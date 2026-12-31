using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Areas.ProjectOfficeReports.Pages.Training;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Services;
using ProjectManagement.Services.ProjectOfficeReports.Training;
using ProjectManagement.Tests.Fakes;
using Xunit;

namespace ProjectManagement.Tests.ProjectOfficeReports.Training;

public sealed class ManageModelTests
{
    private static readonly Guid SimulatorTrainingTypeId = new("f4a9b1c7-0a3c-46da-92ff-39b861fd4c91");
    private static readonly Guid DroneTrainingTypeId = new("39f0d83c-5322-4a6d-bd1c-1b4dfbb5887b");

    [Fact]
    public async Task OnPostSaveAsync_AllowsNonLegacySubmissionWithZeroLegacyCounts()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ApplicationDbContext(options);

        var trainingType = new TrainingType
        {
            Id = Guid.NewGuid(),
            Name = "Induction Course",
            IsActive = true,
            DisplayOrder = 1,
            CreatedByUserId = "seed",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            RowVersion = Guid.NewGuid().ToByteArray()
        };

        db.TrainingTypes.Add(trainingType);
        await db.SaveChangesAsync();

        var readService = new TrainingTrackerReadService(db);
        var clock = FakeClock.AtUtc(DateTimeOffset.UtcNow);
        var writeService = new TrainingWriteService(db, clock, new NoOpTrainingNotificationService(), NullLogger<TrainingWriteService>.Instance);
        var optionsSnapshot = new StubOptionsSnapshot<TrainingTrackerOptions>(new TrainingTrackerOptions { Enabled = true });
        var userContext = new StubUserContext("creator");

        var page = new ManageModel(optionsSnapshot, db, readService, writeService, userContext)
        {
            Input = new ManageModel.InputModel
            {
                TrainingTypeId = trainingType.Id,
                ScheduleMode = ManageModel.TrainingScheduleMode.DateRange,
                StartDate = new DateOnly(2024, 1, 1),
                EndDate = new DateOnly(2024, 1, 5),
                ProjectIds = new List<int>(),
                LegacyOfficerCount = 0,
                LegacyJcoCount = 0,
                LegacyOrCount = 0,
                IsLegacyRecord = false,
                HasRoster = false
            }
        };

        ConfigurePageContext(page);

        var result = await page.OnPostSaveAsync(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.Null(redirect.RouteValues);
        Assert.True(page.ModelState.IsValid);
        Assert.True(page.TrainingId.HasValue);
    }

    [Fact]
    public async Task OnPostSaveAsync_RequiresProjectForSimulatorTraining()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ApplicationDbContext(options);

        var simulator = new TrainingType
        {
            Id = SimulatorTrainingTypeId,
            Name = "Simulator",
            IsActive = true,
            DisplayOrder = 1,
            CreatedByUserId = "seed",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            RowVersion = Guid.NewGuid().ToByteArray()
        };

        db.TrainingTypes.Add(simulator);
        await db.SaveChangesAsync();

        var readService = new TrainingTrackerReadService(db);
        var clock = FakeClock.AtUtc(DateTimeOffset.UtcNow);
        var writeService = new TrainingWriteService(db, clock, new NoOpTrainingNotificationService(), NullLogger<TrainingWriteService>.Instance);
        var optionsSnapshot = new StubOptionsSnapshot<TrainingTrackerOptions>(new TrainingTrackerOptions { Enabled = true });
        var userContext = new StubUserContext("creator");

        var page = new ManageModel(optionsSnapshot, db, readService, writeService, userContext)
        {
            Input = new ManageModel.InputModel
            {
                TrainingTypeId = simulator.Id,
                ScheduleMode = ManageModel.TrainingScheduleMode.DateRange,
                StartDate = new DateOnly(2024, 5, 1),
                EndDate = new DateOnly(2024, 5, 3),
                ProjectIds = null,
                LegacyOfficerCount = 0,
                LegacyJcoCount = 0,
                LegacyOrCount = 0,
                IsLegacyRecord = false,
                HasRoster = false
            }
        };

        ConfigurePageContext(page);

