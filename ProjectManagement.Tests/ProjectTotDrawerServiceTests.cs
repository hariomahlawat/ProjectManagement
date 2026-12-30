using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Remarks;
using ProjectManagement.Services;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>
/// The shared ToT drawer service: each hosting page passes its own access rule, and the service
/// applies it to reads, saves and remarks (redesign PR 6a, docs/ux/tot.md).
/// </summary>
public sealed class ProjectTotDrawerServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 5, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Details_ReportTheHostPagesAccessRule()
    {
        await using var db = await SeedAsync();
        var service = new ProjectTotDrawerService(db, new FixedClock(Now));

        var allowed = await service.GetDetailsAsync(901, Access(canManage: true), CancellationToken.None);
        var denied = await service.GetDetailsAsync(901, Access(canManage: false), CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, allowed.StatusCode);
        Assert.True(Json(allowed).GetProperty("canManage").GetBoolean());
        Assert.False(Json(denied).GetProperty("canManage").GetBoolean());
        Assert.Equal(901, Json(allowed).GetProperty("projectId").GetInt32());
        Assert.Equal("BMP-II Sml", Json(allowed).GetProperty("projectName").GetString());
    }

    [Fact]
    public async Task Save_AndRemark_AreRefusedWhenTheHostSaysNo()
    {
        await using var db = await SeedAsync();
        var service = new ProjectTotDrawerService(db, new FixedClock(Now));
        var input = new ProjectTotDrawerInput { ProjectId = 901, Status = ProjectTotStatus.NotRequired };

        var save = await service.SaveAsync(901, input, Access(canManage: false), CancellationToken.None);
        var remark = await service.AddRemarkAsync(901, 901, "Checked with the user unit.", null, new NoRemarkService(), Access(canManage: false), CancellationToken.None);

        Assert.Equal(StatusCodes.Status403Forbidden, save.StatusCode);
        Assert.Equal(StatusCodes.Status403Forbidden, remark.StatusCode);
        db.ChangeTracker.Clear();
        Assert.Equal(ProjectTotStatus.NotStarted, (await db.ProjectTots.SingleAsync(t => t.ProjectId == 901)).Status);
        Assert.False(await db.Remarks.AnyAsync(r => r.ProjectId == 901));
    }

    [Fact]
    public async Task Save_FromAFormOpenedBeforeSomeoneElsesSave_IsRefused()
    {
        await using var db = await SeedAsync();
        var service = new ProjectTotDrawerService(db, new FixedClock(Now));
        var hod = Access(canManage: true, canApprove: true);
        var version = Json(await service.GetDetailsAsync(901, hod, CancellationToken.None)).GetProperty("input").GetProperty("version").GetString();
        ProjectTotDrawerInput Input(ProjectTotStatus status, string? from) => new() { ProjectId = 901, Status = status, Version = from };

        var first = await service.SaveAsync(901, Input(ProjectTotStatus.NotRequired, version), hod, CancellationToken.None);
        db.ChangeTracker.Clear();
        var second = await service.SaveAsync(901, Input(ProjectTotStatus.NotKnown, version), hod, CancellationToken.None);
        db.ChangeTracker.Clear();
        var submitted = await service.SaveAsync(901, Input(ProjectTotStatus.NotKnown, version), Access(canManage: true), CancellationToken.None);
        db.ChangeTracker.Clear();

        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, second.StatusCode);
        Assert.Equal(StatusCodes.Status409Conflict, submitted.StatusCode);
        Assert.Contains("Someone else changed", Json(second).GetProperty("error").GetString());
        Assert.Contains("Someone else changed", Json(submitted).GetProperty("error").GetString());
        Assert.Equal(ProjectTotStatus.NotRequired, (await db.ProjectTots.SingleAsync(t => t.ProjectId == 901)).Status);

        // The details read again carry the new version, and that save goes through.
        var current = Json(await service.GetDetailsAsync(901, hod, CancellationToken.None)).GetProperty("input").GetProperty("version").GetString();
        db.ChangeTracker.Clear();
        Assert.Equal(StatusCodes.Status200OK, (await service.SaveAsync(901, Input(ProjectTotStatus.NotKnown, current), hod, CancellationToken.None)).StatusCode);
    }

    [Theory]
    [InlineData("Project Office", "someone", false, false)] // external remarks are the HoD's to make
    [InlineData("Main Office", "someone", false, false)]
    [InlineData("Project Office", "office-1", true, false)] // also this project's lead officer
    [InlineData("HoD", "someone", true, true)]
    [InlineData("Project Office,Comdt", "someone", true, true)]
    [InlineData("Admin", "someone", true, true)]
    public async Task RemarkButtonAndType_FollowTheRemarkRule(string role, string leadPo, bool canRemark, bool canRemarkExternal)
    {
        await using var db = await SeedAsync();
        (await db.Projects.SingleAsync()).LeadPoUserId = leadPo;
        await db.SaveChangesAsync();
        var service = new ProjectTotDrawerService(db, new FixedClock(Now));
        var access = Access(canManage: true) with { RoleNames = role.Split(',') };

        var details = Json(await service.GetDetailsAsync(901, access, CancellationToken.None));
        var plain = new RecordingRemarkService();
        var plainResponse = await service.AddRemarkAsync(901, 901, "Checked with the user unit.", null, plain, access, CancellationToken.None);
        var external = new RecordingRemarkService();
        var externalResponse = await service.AddRemarkAsync(901, 901, "Checked with the user unit.", RemarkType.External, external, access, CancellationToken.None);

        Assert.Equal(canRemark, details.GetProperty("canRemark").GetBoolean());
        Assert.Equal(canRemarkExternal, details.GetProperty("canRemarkExternal").GetBoolean());
        Assert.Equal(canRemark ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden, plainResponse.StatusCode);
        Assert.Equal(canRemark ? RemarkType.Internal : null, plain.Type);
        Assert.Equal(canRemarkExternal ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden, externalResponse.StatusCode);
        Assert.Equal(canRemarkExternal ? RemarkType.External : null, external.Type);
    }

    [Fact]
    public void Version_ReadsNoRecordAsAnEmptyNotStartedOne()
    {
        Assert.Equal(ProjectTotServiceVersion(null), ProjectTotServiceVersion(new ProjectTot { Status = ProjectTotStatus.NotStarted }));
        Assert.NotEqual(ProjectTotServiceVersion(null), ProjectTotServiceVersion(new ProjectTot { Status = ProjectTotStatus.NotRequired }));

        static string ProjectTotServiceVersion(ProjectTot? tot) => ProjectManagement.Services.Projects.ProjectTotService.VersionOf(tot);
    }

    [Fact]
    public async Task Save_ByASubmitter_GoesForApproval()
    {
        await using var db = await SeedAsync();
        var service = new ProjectTotDrawerService(db, new FixedClock(Now));
        var input = new ProjectTotDrawerInput { ProjectId = 901, Status = ProjectTotStatus.NotRequired };

        var save = await service.SaveAsync(901, input, Access(canManage: true, canApprove: false), CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, save.StatusCode);
        Assert.True(Json(save).GetProperty("submittedForApproval").GetBoolean());
        db.ChangeTracker.Clear();
        Assert.Equal(ProjectTotStatus.NotStarted, (await db.ProjectTots.SingleAsync(t => t.ProjectId == 901)).Status);
        Assert.Equal(ProjectTotStatus.NotRequired, (await db.ProjectTotRequests.SingleAsync(r => r.ProjectId == 901)).ProposedStatus);
    }

    [Fact]
    public async Task Decide_NeedsAnApprover()
    {
        await using var db = await SeedAsync();
        var service = new ProjectTotDrawerService(db, new FixedClock(Now));

        var response = await service.DecideAsync(901, approve: true, "AAAA", null, Access(canManage: true, canApprove: false), CancellationToken.None);

        Assert.Equal(StatusCodes.Status403Forbidden, response.StatusCode);
    }

    private static ProjectTotDrawerAccess Access(bool canManage, bool canApprove = false)
        => new("office-1", (_, _) => Task.FromResult(canManage), canApprove, IsAdmin: false, IsHoD: canApprove);

    private static JsonElement Json(ProjectTotDrawerResponse response) => JsonSerializer.SerializeToElement(response.Body);

    private static async Task<ApplicationDbContext> SeedAsync()
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
        db.Users.Add(new ApplicationUser { Id = "office-1", UserName = "office-1", FullName = "Project Office" });
        db.Projects.Add(new Project
        {
            Id = 901,
            Name = "BMP-II Sml",
            CreatedByUserId = "office-1",
            CreatedAt = new DateTime(2008, 1, 1),
            LifecycleStatus = ProjectLifecycleStatus.Completed,
            CompletedYear = 2008,
            RowVersion = new byte[] { 1 },
            Tot = new ProjectTot { ProjectId = 901, Status = ProjectTotStatus.NotStarted }
        });
        await db.SaveChangesAsync();
        return db;
    }

    private sealed class RecordingRemarkService : NoRemarkService
    {
        public RemarkType? Type { get; private set; }

        public override Task<Remark> CreateRemarkAsync(ProjectManagement.Services.Remarks.CreateRemarkRequest request, CancellationToken cancellationToken = default)
        {
            Type = request.Type;
            return Task.FromResult(new Remark());
        }
    }

    // Must never be reached: the access check refuses first.
    private class NoRemarkService : ProjectManagement.Services.Remarks.IRemarkService
    {
        public virtual Task<Remark> CreateRemarkAsync(ProjectManagement.Services.Remarks.CreateRemarkRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("not expected");

        public Task<ProjectManagement.Services.Remarks.RemarkListResult> ListRemarksAsync(ProjectManagement.Services.Remarks.ListRemarksRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("not expected");

        public Task<Remark?> EditRemarkAsync(int remarkId, ProjectManagement.Services.Remarks.EditRemarkRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("not expected");

        public Task<bool> SoftDeleteRemarkAsync(int remarkId, ProjectManagement.Services.Remarks.SoftDeleteRemarkRequest request, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("not expected");

        public Task<System.Collections.Generic.IReadOnlyList<RemarkAudit>> GetRemarkAuditAsync(int remarkId, ProjectManagement.Services.Remarks.RemarkActorContext actor, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("not expected");
    }

    private sealed class FixedClock : IClock
    {
        public FixedClock(DateTimeOffset now) => UtcNow = now;

        public DateTimeOffset UtcNow { get; }
    }
}
