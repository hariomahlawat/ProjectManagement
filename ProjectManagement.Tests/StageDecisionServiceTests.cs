using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Plans;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Stages;
using Xunit;

namespace ProjectManagement.Tests;

public sealed class StageDecisionServiceTests
{
    [Fact]
    public async Task ApproveAsync_UpdatesStageAndLogs()
    {
        var clock = new TestClock(new DateTimeOffset(2024, 1, 20, 8, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext();
        await SeedProjectAsync(
            db,
            "hod-1",
            (StageCodes.FS, StageStatus.Completed),
            (StageCodes.IPA, StageStatus.NotStarted));

        var request = await SeedRequestAsync(
            db,
            projectId: 1,
            StageCodes.IPA,
            StageStatus.InProgress.ToString(),
            new DateOnly(2024, 1, 15),
            note: null);

        var service = CreateService(db, clock);
        var result = await service.DecideAsync(
            new StageDecisionInput(request.Id, StageDecisionAction.Approve, "  Please approve  "),
            "hod-1",
            isAdmin: false,
            isHoD: true,
            cancellationToken: CancellationToken.None);

        Assert.Equal(StageDecisionOutcome.Success, result.Outcome);
        Assert.Empty(result.Warnings);
        Assert.NotNull(result.Stage);
        Assert.Equal(StageStatus.InProgress, result.Stage!.Status);
        Assert.Equal(new DateOnly(2024, 1, 15), result.Stage!.ActualStart);
        Assert.Null(result.Stage!.CompletedOn);

        var stage = await db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.IPA);
        Assert.Equal(StageStatus.InProgress, stage.Status);
        Assert.Equal(new DateOnly(2024, 1, 15), stage.ActualStart);

        var persistedRequest = await db.StageChangeRequests.SingleAsync();
        Assert.Equal("Approved", persistedRequest.DecisionStatus);
        Assert.Equal("Please approve", persistedRequest.DecisionNote);
        Assert.Equal("hod-1", persistedRequest.DecidedByUserId);
        Assert.NotNull(persistedRequest.DecidedOn);

        var logs = await db.StageChangeLogs.OrderBy(l => l.Id).ToListAsync();
        Assert.Collection(
            logs,
            log =>
            {
                Assert.Equal("Approved", log.Action);
                Assert.Equal(StageStatus.NotStarted.ToString(), log.FromStatus);
                Assert.Equal(StageStatus.InProgress.ToString(), log.ToStatus);
                Assert.Equal(new DateOnly(2024, 1, 15), log.ToActualStart);
                Assert.Equal("Please approve", log.Note);
            },
            log =>
            {
                Assert.Equal("Applied", log.Action);
                Assert.Equal(StageStatus.NotStarted.ToString(), log.FromStatus);
                Assert.Equal(StageStatus.InProgress.ToString(), log.ToStatus);
                Assert.Equal(new DateOnly(2024, 1, 15), log.ToActualStart);
                Assert.Equal("Please approve", log.Note);
            });
    }

    [Theory]
    [InlineData(StageDecisionAction.Approve)]
    [InlineData(StageDecisionAction.Reject)]
    public async Task DecideAsync_ProjectInTrash_IsRefused(StageDecisionAction action)
    {
        await using var db = CreateContext();
        await SeedProjectAsync(db, "hod-1", (StageCodes.FS, StageStatus.Completed), (StageCodes.IPA, StageStatus.NotStarted));
        var request = await SeedRequestAsync(db, projectId: 1, StageCodes.IPA,
            StageStatus.InProgress.ToString(), new DateOnly(2024, 1, 15), note: null);
        (await db.Projects.SingleAsync()).IsDeleted = true;
        await db.SaveChangesAsync();

        var service = CreateService(db, new TestClock(new DateTimeOffset(2024, 1, 20, 8, 0, 0, TimeSpan.Zero)));
        var result = await service.DecideAsync(new StageDecisionInput(request.Id, action, "No"), "hod-1",
            isAdmin: false, isHoD: true, cancellationToken: CancellationToken.None);

        Assert.NotEqual(StageDecisionOutcome.Success, result.Outcome);
        Assert.Equal("Pending", (await db.StageChangeRequests.AsNoTracking().SingleAsync()).DecisionStatus);
    }

    [Fact]
    public async Task ApproveAsync_AllowsCaseInsensitiveHodMatch()
    {
        var clock = new TestClock(new DateTimeOffset(2024, 6, 10, 9, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext();
        await SeedProjectAsync(
            db,
            "HOD-CASE",
            (StageCodes.FS, StageStatus.Completed),
            (StageCodes.IPA, StageStatus.NotStarted));

        var request = await SeedRequestAsync(
            db,
            projectId: 1,
            StageCodes.IPA,
            StageStatus.InProgress.ToString(),
            new DateOnly(2024, 6, 5),
            note: null);

        var service = CreateService(db, clock);
        var result = await service.DecideAsync(
            new StageDecisionInput(request.Id, StageDecisionAction.Approve, null),
            "hod-case",
            isAdmin: false,
            isHoD: true,
            cancellationToken: CancellationToken.None);

        Assert.Equal(StageDecisionOutcome.Success, result.Outcome);
        Assert.NotNull(result.Stage);
        Assert.Equal(StageStatus.InProgress, result.Stage!.Status);
    }

    [Fact]
    public async Task RejectAsync_DoesNotModifyStage()
    {
        var clock = new TestClock(new DateTimeOffset(2024, 2, 10, 9, 30, 0, TimeSpan.Zero));
        await using var db = CreateContext();
        await SeedProjectAsync(
            db,
            "hod-9",
            (StageCodes.FS, StageStatus.Completed),
            (StageCodes.IPA, StageStatus.NotStarted));

        var request = await SeedRequestAsync(
            db,
            projectId: 1,
            StageCodes.IPA,
            StageStatus.InProgress.ToString(),
            new DateOnly(2024, 2, 5),
            note: null);

        var service = CreateService(db, clock);
        var result = await service.DecideAsync(
            new StageDecisionInput(request.Id, StageDecisionAction.Reject, " Need more info "),
            "hod-9",
            isAdmin: false,
            isHoD: true,
            cancellationToken: CancellationToken.None);

        Assert.Equal(StageDecisionOutcome.Success, result.Outcome);
        Assert.NotNull(result.Stage);
        Assert.Equal(StageStatus.NotStarted, result.Stage!.Status);
        Assert.Null(result.Stage!.ActualStart);
        Assert.Null(result.Stage!.CompletedOn);

        var stage = await db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.IPA);
        Assert.Equal(StageStatus.NotStarted, stage.Status);
        Assert.Null(stage.ActualStart);

        var persistedRequest = await db.StageChangeRequests.SingleAsync();
        Assert.Equal("Rejected", persistedRequest.DecisionStatus);
        Assert.Equal("Need more info", persistedRequest.DecisionNote);
        Assert.Equal("hod-9", persistedRequest.DecidedByUserId);

        var log = await db.StageChangeLogs.SingleAsync();
        Assert.Equal("Rejected", log.Action);
        Assert.Equal(StageStatus.NotStarted.ToString(), log.FromStatus);
        Assert.Equal(StageStatus.NotStarted.ToString(), log.ToStatus);
        Assert.Equal("Need more info", log.Note);
    }

    [Fact]
    public async Task ApproveAsync_RejectsCompletionBeforeRecordedStart_WithoutClamping()
    {
        var clock = new TestClock(new DateTimeOffset(2024, 3, 20, 12, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext();
        await SeedProjectAsync(
            db,
            "hod-5",
            (StageCodes.FS, StageStatus.Completed, null, null),
            (StageCodes.IPA, StageStatus.InProgress, new DateOnly(2024, 3, 10), null));

        db.ProjectIpaFacts.Add(new ProjectIpaFact
        {
            ProjectId = 1,
            IpaCost = 200m,
            CreatedByUserId = "seed",
            CreatedOnUtc = clock.UtcNow.UtcDateTime
        });
        await db.SaveChangesAsync();

        var request = await SeedRequestAsync(
            db,
            projectId: 1,
            StageCodes.IPA,
            StageStatus.Completed.ToString(),
            new DateOnly(2024, 3, 5),
            note: " Close stage ");

        var service = CreateService(db, clock);
        var result = await service.DecideAsync(
            new StageDecisionInput(request.Id, StageDecisionAction.Approve, " Close stage "),
            "hod-5",
            isAdmin: false,
            isHoD: true,
            cancellationToken: CancellationToken.None);

        Assert.Equal(StageDecisionOutcome.ValidationFailed, result.Outcome);
        var stage = await db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.IPA);
        Assert.Equal(StageStatus.InProgress, stage.Status);
        Assert.Null(stage.CompletedOn);
        Assert.Equal(new DateOnly(2024, 3, 10), stage.ActualStart);
        Assert.Equal("Pending", (await db.StageChangeRequests.SingleAsync()).DecisionStatus);
        Assert.Empty(await db.StageChangeLogs.ToListAsync());
    }

    [Fact]
    public async Task ApproveCompletionAsync_UsesSupersededProposedStart()
    {
        var clock = new TestClock(new DateTimeOffset(2024, 3, 20, 12, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext();
        await SeedProjectAsync(
            db,
            "hod-5",
            (StageCodes.FS, StageStatus.Completed),
            (StageCodes.IPA, StageStatus.NotStarted));

        db.ProjectIpaFacts.Add(new ProjectIpaFact
        {
            ProjectId = 1,
            IpaCost = 200m,
            CreatedByUserId = "seed",
            CreatedOnUtc = clock.UtcNow.UtcDateTime
        });

        var proposedStart = new DateOnly(2024, 3, 2);
        db.StageChangeRequests.Add(new StageChangeRequest
        {
            ProjectId = 1,
            StageCode = StageCodes.IPA,
            RequestedStatus = StageStatus.InProgress.ToString(),
            RequestedDate = proposedStart,
            RequestedByUserId = "po-1",
            RequestedOn = clock.UtcNow.AddDays(-2),
            DecisionStatus = "Superseded",
            DecidedByUserId = "po-1",
            DecidedOn = clock.UtcNow.AddDays(-1),
            DecisionNote = "Superseded by newer stage update"
        });

        var completionRequest = new StageChangeRequest
        {
            ProjectId = 1,
            StageCode = StageCodes.IPA,
            RequestedStatus = StageStatus.Completed.ToString(),
            RequestedDate = new DateOnly(2024, 3, 10),
            RequestedByUserId = "po-1",
            RequestedOn = clock.UtcNow.AddHours(-1),
            DecisionStatus = "Pending"
        };
        db.StageChangeRequests.Add(completionRequest);
        await db.SaveChangesAsync();

        var service = CreateService(db, clock);
        var result = await service.DecideAsync(
            new StageDecisionInput(completionRequest.Id, StageDecisionAction.Approve, null),
            "hod-5",
            isAdmin: false,
            isHoD: true,
            cancellationToken: CancellationToken.None);

        Assert.Equal(StageDecisionOutcome.Success, result.Outcome);
        Assert.NotNull(result.Stage);
        Assert.Equal(StageStatus.Completed, result.Stage!.Status);
        Assert.Equal(proposedStart, result.Stage.ActualStart);
        Assert.Equal(new DateOnly(2024, 3, 10), result.Stage.CompletedOn);
    }

    [Fact]
    public async Task ApproveAsync_RejectsMissingRequiredPredecessor()
    {
        var clock = new TestClock(new DateTimeOffset(2024, 4, 15, 7, 0, 0, TimeSpan.Zero));
        await using var db = CreateContext();
        await SeedProjectAsync(
            db,
            "hod-4",
            (StageCodes.FS, StageStatus.Completed),
            (StageCodes.IPA, StageStatus.NotStarted),
            (StageCodes.SOW, StageStatus.NotStarted));

        var request = await SeedRequestAsync(
            db,
            projectId: 1,
            StageCodes.SOW,
            StageStatus.InProgress.ToString(),
            new DateOnly(2024, 4, 14),
            note: null);

        var service = CreateService(db, clock);
        var result = await service.DecideAsync(
            new StageDecisionInput(request.Id, StageDecisionAction.Approve, null),
            "hod-4",
            isAdmin: false,
            isHoD: true,
            cancellationToken: CancellationToken.None);

        Assert.Equal(StageDecisionOutcome.ValidationFailed, result.Outcome);
        Assert.Contains(StageCodes.IPA, result.Error);
        var persistedRequest = await db.StageChangeRequests.SingleAsync(r => r.Id == request.Id);
        Assert.Equal("Pending", persistedRequest.DecisionStatus);
        var stage = await db.ProjectStages.SingleAsync(s => s.StageCode == StageCodes.SOW);
        Assert.Equal(StageStatus.NotStarted, stage.Status);
        Assert.Null(stage.ActualStart);
        Assert.Null(stage.CompletedOn);
    }

    private static async Task SeedProjectAsync(
        ApplicationDbContext db,
        string hodUserId,
        params (string Code, StageStatus Status, DateOnly? ActualStart, DateOnly? CompletedOn)[] stages)
    {
        db.Projects.Add(new Project
        {
            Id = 1,
            Name = "Project",
            CreatedByUserId = "seed",
            HodUserId = hodUserId,
            WorkflowVersion = ProcurementWorkflow.VersionV1
        });

        foreach (var (code, status, actualStart, completedOn) in stages)
        {
            db.ProjectStages.Add(new ProjectStage
            {
                ProjectId = 1,
                StageCode = code,
                SortOrder = Array.IndexOf(StageCodes.All, code),
                Status = status,
                ActualStart = actualStart,
                CompletedOn = completedOn
            });
        }

        await db.SaveChangesAsync();
    }

    private static async Task SeedProjectAsync(
        ApplicationDbContext db,
        string hodUserId,
        params (string Code, StageStatus Status)[] stages)
    {
        var expanded = stages
            .Select(s => (s.Code, s.Status, (DateOnly?)null, (DateOnly?)null))
            .ToArray();

        await SeedProjectAsync(db, hodUserId, expanded);
    }

    private static async Task<StageChangeRequest> SeedRequestAsync(
        ApplicationDbContext db,
        int projectId,
        string stageCode,
        string requestedStatus,
        DateOnly? requestedDate,
        string? note)
    {
        var request = new StageChangeRequest
        {
            ProjectId = projectId,
            StageCode = stageCode,
            RequestedStatus = requestedStatus,
            RequestedDate = requestedDate,
            Note = note,
            RequestedByUserId = "po-1",
            RequestedOn = DateTimeOffset.UtcNow,
            DecisionStatus = "Pending"
        };

        db.StageChangeRequests.Add(request);
        await db.SaveChangesAsync();
        return request;
    }

    private static StageDecisionService CreateService(ApplicationDbContext db, TestClock clock)
    {
        var workflowPolicy = StageWorkflowTestFactory.CreatePolicy(db);
        var progress = new StageProgressService(
            db,
            clock,
            new FakeAudit(),
            new ProjectFactsReadService(db),
            new NullStageNotificationService(),
            workflowPolicy);
        return new StageDecisionService(
            db,
            clock,
            progress,
            NullLogger<StageDecisionService>.Instance,
            workflowPolicy);
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ApplicationDbContext(options);
    }

    private sealed class TestClock : IClock
    {
        public TestClock(DateTimeOffset now) => UtcNow = now;

        public DateTimeOffset UtcNow { get; set; }
    }

    private sealed class FakeAudit : IAuditService
    {
        public Task LogAsync(
            string action,
            string? message = null,
            string level = "Info",
            string? userId = null,
            string? userName = null,
            IDictionary<string, string?>? data = null,
            Microsoft.AspNetCore.Http.HttpContext? http = null)
            => Task.CompletedTask;
    }
    private sealed class NullStageNotificationService : IStageNotificationService
    {
        public Task NotifyStageStatusChangedAsync(ProjectStage stage, Project project, StageStatus previousStatus, string actorUserId, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }
}