        var result = await page.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var projectErrors = page.ModelState["Input.ProjectIds"]?.Errors;
        Assert.NotNull(projectErrors);
        Assert.Contains(projectErrors!, error => error.ErrorMessage.Contains("Select at least one project", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task OnPostSaveAsync_AllowsDroneTrainingWithoutProjects()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ApplicationDbContext(options);

        var drone = new TrainingType
        {
            Id = DroneTrainingTypeId,
            Name = "Drone",
            IsActive = true,
            DisplayOrder = 1,
            CreatedByUserId = "seed",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            RowVersion = Guid.NewGuid().ToByteArray()
        };

        db.TrainingTypes.Add(drone);
        await db.SaveChangesAsync();

        var readService = new TrainingTrackerReadService(db);
        var clock = FakeClock.AtUtc(DateTimeOffset.UtcNow);
        var writeService = new TrainingWriteService(db, clock, new NoOpTrainingNotificationService(), NullLogger<TrainingWriteService>.Instance);
        var optionsSnapshot = new StubOptionsSnapshot<TrainingTrackerOptions>(new TrainingTrackerOptions { Enabled = true });
        var userContext = new StubUserContext("creator");

        var page = new ManageModel(optionsSnapshot, db, readService, writeService, userContext)
        {
            Input = new ManageModel.InputModel
            {
                TrainingTypeId = drone.Id,
                ScheduleMode = ManageModel.TrainingScheduleMode.DateRange,
                StartDate = new DateOnly(2024, 6, 1),
                EndDate = new DateOnly(2024, 6, 4),
                ProjectIds = null,
                LegacyOfficerCount = 0,
                LegacyJcoCount = 0,
                LegacyOrCount = 0,
                IsLegacyRecord = false,
                HasRoster = false
            }
        };

        ConfigurePageContext(page);

        var result = await page.OnPostSaveAsync(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.Null(redirect.RouteValues);
        Assert.True(page.ModelState.IsValid);
        Assert.True(page.TrainingId.HasValue);
    }

    [Fact]
    public async Task OnPostSaveAsync_RejectsLegacySubmissionWithoutLegacyCounts()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ApplicationDbContext(options);

        var trainingType = new TrainingType
        {
            Id = Guid.NewGuid(),
            Name = "Conversion Course",
            IsActive = true,
            DisplayOrder = 1,
            CreatedByUserId = "seed",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            RowVersion = Guid.NewGuid().ToByteArray()
        };

        db.TrainingTypes.Add(trainingType);
        await db.SaveChangesAsync();

        var readService = new TrainingTrackerReadService(db);
        var clock = FakeClock.AtUtc(DateTimeOffset.UtcNow);
        var writeService = new TrainingWriteService(db, clock, new NoOpTrainingNotificationService(), NullLogger<TrainingWriteService>.Instance);
        var optionsSnapshot = new StubOptionsSnapshot<TrainingTrackerOptions>(new TrainingTrackerOptions { Enabled = true });
        var userContext = new StubUserContext("creator");

        var page = new ManageModel(optionsSnapshot, db, readService, writeService, userContext)
        {
            Input = new ManageModel.InputModel
            {
                TrainingTypeId = trainingType.Id,
                ScheduleMode = ManageModel.TrainingScheduleMode.DateRange,
                StartDate = new DateOnly(2024, 2, 1),
                EndDate = new DateOnly(2024, 2, 3),
                ProjectIds = new List<int>(),
                LegacyOfficerCount = 0,
                LegacyJcoCount = 0,
                LegacyOrCount = 0,
                IsLegacyRecord = true,
                HasRoster = true
            }
        };

        ConfigurePageContext(page);

        var result = await page.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(page.ModelState.IsValid);
        var legacyErrors = page.ModelState[string.Empty]?.Errors;
        Assert.NotNull(legacyErrors);
        Assert.Contains(legacyErrors!, error => error.ErrorMessage.Contains("Enter how many attended", StringComparison.Ordinal));
        Assert.False(page.Input.HasRoster);
    }

    [Fact]
    public async Task OnPostSaveAsync_PersistsRosterAndCountersForNewTraining()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new ApplicationDbContext(options);

        var trainingType = new TrainingType
        {
            Id = Guid.NewGuid(),
            Name = "Signal Orientation",
            IsActive = true,
            DisplayOrder = 1,
            CreatedByUserId = "seed",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            RowVersion = Guid.NewGuid().ToByteArray()
        };

        db.TrainingTypes.Add(trainingType);
        await db.SaveChangesAsync();

        var readService = new TrainingTrackerReadService(db);
        var clock = FakeClock.AtUtc(DateTimeOffset.UtcNow);
        var writeService = new TrainingWriteService(db, clock, new NoOpTrainingNotificationService(), NullLogger<TrainingWriteService>.Instance);
        var optionsSnapshot = new StubOptionsSnapshot<TrainingTrackerOptions>(new TrainingTrackerOptions { Enabled = true });
        var userContext = new StubUserContext("creator");

        var rosterPayload = EncodeRosterPayload(
            new { armyNumber = "A001", rank = "Capt", name = "Alpha", unitName = "Signals", category = 0 },
            new { armyNumber = "A002", rank = "Subedar", name = "Bravo", unitName = "Signals", category = 1 },
            new { armyNumber = "A003", rank = "Sep", name = "Charlie", unitName = "Signals", category = 2 });

        var page = new ManageModel(optionsSnapshot, db, readService, writeService, userContext)
        {
            Input = new ManageModel.InputModel
            {
                TrainingTypeId = trainingType.Id,
                ScheduleMode = ManageModel.TrainingScheduleMode.DateRange,
                StartDate = new DateOnly(2024, 3, 1),
                EndDate = new DateOnly(2024, 3, 5),
                ProjectIds = new List<int>(),
                LegacyOfficerCount = 0,
                LegacyJcoCount = 0,
                LegacyOrCount = 0,
                IsLegacyRecord = false,
                RosterPayload = rosterPayload
            }
        };

        ConfigurePageContext(page);

        var result = await page.OnPostSaveAsync(CancellationToken.None);

        var redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
        Assert.Null(redirect.RouteValues);

        var training = await db.Trainings
            .Include(t => t.Counters)
            .Include(t => t.Trainees)
            .SingleAsync();

        Assert.Equal(training.Id, page.TrainingId);

        Assert.Equal(3, training.Trainees.Count);
        Assert.Equal(TrainingCounterSource.Roster, training.Counters!.Source);
        Assert.Equal(1, training.Counters.Officers);
        Assert.Equal(1, training.Counters.JuniorCommissionedOfficers);
        Assert.Equal(1, training.Counters.OtherRanks);
        Assert.Equal(3, training.Counters.Total);

        var trackerItems = await readService.SearchAsync(null, CancellationToken.None);
        var item = Assert.Single(trackerItems);
        Assert.Equal(TrainingCounterSource.Roster, item.CounterSource);
        Assert.Equal(1, item.CounterOfficers);
        Assert.Equal(1, item.CounterJcos);
        Assert.Equal(1, item.CounterOrs);
        Assert.Equal(3, item.CounterTotal);
    }

