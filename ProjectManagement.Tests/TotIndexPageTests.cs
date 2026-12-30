using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Pages.Tot;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Remarks;
using ProjectManagement.Services;
using ProjectManagement.Services.Remarks;
using ProjectManagement.Utilities.PartialDates;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>
/// The ToT register hosts the shared drawer with its own rules: Project Office, HoD and Admin act
/// on any project, a Project Officer on projects they lead; HoD and Admin save directly and decide,
/// everyone else submits for approval; viewers (the Comdt) only read (redesign PR 6b).
/// </summary>
public sealed class TotIndexPageTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 6, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("office", "Project Office", true)]
    [InlineData("office-alt", "ProjectOffice", true)]
    [InlineData("hod", "HoD", true)]
    [InlineData("po-1", "Project Officer", false)]
    [InlineData("comdt", "Comdt", false)]
    public async Task Details_ReportWhoMayUpdateAnotherOfficersProject(string userId, string role, bool canManage)
    {
        await using var db = await SeedAsync();

        var details = await DetailsAsync(db, 630, userId, role);

        Assert.Equal(canManage, details.GetProperty("canManage").GetBoolean());
        Assert.Equal("Another officer project", details.GetProperty("projectName").GetString());
    }

    [Fact]
    public async Task ProjectOfficer_SubmitsForTheirOwnProjectOnly()
    {
        await using var db = await SeedAsync();

        var other = await SaveAsync(db, 630, "po-1", "Project Officer", ProjectTotStatus.NotRequired);
        var own = await SaveAsync(db, 631, "po-1", "Project Officer", ProjectTotStatus.NotRequired);

        Assert.Equal(StatusCodes.Status403Forbidden, other.Status);
        Assert.Equal(StatusCodes.Status200OK, own.Status);
        Assert.True(own.Body.GetProperty("submittedForApproval").GetBoolean());
        Assert.False(await db.ProjectTotRequests.AnyAsync(r => r.ProjectId == 630));
        Assert.Equal(ProjectTotStatus.NotRequired, (await db.ProjectTotRequests.SingleAsync(r => r.ProjectId == 631)).ProposedStatus);
    }

    [Fact]
    public async Task ProjectOffice_SubmitsForAnyProject_ForApproval()
    {
        await using var db = await SeedAsync();

        var result = await SaveAsync(db, 630, "office", "Project Office", ProjectTotStatus.NotRequired);

        Assert.Equal(StatusCodes.Status200OK, result.Status);
        Assert.True(result.Body.GetProperty("submittedForApproval").GetBoolean());
        db.ChangeTracker.Clear();
        Assert.Equal(ProjectTotStatus.NotStarted, (await db.ProjectTots.SingleAsync(t => t.ProjectId == 630)).Status);
    }

    [Fact]
    public async Task Hod_SavesDirectly()
    {
        await using var db = await SeedAsync();

        var result = await SaveAsync(db, 630, "hod", "HoD", ProjectTotStatus.NotRequired);

        Assert.Equal(StatusCodes.Status200OK, result.Status);
        Assert.False(result.Body.GetProperty("submittedForApproval").GetBoolean());
        db.ChangeTracker.Clear();
        Assert.Equal(ProjectTotStatus.NotRequired, (await db.ProjectTots.SingleAsync(t => t.ProjectId == 630)).Status);
    }

    [Fact]
    public async Task Viewer_CannotSaveOrDecide()
    {
        await using var db = await SeedAsync();

        var save = await SaveAsync(db, 630, "comdt", "Comdt", ProjectTotStatus.NotRequired);
        var decide = await DecideAsync(db, 630, "comdt", "Comdt", approve: true, version: "AAAA", reason: null);

        Assert.Equal(StatusCodes.Status403Forbidden, save.Status);
        Assert.Equal(StatusCodes.Status403Forbidden, decide.Status);
    }

    [Fact]
    public async Task Hod_DecidesASubmissionFromTheRegister()
    {
        await using var db = await SeedAsync();
        await SaveAsync(db, 630, "office", "Project Office", ProjectTotStatus.NotRequired);
        var details = await DetailsAsync(db, 630, "hod", "HoD");
        var pending = details.GetProperty("pending");
        Assert.True(pending.GetProperty("canDecide").GetBoolean());

        var stale = await DecideAsync(db, 630, "hod", "HoD", approve: true, version: "AAAAAAAAAAAAAAAAAAAAAA==", reason: null);
        var rejectWithoutReason = await DecideAsync(db, 630, "hod", "HoD", approve: false, pending.GetProperty("rowVersion").GetString(), reason: " ");
        var approve = await DecideAsync(db, 630, "hod", "HoD", approve: true, pending.GetProperty("rowVersion").GetString(), reason: null);

        Assert.Equal(StatusCodes.Status409Conflict, stale.Status);
        Assert.Equal(StatusCodes.Status400BadRequest, rejectWithoutReason.Status);
        Assert.Equal(StatusCodes.Status200OK, approve.Status);
        db.ChangeTracker.Clear();
        Assert.Equal(ProjectTotStatus.NotRequired, (await db.ProjectTots.SingleAsync(t => t.ProjectId == 630)).Status);
    }

    [Fact]
    public async Task ProjectOffice_CannotDecide()
    {
        await using var db = await SeedAsync();
        await SaveAsync(db, 630, "po-other", "Project Officer", ProjectTotStatus.NotRequired);
        var details = await DetailsAsync(db, 630, "office", "Project Office");

        var decide = await DecideAsync(db, 630, "office", "Project Office", approve: true, details.GetProperty("pending").GetProperty("rowVersion").GetString(), reason: null);

        Assert.False(details.GetProperty("pending").GetProperty("canDecide").GetBoolean());
        Assert.Equal(StatusCodes.Status403Forbidden, decide.Status);
    }

    [Fact]
    public async Task ArchivedProject_IsReadOnly()
    {
        await using var db = await SeedAsync();
        var project = await db.Projects.SingleAsync(p => p.Id == 631);
        project.IsArchived = true;
        await db.SaveChangesAsync();

        var result = await SaveAsync(db, 631, "office", "Project Office", ProjectTotStatus.NotRequired);

        Assert.NotEqual(StatusCodes.Status200OK, result.Status);
    }

    [Theory]
    [InlineData("hod", "HoD", 630, null, RemarkActorRole.HeadOfDepartment, RemarkType.Internal)]
    [InlineData("hod", "HoD", 630, RemarkType.External, RemarkActorRole.HeadOfDepartment, RemarkType.External)]
    [InlineData("po-1", "Project Officer", 631, null, RemarkActorRole.ProjectOfficer, RemarkType.Internal)]
    public async Task Remarks_GoThroughTheRemarkService_WithTheAuthorsRole(
        string userId, string role, int projectId, RemarkType? chosen, RemarkActorRole expectedRole, RemarkType expectedType)
    {
        await using var db = await SeedAsync();
        var remarks = new RecordingRemarkService();
        var page = CreatePage(db, userId, role, remarks);

        var result = Assert.IsType<JsonResult>(await page.OnPostTotRemarkAsync(projectId, projectId, "Checked with the user unit.", chosen, CancellationToken.None));

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode ?? StatusCodes.Status200OK);
        var request = Assert.Single(remarks.Created);
        Assert.Equal(projectId, request.ProjectId);
        Assert.Equal(expectedRole, request.Actor.ActorRole);
        Assert.Equal(expectedType, request.Type);
        Assert.Equal(RemarkScope.TransferOfTechnology, request.Scope);
        Assert.Equal("Checked with the user unit.", request.Body);
    }

    [Theory]
    [InlineData("office", "Project Office", 630)] // may update ToT; external remarks are the HoD's
    [InlineData("po-1", "Project Officer", 630)] // not their project
    public async Task Remarks_AreRefusedToThoseWhoMayNotAddThem(string userId, string role, int projectId)
    {
        await using var db = await SeedAsync();
        var remarks = new RecordingRemarkService();

        var result = Assert.IsType<JsonResult>(await CreatePage(db, userId, role, remarks)
            .OnPostTotRemarkAsync(projectId, projectId, "Not mine to add.", null, CancellationToken.None));

        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        Assert.Empty(remarks.Created);
    }

    [Theory]
    [InlineData("hod", "HoD", IndexModel.TotRoleView.Approver)]
    [InlineData("admin", "Admin", IndexModel.TotRoleView.Approver)]
    [InlineData("office", "Project Office", IndexModel.TotRoleView.Maintainer)]
    [InlineData("po-1", "Project Officer", IndexModel.TotRoleView.Maintainer)]
    [InlineData("comdt", "Comdt", IndexModel.TotRoleView.Viewer)]
    public async Task WaitingLine_FollowsTheReadersRole(string userId, string role, IndexModel.TotRoleView expected)
    {
        await using var db = await SeedAsync();
        var page = CreatePage(db, userId, role);

        await page.OnGetAsync(CancellationToken.None);

        Assert.Equal(expected, page.RoleView);
    }

    [Fact]
    public async Task WaitingLine_NamesTheUpdate_AndForAProjectOfficerOnlyTheirOwn()
    {
        await using var db = await SeedAsync();
        await SaveAsync(db, 630, "office", "Project Office", ProjectTotStatus.NotRequired);
        var hod = CreatePage(db, "hod", "HoD");
        var officer = CreatePage(db, "po-1", "Project Officer");
        var office = CreatePage(db, "office", "Project Office");

        await hod.OnGetAsync(CancellationToken.None);
        await officer.OnGetAsync(CancellationToken.None);
        await office.OnGetAsync(CancellationToken.None);

        var waiting = Assert.Single(hod.WaitingForDecision);
        Assert.Equal(630, waiting.ProjectId);
        Assert.Equal("Not started → Not required", ProjectTotOverview.ChangeSummary(waiting.Pending!));
        Assert.True(officer.OwnProjectsOnly);
        Assert.Empty(officer.WaitingForDecision);
        Assert.False(office.OwnProjectsOnly);
        Assert.Single(office.WaitingForDecision);
    }

    [Fact]
    public async Task Opening_ShowsRecentlyCompletedProjects_ThoseStillToFinishFirst()
    {
        await using var db = await SeedAsync();
        db.Projects.AddRange(
            RecentProject(640, "A done", 2026, ProjectTotStatus.Completed),
            RecentProject(641, "B not known", 2026, ProjectTotStatus.NotKnown),
            RecentProject(642, "C not required", 2026, ProjectTotStatus.NotRequired),
            RecentProject(643, "D not started", 2025, ProjectTotStatus.NotStarted),
            RecentProject(644, "E under way", 2024, ProjectTotStatus.InProgress));
        await db.SaveChangesAsync();
        var page = CreatePage(db, "comdt", "Comdt");

        await page.OnGetAsync(CancellationToken.None);

        Assert.True(page.IsRecentView);
        Assert.Equal(2024, page.RecentSinceYear);
        Assert.Equal(new[] { 644, 643, 632, 641, 640 }, page.Projects.Select(p => p.ProjectId));
        Assert.Equal(5, page.StatusCounts.Recent);
        Assert.Equal(10, page.StatusCountAll);
        Assert.Equal("Of the 5 projects completed since 2024 that need it, 1 has completed Transfer of Technology.", page.Narrative);
        Assert.Empty(page.RegisterRoute());
    }

    [Fact]
    public async Task SearchAndFilters_CoverEveryProject_UnlessRecentIsChosen()
    {
        await using var db = await SeedAsync();
        var search = CreatePage(db, "comdt", "Comdt");
        search.SearchTerm = "project";
        await search.OnGetAsync(CancellationToken.None);
        Assert.False(search.IsRecentView);
        Assert.Equal(new[] { 630, 631, 632 }, search.Projects.Select(p => p.ProjectId));
        Assert.Equal(1, search.StatusCounts.Recent);

        var recent = CreatePage(db, "comdt", "Comdt");
        recent.SearchTerm = "project";
        recent.Show = "recent";
        recent.Sort = "name";
        await recent.OnGetAsync(CancellationToken.None);
        Assert.Equal(632, Assert.Single(recent.Projects).ProjectId);
        // The links carry the choice, and the order when it is not the view's own.
        Assert.Equal("recent", recent.RegisterRoute()[nameof(recent.Show)]);
        Assert.Equal("name", recent.RegisterRoute()[nameof(recent.Sort)]);
    }

    [Fact]
    public async Task NoYearView_ListsTheProjectsTheRecentViewCannotPlace()
    {
        await using var db = await SeedAsync();
        var needs = RecentProject(650, "No year", 2026, ProjectTotStatus.NotStarted);
        var notRequired = RecentProject(651, "No year, not required", 2026, ProjectTotStatus.NotRequired);
        needs.CompletedYear = notRequired.CompletedYear = null;
        db.Projects.AddRange(needs, notRequired);
        await db.SaveChangesAsync();
        var opening = CreatePage(db, "comdt", "Comdt");
        var export = new StubProjectTotExportService();
        var page = CreatePage(db, "hod", "HoD", export: export);
        page.TempData = new TempDataDictionary(page.HttpContext, new NoTempData());
        page.Show = "noyear";

        await opening.OnGetAsync(CancellationToken.None);
        await page.OnGetAsync(CancellationToken.None);
        await page.OnPostExportAsync(CancellationToken.None);

        Assert.DoesNotContain(opening.Projects, p => p.ProjectId == 650);
        Assert.Equal(1, opening.Position.NoCompletionYear);
        Assert.Equal(650, Assert.Single(page.Projects).ProjectId);
        Assert.Equal("noyear", page.RegisterRoute()[nameof(page.Show)]);
        Assert.True(export.Last!.NoProjectCompletionYear);
        Assert.True(export.Last.RequiresTotOnly);
    }

    [Fact]
    public async Task YearsTab_GivesTheCompletionsPerYear()
    {
        await using var db = await SeedAsync();
        var page = CreatePage(db, "comdt", "Comdt");
        page.Show = "years";

        await page.OnGetAsync(CancellationToken.None);

        Assert.True(page.ShowYears);
        Assert.False(page.IsRecentView);
        Assert.Equal(new[] { 2020, 2025 }, page.YearlyCompletions.Where(p => p.Count > 0).Select(p => p.Year));
    }

    [Theory]
    [InlineData(null, null, 2024)]
    [InlineData("all", null, null)]
    [InlineData(null, "project", null)]
    [InlineData("recent", "project", 2024)]
    public async Task Export_CarriesTheViewOnScreen(string? show, string? search, int? expectedSince)
    {
        await using var db = await SeedAsync();
        var export = new StubProjectTotExportService();
        var page = CreatePage(db, "hod", "HoD", export: export);
        page.TempData = new TempDataDictionary(page.HttpContext, new NoTempData());
        page.Show = show;
        page.SearchTerm = search;

        await page.OnPostExportAsync(CancellationToken.None);

        Assert.Equal(expectedSince, export.Last!.ProjectCompletedSinceYear);
        Assert.Equal(expectedSince.HasValue, export.Last.RequiresTotOnly);
    }

    private static Project RecentProject(int id, string name, int year, ProjectTotStatus status) => new()
    {
        Id = id,
        Name = name,
        CreatedByUserId = "office",
        CreatedAt = new DateTime(year, 1, 1),
        LifecycleStatus = ProjectLifecycleStatus.Completed,
        CompletedYear = year,
        RowVersion = new byte[] { 1 },
        Tot = new ProjectTot { ProjectId = id, Status = status }
    };

    private sealed class NoTempData : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    [Fact]
    public async Task Details_ProjectWithoutARecord_SaysNotStartedLikeTheRegister()
    {
        await using var db = await SeedAsync();
        db.ProjectTots.Remove(await db.ProjectTots.SingleAsync(t => t.ProjectId == 632));
        await db.SaveChangesAsync();

        var details = await DetailsAsync(db, 632, "hod", "HoD");

        Assert.Equal("Not started", details.GetProperty("summary").GetProperty("statusLabel").GetString());
        Assert.Equal("Not started", details.GetProperty("card").GetProperty("Title").GetString());
    }

    [Theory]
    [InlineData(null, null, new[] { 630, 633, 634, 631, 632 })]          // name: "Another…", "Completed in 2020", "Completed in 2025", "Own project", "Recent project"
    [InlineData("project", "desc", new[] { 632, 634, 633, 631, 630 })]  // project completed 2024, 2022, 2019, 2016, 2015
    [InlineData("tot", "desc", new[] { 634, 633, 630, 631, 632 })]      // ToT completed first, the rest last by name
    [InlineData("status", null, new[] { 633, 634, 630, 631, 632 })]     // Completed before Not started
    public async Task Register_SortsByTheChosenColumn(string? sort, string? dir, int[] expected)
    {
        await using var db = await SeedAsync();
        var page = CreatePage(db, "comdt", "Comdt");
        page.Show = "all";
        page.Sort = sort;
        page.Dir = dir;

        await page.OnGetAsync(CancellationToken.None);

        Assert.Equal(expected, page.Projects.Select(p => p.ProjectId));
    }

    [Fact]
    public async Task Register_ShowsOptionalColumnsOnlyWithData_AndCountsStatusesBeyondTheChosenOne()
    {
        await using var db = await SeedAsync();
        var page = CreatePage(db, "comdt", "Comdt");
        page.TotStatusFilter = ProjectTotStatus.Completed;

        await page.OnGetAsync(CancellationToken.None);

        Assert.Equal(new[] { 633, 634 }, page.Projects.Select(p => p.ProjectId).OrderBy(id => id));
        Assert.False(page.ShowStartedColumn);
        Assert.False(page.ShowMetColumn);
        // The status buttons still count every status for the other filters.
        Assert.Equal(5, page.StatusCountAll);
        Assert.Equal(2, page.StatusCounts.Completed);
        Assert.Equal(3, page.StatusCounts.NotStarted);
        Assert.Equal("3 years after completion", ProjectTotOverview.RowNote(page.RowFacts[634]));
    }

    [Fact]
    public async Task WaitingForDecision_IsCountedAndShownWithoutTheLatestRequestFilter()
    {
        await using var db = await SeedAsync();
        await SaveAsync(db, 631, "po-1", "Project Officer", ProjectTotStatus.NotRequired);

        // With "Latest request: Approved", the Waiting button still counts the pending request it opens.
        var approved = CreatePage(db, "comdt", "Comdt");
        approved.RequestStateFilter = ProjectTotRequestDecisionState.Approved;
        await approved.OnGetAsync(CancellationToken.None);
        Assert.Empty(approved.Projects);
        Assert.Equal(1, approved.StatusCounts.WaitingForDecision);
        Assert.Equal(0, approved.StatusCountAll);

        // On the Waiting page the request filter is dropped, so no other button brings it back.
        var waiting = CreatePage(db, "comdt", "Comdt");
        waiting.OnlyPending = true;
        waiting.RequestStateFilter = ProjectTotRequestDecisionState.Approved;
        await waiting.OnGetAsync(CancellationToken.None);
        Assert.Null(waiting.RequestStateFilter);
        Assert.False(waiting.RegisterRoute().ContainsKey(nameof(waiting.RequestStateFilter)));
        Assert.Equal(631, Assert.Single(waiting.Projects).ProjectId);
        Assert.Equal(5, waiting.StatusCountAll);
    }

    [Fact]
    public async Task StartedColumn_AppearsOnlyWhenAnInProgressProjectIsListed()
    {
        await using var db = await SeedAsync();
        var hod = CreatePage(db, "hod", "HoD");
        var input = new ProjectTotDrawerInput { ProjectId = 630, Status = ProjectTotStatus.InProgress, StartYear = 2025 };
        var save = Assert.IsType<JsonResult>(await hod.OnPostTotAsync(630, input, CancellationToken.None));
        Assert.Equal(StatusCodes.Status200OK, save.StatusCode ?? StatusCodes.Status200OK);
        db.ChangeTracker.Clear();

        var all = CreatePage(db, "comdt", "Comdt");
        all.Show = "all";
        await all.OnGetAsync(CancellationToken.None);
        Assert.True(all.ShowStartedColumn);

        var completed = CreatePage(db, "comdt", "Comdt");
        completed.TotStatusFilter = ProjectTotStatus.Completed;
        await completed.OnGetAsync(CancellationToken.None);
        Assert.False(completed.ShowStartedColumn);
    }

    [Fact]
    public async Task RegisterHandler_ReturnsJustTheRegister()
    {
        await using var db = await SeedAsync();
        var page = CreatePage(db, "comdt", "Comdt");
        page.SearchTerm = "Own";

        var result = Assert.IsType<PartialViewResult>(await page.OnGetRegisterAsync(CancellationToken.None));

        Assert.Equal("_TotRegister", result.ViewName);
        Assert.Equal(631, Assert.Single(page.Projects).ProjectId);
    }

    private static async Task<JsonElement> DetailsAsync(ApplicationDbContext db, int projectId, string userId, string role)
    {
        var page = CreatePage(db, userId, role);
        var result = Assert.IsType<JsonResult>(await page.OnGetTotDetailsAsync(projectId, CancellationToken.None));
        return JsonSerializer.SerializeToElement(result.Value);
    }

    private static async Task<(int Status, JsonElement Body)> SaveAsync(
        ApplicationDbContext db, int projectId, string userId, string role, ProjectTotStatus status)
    {
        var page = CreatePage(db, userId, role);
        var input = new ProjectTotDrawerInput { ProjectId = projectId, Status = status };
        var result = Assert.IsType<JsonResult>(await page.OnPostTotAsync(projectId, input, CancellationToken.None));
        db.ChangeTracker.Clear();
        return (result.StatusCode ?? StatusCodes.Status200OK, JsonSerializer.SerializeToElement(result.Value));
    }

    private static async Task<(int Status, JsonElement Body)> DecideAsync(
        ApplicationDbContext db, int projectId, string userId, string role, bool approve, string? version, string? reason)
    {
        var page = CreatePage(db, userId, role);
        var result = Assert.IsType<JsonResult>(await page.OnPostTotDecideAsync(projectId, approve, version, reason, CancellationToken.None));
        db.ChangeTracker.Clear();
        return (result.StatusCode ?? StatusCodes.Status200OK, JsonSerializer.SerializeToElement(result.Value));
    }

    private static async Task<ApplicationDbContext> SeedAsync()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        foreach (var id in new[] { "office", "office-alt", "hod", "admin", "po-1", "po-other", "comdt" })
        {
            db.Users.Add(new ApplicationUser { Id = id, UserName = id, FullName = id });
        }

        db.Projects.AddRange(
            new Project
            {
                Id = 630,
                Name = "Another officer project",
                CreatedByUserId = "office",
                CreatedAt = new DateTime(2015, 1, 1),
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2015,
                LeadPoUserId = "po-other",
                RowVersion = new byte[] { 1 },
                Tot = new ProjectTot { ProjectId = 630, Status = ProjectTotStatus.NotStarted }
            },
            new Project
            {
                Id = 631,
                Name = "Own project",
                CreatedByUserId = "office",
                CreatedAt = new DateTime(2016, 1, 1),
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2016,
                LeadPoUserId = "po-1",
                RowVersion = new byte[] { 1 },
                Tot = new ProjectTot { ProjectId = 631, Status = ProjectTotStatus.NotStarted, StartDatePrecision = PartialDatePrecision.None }
            },
            new Project
            {
                Id = 632,
                Name = "Recent project",
                CreatedByUserId = "office",
                CreatedAt = new DateTime(2024, 1, 1),
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2024,
                RowVersion = new byte[] { 1 },
                Tot = new ProjectTot { ProjectId = 632, Status = ProjectTotStatus.NotStarted }
            },
            new Project
            {
                Id = 633,
                Name = "Completed in 2020",
                CreatedByUserId = "office",
                CreatedAt = new DateTime(2019, 1, 1),
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2019,
                RowVersion = new byte[] { 1 },
                Tot = new ProjectTot { ProjectId = 633, Status = ProjectTotStatus.Completed, CompletedOn = new DateOnly(2020, 6, 6), CompletionDatePrecision = PartialDatePrecision.Day }
            },
            new Project
            {
                Id = 634,
                Name = "Completed in 2025",
                CreatedByUserId = "office",
                CreatedAt = new DateTime(2022, 1, 1),
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                CompletedYear = 2022,
                RowVersion = new byte[] { 1 },
                Tot = new ProjectTot { ProjectId = 634, Status = ProjectTotStatus.Completed, CompletedOn = new DateOnly(2025, 11, 19), CompletionDatePrecision = PartialDatePrecision.Month }
            });
        await db.SaveChangesAsync();
        return db;
    }

    private static IndexModel CreatePage(ApplicationDbContext db, string userId, string role, RecordingRemarkService? remarks = null, StubProjectTotExportService? export = null)
    {
        var page = new IndexModel(
            db,
            new ProjectTotTrackerReadService(db),
            export ?? new StubProjectTotExportService(),
            new RoleAuthorizationService(),
            CreateUserManager(db),
            new FixedClock(Now),
            remarks ?? new RecordingRemarkService(),
            NullLogger<IndexModel>.Instance);

        var user = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Name, userId), new Claim(ClaimTypes.Role, role) },
            "Test"));
        var httpContext = new DefaultHttpContext { User = user };
        page.PageContext = new PageContext(new ActionContext(httpContext, new RouteData(), new PageActionDescriptor()))
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };
        page.MetadataProvider = new EmptyModelMetadataProvider();
        return page;
    }

    private static UserManager<ApplicationUser> CreateUserManager(ApplicationDbContext db)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<ILookupNormalizer, UpperInvariantLookupNormalizer>()
            .BuildServiceProvider();

        return new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser>(db),
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            services.GetRequiredService<ILookupNormalizer>(),
            new IdentityErrorDescriber(),
            services,
            NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    // Grants the ToT policies by the same role lists the app registers.
    private sealed class RoleAuthorizationService : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            var roles = policyName switch
            {
                ProjectOfficeReportsPolicies.ManageTotTracker => ProjectOfficeReportsPolicies.TotTrackerSubmitterRoles,
                ProjectOfficeReportsPolicies.ApproveTotTracker => ProjectOfficeReportsPolicies.TotTrackerApproverRoles,
                _ => Array.Empty<string>()
            };
            return Task.FromResult(roles.Any(user.IsInRole) ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        }
    }

    private sealed class RecordingRemarkService : IRemarkService
    {
        public List<CreateRemarkRequest> Created { get; } = new();

        public Task<Remark> CreateRemarkAsync(CreateRemarkRequest request, CancellationToken cancellationToken = default)
        {
            Created.Add(request);
            return Task.FromResult(new Remark { ProjectId = request.ProjectId, Body = request.Body });
        }

        public Task<RemarkListResult> ListRemarksAsync(ListRemarksRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new RemarkListResult(0, Array.Empty<Remark>(), 1, 0));

        public Task<Remark?> EditRemarkAsync(int remarkId, EditRemarkRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult<Remark?>(null);

        public Task<bool> SoftDeleteRemarkAsync(int remarkId, SoftDeleteRemarkRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<RemarkAudit>> GetRemarkAuditAsync(int remarkId, RemarkActorContext actor, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<RemarkAudit>>(Array.Empty<RemarkAudit>());
    }

    private sealed class StubProjectTotExportService : IProjectTotExportService
    {
        public ProjectTotExportRequest? Last { get; private set; }

        public Task<ProjectTotExportResult> ExportAsync(ProjectTotExportRequest request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(ProjectTotExportResult.Failure("Not supported in tests."));
        }
    }

    private sealed class FixedClock : IClock
    {
        public FixedClock(DateTimeOffset now) => UtcNow = now;

        public DateTimeOffset UtcNow { get; }
    }
}
