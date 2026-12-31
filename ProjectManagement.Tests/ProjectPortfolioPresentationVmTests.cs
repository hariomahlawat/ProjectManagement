using System;
using System.Linq;
using ProjectManagement.Models;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.ViewModels;

namespace ProjectManagement.Tests;

public sealed class ProjectPortfolioPresentationVmTests
{
    [Fact]
    public void Create_UsesOneMissingFactsCollectionForCountAndPercentage()
    {
        var project = new Project
        {
            Name = "Project",
            CategoryId = 1,
            TechnicalCategoryId = 2,
            HodUserId = "hod",
            LeadPoUserId = "po",
            SponsoringLineDirectorateId = 3
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            project,
            new TimelineVm(),
            hasBackfill: false);

        Assert.Equal(
            new[] { "project type", "sponsoring unit", "project description" },
            presentation.MissingProfileFacts);
        Assert.Equal(67, presentation.CompletenessPercent);
        Assert.Equal("3 recommended details missing", presentation.ProfileCompletenessDetail);
    }

    [Fact]
    public void Create_UsesProcurementLifecyclePositionAndKeepsTotSeparate()
    {
        var definitions = new WorkflowStageMetadataProvider()
            .GetStages(ProcurementWorkflow.VersionV2);
        var timeline = new TimelineVm
        {
            TotalStages = definitions.Count,
            Items = definitions
                .Select((definition, index) => new TimelineItemVm
                {
                    Code = definition.Code,
                    Name = definition.Name,
                    SortOrder = index,
                    Status = StageCodes.IsTot(definition.Code)
                        ? StageStatus.NotStarted
                        : StageStatus.Completed
                })
                .ToArray()
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            new Project { Name = "Project", CreatedByUserId = "seed" },
            timeline,
            hasBackfill: false);

        Assert.True(presentation.IsWorkflowConcluded);
        Assert.Equal("Only Transfer of Technology remains", presentation.CurrentStageDetail);
        Assert.Null(presentation.CurrentStage);
        Assert.Equal("No further lifecycle action", presentation.NextAction);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, ProjectTotStatus.NotRequired)]
    public void OpenTotStage_IsNotCounted_WhereTotDoesNotApply(bool isBuild, ProjectTotStatus? tot)
    {
        var timeline = new TimelineVm
        {
            TotalStages = 2,
            Items = new[]
            {
                new TimelineItemVm { Code = StageCodes.PAYMENT, Name = "Payment", SortOrder = 0, Status = StageStatus.Completed },
                new TimelineItemVm { Code = StageCodes.TOT, Name = "Transfer of Technology", SortOrder = 1, Status = StageStatus.NotStarted }
            }
        };
        var project = new Project { Name = "Project", CreatedByUserId = "seed", IsBuild = isBuild };
        if (tot is ProjectTotStatus status)
        {
            project.Tot = new ProjectTot { Status = status };
        }

        var presentation = ProjectPortfolioPresentationVm.Create(project, timeline, hasBackfill: false);

        Assert.False(presentation.IsTotOutstanding);
        Assert.Equal(1, presentation.TotalStages);
        Assert.Equal(100, presentation.ProgressPercent);
    }

    // The missing date is said by the banner and on the stage's own row, so the stage tile
    // says what comes next instead.
    [Fact]
    public void StageDetail_NamesTheNextStage_NotTheMissingDates()
    {
        var timeline = new TimelineVm
        {
            TotalStages = 3,
            Items = new[]
            {
                new TimelineItemVm { Code = StageCodes.ATP, Name = "Acceptance Testing", SortOrder = 0, Status = StageStatus.Completed, RequiresBackfill = true },
                new TimelineItemVm { Code = StageCodes.PAYMENT, Name = "Payment", SortOrder = 1, Status = StageStatus.InProgress },
                new TimelineItemVm { Code = StageCodes.TOT, Name = "Transfer of Technology", SortOrder = 2, Status = StageStatus.NotStarted }
            }
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            new Project { Name = "Project", CreatedByUserId = "seed" }, timeline, hasBackfill: true);

        Assert.Equal("Next: Transfer of Technology", presentation.CurrentStageDetail);
    }

    [Fact]
    public void Create_KeepsNotStartedStageCurrentAndUsesStartLanguage()
    {
        var timeline = new TimelineVm
        {
            TotalStages = 2,
            Items = new[]
            {
                new TimelineItemVm
                {
                    Code = StageCodes.FS,
                    Name = "Feasibility Study",
                    SortOrder = 0,
                    Status = StageStatus.Completed,
                    CompletedOn = new DateOnly(2026, 1, 1)
                },
                new TimelineItemVm
                {
                    Code = StageCodes.SOW,
                    Name = "SOW Vetting",
                    SortOrder = 1,
                    Status = StageStatus.NotStarted
                }
            }
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            new Project { Name = "Project", CreatedByUserId = "seed" },
            timeline,
            hasBackfill: false);

        Assert.Equal(StageCodes.SOW, presentation.CurrentStage?.Code);
        Assert.Equal("SOW Vetting", presentation.CurrentStageDisplay);
        Assert.Equal("Start SOW Vetting", presentation.NextAction);
        Assert.Equal("Current stage not started", presentation.ScheduleStatus);
    }

    [Fact]
    public void Create_CancelledLifecycleUsesHistoricalLanguage()
    {
        var timeline = new TimelineVm
        {
            TotalStages = 2,
            Items = new[]
            {
                new TimelineItemVm
                {
                    Code = StageCodes.FS,
                    Name = "Feasibility Study",
                    SortOrder = 0,
                    Status = StageStatus.Completed,
                    CompletedOn = new DateOnly(2025, 11, 1)
                },
                new TimelineItemVm
                {
                    Code = StageCodes.SOW,
                    Name = "SOW Vetting",
                    SortOrder = 1,
                    Status = StageStatus.InProgress
                }
            }
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            new Project
            {
                Name = "Cancelled project",
                CreatedByUserId = "seed",
                LifecycleStatus = ProjectLifecycleStatus.Cancelled
            },
            timeline,
            hasBackfill: false);

        Assert.True(presentation.IsTerminalLifecycle);
        Assert.Equal("No further lifecycle action", presentation.NextAction);
        Assert.Equal("Stage progression ceased at cancellation", presentation.NextActionDetail);
        Assert.Equal("Lifecycle cancelled", presentation.ScheduleStatus);
        Assert.Equal("Historical plan", presentation.TimelinePlanLabel);
        Assert.Null(presentation.CurrentStageOverdueDays);
    }

    [Theory]
    [InlineData(true, true, "Revision pending")]
    [InlineData(true, false, "Approved")]
    [InlineData(false, true, "Pending")]
    [InlineData(false, false, "Not approved")]
    public void Create_DoesNotReportApprovedWhileANewerSubmissionIsPending(
        bool previouslyApproved, bool pending, string expected)
    {
        var project = new Project
        {
            Name = "Project",
            CreatedByUserId = "seed",
            PlanApprovedAt = previouslyApproved ? new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero) : null
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            project,
            new TimelineVm { PlanPendingApproval = pending },
            hasBackfill: false);

        Assert.Equal(expected, presentation.PlanStatus);
        if (previouslyApproved && pending)
        {
            Assert.Equal("The approved plan stays in force until the HoD decides", presentation.PlanHealth);
        }
    }

    [Fact]
    public void Create_TerminalProjectKeepsApprovedStatusRegardlessOfAStalePendingFlag()
    {
        var presentation = ProjectPortfolioPresentationVm.Create(
            new Project
            {
                Name = "Completed project",
                CreatedByUserId = "seed",
                LifecycleStatus = ProjectLifecycleStatus.Completed,
                PlanApprovedAt = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)
            },
            new TimelineVm { PlanPendingApproval = true },
            hasBackfill: false);

        Assert.Equal("Approved", presentation.PlanStatus);
    }

    [Fact]
    public void OverdueCurrentStage_NextActionSaysWhatToDo()
    {
        var timeline = new TimelineVm
        {
            ProjectId = 1,
            Items = new[]
            {
                new TimelineItemVm
                {
                    Code = StageCodes.TEC,
                    Name = "Technical Evaluation",
                    SortOrder = 0,
                    Status = StageStatus.InProgress,
                    ActualStart = new DateOnly(2026, 6, 20),
                    PlannedEnd = new DateOnly(2026, 8, 7),
                    Today = new DateOnly(2026, 10, 22)
                }
            }
        };

        var presentation = ProjectPortfolioPresentationVm.Create(
            new Project { Name = "Project", CreatedByUserId = "seed" },
            timeline,
            hasBackfill: false);

        Assert.Equal("Set a revised PDC or complete Technical Evaluation", presentation.NextAction);
        Assert.Equal(76, presentation.CurrentStageOverdueDays);
    }
}