    // ------------------------------------------------------------------ safe saving (31 Dec 2026)

    [Fact]
    public async Task ARefusedRoster_StoresNothing_AndKeepsWhatWasTyped()
    {
        await using var db = CreateDb();
        var page = CreatePage(db, AddType(db));
        page.Input.RosterPayload = EncodeRosterPayload(
            new { rank = "Hav", name = "Demo One", unitName = "Demo Unit", category = 2 },
            new { armyNumber = new string('9', 40), rank = "Sep", name = "Demo Two", unitName = "", category = 2 });

        Assert.IsType<PageResult>(await page.OnPostSaveAsync(CancellationToken.None));

        Assert.Empty(db.Trainings);
        Assert.Null(page.Input.Id);
        Assert.Equal(new[] { "Demo One", "Demo Two" }, page.Input.Roster.Select(row => row.Name));
        Assert.Equal(
            new[] { "Person 2: enter the unit.", "Person 2: the army number is longer than 32 characters." },
            page.ModelState[string.Empty]!.Errors.Select(error => error.ErrorMessage));
        Assert.Contains("\"index\":1,\"field\":\"unitName\"", page.RosterErrorsJson);

        // Corrected, the same page makes one training, not two.
        page.ModelState.Clear();
        page.Input.RosterPayload = EncodeRosterPayload(
            new { rank = "Hav", name = "Demo One", unitName = "Demo Unit", category = 2 },
            new { rank = "Sep", name = "Demo Two", unitName = "Demo Unit", category = 2 });
        Assert.IsType<RedirectToPageResult>(await page.OnPostSaveAsync(CancellationToken.None));
        Assert.Equal(2, Assert.Single(db.Trainings.Include(t => t.Trainees)).Trainees.Count);
    }

