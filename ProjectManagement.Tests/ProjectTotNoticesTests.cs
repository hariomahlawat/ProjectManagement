using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Notifications;
using ProjectManagement.Services;
using ProjectManagement.Services.Notifications;
using ProjectManagement.Services.Projects;
using ProjectManagement.Utilities.PartialDates;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>A ToT update tells the HoD that it waits, and its sender what was decided.</summary>
public sealed class ProjectTotNoticesTests
{
    [Fact]
    public async Task Submitting_TellsEveryActiveHod_ButNotTheSender()
    {
        await using var db = await SeedAsync();

        var result = await Service(db).SubmitRequestAsync(71, InProgressJune(), "po");

        Assert.True(result.IsSuccess);
        var row = Assert.Single(await db.NotificationDispatches.AsNoTracking().ToListAsync());
        Assert.Equal(NotificationKind.TotUpdateSubmitted, row.Kind);
        Assert.Equal("hod", row.RecipientUserId); // hod-gone is disabled; admin and po are not the HoD
        Assert.Equal("po", row.ActorUserId);
        Assert.Equal("BMP-II Sml: ToT update for your decision", row.Title);
        Assert.Equal("Proposed: In progress, started Jun 2026.", row.Summary);
        Assert.Equal("/ProjectOfficeReports/Tot?SelectedProjectId=71", row.Route);
    }

    [Theory]
    [InlineData(true, NotificationKind.TotUpdateApproved, "BMP-II Sml: ToT update approved", "Proposed: In progress, started Jun 2026.")]
    [InlineData(false, NotificationKind.TotUpdateRejected, "BMP-II Sml: ToT update rejected", "Reason: Check the date")]
    public async Task Deciding_TellsTheSender(bool approve, NotificationKind kind, string title, string summary)
    {
        await using var db = await SeedAsync();
        await Service(db).SubmitRequestAsync(71, InProgressJune(), "po");
        var version = (await db.ProjectTotRequests.AsNoTracking().SingleAsync()).RowVersion;

        var result = await Service(db).DecideRequestAsync(71, approve, "hod", false, true, version, approve ? null : "Check the date");

        Assert.True(result.IsSuccess);
        var row = Assert.Single(await db.NotificationDispatches.AsNoTracking().Where(item => item.Kind == kind).ToListAsync());
        Assert.Equal(("po", "hod", title, summary), (row.RecipientUserId, row.ActorUserId, row.Title, row.Summary));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deciding_ClosesTheHodNotices_OfThatProjectOnly(bool approve)
    {
        await using var db = await SeedAsync();
        await Service(db).SubmitRequestAsync(71, InProgressJune(), "po");
        db.Notifications.AddRange(Notice(71, "hod"), Notice(71, "hod-gone"), Notice(72, "hod"));
        await db.SaveChangesAsync();
        var version = (await db.ProjectTotRequests.AsNoTracking().SingleAsync()).RowVersion;

        await Service(db).DecideRequestAsync(71, approve, "admin", true, false, version, approve ? null : "Check the date");

        db.ChangeTracker.Clear();
        var notices = await db.Notifications.ToListAsync();
        Assert.All(notices.Where(n => n.ProjectId == 71), n => Assert.True(n.ReadUtc is not null && n.SeenUtc is not null));
        Assert.Null(notices.Single(n => n.ProjectId == 72).ReadUtc);
        // The one still waiting to be sent is not sent; the sender's decision notice is.
        Assert.NotNull((await db.NotificationDispatches.SingleAsync(d => d.Kind == NotificationKind.TotUpdateSubmitted)).DispatchedUtc);
        Assert.Null((await db.NotificationDispatches.SingleAsync(d => d.RecipientUserId == "po")).DispatchedUtc);

        static Notification Notice(int projectId, string to) => new()
        {
            RecipientUserId = to, Kind = NotificationKind.TotUpdateSubmitted, ProjectId = projectId, CreatedUtc = DateTime.UtcNow
        };
    }

    [Fact]
    public async Task ADirectSave_AndARefusedSubmission_TellNobody()
    {
        await using var db = await SeedAsync();

        await Service(db).UpdateAsync(71, InProgressJune(), "hod");
        var refused = await Service(db).SubmitRequestAsync(71, InProgressJune(), "po", CancellationToken.None, expectedVersion: "older");

        Assert.Equal(ProjectTotRequestActionStatus.Conflict, refused.Status);
        Assert.Empty(await db.NotificationDispatches.AsNoTracking().ToListAsync());
    }

    private static ProjectTotUpdateRequest InProgressJune() => new(
        ProjectTotStatus.InProgress, new DateOnly(2026, 6, 1), PartialDatePrecision.Month, null, PartialDatePrecision.None, null, null, null, null);

    private static ProjectTotService Service(ApplicationDbContext db)
    {
        var clock = new Clock();
        return new ProjectTotService(db, clock, new ProjectTotNotices(
            db,
            new NotificationPublisher(db, clock, NullLogger<NotificationPublisher>.Instance),
            new NotificationPreferenceService(db)));
    }

    private static async Task<ApplicationDbContext> SeedAsync()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Roles.AddRange(new IdentityRole("HoD") { Id = "r-hod" }, new IdentityRole("Admin") { Id = "r-admin" });
        foreach (var id in new[] { "po", "hod", "hod-gone", "admin" })
        {
            db.Users.Add(new ApplicationUser { Id = id, UserName = id, FullName = id, IsDisabled = id == "hod-gone" });
        }

        db.UserRoles.AddRange(
            new IdentityUserRole<string> { UserId = "hod", RoleId = "r-hod" },
            new IdentityUserRole<string> { UserId = "hod-gone", RoleId = "r-hod" },
            new IdentityUserRole<string> { UserId = "admin", RoleId = "r-admin" });
        db.Projects.Add(new Project
        {
            Id = 71,
            Name = "BMP-II Sml",
            CreatedByUserId = "admin",
            LeadPoUserId = "po",
            LifecycleStatus = ProjectLifecycleStatus.Completed,
            CompletedYear = 2008,
            RowVersion = new byte[] { 1 }
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private sealed class Clock : IClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 30, 6, 0, 0, TimeSpan.Zero);
    }
}
