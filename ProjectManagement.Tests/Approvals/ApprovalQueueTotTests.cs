using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models.Stages;
using ProjectManagement.Models;
using ProjectManagement.Services.Approvals;
using ProjectManagement.Services.Plans;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Stages;
using ProjectManagement.ViewModels;
using Xunit;

namespace ProjectManagement.Tests.Approvals;

/// <summary>Transfer of Technology requests on the Approvals page.</summary>
public sealed class ApprovalQueueTotTests
{
    private static readonly ClaimsPrincipal Hod = new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, "HoD") }, "Test"));

    [Fact]
    public async Task SubmittedTime_IsReadAsUtc_InTheListAndTheDetail()
    {
        await using var db = await SeedAsync();
        var queue = Queue(db);

        var item = Assert.Single(await queue.GetPendingAsync(new ApprovalQueueQuery { Type = ApprovalQueueType.TotRequest }, Hod));
        var detail = await queue.GetDetailAsync(ApprovalQueueType.TotRequest, "5", Hod);

        var expected = new DateTimeOffset(2026, 12, 30, 16, 8, 0, TimeSpan.Zero);
        Assert.Equal(expected, item.RequestedAtUtc);
        Assert.Equal(expected, detail!.Item.RequestedAtUtc);
    }

    [Theory]
    [InlineData("archived")]
    [InlineData("trash")]
    [InlineData("active again")]
    [InlineData("repeat build")]
    public async Task ARequestThatCannotBeApplied_DoesNotWait_ButIsKept(string change)
    {
        await using var db = await SeedAsync();
        var query = new ApprovalQueueQuery { Type = ApprovalQueueType.TotRequest };
        var before = await Queue(db).GetPendingCountAsync(Hod);
        var project = await db.Projects.SingleAsync();
        project.IsArchived = change == "archived";
        project.IsDeleted = change == "trash";
        project.IsBuild = change == "repeat build";
        project.LifecycleStatus = change == "active again" ? ProjectLifecycleStatus.Active : ProjectLifecycleStatus.Completed;
        await db.SaveChangesAsync();

        Assert.Equal(1, before);
        Assert.Empty(await Queue(db).GetPendingAsync(query, Hod));
        Assert.Equal(0, await Queue(db).GetPendingCountAsync(Hod));
        Assert.Equal(ProjectTotRequestDecisionState.Pending, (await db.ProjectTotRequests.SingleAsync()).DecisionState);
        if (change != "repeat build")
        {
            var opened = (await Queue(db).GetDetailAsync(ApprovalQueueType.TotRequest, "5", Hod))!.Item;
            Assert.Equal(ApprovalReadiness.Blocked, opened.Readiness);
            Assert.Equal(ProjectTotApplicabilityPolicy.GetIneligibilityReason(project), opened.ReadinessMessage);
        }
    }

    private static ApprovalQueueService Queue(ApplicationDbContext db)
        => new(db, new PlanCompareService(db), new StageApprovalSequenceService(
            db, new ProjectStageWorkflowPolicy(db, new WorkflowStageMetadataProvider()), new ProjectFactsReadService(db)));

    private static async Task<ApplicationDbContext> SeedAsync()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Users.Add(new ApplicationUser { Id = "po", UserName = "po", FullName = "Officer" });
        db.Projects.Add(new Project
        {
            Id = 71,
            Name = "BMP-II Sml",
            CreatedByUserId = "po",
            LifecycleStatus = ProjectLifecycleStatus.Completed,
            CompletedYear = 2008,
            RowVersion = new byte[] { 1 }
        });
        db.ProjectTotRequests.Add(new ProjectTotRequest
        {
            Id = 5,
            ProjectId = 71,
            ProposedStatus = ProjectTotStatus.NotRequired,
            SubmittedByUserId = "po",
            // As PostgreSQL returns it: the column has no zone.
            SubmittedOnUtc = new DateTime(2026, 12, 30, 16, 8, 0, DateTimeKind.Unspecified),
            RowVersion = new byte[] { 1 }
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }
}