    [Fact]
    public async Task ARefusedEdit_KeepsTheRosterTyped()
    {
        await using var db = CreateDb();
        var (_, page) = await SavedAsync(db);
        page.Input.EndDate = null;
        page.Input.RosterPayload = EncodeRosterPayload(
            new { rank = "Hav", name = "Demo One", unitName = "Demo Unit", category = 2 },
            new { rank = "Sep", name = "Demo Two", unitName = "Demo Unit", category = 2 });

        Assert.IsType<PageResult>(await page.OnPostSaveAsync(CancellationToken.None));

        Assert.Equal(2, page.Input.Roster.Count);
        Assert.Equal("Enter an end date.", Assert.Single(page.ModelState["Input.EndDate"]!.Errors).ErrorMessage);
    }

    [Fact]
    public async Task AChangeByAnotherUser_IsReportedOnce_AndSavingAgainReplacesIt()
    {
        await using var db = CreateDb();
        var (id, page) = await SavedAsync(db);
        var training = await db.Trainings.SingleAsync();
        training.Notes = "Theirs";
        training.RowVersion = Guid.NewGuid().ToByteArray();
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        page.Input.Notes = "Mine";
        Assert.IsType<PageResult>(await page.OnPostSaveAsync(CancellationToken.None));
        Assert.True(page.ChangedElsewhere);
        Assert.Equal("Mine", page.Input.Notes);
        Assert.Equal("Theirs", (await db.Trainings.AsNoTracking().SingleAsync()).Notes);

        page.ModelState.Clear();
        db.ChangeTracker.Clear();
        var saved = Assert.IsType<RedirectToPageResult>(await page.OnPostSaveAsync(CancellationToken.None));
        Assert.Equal("./View", saved.PageName);
        Assert.Equal(id, saved.RouteValues!["id"]);
        Assert.Equal("Mine", (await db.Trainings.AsNoTracking().SingleAsync()).Notes);
    }

    [Fact]
    public async Task HiddenFields_NeitherStopASaveNorComeBack()
    {
        await using var db = CreateDb();
        var page = CreatePage(db, AddType(db));
        page.Input.LegacyOrCount = 9;
        page.Input.TrainingYear = 99;
        page.ModelState.AddModelError("Input.LegacyJcoCount", "The value '' is invalid.");
        page.ModelState.AddModelError("Input.TrainingYear", "Out of range.");

        Assert.IsType<RedirectToPageResult>(await page.OnPostSaveAsync(CancellationToken.None));

        var training = await db.Trainings.Include(t => t.Counters).SingleAsync();
        Assert.Equal(0, training.Counters!.Total);
        Assert.Equal(0, training.LegacyOrCount);
        Assert.Null(training.TrainingYear);

        // Nobody is listed yet: it opens as a roster, so it can still be edited.
        db.ChangeTracker.Clear();
        var again = CreatePage(db, training.TrainingTypeId);
        await again.OnGetAsync(training.Id, CancellationToken.None);
        Assert.False(again.Input.IsLegacyRecord);
        ConfigurePageContext(again);
        Assert.IsType<RedirectToPageResult>(await again.OnPostSaveAsync(CancellationToken.None));
    }

