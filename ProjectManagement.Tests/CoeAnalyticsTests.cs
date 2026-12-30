using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Analytics;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.Pages.Analytics;
using ProjectManagement.Services.Analytics;
using ProjectManagement.Services.Projects;

namespace ProjectManagement.Tests;

/// <summary>
/// The Ongoing and CoE modes: the aggregation in <see cref="PortfolioAnalyticsService"/> and the
/// page rules on top of it (headline hints, the select-all filter rule, the switcher badges).
/// </summary>
public sealed class CoeAnalyticsTests : IDisposable
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private readonly SqliteConnection _connection;
    private readonly ApplicationDbContext _db;
    private readonly PortfolioAnalyticsService _service;
    private readonly IndexModel _pageModel;

    public CoeAnalyticsTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new ApplicationDbContext(options);
        _db.Database.EnsureCreated();

        _service = new PortfolioAnalyticsService(_db, new WorkflowStageMetadataProvider());
        _pageModel = new IndexModel(_db, new StubProjectAnalyticsService(), _service);
    }

    [Fact]
    public async Task OngoingAnalytics_UsesCanonicalFirstStageAndRecursiveRootCategoryForNewProject()
    {
        var dcdRoot = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        var arVr = new ProjectCategory { Name = "AR / VR", Parent = dcdRoot, SortOrder = 1 };
        var medical = new ProjectCategory { Name = "Medical Simulation", Parent = arVr, SortOrder = 1 };
        _db.ProjectCategories.AddRange(dcdRoot, arVr, medical);

        _db.Projects.Add(new Project
        {
            Name = "VR CMC (Philippines 2026)",
            CreatedByUserId = "seed",
            LifecycleStatus = ProjectLifecycleStatus.Active,
            WorkflowVersion = ProcurementWorkflow.VersionV1,
            Category = medical
        });
        await _db.SaveChangesAsync();

        await _pageModel.OnGetAsync("ongoing", CancellationToken.None);

        var stagePoint = Assert.Single(_pageModel.Ongoing!.ByStageByParentCategory);
        Assert.Equal(StageCodes.FS, stagePoint.StageCode);
        Assert.Equal("DCD Projects", stagePoint.CategoryName);
        Assert.Equal(1, stagePoint.Count);

        var stageBoard = Assert.Single(_pageModel.Ongoing.StageBoard);
        Assert.Equal(StageCodes.FS, stageBoard.StageCode);
        var category = Assert.Single(stageBoard.Categories);
        Assert.Equal("DCD Projects", category.ParentCategoryName);
    }

    [Fact]
    public async Task BuildCoeAsync_ComputesLifecycleStagesAndSubcategories()
    {
        var coeRoot = new ProjectCategory { Name = "CoE Programs" };
        var ai = new ProjectCategory { Name = "AI Innovation", Parent = coeRoot };
        var robotics = new ProjectCategory { Name = "Robotics", Parent = coeRoot };
        _db.ProjectCategories.AddRange(coeRoot, ai, robotics);
        await _db.SaveChangesAsync();

        var activeProject = new Project
        {
            Name = "Active",
            CategoryId = ai.Id,
            LifecycleStatus = ProjectLifecycleStatus.Active,
            CreatedByUserId = "user",
            CreatedAt = DateTime.UtcNow,
            ProjectStages =
            {
                new ProjectStage
                {
                    StageCode = StageCodes.FS,
                    SortOrder = 10,
                    Status = StageStatus.Completed,
                    CompletedOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-7))
                },
                new ProjectStage
                {
                    StageCode = StageCodes.IPA,
                    SortOrder = 20,
                    Status = StageStatus.InProgress
                }
            }
        };

        var completedProject = new Project
        {
            Name = "Completed",
            CategoryId = robotics.Id,
            LifecycleStatus = ProjectLifecycleStatus.Completed,
            CreatedByUserId = "user",
            CreatedAt = DateTime.UtcNow
        };

        var cancelledProject = new Project
        {
            Name = "Cancelled",
            CategoryId = robotics.Id,
            LifecycleStatus = ProjectLifecycleStatus.Cancelled,
            CreatedByUserId = "user",
            CreatedAt = DateTime.UtcNow
        };

        _db.Projects.AddRange(activeProject, completedProject, cancelledProject);
        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        // Cancelled projects are neither shown nor counted; only the slides' notes name them.
        Assert.Equal(2, result.TotalCoeProjects);
        Assert.Equal((1, 1), (result.OngoingCount, result.CompletedCount));
        Assert.Equal(new[] { "Cancelled" }, result.CancelledProjectNames);
        Assert.DoesNotContain(result.SubcategoryProjects.SelectMany(bucket => bucket.Projects), project => project.Name == "Cancelled");

        Assert.Equal(StageCodes.All.Length, result.ByStage.Count);
        var stageBucket = Assert.Single(result.ByStage
            .Where(bucket => bucket.StageName == StageCodes.DisplayNameOf(StageCodes.IPA)));
        Assert.Equal(1, stageBucket.ProjectCount);
        Assert.All(result.ByStage.Where(bucket => bucket.StageName != StageCodes.DisplayNameOf(StageCodes.IPA)), bucket =>
        {
            Assert.Equal(0, bucket.ProjectCount);
        });

        var aiBucket = Assert.Single(result.SubcategoryProjects.Where(s => s.SubcategoryName == "AI Innovation"));
        Assert.Equal((1, 0), (aiBucket.OngoingCount, aiBucket.CompletedCount));

        var roboticsBucket = Assert.Single(result.SubcategoryProjects.Where(s => s.SubcategoryName == "Robotics"));
        Assert.Equal((0, 1), (roboticsBucket.OngoingCount, roboticsBucket.CompletedCount));

        // The steps over the chart are counted from the rows they open.
        var steps = AnalyticsSteps.Coe(result);
        Assert.Equal(new[] { ("Before AoN", 1), ("AoN to supply order", 0), ("Development", 0), ("After development", 0) }, steps.Select(step => (step.Name, step.Count)));
    }

    [Fact]
    public async Task CoeTab_ProjectFiledUnderTheCoeParent_IsLabelledNoSubCategory_AndNotCountedAsOne()
    {
        var coeRoot = new ProjectCategory { Name = "CoE" };
        var midTerm = new ProjectCategory { Name = "CoE Mid Term", Parent = coeRoot };
        var shortTerm = new ProjectCategory { Name = "CoE Short Term", Parent = coeRoot };
        _db.ProjectCategories.AddRange(coeRoot, midTerm, shortTerm);
        await _db.SaveChangesAsync();

        Project P(string name, ProjectCategory category) => new()
        {
            Name = name,
            CategoryId = category.Id,
            LifecycleStatus = ProjectLifecycleStatus.Active,
            CreatedByUserId = "user",
            WorkflowVersion = ProcurementWorkflow.VersionV1
        };
        _db.Projects.AddRange(P("Mid one", midTerm), P("Short one", shortTerm), P("Parent one", coeRoot));
        await _db.SaveChangesAsync();

        await _pageModel.OnGetAsync("coe", CancellationToken.None);
        var coe = _pageModel.Coe!;

        // The parent row is named for what it is and stands last.
        Assert.Equal(new[] { "CoE Mid Term", "CoE Short Term", "CoE (no sub-category)" }, coe.SubcategoryProjects.Select(bucket => bucket.SubcategoryName));
        var parentRow = Assert.Single(coe.SubcategoryProjects, bucket => bucket.WithoutSubcategory);
        Assert.Equal("CoE (no sub-category)", parentRow.SubcategoryName);
        Assert.Equal("Parent one", Assert.Single(parentRow.Projects).Name);

        Assert.Equal(2, coe.SubcategoryCount);
        // The sentence says where every CoE project sits.
        Assert.Equal(
            "3 Centre of Excellence (AR/VR) projects in 2 sub-categories; one project is in neither.",
            string.Concat(_pageModel.Say.Select(part => part.Text)));
    }

    [Fact]
    public async Task BuildCoeAsync_ListsEverySubcategory_LargestFirst()
    {
        var coeRoot = new ProjectCategory { Name = "Centres of Excellence" };
        _db.ProjectCategories.Add(coeRoot);
        await _db.SaveChangesAsync();

        var children = Enumerable.Range(0, 12)
            .Select(i => new ProjectCategory { Name = $"Sub {i:D2}", Parent = coeRoot })
            .ToList();
        _db.ProjectCategories.AddRange(children);
        await _db.SaveChangesAsync();

        foreach (var child in children)
        {
            _db.Projects.Add(new Project
            {
                Name = $"Project {child.Name}",
                CategoryId = child.Id,
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CreatedByUserId = "user",
                CreatedAt = DateTime.UtcNow
            });
        }
        _db.Projects.Add(new Project { Name = "Second", CategoryId = children[^1].Id, LifecycleStatus = ProjectLifecycleStatus.Active, CreatedByUserId = "user" });

        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        Assert.Equal(13, result.TotalCoeProjects);
        Assert.Equal(
            new[] { "Sub 11" }.Concat(Enumerable.Range(0, 11).Select(i => $"Sub {i:D2}")),
            result.SubcategoryProjects.Select(bucket => bucket.SubcategoryName));
    }

    [Fact]
    public async Task BuildCoeAsync_OnlyCancelledProjects_ShowsNone_ButTheSlideNotesStillNameThem()
    {
        var coeRoot = new ProjectCategory { Name = "CoE" };
        _db.ProjectCategories.Add(coeRoot);
        await _db.SaveChangesAsync();
        _db.Projects.Add(new Project { Name = "VR Dropped", CategoryId = coeRoot.Id, LifecycleStatus = ProjectLifecycleStatus.Cancelled, CreatedByUserId = "user" });
        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        Assert.False(result.HasCoeProjects);
        Assert.Empty(result.SubcategoryProjects);
        var slides = ProjectManagement.Services.Analytics.Presentation.CoeSlidesDataBuilder.Build(Today, result, impact: null);
        Assert.Equal(new[] { "VR Dropped" }, slides.CancelledLeftOut);
    }

    [Fact]
    public async Task BuildCoeAsync_NoCoeCategoriesReturnsEmpty()
    {
        var generalCategory = new ProjectCategory { Name = "General" };
        _db.ProjectCategories.Add(generalCategory);
        await _db.SaveChangesAsync();

        _db.Projects.Add(new Project
        {
            Name = "General Project",
            CategoryId = generalCategory.Id,
            LifecycleStatus = ProjectLifecycleStatus.Active,
            CreatedByUserId = "user",
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        Assert.False(result.HasCoeProjects);
        Assert.Empty(result.ByStage);
        Assert.Empty(result.SubcategoryProjects);
    }

    [Fact]
    public async Task OngoingAnalytics_ParentCategoryFilter_HeadlineTotalFollowsTheFilter()
    {
        var dcd = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        var other = new ProjectCategory { Name = "Other R&D Projects", SortOrder = 2 };
        _db.ProjectCategories.AddRange(dcd, other);
        await _db.SaveChangesAsync();

        _db.Projects.AddRange(
            new Project { Name = "DCD one", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1, CategoryId = dcd.Id },
            new Project { Name = "Other one", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1, CategoryId = other.Id },
            new Project { Name = "Other two", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1, CategoryId = other.Id });
        await _db.SaveChangesAsync();

        _pageModel.OngoingStageParentCategoryIds = new List<int> { dcd.Id };
        await _pageModel.OnGetAsync("ongoing", CancellationToken.None);

        Assert.True(_pageModel.IsOngoingFiltered);
        Assert.Equal(3, _pageModel.OngoingCount); // the switcher badge is the portfolio total
        Assert.Equal(1, _pageModel.Ongoing!.TotalOngoingProjects); // the figures follow the filter
        Assert.Equal(1, _pageModel.Ongoing.TopStageCount);
        // The phases follow the filter too: one new project, so one in Pre-AoN and none elsewhere.
        var steps = AnalyticsSteps.Ongoing(_pageModel.Ongoing);
        Assert.Equal(new[] { "Pre-AoN", "Procurement", "Development", "Post-development" }, steps.Select(step => step.Name));
        Assert.Equal(new[] { 1, 0, 0, 0 }, steps.Select(step => step.Count));
        Assert.Equal("none past 180 days", steps[0].Hint);
        Assert.Equal(new[] { "FS", "IPA", "SOW", "AON" }, steps[0].StageCodes);
        Assert.Equal(
            "1 of the 3 ongoing projects is in the parent categories you chose. None has been in its current stage for more than 180 days.",
            string.Concat(_pageModel.Say.Select(part => part.Text)));
    }

    [Fact]
    public async Task OngoingAnalytics_NoFilter_HeadlineTotalIsThePortfolio()
    {
        var dcd = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        _db.ProjectCategories.Add(dcd);
        await _db.SaveChangesAsync();
        _db.Projects.AddRange(
            new Project { Name = "A", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1, CategoryId = dcd.Id },
            new Project { Name = "B", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1 });
        await _db.SaveChangesAsync();

        await _pageModel.OnGetAsync("ongoing", CancellationToken.None);

        Assert.False(_pageModel.IsOngoingFiltered);
        Assert.Equal(2, _pageModel.Ongoing!.TotalOngoingProjects);
        Assert.Equal(2, _pageModel.Ongoing.Phases.Sum(phase => phase.Count));
    }

    [Fact]
    public async Task BuildOngoingAsync_PartitionsProjectsIntoTheFourPhasesByCurrentStage()
    {
        var root = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        _db.ProjectCategories.Add(root);
        await _db.SaveChangesAsync();
        var started = new DateOnly(2026, 1, 1);

        Project At(string name, params (string Code, StageStatus Status)[] stages) => new()
        {
            Name = name,
            CreatedByUserId = "seed",
            LifecycleStatus = ProjectLifecycleStatus.Active,
            WorkflowVersion = ProcurementWorkflow.VersionV1,
            CategoryId = root.Id,
            ProjectStages = stages
                .Select((stage, index) => new ProjectStage
                {
                    StageCode = stage.Code,
                    SortOrder = (index + 1) * 10,
                    Status = stage.Status,
                    ActualStart = started,
                    CompletedOn = stage.Status == StageStatus.Completed ? started.AddDays(1) : null
                })
                .ToList()
        };

        _db.Projects.AddRange(
            At("No stages at all"),
            At("In SoW", (StageCodes.FS, StageStatus.Completed), (StageCodes.IPA, StageStatus.Completed), (StageCodes.SOW, StageStatus.InProgress)),
            At("AoN done, in Bid", (StageCodes.FS, StageStatus.Completed), (StageCodes.IPA, StageStatus.Completed), (StageCodes.SOW, StageStatus.Completed), (StageCodes.AON, StageStatus.Completed), (StageCodes.BID, StageStatus.InProgress)),
            At("In SO", (StageCodes.FS, StageStatus.Completed), (StageCodes.IPA, StageStatus.Completed), (StageCodes.SOW, StageStatus.Completed), (StageCodes.AON, StageStatus.Completed), (StageCodes.BID, StageStatus.Completed), (StageCodes.TEC, StageStatus.Completed), (StageCodes.BM, StageStatus.Completed), (StageCodes.COB, StageStatus.Completed), (StageCodes.PNC, StageStatus.Completed), (StageCodes.EAS, StageStatus.Completed), (StageCodes.SO, StageStatus.InProgress)),
            At("In Devp", (StageCodes.FS, StageStatus.Completed), (StageCodes.IPA, StageStatus.Completed), (StageCodes.SOW, StageStatus.Completed), (StageCodes.AON, StageStatus.Completed), (StageCodes.BID, StageStatus.Completed), (StageCodes.TEC, StageStatus.Completed), (StageCodes.BM, StageStatus.Completed), (StageCodes.COB, StageStatus.Completed), (StageCodes.PNC, StageStatus.Completed), (StageCodes.EAS, StageStatus.Completed), (StageCodes.SO, StageStatus.Completed), (StageCodes.DEVP, StageStatus.InProgress)),
            At("Devp done, in ATP", (StageCodes.FS, StageStatus.Completed), (StageCodes.IPA, StageStatus.Completed), (StageCodes.SOW, StageStatus.Completed), (StageCodes.AON, StageStatus.Completed), (StageCodes.BID, StageStatus.Completed), (StageCodes.TEC, StageStatus.Completed), (StageCodes.BM, StageStatus.Completed), (StageCodes.COB, StageStatus.Completed), (StageCodes.PNC, StageStatus.Completed), (StageCodes.EAS, StageStatus.Completed), (StageCodes.SO, StageStatus.Completed), (StageCodes.DEVP, StageStatus.Completed), (StageCodes.ATP, StageStatus.InProgress)));
        await _db.SaveChangesAsync();

        var result = await _service.BuildOngoingAsync(Array.Empty<int>(), new[] { root.Id }, started.AddDays(OngoingAnalyticsVm.LongStageThresholdDays + 10), CancellationToken.None);

        Assert.Equal(new[] { "pre-aon", "procurement", "development", "post-development" }, result.Phases.Select(phase => phase.Key));
        Assert.Equal(new[] { 2, 2, 1, 1 }, result.Phases.Select(phase => phase.Count));
        Assert.Equal(result.TotalOngoingProjects, result.Phases.Sum(phase => phase.Count));
        // Every project with a start date has sat in its stage past the threshold; the one without stages has no age.
        Assert.Equal(new[] { 1, 2, 1, 1 }, result.Phases.Select(phase => phase.PastThresholdCount));
        // The list the "past 180 days" link opens holds exactly the projects that figure counts.
        Assert.Equal(result.ProjectsPastThreshold, result.LongStageBoard.Sum(group => group.Projects.Count));
        Assert.All(result.LongStageBoard.SelectMany(group => group.Projects), project => Assert.EndsWith(" days", project.Detail));
        Assert.Equal(new[] { StageCodes.FS, StageCodes.IPA, StageCodes.SOW, StageCodes.AON }, result.Phases[0].StageCodes);
        Assert.Equal(new[] { StageCodes.DEVP }, result.Phases[2].StageCodes);
    }

    [Fact]
    public void StagePhases_CoverEveryWorkflowStageExactlyOnce_AndNoStageIsPreAon()
    {
        var mapped = StagePhases.All.SelectMany(definition => definition.StageCodes).ToList();

        Assert.Equal(StageCodes.All.OrderBy(code => code), mapped.OrderBy(code => code));
        Assert.Equal(mapped.Count, mapped.Distinct().Count());
        Assert.Equal(StagePhase.PreAon, StagePhases.Of(null));
        Assert.Equal(StagePhase.PreAon, StagePhases.Of(StageCodes.AON));
        Assert.Equal(StagePhase.Procurement, StagePhases.Of(StageCodes.SO));
        Assert.Equal(StagePhase.Development, StagePhases.Of("devp"));
        Assert.Equal(StagePhase.PostDevelopment, StagePhases.Of(StageCodes.TOT));
        Assert.Null(StagePhases.Of("ADHOC"));
    }

    [Fact]
    public async Task OngoingAnalytics_SelectAllParentCategories_IsNoFilterAndKeepsUncategorizedProjects()
    {
        var dcd = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        var other = new ProjectCategory { Name = "Other R&D Projects", SortOrder = 2 };
        _db.ProjectCategories.AddRange(dcd, other);
        await _db.SaveChangesAsync();
        _db.Projects.AddRange(
            new Project { Name = "DCD one", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1, CategoryId = dcd.Id },
            new Project { Name = "No category", CreatedByUserId = "seed", LifecycleStatus = ProjectLifecycleStatus.Active, WorkflowVersion = ProcurementWorkflow.VersionV1 });
        await _db.SaveChangesAsync();

        _pageModel.OngoingStageParentCategoryIds = new List<int> { dcd.Id, other.Id };
        await _pageModel.OnGetAsync("ongoing", CancellationToken.None);

        Assert.False(_pageModel.IsOngoingFiltered);
        Assert.Empty(_pageModel.ActiveOngoingStageParentCategoryIds);
        Assert.Equal(2, _pageModel.Ongoing!.TotalOngoingProjects);
        Assert.Equal(2, _pageModel.Ongoing.StageBoard.Sum(stage => stage.StageCount));
        Assert.Contains(_pageModel.Ongoing.ByStageByParentCategory, point => point.CategoryName == "Uncategorized");
    }

    [Fact]
    public async Task CountCoeProjectsAsync_MatchesTheFullAggregationTotal()
    {
        var coeRoot = new ProjectCategory { Name = "CoE Programs" };
        var ai = new ProjectCategory { Name = "AI Innovation", Parent = coeRoot };
        var general = new ProjectCategory { Name = "General" };
        _db.ProjectCategories.AddRange(coeRoot, ai, general);
        await _db.SaveChangesAsync();

        _db.Projects.AddRange(
            new Project { Name = "CoE active", CategoryId = ai.Id, LifecycleStatus = ProjectLifecycleStatus.Active, CreatedByUserId = "user" },
            new Project { Name = "CoE completed", CategoryId = coeRoot.Id, LifecycleStatus = ProjectLifecycleStatus.Completed, CreatedByUserId = "user" },
            new Project { Name = "CoE cancelled", CategoryId = ai.Id, LifecycleStatus = ProjectLifecycleStatus.Cancelled, CreatedByUserId = "user" },
            new Project { Name = "CoE archived", CategoryId = ai.Id, LifecycleStatus = ProjectLifecycleStatus.Active, CreatedByUserId = "user", IsArchived = true },
            new Project { Name = "General", CategoryId = general.Id, LifecycleStatus = ProjectLifecycleStatus.Active, CreatedByUserId = "user" });
        await _db.SaveChangesAsync();

        var count = await _service.CountCoeProjectsAsync(CancellationToken.None);
        var full = await _service.BuildCoeAsync(Today, CancellationToken.None);

        Assert.Equal(2, count);
        Assert.Equal(full.TotalCoeProjects, count);
    }

    [Fact]
    public async Task CountCoeProjectsAsync_NoCoeCategoriesIsZero()
    {
        _db.ProjectCategories.Add(new ProjectCategory { Name = "General" });
        await _db.SaveChangesAsync();

        Assert.Equal(0, await _service.CountCoeProjectsAsync(CancellationToken.None));
    }

    [Fact]
    public async Task OngoingTab_CoeBadgeIsTheCoeTotal_AndCoeTabHydratesTheMode()
    {
        var coeRoot = new ProjectCategory { Name = "Centre of Excellence" };
        _db.ProjectCategories.Add(coeRoot);
        await _db.SaveChangesAsync();
        _db.Projects.Add(new Project { Name = "CoE one", CategoryId = coeRoot.Id, LifecycleStatus = ProjectLifecycleStatus.Active, CreatedByUserId = "user", WorkflowVersion = ProcurementWorkflow.VersionV1 });
        await _db.SaveChangesAsync();

        await _pageModel.OnGetAsync("ongoing", CancellationToken.None);
        Assert.Equal(1, _pageModel.CoeCount);
        Assert.Null(_pageModel.Coe);

        await _pageModel.OnGetAsync("coe", CancellationToken.None);
        Assert.Equal(1, _pageModel.CoeCount);
        Assert.NotNull(_pageModel.Coe);
        Assert.Equal(1, _pageModel.Coe!.OngoingCount);
    }

    [Fact]
    public async Task BuildOngoingAsync_MeasuresDaysInStageAgainstTheReferenceDate()
    {
        var root = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        _db.ProjectCategories.Add(root);
        await _db.SaveChangesAsync();
        var started = new DateOnly(2026, 1, 1);
        _db.Projects.Add(new Project
        {
            Name = "In FS",
            CreatedByUserId = "seed",
            LifecycleStatus = ProjectLifecycleStatus.Active,
            WorkflowVersion = ProcurementWorkflow.VersionV1,
            CategoryId = root.Id,
            ProjectStages =
            {
                new ProjectStage { StageCode = StageCodes.FS, SortOrder = 10, Status = StageStatus.InProgress, ActualStart = started }
            }
        });
        await _db.SaveChangesAsync();

        var tenDaysLater = await _service.BuildOngoingAsync(Array.Empty<int>(), new[] { root.Id }, started.AddDays(10), CancellationToken.None);
        var pastThreshold = await _service.BuildOngoingAsync(Array.Empty<int>(), new[] { root.Id }, started.AddDays(OngoingAnalyticsVm.LongStageThresholdDays + 20), CancellationToken.None);

        Assert.Equal(1, tenDaysLater.TotalOngoingProjects);
        Assert.Equal(StageCodes.FS, Assert.Single(tenDaysLater.StageBoard).StageCode);
        Assert.Equal(0, tenDaysLater.ProjectsPastThreshold);
        Assert.Equal(1, pastThreshold.ProjectsPastThreshold);
        Assert.True(pastThreshold.MedianDaysInCurrentStage > tenDaysLater.MedianDaysInCurrentStage);
    }

    [Fact]
    public async Task BuildOngoingAsync_AgesARunningStageWithoutAStartFromTheDayAfterItsPredecessor()
    {
        var root = new ProjectCategory { Name = "DCD Projects", SortOrder = 1 };
        _db.ProjectCategories.Add(root);
        await _db.SaveChangesAsync();
        var fsDone = new DateOnly(2026, 1, 10);
        _db.Projects.Add(new Project
        {
            Name = "In SoW, start not recorded",
            CreatedByUserId = "seed",
            LifecycleStatus = ProjectLifecycleStatus.Active,
            WorkflowVersion = ProcurementWorkflow.VersionV2,
            CategoryId = root.Id,
            ProjectStages =
            {
                new ProjectStage { StageCode = StageCodes.FS, SortOrder = 10, Status = StageStatus.Completed, ActualStart = new DateOnly(2026, 1, 1), CompletedOn = fsDone },
                new ProjectStage { StageCode = StageCodes.SOW, SortOrder = 20, Status = StageStatus.InProgress }
            }
        });
        await _db.SaveChangesAsync();

        var result = await _service.BuildOngoingAsync(Array.Empty<int>(), new[] { root.Id }, fsDone.AddDays(21), CancellationToken.None);

        // SoW began on 11 Jan, the day after FS finished: 20 days in stage by 31 Jan.
        Assert.Equal(20, result.MedianDaysInCurrentStage);
    }

    [Fact]
    public async Task BuildCoeAsync_ListsArVrProjectsOutsideTheCoe_EarlierAndUnderDcd_CompletedFirst()
    {
        var coeRoot = new ProjectCategory { Name = "CoE" };
        var coeShort = new ProjectCategory { Name = "CoE Short Term", Parent = coeRoot };
        var dcd = new ProjectCategory { Name = "DCD Projects" };
        var dcdChild = new ProjectCategory { Name = "Simulators", Parent = dcd };
        var other = new ProjectCategory { Name = "Other R&D Projects" };
        _db.ProjectCategories.AddRange(coeRoot, coeShort, dcd, dcdChild, other);
        var arVr = new TechnicalCategory { Name = "AR/ VR", IsActive = true };
        var firing = new TechnicalCategory { Name = "Firing Smls", IsActive = true };
        _db.TechnicalCategories.AddRange(arVr, firing);
        await _db.SaveChangesAsync();

        Project P(string name, ProjectCategory? category, TechnicalCategory tech, ProjectLifecycleStatus status, int? year = null, bool build = false) => new()
        {
            Name = name, CreatedByUserId = "seed", LifecycleStatus = status, CompletedYear = year, IsBuild = build,
            CategoryId = category?.Id, TechnicalCategoryId = tech.Id, WorkflowVersion = ProcurementWorkflow.VersionV1
        };
        _db.Projects.AddRange(
            P("In the CoE", coeShort, arVr, ProjectLifecycleStatus.Active),                       // excluded: CoE category
            P("Other, not AR/VR", other, firing, ProjectLifecycleStatus.Completed, 2020),          // excluded: not AR/VR
            P("VR Sniper", other, arVr, ProjectLifecycleStatus.Completed, 2022),
            P("VR Medical", other, arVr, ProjectLifecycleStatus.Completed, 2020),
            P("VR Tac RPA", other, arVr, ProjectLifecycleStatus.Active),
            P("AR Dropped", other, arVr, ProjectLifecycleStatus.Cancelled),
            P("No category VR", null, arVr, ProjectLifecycleStatus.Completed, 2019),
            P("DCD fresh VR", dcdChild, arVr, ProjectLifecycleStatus.Active),
            P("DCD VR for Bangladesh", dcd, arVr, ProjectLifecycleStatus.Completed, 2021, build: true));
        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        Assert.Equal(new[] { "earlier", "dcd-fresh", "dcd-repeat" }, result.ArVrOutsideCoe.Select(group => group.Key));
        var earlier = result.ArVrOutsideCoe[0];
        Assert.Equal(4, earlier.Count);
        Assert.Equal("3 completed · 1 ongoing", earlier.Hint);
        // Completed first, oldest first; then ongoing with its stage; the cancelled one is not shown.
        Assert.Equal(new[] { "No category VR", "VR Medical", "VR Sniper", "VR Tac RPA" }, earlier.Projects.Select(project => project.ProjectName));
        Assert.Equal("Completed 2019", earlier.Projects[0].Detail);
        Assert.Equal("Ongoing · " + StageCodes.DisplayNameOf(StageCodes.FS), earlier.Projects[3].Detail);

        var fresh = result.ArVrOutsideCoe[1];
        Assert.Equal("DCD fresh VR", Assert.Single(fresh.Projects).ProjectName); // a DCD child category rolls up to DCD
        var repeat = result.ArVrOutsideCoe[2];
        Assert.Equal("DCD VR for Bangladesh", Assert.Single(repeat.Projects).ProjectName);
        Assert.Equal("Completed 2021", repeat.Projects[0].Detail);

        Assert.Equal(1, result.TotalCoeProjects); // the lists are not part of the CoE counts

        // Completed AR/VR projects by where they sit: the CoE first, then the three groups.
        Assert.Equal(
            new[] { ("CoE (AR/VR)", 0), ("Before the CoE nomination", 3), ("DCD · Fresh projects", 0), ("DCD · Repeat builds", 1) },
            result.ArVrCompleted.Select(group => (group.Name, group.Completed)));
        Assert.Equal(4, result.ArVrCompletedTotal);
        Assert.Equal(
            new[] { ("No category VR", (int?)2019), ("VR Medical", 2020), ("VR Sniper", 2022) },
            result.ArVrCompleted[1].Projects.Select(project => (project.Name, project.Year)).OrderBy(item => item.Year));
    }

    [Fact]
    public async Task BuildCoeAsync_CarriesTheCurrentStagePdc_ForOngoingProjects()
    {
        var coeRoot = new ProjectCategory { Name = "CoE" };
        var mid = new ProjectCategory { Name = "CoE Mid Term", Parent = coeRoot };
        _db.ProjectCategories.AddRange(coeRoot, mid);
        await _db.SaveChangesAsync();

        var pdc = Today.AddDays(120);
        _db.Projects.Add(new Project
        {
            Name = "VR Gunnery",
            CategoryId = mid.Id,
            LifecycleStatus = ProjectLifecycleStatus.Active,
            CreatedByUserId = "user",
            WorkflowVersion = ProcurementWorkflow.VersionV1,
            ProjectStages =
            {
                new ProjectStage { StageCode = StageCodes.FS, SortOrder = 10, Status = StageStatus.Completed, CompletedOn = Today.AddDays(-200) },
                new ProjectStage { StageCode = StageCodes.DEVP, SortOrder = 20, Status = StageStatus.InProgress, ActualStart = Today.AddDays(-30), PlannedDue = pdc }
            }
        });
        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        var project = Assert.Single(Assert.Single(result.SubcategoryProjects).Projects);
        Assert.Equal(StageCodes.DEVP, project.CurrentStageCode);
        Assert.Equal(pdc, project.CurrentStagePdc);
    }

    [Fact]
    public async Task BuildCoeAsync_ArVrGroupsAreAlwaysPresent_AtZeroWhenEmpty()
    {
        _db.ProjectCategories.Add(new ProjectCategory { Name = "General" });
        await _db.SaveChangesAsync();

        var result = await _service.BuildCoeAsync(Today, CancellationToken.None);

        Assert.Equal(3, result.ArVrOutsideCoe.Count);
        Assert.All(result.ArVrOutsideCoe, group => { Assert.Equal(0, group.Count); Assert.Null(group.Hint); });
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    /// <summary>The Insights service is not under test here; the page only needs an instance.</summary>
    private sealed class StubProjectAnalyticsService : IProjectAnalyticsService
    {
        public Task<CategoryShareResult> GetCategoryShareAsync(ProjectLifecycleFilter lifecycle, int? categoryId = null, int? technicalCategoryId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CategoryShareResult(Array.Empty<CategoryShareSlice>(), 0));

        public Task<StageDistributionResult> GetStageDistributionAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StageDistributionResult(Array.Empty<StageDistributionItem>(), lifecycle));

        public Task<SlipBucketResult> GetSlipBucketsAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SlipBucketResult(Array.Empty<SlipBucketItem>()));

        public Task<IReadOnlyCollection<int>> GetProjectIdsForSlipBucketAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, string bucketKey, CancellationToken cancellationToken = default, IReadOnlyCollection<int>? expandedCategoryIds = null) =>
            Task.FromResult<IReadOnlyCollection<int>>(Array.Empty<int>());

        public Task<TopOverdueProjectsResult> GetTopOverdueProjectsAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, int take, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TopOverdueProjectsResult(Array.Empty<TopOverdueProject>()));

        public Task<StageTimeInsightsVm> GetStageTimeInsightsAsync(int? categoryId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StageTimeInsightsVm { SelectedCategoryId = categoryId });
    }
}
