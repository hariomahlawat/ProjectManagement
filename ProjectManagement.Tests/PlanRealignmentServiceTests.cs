using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Plans;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Scheduling;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Plans;
using ProjectManagement.Services.Stages;
using ProjectManagement.Tests.Fakes;
using ProjectManagement.ViewModels;
using Xunit;

namespace ProjectManagement.Tests;

public class PlanRealignmentServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Realignment_UsesCurrentPublishedInputsWithApprovedDateShiftAndIgnoresOtherActorsWork(bool relational)
    {
        await using var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>();
        if (relational)
        {
            await connection.OpenAsync();
            options.UseSqlite(connection);
        }
        else options.UseInMemoryDatabase(Guid.NewGuid().ToString());
        await using var db = new ApplicationDbContext(options.Options);
        if (relational) await db.Database.EnsureCreatedAsync();
        db.Projects.Add(new Project { Id = 1, Name = "Realignment", ActivePlanVersionNo = 1, PncApplicable = false, PublishedPlanningInputVersion = PlanningInputVersions.Current });
        db.ProjectScheduleSettings.Add(new ProjectScheduleSettings
        {
            ProjectId = 1, AnchorStart = new DateOnly(2026, 12, 9), IncludeWeekends = true,
            SkipHolidays = false, NextStageStartPolicy = NextStageStartPolicies.SameDay
        });
        db.ProjectPlanDurations.AddRange(
            new ProjectPlanDuration { ProjectId = 1, StageCode = StageCodes.FS, DurationDays = 11, SortOrder = 12 },
            new ProjectPlanDuration { ProjectId = 1, StageCode = StageCodes.IPA, DurationDays = null, SortOrder = 24 },
            new ProjectPlanDuration { ProjectId = 1, StageCode = "EXTENSION", DurationDays = 4, SortOrder = 88 });
        var approved = new PlanVersion
        {
            ProjectId = 1, VersionNo = 1, CreatedByUserId = "original-po", Status = PlanVersionStatus.Approved,
            AnchorStageCode = StageCodes.FS, AnchorDate = new DateOnly(2026, 11, 10),
            SkipWeekends = true, SkipHolidays = true, TransitionRule = PlanTransitionRule.NextWorkingDay, PncApplicable = true
        };
        approved.StagePlans.AddRange(new[]
        {
            new StagePlan { StageCode = StageCodes.FS, DurationDays = 7, SortOrder = 10, PlannedStart = new DateOnly(2026, 11, 10), PlannedDue = new DateOnly(2026, 11, 16) },
            new StagePlan { StageCode = StageCodes.IPA, DurationDays = 3, SortOrder = 20, PlannedStart = new DateOnly(2026, 11, 16), PlannedDue = new DateOnly(2026, 11, 18) },
            new StagePlan { StageCode = "EXTENSION", DurationDays = 2, SortOrder = 73, PlannedStart = new DateOnly(2026, 11, 19), PlannedDue = new DateOnly(2026, 11, 20) }
        });
        db.PlanVersions.Add(approved);
        foreach (var (status, number) in new[] { (PlanVersionStatus.Draft, 2), (PlanVersionStatus.Withdrawn, 3) })
        {
            var other = new PlanVersion
            {
                ProjectId = 1, VersionNo = number, CreatedByUserId = "other-actor", OwnerUserId = "other-actor",
                Status = status, AnchorStageCode = StageCodes.IPA, AnchorDate = new DateOnly(2027, 5, 1),
                SkipWeekends = true, SkipHolidays = true, TransitionRule = PlanTransitionRule.NextWorkingDay, PncApplicable = true
            };
            other.StagePlans.Add(new StagePlan { StageCode = StageCodes.FS, DurationDays = 99, SortOrder = 900 });
            db.PlanVersions.Add(other);
        }
        await db.SaveChangesAsync();
        var clock = new TestClock();

        await new PlanRealignmentService(db, clock).CreateRealignmentDraftAsync(1, StageCodes.FS, 4, "trigger-user");

        db.ChangeTracker.Clear();
        var pending = await db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.VersionNo == 4);
        Assert.Equal(PlanVersionStatus.PendingApproval, pending.Status);
        Assert.Null(pending.OwnerUserId);
        Assert.Equal("trigger-user", pending.CreatedByUserId);
        Assert.Null(pending.SubmittedByUserId);
        Assert.Equal(clock.UtcNow, pending.SubmittedOn);
        Assert.Equal(StageCodes.FS, pending.AnchorStageCode);
        Assert.Equal(new DateOnly(2026, 12, 9), pending.AnchorDate);
        Assert.False(pending.SkipWeekends);
        Assert.False(pending.SkipHolidays);
        Assert.Equal(PlanTransitionRule.SameDay, pending.TransitionRule);
        Assert.False(pending.PncApplicable);
        var rows = pending.StagePlans.ToDictionary(s => s.StageCode);
        Assert.Equal(11, rows[StageCodes.FS].DurationDays);
        Assert.Equal(ProcurementWorkflow.OrderOf(null, StageCodes.FS), rows[StageCodes.FS].SortOrder);
        Assert.Equal(new DateOnly(2026, 11, 10), rows[StageCodes.FS].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 16), rows[StageCodes.FS].PlannedDue);
        Assert.Equal(0, rows[StageCodes.IPA].DurationDays);
        Assert.Equal(ProcurementWorkflow.OrderOf(null, StageCodes.IPA), rows[StageCodes.IPA].SortOrder);
        Assert.Equal(new DateOnly(2026, 11, 20), rows[StageCodes.IPA].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 22), rows[StageCodes.IPA].PlannedDue);
        Assert.Equal(88, rows["EXTENSION"].SortOrder);
        Assert.Equal(4, rows["EXTENSION"].DurationDays);
        var audit = await db.PlanRealignmentAudits.SingleAsync();
        Assert.Equal(4, audit.PlanVersionNo);
        Assert.Equal(4, audit.DelayDays);
        Assert.Equal(StageCodes.FS, audit.SourceStageCode);
        Assert.Equal(1, (await db.Projects.SingleAsync()).ActivePlanVersionNo);
        Assert.Equal(2, await db.PlanVersions.CountAsync(p => p.OwnerUserId == "other-actor"));
    }

    [Fact]
    public async Task Realignment_AbsentPublishedInputsUseDefaultsInsteadOfOldApprovedInputs()
    {
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Projects.Add(new Project
        {
            Id = 1, Name = "Legacy realignment", ActivePlanVersionNo = 1, PncApplicable = false,
            WorkflowVersion = PlanConstants.StageTemplateVersionV1
        });
        db.ProjectStages.Add(new ProjectStage
        {
            ProjectId = 1, StageCode = StageCodes.FS, SortOrder = 15,
            PlannedStart = new DateOnly(2026, 11, 10), PlannedDue = new DateOnly(2026, 11, 16)
        });
        db.StageTemplates.Add(new StageTemplate
        {
            Version = PlanConstants.StageTemplateVersionV1, Code = StageCodes.IPA, Name = "IPA", Sequence = 20
        });
        var approved = new PlanVersion
        {
            ProjectId = 1, VersionNo = 1, CreatedByUserId = "original-po", Status = PlanVersionStatus.Approved,
            AnchorStageCode = StageCodes.FS, AnchorDate = new DateOnly(2026, 11, 10),
            SkipWeekends = false, SkipHolidays = false, TransitionRule = PlanTransitionRule.SameDay, PncApplicable = true
        };
        approved.StagePlans.AddRange(new[]
        {
            new StagePlan { StageCode = StageCodes.FS, DurationDays = 7, SortOrder = 91, PlannedStart = new DateOnly(2026, 11, 10), PlannedDue = new DateOnly(2026, 11, 16) },
            new StagePlan { StageCode = StageCodes.IPA, DurationDays = 3, SortOrder = 92, PlannedStart = new DateOnly(2026, 11, 16), PlannedDue = new DateOnly(2026, 11, 18) },
            new StagePlan { StageCode = "EXTENSION", DurationDays = 2, SortOrder = 93 }
        });
        db.PlanVersions.Add(approved);
        await db.SaveChangesAsync();
        var extensionFallback = approved.StagePlans.Single(s => s.StageCode == "EXTENSION").Id;
        var clock = new TestClock();

        await new PlanRealignmentService(db, clock).CreateRealignmentDraftAsync(1, StageCodes.FS, 4, "trigger-user");

        db.ChangeTracker.Clear();
        var pending = await db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.VersionNo == 2);
        Assert.Null(pending.AnchorDate);
        Assert.True(pending.SkipWeekends);
        Assert.True(pending.SkipHolidays);
        Assert.Equal(PlanTransitionRule.NextWorkingDay, pending.TransitionRule);
        Assert.False(pending.PncApplicable);
        Assert.Null(pending.OwnerUserId);
        Assert.Equal(PlanVersionStatus.PendingApproval, pending.Status);
        Assert.All(pending.StagePlans, s => Assert.Equal(0, s.DurationDays));
        var rows = pending.StagePlans.ToDictionary(s => s.StageCode);
        Assert.Equal(ProcurementWorkflow.OrderOf(PlanConstants.StageTemplateVersionV1, StageCodes.FS), rows[StageCodes.FS].SortOrder);
        Assert.Equal(20, rows[StageCodes.IPA].SortOrder);
        Assert.Equal(extensionFallback, rows["EXTENSION"].SortOrder);
        Assert.Equal(new DateOnly(2026, 11, 10), rows[StageCodes.FS].PlannedStart);
        // The day after the finish on Friday 20 November is a weekend.
        Assert.Equal(new DateOnly(2026, 11, 23), rows[StageCodes.IPA].PlannedStart);
        Assert.Empty(await db.ProjectScheduleSettings.ToListAsync());
        Assert.Empty(await db.ProjectPlanDurations.ToListAsync());
        Assert.Equal(new DateOnly(2026, 11, 10), (await db.ProjectStages.SingleAsync()).PlannedStart);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Realignment_LegacySharedPrivateInputsAreIgnoredEvenAfterOldDraftDiscard(bool discarded)
    {
        await using var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Projects.Add(new Project
        {
            Id = 1, Name = "Legacy private inputs", PncApplicable = false, ActivePlanVersionNo = 1,
            PublishedPlanningInputVersion = PlanningInputVersions.Legacy
        });
        db.ProjectScheduleSettings.Add(new ProjectScheduleSettings
        {
            ProjectId = 1, AnchorStart = new DateOnly(2027, 5, 1), IncludeWeekends = true,
            SkipHolidays = false, NextStageStartPolicy = NextStageStartPolicies.SameDay
        });
        db.ProjectPlanDurations.AddRange(
            new ProjectPlanDuration { ProjectId = 1, StageCode = StageCodes.FS, DurationDays = 99, SortOrder = 999 },
            new ProjectPlanDuration { ProjectId = 1, StageCode = StageCodes.PNC, DurationDays = 88, SortOrder = 998 });
        db.ProjectStages.Add(new ProjectStage
        {
            ProjectId = 1, StageCode = StageCodes.PNC, Status = StageStatus.Completed,
            PlannedStart = new DateOnly(2026, 11, 20), PlannedDue = new DateOnly(2026, 11, 21),
            ActualStart = new DateOnly(2026, 11, 20), CompletedOn = new DateOnly(2026, 11, 21)
        });
        var approved = new PlanVersion
        {
            ProjectId = 1, VersionNo = 1, CreatedByUserId = "old-po", Status = PlanVersionStatus.Approved,
            PlanningInputVersion = PlanningInputVersions.Legacy
        };
        approved.StagePlans.AddRange(new[]
        {
            new StagePlan { StageCode = StageCodes.FS, DurationDays = 5, PlannedStart = new DateOnly(2026, 11, 1), PlannedDue = new DateOnly(2026, 11, 5) },
            new StagePlan { StageCode = StageCodes.IPA, DurationDays = 2, PlannedStart = new DateOnly(2026, 11, 9), PlannedDue = new DateOnly(2026, 11, 10) },
            new StagePlan { StageCode = StageCodes.PNC, DurationDays = 4, PlannedStart = new DateOnly(2026, 11, 20), PlannedDue = new DateOnly(2026, 11, 21) }
        });
        db.PlanVersions.Add(approved);
        if (!discarded)
            db.PlanVersions.Add(new PlanVersion
            {
                ProjectId = 1, VersionNo = 2, CreatedByUserId = "private-po", OwnerUserId = "private-po",
                Status = PlanVersionStatus.Draft, PlanningInputVersion = PlanningInputVersions.Legacy,
                AnchorDate = new DateOnly(2027, 5, 1)
            });
        await db.SaveChangesAsync();

        await new PlanRealignmentService(db, new TestClock()).CreateRealignmentDraftAsync(1, StageCodes.FS, 4, "trigger-user");

        db.ChangeTracker.Clear();
        var pending = await db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.Status == PlanVersionStatus.PendingApproval);
        Assert.Equal(PlanningInputVersions.Current, pending.PlanningInputVersion);
        Assert.Null(pending.OwnerUserId);
        Assert.Null(pending.AnchorDate);
        Assert.True(pending.SkipWeekends);
        Assert.True(pending.SkipHolidays);
        Assert.Equal(PlanTransitionRule.NextWorkingDay, pending.TransitionRule);
        Assert.False(pending.PncApplicable);
        var fs = pending.StagePlans.Single(s => s.StageCode == StageCodes.FS);
        Assert.Equal(0, fs.DurationDays);
        Assert.Equal(new DateOnly(2026, 11, 1), fs.PlannedStart);
        var pnc = pending.StagePlans.Single(s => s.StageCode == StageCodes.PNC);
        Assert.Equal(0, pnc.DurationDays);
        Assert.Null(pnc.PlannedStart);
        Assert.Null(pnc.PlannedDue);
        var official = await db.ProjectStages.SingleAsync();
        Assert.Equal(new DateOnly(2026, 11, 20), official.PlannedStart);
        Assert.Equal(StageStatus.Completed, official.Status);
        Assert.Equal(99, (await db.ProjectPlanDurations.SingleAsync(d => d.StageCode == StageCodes.FS)).DurationDays);
        Assert.Equal(PlanningInputVersions.Legacy, (await db.Projects.SingleAsync()).PublishedPlanningInputVersion);
    }

    [Fact]
    public async Task Realignment_RejectionPreservesActorsExistingPrivateDraftWithoutOwnerCollision()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        await connection.OpenAsync();
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Projects.Add(new Project { Id = 1, Name = "Realignment rejection", ActivePlanVersionNo = 1 });
        var approved = new PlanVersion
        {
            ProjectId = 1, VersionNo = 1, CreatedByUserId = "original-po", Status = PlanVersionStatus.Approved
        };
        approved.StagePlans.Add(new StagePlan
        {
            StageCode = StageCodes.FS, DurationDays = 3,
            PlannedStart = new DateOnly(2026, 11, 10), PlannedDue = new DateOnly(2026, 11, 12)
        });
        approved.StagePlans.Add(new StagePlan
        {
            StageCode = StageCodes.IPA, DurationDays = 2,
            PlannedStart = new DateOnly(2026, 11, 13), PlannedDue = new DateOnly(2026, 11, 14)
        });
        var privateDraft = new PlanVersion
        {
            ProjectId = 1, VersionNo = 2, CreatedByUserId = "trigger-user", OwnerUserId = "trigger-user",
            Status = PlanVersionStatus.Draft, AnchorDate = new DateOnly(2027, 1, 1),
            SkipHolidays = false, PncApplicable = false
        };
        privateDraft.StagePlans.Add(new StagePlan
        {
            StageCode = StageCodes.FS, DurationDays = 17, SortOrder = 12,
            PlannedStart = new DateOnly(2027, 1, 1), PlannedDue = new DateOnly(2027, 1, 17)
        });
        db.PlanVersions.AddRange(approved, privateDraft);
        await db.SaveChangesAsync();
        var privateDraftId = privateDraft.Id;
        var privateStageId = privateDraft.StagePlans.Single().Id;
        var clock = new TestClock();

        await new PlanRealignmentService(db, clock).CreateRealignmentDraftAsync(1, StageCodes.FS, 4, "trigger-user");
        var pending = await db.PlanVersions.SingleAsync(p => p.VersionNo == 3);
        Assert.Equal(PlanVersionStatus.PendingApproval, pending.Status);
        Assert.Equal("trigger-user", pending.CreatedByUserId);
        Assert.Null(pending.SubmittedByUserId);
        var approval = new PlanApprovalService(db, clock, NullLogger<PlanApprovalService>.Instance,
            new PlanSnapshotService(db), new NullNotifications());

        Assert.True(await approval.RejectVersionAsync(pending.Id, "hod-reviewer", false, true, "Revise this realignment."));

        db.ChangeTracker.Clear();
        var rejected = await db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.VersionNo == 3);
        Assert.Equal(PlanVersionStatus.Rejected, rejected.Status);
        Assert.Null(rejected.OwnerUserId);
        Assert.Equal("trigger-user", rejected.CreatedByUserId);
        Assert.Equal("hod-reviewer", rejected.RejectedByUserId);
        Assert.Equal("Revise this realignment.", rejected.RejectionNote);
        Assert.Equal(2, rejected.StagePlans.Count);
        var unchanged = await db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.Id == privateDraftId);
        Assert.Equal(PlanVersionStatus.Draft, unchanged.Status);
        Assert.Equal("trigger-user", unchanged.OwnerUserId);
        Assert.Equal(new DateOnly(2027, 1, 1), unchanged.AnchorDate);
        Assert.False(unchanged.SkipHolidays);
        Assert.False(unchanged.PncApplicable);
        var stage = Assert.Single(unchanged.StagePlans);
        Assert.Equal(privateStageId, stage.Id);
        Assert.Equal(17, stage.DurationDays);
        Assert.Equal(12, stage.SortOrder);
        Assert.Equal(new DateOnly(2027, 1, 1), stage.PlannedStart);
        Assert.Equal(new DateOnly(2027, 1, 17), stage.PlannedDue);
        Assert.Equal(1, await db.PlanVersions.CountAsync(p => p.OwnerUserId == "trigger-user" && p.Status == PlanVersionStatus.Draft));
        Assert.Equal("Rejected", (await db.PlanApprovalLogs.SingleAsync()).Action);
    }

    [Fact]
    public async Task Realignment_MovesOnlyUnfinishedStagesThatWaitForTheLateOne()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;

        await fixture.FinishLateAsync(StageCodes.TEC, 7);

        var rows = await fixture.PendingRowsAsync();
        // Finished before the late stage: untouched.
        Assert.Equal(new DateOnly(2026, 11, 3), rows[StageCodes.BID].PlannedDue);
        Assert.Equal(new DateOnly(2026, 11, 10), rows[StageCodes.TEC].PlannedDue);
        // Benchmarking runs beside the technical evaluation, so it does not wait for it.
        Assert.Equal(new DateOnly(2026, 11, 4), rows[StageCodes.BM].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 18), rows[StageCodes.COB].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 19), rows[StageCodes.COB].PlannedDue);
        // Finished out of order: keeps the date it was measured against.
        Assert.Equal(new DateOnly(2026, 11, 13), rows[StageCodes.EAS].PlannedStart);
    }

    [Fact]
    public async Task Realignment_StartLandingOnAWeekendMovesToTheNextWorkingDay()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        (await db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.EAS)).Status = StageStatus.NotStarted;
        await db.SaveChangesAsync();

        // One day takes the sanction from Friday 13 to Saturday 14 November.
        await fixture.FinishLateAsync(StageCodes.BM, 1);

        var rows = await fixture.PendingRowsAsync();
        Assert.Equal(new DateOnly(2026, 11, 13), rows[StageCodes.COB].PlannedDue);
        Assert.Equal(new DateOnly(2026, 11, 16), rows[StageCodes.EAS].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 16), rows[StageCodes.EAS].PlannedDue);
        Assert.Equal(new DateOnly(2026, 11, 17), rows[StageCodes.SO].PlannedStart);
    }

    [Fact]
    public async Task Realignment_StartsFromTheDatesTheHoDSavedDirectly()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        // Saved on the project after the plan was approved; the approved plan keeps the old dates.
        foreach (var (code, start, due) in new[]
        {
            (StageCodes.TEC, new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 30)),
            (StageCodes.BM, new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 30)),
            (StageCodes.COB, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 3)),
            (StageCodes.SO, new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 9))
        })
        {
            var stage = await db.ProjectStages.SingleAsync(s => s.StageCode == code);
            (stage.PlannedStart, stage.PlannedDue) = (start, due);
        }
        await db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 2);

        var rows = await fixture.PendingRowsAsync();
        Assert.Equal(new DateOnly(2026, 11, 20), rows[StageCodes.BM].PlannedStart);
        Assert.Equal(new DateOnly(2026, 12, 3), rows[StageCodes.COB].PlannedStart);
        Assert.Equal(new DateOnly(2026, 12, 5), rows[StageCodes.COB].PlannedDue);
        // There was room before this one, so it stays.
        Assert.Equal(new DateOnly(2026, 12, 7), rows[StageCodes.SO].PlannedStart);
    }

    [Fact]
    public async Task Realignment_ALateStageThatStillLeavesRoomProposesNothing()
    {
        await using var fixture = await Fixture.CreateAsync();
        var cob = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.COB);
        (cob.PlannedStart, cob.PlannedDue) = (new DateOnly(2026, 11, 25), new DateOnly(2026, 11, 26));
        var so = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.SO);
        (so.PlannedStart, so.PlannedDue) = (new DateOnly(2026, 11, 27), new DateOnly(2026, 11, 30));
        await fixture.Db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 5);

        Assert.Equal(1, await fixture.Db.PlanVersions.CountAsync());
    }

    [Fact]
    public async Task Realignment_TwoLateStagesSideBySide_AreCountedOnce()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 6);
        await fixture.ApprovePendingAsync();
        Assert.Equal(new DateOnly(2026, 11, 17), await fixture.StartInForceAsync(StageCodes.COB));

        // Benchmarking finishes three days late, on the 13th: the new dates already allow for it.
        await fixture.FinishLateAsync(StageCodes.BM, 3);
        Assert.Equal(2, await fixture.Db.PlanVersions.CountAsync());

        // Finishing on the 18th needs one more day than the 17th, not eight more.
        await fixture.FinishLateAsync(StageCodes.BM, 8);
        Assert.Equal(new DateOnly(2026, 11, 19), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_AStageFinishedAgainLater_IsCountedOnce()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 6);
        await fixture.ApprovePendingAsync();

        // Reopened and finished on the 18th instead of the 16th.
        await fixture.FinishLateAsync(StageCodes.TEC, 8);

        Assert.Equal(new DateOnly(2026, 11, 19), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_FinishedAgainEarlier_ReplacesTheWaitingDates()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.TEC, 7);

        Assert.Equal(new DateOnly(2026, 11, 18), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_ARejectedProposalIsNotBroughtBackByTheNextLateStage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        (await fixture.Db.PlanVersions.SingleAsync(p => p.VersionNo == 2)).Status = PlanVersionStatus.Rejected;
        await fixture.Db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.BM, 2);

        Assert.Equal(new DateOnly(2026, 11, 13), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_AnEarlierStageFinishedAfterALaterOne_StillCounts()
    {
        await using var fixture = await Fixture.CreateAsync();
        var eas = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.EAS);
        (eas.Status, eas.CompletedOn) = (StageStatus.NotStarted, null);
        await fixture.Db.SaveChangesAsync();
        await fixture.FinishLateAsync(StageCodes.COB, 8); // 20 November
        Assert.Equal(new DateOnly(2026, 11, 23), (await fixture.PendingRowsAsync())[StageCodes.EAS].PlannedStart);

        await fixture.FinishLateAsync(StageCodes.TEC, 14); // reopened, 24 November

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.EAS].PlannedStart);
    }

    [Fact]
    public async Task Realignment_ALateStageThatChangedNothing_CountsWhenTheOtherIsCorrected()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.BM, 10); // 20 November: nothing new to propose

        await fixture.FinishLateAsync(StageCodes.TEC, 1);

        Assert.Equal(new DateOnly(2026, 11, 23), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_AStageCorrectedToOnTime_ClosesOrRecalculatesTheWaitingDates()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.BM, 2);

        await fixture.FinishLateAsync(StageCodes.TEC, 0);
        Assert.Equal(new DateOnly(2026, 11, 13), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        var reason = await fixture.Db.PlanRealignmentAudits.OrderByDescending(a => a.PlanVersionNo).FirstAsync();
        Assert.Equal((StageCodes.BM, 2), (reason.SourceStageCode, reason.DelayDays));

        await fixture.FinishLateAsync(StageCodes.BM, 0);
        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    public enum Route { ActualDatesPage, Backfill, ApprovedProposal }

    [Theory]
    [InlineData(Route.ActualDatesPage)]
    [InlineData(Route.ApprovedProposal)]
    public async Task CorrectedFinish_ClosesRecalculatesOrMakesTheProposal(Route route)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.CorrectFinishAsync(route, StageCodes.TEC, new DateOnly(2026, 11, 24));
        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);

        await fixture.CorrectFinishAsync(route, StageCodes.TEC, new DateOnly(2026, 11, 17));
        Assert.Equal(new DateOnly(2026, 11, 18), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);

        await fixture.CorrectFinishAsync(route, StageCodes.TEC, new DateOnly(2026, 11, 10));
        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task CorrectedFinish_SuppliedByBackfill_MakesAProposal()
    {
        await using var fixture = await Fixture.CreateAsync();
        var tec = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.TEC);
        (tec.CompletedOn, tec.RequiresBackfill) = (null, true);
        await fixture.Db.SaveChangesAsync();

        await fixture.CorrectFinishAsync(Route.Backfill, StageCodes.TEC, new DateOnly(2026, 11, 24));

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task CorrectedFinish_OfAnOldStageThatHoldsNothingBack_ProposesNothing()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 0);

        // One day late, but the stages after it have finished or are planned later.
        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.BID, new DateOnly(2026, 11, 4));

        Assert.Equal(1, await fixture.Db.PlanVersions.CountAsync());
    }

    [Fact]
    public async Task CorrectedFinish_OnAClosedProject_ProposesNothing()
    {
        await using var fixture = await Fixture.CreateAsync();
        (await fixture.Db.Projects.SingleAsync()).LifecycleStatus = ProjectLifecycleStatus.Cancelled;
        await fixture.Db.SaveChangesAsync();

        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.TEC, new DateOnly(2026, 11, 24));

        Assert.Equal(1, await fixture.Db.PlanVersions.CountAsync());
    }

    [Fact]
    public async Task CorrectedStart_LeavesTheWaitingProposalAlone()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);

        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.TEC, new DateOnly(2026, 11, 24), new DateOnly(2026, 11, 5));

        Assert.Equal(2, await fixture.Db.PlanVersions.CountAsync());
        Assert.Single(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task CorrectedFinishes_OfTwoStages_MakeOneProposal()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 0);
        foreach (var (code, day) in new[] { (StageCodes.TEC, 17), (StageCodes.BM, 24) })
        {
            (await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == code)).CompletedOn = new DateOnly(2026, 11, day);
        }

        await fixture.Db.SaveChangesAsync();
        await new PlanRealignmentService(fixture.Db, new TestClock())
            .RecheckFinishesAsync(1, new[] { StageCodes.TEC, StageCodes.BM }, "hod");

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        Assert.Equal(2, await fixture.Db.PlanVersions.CountAsync());
        var reasons = await fixture.Db.PlanRealignmentAudits.OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(
            new[] { (StageCodes.BM, 14), (StageCodes.TEC, 7) },
            reasons.Select(reason => (reason.SourceStageCode, reason.DelayDays)));

        // Rejected as a whole: a third stage brings neither back.
        await fixture.RejectPendingAsync();
        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.BID, new DateOnly(2026, 11, 4));
        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task Realignment_ARejectionCoversALateStageThatChangedNothing()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.BM, 10);
        Assert.Equal(2, await fixture.Db.PlanVersions.CountAsync());

        await fixture.RejectPendingAsync();
        await fixture.FinishLateAsync(StageCodes.BID, 1);

        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task CorrectedFinish_OfARejectedProposal_CountsItsOtherLateStagesAgain()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 7); // 17 November
        await fixture.FinishLateAsync(StageCodes.BM, 14); // 24 November, a mistake
        await fixture.RejectPendingAsync();

        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.BM, new DateOnly(2026, 11, 12));

        Assert.Equal(new DateOnly(2026, 11, 18), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task AFinishRecordedWhileAPersonsPlanWaits_IsLookedAtOnceThatIsDecided(bool approve, bool finishedDuringWait)
    {
        await using var fixture = await Fixture.CreateAsync();
        var submitted = await fixture.SubmitPersonsPlanAsync();
        fixture.Db.StageChangeLogs.Add(new StageChangeLog
        {
            ProjectId = 1, StageCode = StageCodes.TEC, Action = "Applied", UserId = "hod",
            ToCompletedOn = new DateOnly(2026, 11, 24), At = submitted.AddHours(finishedDuringWait ? 1 : -1)
        });
        await fixture.Db.SaveChangesAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        Assert.Equal(1, await PlanRevisionConsistency.ActionablePending(fixture.Db).CountAsync());

        await fixture.DecidePersonsPlanAsync(approve);

        if (finishedDuringWait)
        {
            Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        }
        else
        {
            Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
        }
    }

    [Theory]
    [InlineData(Route.ActualDatesPage, 10, 11, 0)]
    [InlineData(Route.ApprovedProposal, 10, 11, 0)]
    [InlineData(Route.ActualDatesPage, 9, 11, -1)]
    [InlineData(Route.ActualDatesPage, 16, 17, 6)]
    public async Task AFinishCorrectedAfterApproval_ProposesEarlierDates(Route route, int finished, int cobStarts, int daysLate)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        Assert.Equal(new DateOnly(2026, 11, 25), await fixture.StartInForceAsync(StageCodes.COB));

        await fixture.CorrectFinishAsync(route, StageCodes.TEC, new DateOnly(2026, 11, finished));

        var rows = await fixture.PendingRowsAsync();
        Assert.Equal(new DateOnly(2026, 11, cobStarts), rows[StageCodes.COB].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, cobStarts + 1), rows[StageCodes.COB].PlannedDue);
        var review = await new PlanCompareService(fixture.Db).GetLatestPendingReviewAsync(1);
        Assert.Equal((StageCodes.TEC, daysLate), (review!.RealignmentSourceStageCode, review.RealignmentDelayDays));
        Assert.Contains("the finish date was corrected", review.DescribeReason(null));
        Assert.Contains(daysLate > 0 ? $"finished {daysLate} days late" : "finished on time", review.DescribeReason(null));
        Assert.True((await new PlanReadService(fixture.Db).GetAsync(1, "po")).State.PendingLateCorrected);

        await fixture.ApprovePendingAsync(later: 1);
        Assert.Equal(new DateOnly(2026, 11, cobStarts), await fixture.StartInForceAsync(StageCodes.COB));
    }

    [Theory]
    [InlineData("reopened")]
    [InlineData("dates changed since")]
    [InlineData("earlier dates not kept")]
    [InlineData("corrected to later")]
    public async Task ApprovedDates_DoNotGoBackWithoutGoodReason(string why)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        fixture.Db.ChangeTracker.Clear();
        var tec = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.TEC);
        tec.CompletedOn = tec.PlannedDue;
        switch (why)
        {
            case "reopened": (tec.Status, tec.CompletedOn) = (StageStatus.InProgress, null); break;
            case "corrected to later": tec.CompletedOn = tec.PlannedDue!.Value.AddDays(20); break;
            case "earlier dates not kept": fixture.Db.ProjectPlanSnapshots.RemoveRange(fixture.Db.ProjectPlanSnapshots); break;
            default:
                foreach (var stage in fixture.Db.ProjectStages.Where(s => s.Status == StageStatus.NotStarted))
                {
                    stage.PlannedDue = stage.PlannedDue!.Value.AddDays(1);
                }

                break;
        }

        await fixture.Db.SaveChangesAsync();
        await new PlanRealignmentService(fixture.Db, new TestClock()).RecheckFinishesAsync(1, new[] { StageCodes.TEC }, "hod");

        var pending = await PlanRevisionConsistency.ActionablePending(fixture.Db).Include(p => p.StagePlans).ToListAsync();
        if (why == "corrected to later")
        {
            Assert.True(Assert.Single(pending).StagePlans.Single(row => row.StageCode == StageCodes.COB).PlannedStart > new DateOnly(2026, 11, 25));
        }
        else
        {
            Assert.Empty(pending);
        }
    }

    [Fact]
    public async Task AFinishCorrectedTwiceAfterApprovals_GoesBackToTheFirstDates()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 6);
        await fixture.ApprovePendingAsync(later: 1);
        Assert.Equal(new DateOnly(2026, 11, 17), await fixture.StartInForceAsync(StageCodes.COB));

        await fixture.FinishLateAsync(StageCodes.TEC, 0);

        Assert.Equal(new DateOnly(2026, 11, 11), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task EarlierDatesWaitingForTheHod_AreKeptByTheNextLateStageAndClosedWhenTheCorrectionIsUndone()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 0);

        await fixture.FinishLateAsync(StageCodes.BM, 6);
        Assert.Equal(new DateOnly(2026, 11, 17), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);

        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task EarlierDatesTheHodRejected_AreNotBroughtBackByAnotherStage()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 0);
        await fixture.RejectPendingAsync();

        await fixture.FinishLateAsync(StageCodes.BM, 6);

        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Theory]
    [InlineData(StageCodes.COB)] // COB was late, then corrected to on time; TEC stays late.
    [InlineData(StageCodes.TEC)] // COB finished on time after TEC, whose finish is corrected.
    public async Task AStageThatGoesBack_NeverStartsBeforeAnEarlierStageReallyFinished(string corrected)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 0);
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        Assert.Equal(new DateOnly(2026, 11, 27), await fixture.StartInForceAsync(StageCodes.SO));
        await fixture.FinishLateAsync(StageCodes.COB, corrected == StageCodes.COB ? 4 : 0);
        if (corrected == StageCodes.COB)
        {
            await fixture.ApprovePendingAsync(later: 1);
            Assert.Equal(new DateOnly(2026, 12, 1), await fixture.StartInForceAsync(StageCodes.SO));
        }

        await fixture.FinishLateAsync(corrected, 0);

        if (corrected == StageCodes.COB)
        {
            Assert.Equal(new DateOnly(2026, 11, 27), (await fixture.PendingRowsAsync())[StageCodes.SO].PlannedStart);
        }
        else
        {
            Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
        }
    }

    [Fact]
    public async Task ACorrection_DoesNotBringBackLaterDatesTheHodRejected()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 6);
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 20);
        await fixture.RejectPendingAsync();

        await fixture.FinishLateAsync(StageCodes.BM, 0);

        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task AStageOutsideTheWorkflowThatGoesBack_StaysAfterAnOpenStageThatKeepsItsDates()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Db.ProjectStages.Add(new ProjectStage
        {
            ProjectId = 1, StageCode = "EXTRA", SortOrder = 900, Status = StageStatus.NotStarted,
            PlannedStart = new DateOnly(2026, 11, 19), PlannedDue = new DateOnly(2026, 11, 20)
        });
        await fixture.Db.SaveChangesAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 0);
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        var extra = await fixture.StartInForceAsync("EXTRA");
        Assert.Equal(new DateOnly(2026, 11, 30), extra);
        await fixture.FinishLateAsync(StageCodes.COB, 0);

        await fixture.FinishLateAsync(StageCodes.TEC, 0);

        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HolidaysAddedSince_DoNotMakeAnUnexplainedProposal(bool otherStageFinished)
    {
        await using var fixture = await Fixture.CreateAsync();
        if (otherStageFinished)
        {
            await fixture.FinishLateAsync(StageCodes.BM, 0);
        }

        await fixture.FinishLateAsync(StageCodes.TEC, 1);
        await fixture.ApprovePendingAsync();
        fixture.Db.Holidays.AddRange(
            new ProjectManagement.Models.Scheduling.Holiday { Date = new DateOnly(2026, 11, 11), Name = "First" },
            new ProjectManagement.Models.Scheduling.Holiday { Date = new DateOnly(2026, 11, 12), Name = "Second" });
        await fixture.Db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 0);

        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
        Assert.Equal(new DateOnly(2026, 11, 12), await fixture.StartInForceAsync(StageCodes.COB));
    }

    [Fact]
    public async Task ACorrectionMadeWhileAnotherStageWasOpenAgain_CountsWhenThatIsFinished()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 6);
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        fixture.Db.ChangeTracker.Clear();
        var bm = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.BM);
        (bm.Status, bm.CompletedOn) = (StageStatus.InProgress, null);
        await fixture.Db.SaveChangesAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 0);
        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());

        await fixture.FinishLateAsync(StageCodes.BM, 6);

        Assert.Equal(new DateOnly(2026, 11, 17), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task ACorrectionLeavesTheOtherLateStageItsEffect()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 6);
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 0);

        Assert.Equal(new DateOnly(2026, 11, 17), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task AFinishRecordedBeforeTheOwnerReplacedTheWaitingPlan_IsStillLookedAt()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.SubmitPersonsPlanAsync();
        var first = await fixture.Db.PlanVersions.Include(p => p.ApprovalLogs).SingleAsync(p => p.VersionNo == 2);
        var start = first.SubmittedOn!.Value;
        first.SubmittedOn = start.AddDays(-7);
        first.ApprovalLogs.Single().PerformedOn = start.AddDays(-7);
        fixture.Db.StageChangeLogs.Add(new StageChangeLog
        {
            ProjectId = 1, StageCode = StageCodes.TEC, Action = "Applied", UserId = "hod",
            ToCompletedOn = new DateOnly(2026, 11, 24), At = start.AddDays(-3)
        });
        await fixture.Db.SaveChangesAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.AddPersonsDraftAsync(versionNo: 3, laterDays: 2);
        await fixture.Approval().SubmitAsync(1, "po");

        await fixture.DecidePersonsPlanAsync(approve: false);

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task AnEarlierAutomaticPlanLeftPending_DoesNotBlockADraft()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddPersonsDraftAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.TEC, 20);
        fixture.Db.ChangeTracker.Clear();
        // v1.0.5 made the next proposal without closing the one before it.
        var earlier = await fixture.Db.PlanVersions.Include(p => p.ApprovalLogs).SingleAsync(p => p.VersionNo == 3);
        earlier.Status = PlanVersionStatus.PendingApproval;
        fixture.Db.PlanApprovalLogs.RemoveRange(earlier.ApprovalLogs);
        await fixture.Db.SaveChangesAsync();
        await fixture.RejectPendingAsync();

        await fixture.Approval().SubmitAsync(1, "po");

        Assert.Equal("po", (await PlanRevisionConsistency.ActionablePending(fixture.Db).SingleAsync()).OwnerUserId);
    }

    [Fact]
    public async Task AnOvertakenDraftWithAHistory_CanBeDiscarded()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddPersonsDraftAsync();
        fixture.Db.PlanApprovalLogs.Add(new PlanApprovalLog
        {
            PlanVersionId = (await fixture.Db.PlanVersions.SingleAsync(p => p.VersionNo == 2)).Id,
            Action = "CreatedAsReplacement", PerformedByUserId = "po", PerformedOn = DateTimeOffset.UnixEpoch
        });
        await fixture.Db.SaveChangesAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.ApprovePendingAsync();
        fixture.Db.ChangeTracker.Clear();
        Assert.True((await new PlanReadService(fixture.Db).GetAsync(1, "po")).State.CanDiscardDraft);

        var drafts = new PlanDraftService(fixture.Db, new TestClock(), NullLogger<PlanDraftService>.Instance,
            new ProjectManagement.Tests.Fakes.RecordingAudit(), new ProjectManagement.Tests.Activities.TestUserContext("po"));
        Assert.Equal(PlanDraftDeleteResult.Success, await drafts.DeleteDraftAsync(1));

        fixture.Db.ChangeTracker.Clear();
        Assert.Equal(PlanVersionStatus.Superseded, (await fixture.Db.PlanVersions.SingleAsync(p => p.VersionNo == 2)).Status);
        Assert.Equal(4, (await drafts.CreateOrGetDraftAsync(1)).VersionNo);
    }

    [Theory]
    [InlineData(28, 2)]
    [InlineData(14, 1)]
    public async Task AProposalFromAnOlderVersion_IsWorkedOutAgainOnce(int proposedDaysLater, int proposals)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        fixture.Db.ChangeTracker.Clear();
        var older = await fixture.Db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.VersionNo == 2);
        older.SubmittedByUserId = "hod";
        older.StagePlans.Single(row => row.StageCode == StageCodes.COB).PlannedStart = new DateOnly(2026, 11, 11).AddDays(proposedDaysLater);
        await fixture.Db.SaveChangesAsync();
        var pass = new OlderAutomaticPlans(fixture.Db, new PlanRealignmentService(fixture.Db, new TestClock()),
            NullLogger<OlderAutomaticPlans>.Instance);

        Assert.Equal(1, await pass.RecalculateAsync());

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        Assert.Null((await PlanRevisionConsistency.ActionablePending(fixture.Db).SingleAsync()).SubmittedByUserId);
        Assert.Equal(1 + proposals, await fixture.Db.PlanVersions.CountAsync());
        Assert.Equal(0, await pass.RecalculateAsync());
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("rejected")]
    [InlineData("approved")]
    [InlineData("saved directly")]
    [InlineData("waiting")]
    public async Task ADraftBegunBeforeAProposal_CanBeSubmittedWhenTheProposalCameToNothing(string outcome)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.AddPersonsDraftAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        switch (outcome)
        {
            case "closed": await fixture.FinishLateAsync(StageCodes.TEC, 0); break;
            case "rejected": await fixture.RejectPendingAsync(); break;
            case "approved": await fixture.ApprovePendingAsync(); break;
            case "saved directly": Assert.True(await fixture.Approval().CloseAutomaticAsync(1, "hod")); break;
        }

        fixture.Db.ChangeTracker.Clear();
        var state = (await new PlanReadService(fixture.Db).GetAsync(1, "po")).State;
        if (outcome is "closed" or "rejected")
        {
            Assert.True(state.CanSubmit);
            await fixture.Approval().SubmitAsync(1, "po");
            Assert.Equal("po", (await PlanRevisionConsistency.ActionablePending(fixture.Db).SingleAsync()).OwnerUserId);
            return;
        }

        Assert.False(state.CanSubmit);
        var refusal = await Assert.ThrowsAsync<ProjectManagement.Helpers.DomainException>(() => fixture.Approval().SubmitAsync(1, "po"));
        Assert.Contains(outcome is "approved" or "saved directly" ? "Discard this draft and start a new one" : "after that decision", refusal.Message);
        if (outcome is "approved" or "saved directly")
        {
            Assert.True(state.CanDiscardDraft);
            Assert.Contains("Discard it and start a new one", state.SubmissionBlockedReason);
        }
    }

    [Fact]
    public async Task ReopeningALateStage_ClosesItsProposal()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        fixture.Db.ChangeTracker.Clear();
        var clock = FakeClock.ForIstDate(new DateOnly(2026, 12, 15));
        var policy = StageWorkflowTestFactory.CreatePolicy(fixture.Db);

        await new StageDirectApplyService(fixture.Db, clock, new StageValidationService(fixture.Db, clock, policy),
                new StageRulesService(fixture.Db, policy), policy, new PlanRealignmentService(fixture.Db, clock))
            .ApplyAsync(1, StageCodes.TEC, "Reopen", null, "Finish was wrong", "hod", false, default);

        Assert.Empty(await PlanRevisionConsistency.ActionablePending(fixture.Db).ToListAsync());
    }

    [Fact]
    public async Task Realignment_NamesTheCauseBehindAnOpenStageInBetween()
    {
        await using var fixture = await Fixture.CreateAsync();
        var tec = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.TEC);
        (tec.Status, tec.CompletedOn) = (StageStatus.InProgress, null);
        var bid = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.BID);
        bid.CompletedOn = new DateOnly(2026, 11, 17);
        var bm = await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.BM);
        (bm.Status, bm.CompletedOn) = (StageStatus.Completed, new DateOnly(2026, 11, 19));
        await fixture.Db.SaveChangesAsync();

        await new PlanRealignmentService(fixture.Db, new TestClock())
            .RecheckFinishesAsync(1, new[] { StageCodes.BID, StageCodes.BM }, "hod");

        // Technical evaluation moves to 18-24 November, and that is what moves the next stage.
        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        var reason = await fixture.Db.PlanRealignmentAudits.OrderBy(a => a.Id).FirstAsync();
        Assert.Equal((StageCodes.BID, 14), (reason.SourceStageCode, reason.DelayDays));
    }

    [Fact]
    public async Task Realignment_NamesTheStageTheDatesReallyFollow()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.BM, 0);
        // Finished late before PRISM rechecked corrected dates, so nothing was proposed.
        (await fixture.Db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.TEC)).CompletedOn = new DateOnly(2026, 11, 24);
        await fixture.Db.SaveChangesAsync();

        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.BID, new DateOnly(2026, 11, 4));

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        var view = await new PlanReadService(fixture.Db).GetAsync(1, "hod");
        Assert.Equal((StageCodes.TEC, (int?)14), (view.State.PendingLateStageCode, view.State.PendingLateDays));
    }

    [Fact]
    public async Task Realignment_SameDatesForANewReason_ReplaceTheWaitingProposal()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.BM, 14);

        await fixture.CorrectFinishAsync(Route.ActualDatesPage, StageCodes.TEC, new DateOnly(2026, 11, 10));

        Assert.Equal(new DateOnly(2026, 11, 25), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
        var reason = await fixture.Db.PlanRealignmentAudits.OrderByDescending(a => a.PlanVersionNo).ThenBy(a => a.Id).FirstAsync();
        Assert.Equal((StageCodes.BM, 14), (reason.SourceStageCode, reason.DelayDays));
    }

    [Fact]
    public async Task Realignment_AStageOutsideTheWorkflowStaysAfterTheOnesItFollows()
    {
        await using var fixture = await Fixture.CreateAsync();
        fixture.Db.ProjectStages.Add(new ProjectStage
        {
            ProjectId = 1, StageCode = "EXTENSION", SortOrder = 900, Status = StageStatus.NotStarted,
            PlannedStart = new DateOnly(2026, 11, 19), PlannedDue = new DateOnly(2026, 11, 20)
        });
        await fixture.Db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 14);

        var rows = await fixture.PendingRowsAsync();
        Assert.True(rows["EXTENSION"].PlannedStart > rows[StageCodes.SO].PlannedDue);
    }

    [Fact]
    public async Task Realignment_ASkippedStageHoldsNothingBack()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        var skipped = await db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.BM);
        (skipped.Status, skipped.PlannedDue) = (StageStatus.Skipped, new DateOnly(2026, 11, 30));
        await db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 1);

        Assert.Equal(new DateOnly(2026, 11, 12), (await fixture.PendingRowsAsync())[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_AStageMissingFromTheApprovedPlanIsAdded()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        db.ProjectStages.Add(new ProjectStage { ProjectId = 1, StageCode = StageCodes.DEVP, Status = StageStatus.NotStarted });
        await db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 7);

        Assert.Null((await fixture.PendingRowsAsync())[StageCodes.DEVP].PlannedStart);
    }

    [Fact]
    public async Task Realignment_FollowsTheProjectsOwnStageOrder()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        // In this workflow the approval waits for the vetting; the older one had them reversed.
        (await db.Projects.SingleAsync()).WorkflowVersion = PlanConstants.StageTemplateVersionV2;
        db.ProjectStages.AddRange(
            new ProjectStage { ProjectId = 1, StageCode = StageCodes.SOW, Status = StageStatus.Completed, PlannedStart = new DateOnly(2026, 10, 1), PlannedDue = new DateOnly(2026, 10, 2), CompletedOn = new DateOnly(2026, 10, 16) },
            new ProjectStage { ProjectId = 1, StageCode = StageCodes.IPA, Status = StageStatus.NotStarted, PlannedStart = new DateOnly(2026, 10, 5), PlannedDue = new DateOnly(2026, 10, 9) });
        await db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.SOW, 14);

        Assert.Equal(new DateOnly(2026, 10, 19), (await fixture.PendingRowsAsync())[StageCodes.IPA].PlannedStart);
    }

    [Fact]
    public async Task Realignment_RejectingAnOlderAutomaticPlanTellsNobodyTheirPlanWasReturned()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        await fixture.FinishLateAsync(StageCodes.TEC, 7);
        var plan = await db.PlanVersions.SingleAsync(p => p.VersionNo == 2);
        (plan.SubmittedByUserId, plan.Status, plan.RejectedByUserId, plan.RejectedOn) =
            ("hod", PlanVersionStatus.Rejected, "hod", new TestClock().UtcNow);
        await db.SaveChangesAsync();

        Assert.Empty((await new PlanReadService(db).GetAsync(1, "hod")).State.ApprovalHistory);
    }

    [Fact]
    public async Task Realignment_NeverPushesAsideAPersonsSubmission()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        db.PlanVersions.Add(new PlanVersion
        {
            ProjectId = 1, VersionNo = 2, CreatedByUserId = "po", OwnerUserId = "po", SubmittedByUserId = "po",
            Status = PlanVersionStatus.PendingApproval, SubmittedOn = new TestClock().UtcNow
        });
        await db.SaveChangesAsync();

        await fixture.FinishLateAsync(StageCodes.TEC, 7);

        Assert.Equal(2, await db.PlanVersions.CountAsync());
        Assert.Empty(await db.PlanRealignmentAudits.ToListAsync());
        Assert.Equal(2, (await PlanRevisionConsistency.ActionablePending(db).SingleAsync()).VersionNo);
    }

    [Fact]
    public async Task Realignment_SecondLateStageReplacesTheAutomaticPlanAndKeepsItsLaterDates()
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        await fixture.FinishLateAsync(StageCodes.TEC, 14);
        await fixture.FinishLateAsync(StageCodes.BM, 2);

        // The second delay is smaller, so nothing new is proposed.
        Assert.Equal(2, (await PlanRevisionConsistency.ActionablePending(db).SingleAsync()).VersionNo);

        await fixture.FinishLateAsync(StageCodes.BM, 21);

        Assert.Equal(PlanVersionStatus.Superseded, (await db.PlanVersions.SingleAsync(p => p.VersionNo == 2)).Status);
        var rows = await fixture.PendingRowsAsync();
        Assert.Equal(new DateOnly(2026, 12, 2), rows[StageCodes.COB].PlannedStart);
    }

    [Fact]
    public async Task Realignment_LastStageLateProposesNothing()
    {
        await using var fixture = await Fixture.CreateAsync();

        await fixture.FinishLateAsync(StageCodes.SO, 5);

        Assert.Equal(1, await fixture.Db.PlanVersions.CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Realignment_ThePersonWhoCompletedTheLateStageCanApproveIt(bool madeByOlderVersion)
    {
        await using var fixture = await Fixture.CreateAsync();
        var db = fixture.Db;
        await fixture.FinishLateAsync(StageCodes.TEC, 7);
        var pending = await db.PlanVersions.Include(p => p.StagePlans).SingleAsync(p => p.VersionNo == 2);
        if (madeByOlderVersion)
        {
            // Plans already waiting in production name the HoD and moved finished stages too.
            pending.SubmittedByUserId = "hod";
            var finished = pending.StagePlans.Single(s => s.StageCode == StageCodes.EAS);
            finished.PlannedStart = finished.PlannedDue = new DateOnly(2026, 11, 20);
            await db.SaveChangesAsync();
        }

        var state = (await new PlanReadService(db).GetAsync(1, "hod")).State;
        Assert.True(state.PendingIsAutomatic);
        Assert.False(state.PendingOwnedByCurrentUser);
        Assert.Equal(7, state.PendingLateDays);

        var approval = new PlanApprovalService(db, new TestClock(), NullLogger<PlanApprovalService>.Instance,
            new PlanSnapshotService(db), new NullNotifications());
        Assert.True(await approval.IsAutomaticAsync(pending.Id));
        Assert.True(await approval.ApproveVersionAsync(pending.Id, "hod", false, true));

        db.ChangeTracker.Clear();
        var stages = await db.ProjectStages.ToDictionaryAsync(s => s.StageCode!);
        Assert.Equal(new DateOnly(2026, 11, 18), stages[StageCodes.COB].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 13), stages[StageCodes.EAS].PlannedStart);
        Assert.Equal(new DateOnly(2026, 11, 10), stages[StageCodes.TEC].PlannedDue);
    }

    /// <summary>BID and TEC finished, EAS finished out of order; BM, COB and SO still to do.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        public ApplicationDbContext Db { get; }

        private Fixture(SqliteConnection connection, ApplicationDbContext db) => (_connection, Db) = (connection, db);

        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
            await connection.OpenAsync();
            var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            db.Projects.Add(new Project
            {
                Id = 1, Name = "Late stage", ActivePlanVersionNo = 1, PncApplicable = false,
                PublishedPlanningInputVersion = PlanningInputVersions.Current
            });
            var approved = new PlanVersion
            {
                ProjectId = 1, VersionNo = 1, CreatedByUserId = "po", Status = PlanVersionStatus.Approved, PncApplicable = false
            };
            foreach (var (code, status, start, due) in new[]
            {
                (StageCodes.BID, StageStatus.Completed, new DateOnly(2026, 11, 2), new DateOnly(2026, 11, 3)),
                (StageCodes.TEC, StageStatus.Completed, new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 10)),
                (StageCodes.BM, StageStatus.InProgress, new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 10)),
                (StageCodes.COB, StageStatus.NotStarted, new DateOnly(2026, 11, 11), new DateOnly(2026, 11, 12)),
                (StageCodes.EAS, StageStatus.Completed, new DateOnly(2026, 11, 13), new DateOnly(2026, 11, 13)),
                (StageCodes.SO, StageStatus.NotStarted, new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 18))
            })
            {
                approved.StagePlans.Add(new StagePlan { StageCode = code, PlannedStart = start, PlannedDue = due });
                db.ProjectStages.Add(new ProjectStage
                {
                    ProjectId = 1, StageCode = code, Status = status, PlannedStart = start, PlannedDue = due,
                    ActualStart = status == StageStatus.NotStarted ? null : start,
                    CompletedOn = status == StageStatus.Completed ? due : null
                });
            }
            db.PlanVersions.Add(approved);
            await db.SaveChangesAsync();
            return new Fixture(connection, db);
        }

        /// <summary>Finishes the stage the given days after its planned due date, as the stage services do.</summary>
        public async Task FinishLateAsync(string code, int days)
        {
            Db.ChangeTracker.Clear();
            var stage = await Db.ProjectStages.SingleAsync(s => s.StageCode == code);
            (stage.Status, stage.CompletedOn) = (StageStatus.Completed, stage.PlannedDue!.Value.AddDays(days));
            await Db.SaveChangesAsync();
            await new PlanRealignmentService(Db, new TestClock()).CreateRealignmentDraftAsync(1, code, days, "hod");
        }

        /// <summary>Corrects a finish date through one of the real services that can change it.</summary>
        public async Task CorrectFinishAsync(Route route, string code, DateOnly finished, DateOnly? started = null)
        {
            Db.ChangeTracker.Clear();
            var clock = FakeClock.ForIstDate(new DateOnly(2026, 12, 15));
            var realignment = new PlanRealignmentService(Db, clock);
            var stage = await Db.ProjectStages.AsNoTracking().SingleAsync(s => s.StageCode == code);
            var start = started ?? stage.ActualStart;
            switch (route)
            {
                case Route.ActualDatesPage:
                    var updated = await new StageActualsUpdateService(
                            Db, clock, new NoAudit(), NullLogger<StageActualsUpdateService>.Instance, planRealignment: realignment)
                        .UpdateAsync(
                            new ActualsEditInput
                            {
                                ProjectId = 1,
                                Rows = new System.Collections.Generic.List<ActualsEditRowInput> { new() { StageCode = code, ActualStart = start, CompletedOn = finished } }
                            },
                            TestActors.Hod("hod"), "HoD");
                    Assert.Equal(1, updated.UpdatedCount);
                    break;
                case Route.Backfill:
                    await new StageBackfillService(Db, clock, planRealignment: realignment)
                        .ApplyAsync(1, new[] { new StageBackfillUpdate(code, start, finished) }, TestActors.Hod("hod"));
                    break;
                default:
                    var project = await Db.Projects.SingleAsync();
                    project.LeadPoUserId = "po";
                    await Db.SaveChangesAsync();
                    var service = new ActualCorrectionProposalService(Db, clock, planRealignment: realignment);
                    var sent = await service.SubmitAsync(
                        new ActualCorrectionSubmission(1, ActualChangeEntryPoint.Editor,
                            new[] { new ActualCorrectionProposalRow(code, CompletedOn: finished, StageToken: ActualStageToken.Compute(stage)) },
                            new ActualCorrectionBaseline(ActualStageToken.BaselineVersion, null, null)),
                        TestActors.ProjectOfficer("po"));
                    Assert.Equal(ActualCorrectionSubmissionOutcome.Submitted, sent.Outcome);
                    var decided = await service.ApproveAsync(
                        new ActualCorrectionDecision(1, sent.Revision!.Id, sent.Revision.SubmittedOn, sent.Revision.RevisionNo),
                        TestActors.Hod("hod"));
                    Assert.Equal(ActualCorrectionDecisionOutcome.Approved, decided.Outcome);
                    break;
            }
        }

        public PlanApprovalService Approval() => new(Db, new TestClock(), NullLogger<PlanApprovalService>.Instance,
            new PlanSnapshotService(Db), new NullNotifications(),
            new PlannedTimelineValidationService(Db, new ProjectStageWorkflowPolicy(Db, new WorkflowStageMetadataProvider()),
                new ProjectManagement.Services.Scheduling.OfficeCalendarService(Db)),
            planRealignment: new PlanRealignmentService(Db, new TestClock()));

        /// <summary>The project officer's draft: the dates in force, with one stage due a day later.</summary>
        public async Task AddPersonsDraftAsync(int versionNo = 2, int laterDays = 1)
        {
            var plan = new PlanVersion
            {
                ProjectId = 1, VersionNo = versionNo, CreatedByUserId = "po", OwnerUserId = "po", Status = PlanVersionStatus.Draft,
                PncApplicable = false, PlanningInputVersion = PlanningInputVersions.Current
            };
            foreach (var stage in await Db.ProjectStages.AsNoTracking().ToListAsync())
            {
                plan.StagePlans.Add(new StagePlan
                {
                    StageCode = stage.StageCode, PlannedStart = stage.PlannedStart,
                    PlannedDue = stage.StageCode == StageCodes.SO ? stage.PlannedDue!.Value.AddDays(laterDays) : stage.PlannedDue
                });
            }

            Db.PlanVersions.Add(plan);
            await Db.SaveChangesAsync();
        }

        public async Task<DateTimeOffset> SubmitPersonsPlanAsync()
        {
            await AddPersonsDraftAsync();
            await Approval().SubmitAsync(1, "po");
            return (await PlanRevisionConsistency.ActionablePending(Db).SingleAsync()).SubmittedOn!.Value;
        }

        public async Task DecidePersonsPlanAsync(bool approve)
        {
            Db.ChangeTracker.Clear();
            var plan = await PlanRevisionConsistency.ActionablePending(Db).SingleAsync();
            Assert.True(approve
                ? await Approval().ApproveVersionAsync(plan.Id, "hod", false, true)
                : await Approval().RejectVersionAsync(plan.Id, "hod", false, true, "Not yet"));
        }

        public async Task RejectPendingAsync()
        {
            Db.ChangeTracker.Clear();
            (await PlanRevisionConsistency.ActionablePending(Db).SingleAsync()).Status = PlanVersionStatus.Rejected;
            await Db.SaveChangesAsync();
        }

        public async Task ApprovePendingAsync(int later = 0)
        {
            Db.ChangeTracker.Clear();
            var pending = await PlanRevisionConsistency.ActionablePending(Db).SingleAsync();
            var approval = new PlanApprovalService(Db, new TestClock(later), NullLogger<PlanApprovalService>.Instance,
                new PlanSnapshotService(Db), new NullNotifications());
            Assert.True(await approval.ApproveVersionAsync(pending.Id, "hod", false, true));
        }

        public async Task<DateOnly?> StartInForceAsync(string code) =>
            (await Db.ProjectStages.AsNoTracking().SingleAsync(s => s.StageCode == code)).PlannedStart;

        public async Task<System.Collections.Generic.Dictionary<string, StagePlan>> PendingRowsAsync()
        {
            Db.ChangeTracker.Clear();
            var pending = await PlanRevisionConsistency.ActionablePending(Db).Include(p => p.StagePlans).SingleAsync();
            return pending.StagePlans.ToDictionary(s => s.StageCode);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class NoAudit : IAuditService
    {
        public Task LogAsync(string action, string? message = null, string level = "Info", string? userId = null, string? userName = null,
            System.Collections.Generic.IDictionary<string, string?>? data = null, Microsoft.AspNetCore.Http.HttpContext? http = null) => Task.CompletedTask;
    }

    private sealed class NullNotifications : IPlanNotificationService
    {
        public Task NotifyPlanSubmittedAsync(PlanVersion plan, Project project, string actorUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyPlanApprovedAsync(PlanVersion plan, Project project, string actorUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task NotifyPlanRejectedAsync(PlanVersion plan, Project project, string actorUserId, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
    private sealed class TestClock(int hoursLater = 0) : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 10, 17, hoursLater, 0, 0, TimeSpan.Zero);
    }
}