    [Fact]
    public async Task ATypeOrProjectRetiredSince_DoesNotStopAnEdit()
    {
        await using var db = CreateDb();
        var project = new ProjectManagement.Models.Project { Name = "Demo project", CreatedByUserId = "seed" };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        var (id, _) = await SavedAsync(db, project.Id);
        project.IsArchived = true;
        (await db.TrainingTypes.SingleAsync()).IsActive = false;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var page = CreatePage(db, Guid.Empty);
        await page.OnGetAsync(id, CancellationToken.None);
        Assert.Contains(page.ProjectOptions, option => option.Text == "Demo project");
        Assert.Single(page.TrainingTypes);
        page.Input.Notes = "Edited";
        Assert.IsType<RedirectToPageResult>(await page.OnPostSaveAsync(CancellationToken.None));

        // A new training still cannot use them.
        var other = CreatePage(db, page.Input.TrainingTypeId, project.Id);
        Assert.IsType<PageResult>(await other.OnPostSaveAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("Nb Sub", TrainingCategory.JuniorCommissionedOfficer)]
    [InlineData("NB/RIS", TrainingCategory.JuniorCommissionedOfficer)]
    [InlineData("Sub (AIG)", TrainingCategory.JuniorCommissionedOfficer)]
    [InlineData("LT COL", TrainingCategory.Officer)]
    [InlineData("2/Lt", TrainingCategory.Officer)]
    [InlineData("L/Nk", TrainingCategory.OtherRank)]
    [InlineData("Slt", null)]
    [InlineData("", null)]
    public void ARank_HasOneCategory_OrNoneWhenUnknown(string rank, TrainingCategory? expected)
        => Assert.Equal(expected, TrainingRanks.CategoryOf(rank));

    [Fact]
    public async Task ASlipInTheYear_IsRefused()
    {
        await using var db = CreateDb();
        var page = CreatePage(db, AddType(db));
        page.Input.StartDate = new DateOnly(202, 3, 1);

        Assert.IsType<PageResult>(await page.OnPostSaveAsync(CancellationToken.None));

        Assert.Equal("Year must be between 2000 and 2100.", Assert.Single(page.ModelState["Input.StartDate"]!.Errors).ErrorMessage);
        Assert.Empty(db.Trainings);
    }

    private static ApplicationDbContext CreateDb()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Guid AddType(ApplicationDbContext db)
    {
        var type = new TrainingType { Id = DroneTrainingTypeId, Name = "Drone", IsActive = true, CreatedByUserId = "seed", RowVersion = Guid.NewGuid().ToByteArray() };
        db.TrainingTypes.Add(type);
        db.SaveChanges();
        return type.Id;
    }

    private static ManageModel CreatePage(ApplicationDbContext db, Guid typeId, params int[] projectIds)
    {
        var service = new TrainingWriteService(db, FakeClock.AtUtc(DateTimeOffset.UtcNow), new NoOpTrainingNotificationService(), NullLogger<TrainingWriteService>.Instance);
        var page = new ManageModel(
            new StubOptionsSnapshot<TrainingTrackerOptions>(new TrainingTrackerOptions { Enabled = true }),
            db, new TrainingTrackerReadService(db), service, new StubUserContext("editor"))
        {
            Input = new ManageModel.InputModel
            {
                TrainingTypeId = typeId,
                StartDate = new DateOnly(2024, 3, 1),
                EndDate = new DateOnly(2024, 3, 5),
                ProjectIds = projectIds.ToList()
            }
        };
        ConfigurePageContext(page);
        return page;
    }

    private static async Task<(Guid Id, ManageModel Page)> SavedAsync(ApplicationDbContext db, params int[] projectIds)
    {
        var page = CreatePage(db, AddType(db), projectIds);
        page.Input.RosterPayload = EncodeRosterPayload(new { rank = "Hav", name = "Demo One", unitName = "Demo Unit", category = 2 });
        await page.OnPostSaveAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
        var edit = CreatePage(db, Guid.Empty);
        await edit.OnGetAsync(page.TrainingId, CancellationToken.None);
        return (page.TrainingId!.Value, edit);
    }

    private static string EncodeRosterPayload(params object[] rows)
    {
        var json = JsonSerializer.Serialize(rows, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    private static void ConfigurePageContext(PageModel page)
    {
        var httpContext = new DefaultHttpContext();
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor());

        page.PageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        };

        page.TempData = new TempDataDictionary(httpContext, new DictionaryTempDataProvider());
    }

    private sealed class StubOptionsSnapshot<T> : IOptionsSnapshot<T> where T : class, new()
    {
        public StubOptionsSnapshot(T value)
        {
            Value = value;
        }

        public T Value { get; }

        public T Get(string? name) => Value;
    }

    private sealed class StubUserContext : IUserContext
    {
        public StubUserContext(string userId)
        {
            UserId = userId;
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, userId) }, "Test"));
        }

        public ClaimsPrincipal User { get; }

        public string? UserId { get; }
    }

    private sealed class DictionaryTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object?> LoadTempData(HttpContext context) => new Dictionary<string, object?>();

        public void SaveTempData(HttpContext context, IDictionary<string, object?> values)
        {
        }
    }

    private sealed class NoOpTrainingNotificationService : ITrainingNotificationService
    {
        public Task NotifyDeleteApprovedAsync(TrainingDeleteNotificationContext context, string approverUserId, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task NotifyDeleteRejectedAsync(TrainingDeleteNotificationContext context, string approverUserId, string decisionNotes, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task NotifyDeleteRequestedAsync(TrainingDeleteNotificationContext context, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
