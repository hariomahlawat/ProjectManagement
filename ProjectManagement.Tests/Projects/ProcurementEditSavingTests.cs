using System.Security.Claims;
using Microsoft.Extensions.Primitives;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.Pages.Projects.Procurement;
using ProjectManagement.Services.Projects;
using ProjectManagement.Tests.Fakes;
using ProjectManagement.ViewModels;
using Xunit;

namespace ProjectManagement.Tests.Projects;

// The procurement form sends each figure as it was when it was opened, so a save touches only
// what this person changed: a blank clears, and a colleague's newer figure is never lost.
public sealed class ProcurementEditSavingTests
{
    private const int ProjectId = 23;

    [Fact]
    public async Task AnUntouchedFigure_DoesNotOverwriteAColleaguesNewerOne()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SetL1Async(db, 30_00_000m);

        // Opened when L1 was still 25,99,000; only AoN was changed.
        await Page(db, new() { ["AonCost"] = "8000000", ["L1Cost"] = "2599000" }, new() { ["AonCost"] = "7387000", ["L1Cost"] = "2599000" })
            .OnPostAsync(ProjectId, default);

        Assert.Equal(30_00_000m, (await db.ProjectCommercialFacts.SingleAsync()).L1Cost);
        Assert.Equal(80_00_000m, (await db.ProjectAonFacts.SingleAsync()).AonCost);
    }

    [Fact]
    public async Task AFigureChangedByBoth_IsRefused_NothingIsSaved_AndTheEntriesStay()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SetL1Async(db, 30_00_000m);

        var page = Page(db, new() { ["AonCost"] = "8000000", ["L1Cost"] = "2700000" }, new() { ["AonCost"] = "7387000", ["L1Cost"] = "2599000" });
        await page.OnPostAsync(ProjectId, default);

        db.ChangeTracker.Clear();
        Assert.Equal(30_00_000m, (await db.ProjectCommercialFacts.SingleAsync()).L1Cost);
        Assert.Equal(73_87_000m, (await db.ProjectAonFacts.SingleAsync()).AonCost);
        Assert.Contains("L1 cost was changed by someone else", (string)page.TempData["Error"]!);
        var typed = ProcurementEditRecovery.Read(page.TempData[ProcurementEditRecovery.TempDataKey] as string, ProjectId);
        Assert.Equal(new[] { "8000000", "2700000" }, new[] { typed!["AonCost"], typed["L1Cost"] });
    }

    [Theory]
    [InlineData("2700000")]
    [InlineData("2599000")] // nothing changed
    public async Task ASavedForm_IsNotOpenedAgain(string typed)
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SetL1Async(db, 2599000m);

        var page = Page(db, new() { ["L1Cost"] = typed }, new() { ["L1Cost"] = "2599000" });
        var result = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync(ProjectId, default));

        Assert.Equal("/Projects/Overview", result.PageName);
        Assert.False(result.RouteValues!.ContainsKey("oc"));
        Assert.True(page.TempData.ContainsKey("Flash"));
    }

    [Fact]
    public async Task ARefusedSaveFromTheBriefingDesk_OpensTheFormOnProjectOverview()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);
        await SetL1Async(db, 30_00_000m);

        var page = Page(db, new() { ["L1Cost"] = "2700000" }, new() { ["L1Cost"] = "2599000" });
        page.ReturnUrl = "/Workspace?mode=project-officer";
        var result = Assert.IsType<RedirectToPageResult>(await page.OnPostAsync(ProjectId, default));

        Assert.Equal("/Projects/Overview", result.PageName);
        Assert.Equal("procurement", result.RouteValues!["oc"]);
        Assert.True(page.TempData.ContainsKey(ProcurementEditRecovery.TempDataKey));
    }

    [Fact]
    public async Task ABlankedFigure_IsCleared_AndTheAuditKeepsWhatItWas()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var audit = new RecordingAudit();

        await Page(db, new() { ["AonCost"] = "" }, new() { ["AonCost"] = "7387000" }, audit).OnPostAsync(ProjectId, default);

        Assert.False(await db.ProjectAonFacts.AnyAsync());
        Assert.True(await db.ProjectCommercialFacts.AnyAsync());
        var entry = Assert.Single(audit.Entries);
        Assert.Equal("ProjectFacts.AonCostCleared", entry.Action);
        Assert.StartsWith("7387000", entry.Data["PreviousAonCost"]);
    }

    [Fact]
    public async Task NothingChanged_SavesNothingAndSaysSo()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);
        var audit = new RecordingAudit();

        var page = Page(db, new() { ["AonCost"] = "7387000" }, new() { ["AonCost"] = "7387000" }, audit);
        await page.OnPostAsync(ProjectId, default);

        Assert.Empty(audit.Entries);
        Assert.Equal("No procurement details were changed.", page.TempData["Flash"]);
    }

    [Fact]
    public async Task AFormOpenedBeforeTheUpdate_StillSaves_AndItsBlanksClearNothing()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);

        await Page(db, new() { ["AonCost"] = "", ["L1Cost"] = "2700000" }, original: null).OnPostAsync(ProjectId, default);

        Assert.Equal(73_87_000m, (await db.ProjectAonFacts.SingleAsync()).AonCost);
        Assert.Equal(27_00_000m, (await db.ProjectCommercialFacts.SingleAsync()).L1Cost);
    }

    [Fact]
    public async Task AnAmountThatCannotBeRead_IsNamed_AndTheEntriesStay()
    {
        await using var connection = await OpenAsync();
        await using var db = await CreateDbAsync(connection);

        var page = Page(db, new() { ["AonCost"] = "80 lakh", ["L1Cost"] = "2700000" }, new() { ["AonCost"] = "7387000", ["L1Cost"] = "2599000" });
        page.ModelState.AddModelError("Input.AonCost", "Not a number.");
        await page.OnPostAsync(ProjectId, default);

        Assert.Equal(25_99_000m, (await db.ProjectCommercialFacts.SingleAsync()).L1Cost);
        Assert.Contains("Check AoN cost.", (string)page.TempData["Error"]!);
        var typed = ProcurementEditRecovery.Read(page.TempData[ProcurementEditRecovery.TempDataKey] as string, ProjectId);
        Assert.Equal("80 lakh", typed!["AonCost"]);
        Assert.Equal("2700000", typed["L1Cost"]);
        Assert.Null(ProcurementEditRecovery.Read(page.TempData[ProcurementEditRecovery.TempDataKey] as string, ProjectId + 1));
    }

    private static async Task<SqliteConnection> OpenAsync()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        return connection;
    }

    private static async Task SetL1Async(ApplicationDbContext db, decimal amount)
    {
        (await db.ProjectCommercialFacts.SingleAsync()).L1Cost = amount;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<ApplicationDbContext> CreateDbAsync(SqliteConnection connection)
    {
        var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new ApplicationUser { Id = "hod", UserName = "hod" });
        db.Projects.Add(new Project { Id = ProjectId, Name = "Procurement saving project", CreatedByUserId = "hod" });
        var order = 1;
        foreach (var code in new[] { StageCodes.AON, StageCodes.COB })
        {
            db.ProjectStages.Add(new ProjectStage
            {
                ProjectId = ProjectId,
                StageCode = code,
                SortOrder = order++,
                Status = StageStatus.Completed,
                CompletedOn = new DateOnly(2026, 6, order)
            });
        }
        db.ProjectAonFacts.Add(new ProjectAonFact { ProjectId = ProjectId, AonCost = 73_87_000m, CreatedByUserId = "hod" });
        db.ProjectCommercialFacts.Add(new ProjectCommercialFact { ProjectId = ProjectId, L1Cost = 25_99_000m, CreatedByUserId = "hod" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return db;
    }

    private static ProcurementEditInput Bind(Dictionary<string, string> values)
    {
        decimal? Amount(string key) => decimal.TryParse(values.GetValueOrDefault(key), out var amount) ? amount : null;
        return new ProcurementEditInput { ProjectId = ProjectId, AonCost = Amount("AonCost"), L1Cost = Amount("L1Cost") };
    }

    private static EditModel Page(ApplicationDbContext db, Dictionary<string, string> input, Dictionary<string, string>? original, RecordingAudit? audit = null)
    {
        var userManager = new UserManager<ApplicationUser>(
            new UserStore<ApplicationUser>(db),
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            Array.Empty<IUserValidator<ApplicationUser>>(),
            Array.Empty<IPasswordValidator<ApplicationUser>>(),
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        var facts = new ProjectFactsService(db, FakeClock.AtUtc(DateTimeOffset.UtcNow), audit ?? new RecordingAudit());
        var page = new EditModel(facts, userManager, db, NullLogger<EditModel>.Instance)
        {
            Input = Bind(input),
            Original = original is null ? new ProcurementEditInput() : Bind(original)
        };

        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, "hod"),
                new Claim(ClaimTypes.Role, "HoD")
            }, "Test"))
        };
        httpContext.Request.ContentType = "application/x-www-form-urlencoded";
        httpContext.Request.Form = new FormCollection(input.ToDictionary(pair => $"Input.{pair.Key}", pair => new StringValues(pair.Value))
            .Concat((original ?? new()).ToDictionary(pair => $"Original.{pair.Key}", pair => new StringValues(pair.Value)))
            .ToDictionary(pair => pair.Key, pair => pair.Value));
        page.PageContext = new PageContext(new ActionContext(httpContext, new RouteData(), new ActionDescriptor()));
        page.TempData = new TempDataDictionary(httpContext, new NullTempDataProvider());
        return page;
    }

    private sealed class NullTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values)
        {
        }
    }
}
