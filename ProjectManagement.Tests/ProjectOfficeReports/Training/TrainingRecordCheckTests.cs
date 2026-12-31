using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Services.ProjectOfficeReports.Training;
using ProjectManagement.Tests.Fakes;
using Xunit;

namespace ProjectManagement.Tests.ProjectOfficeReports.Training;

/// <summary>Records to check (docs/ux/training.md): what is listed, and what correcting it changes.</summary>
public sealed class TrainingRecordCheckTests : IAsyncLifetime
{
    private static readonly CancellationToken None = CancellationToken.None;
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private readonly Guid _typeId = Guid.NewGuid();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options;
        await using var db = new ApplicationDbContext(_options);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new ApplicationUser { Id = "manager", UserName = "manager", NormalizedUserName = "MANAGER" });
        db.TrainingTypes.Add(new TrainingType
        {
            Id = _typeId, Name = "Demo Course", IsActive = true, DisplayOrder = 1,
            CreatedByUserId = "manager", CreatedAtUtc = DateTimeOffset.UtcNow, RowVersion = Guid.NewGuid().ToByteArray()
        });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task ListsRanksThatDisagree_AndLongTrainings_AndNothingElse()
    {
        var mixed = await SaveAsync(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 5), ("Nb Sub", 2), ("Hav", 2), ("Tech Lead", 1), ("Lt", 2));
        var atTheLimit = await SaveAsync(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 1).AddDays(182), ("Hav", 2));
        var tooLong = await SaveAsync(new DateOnly(2023, 1, 1), new DateOnly(2024, 1, 3), ("Hav", 2));
        await using var db = new ApplicationDbContext(_options);
        var service = new TrainingRecordCheckService(db);

        var checks = await service.GetAsync(None);

        Assert.All(checks.Ranks, x => Assert.Equal(mixed, x.TrainingId));
        Assert.Equal(
            new[] { ("Lt", TrainingCategory.Officer), ("Nb Sub", TrainingCategory.JuniorCommissionedOfficer) },
            checks.Ranks.Select(x => (x.Rank, x.ByRank)).OrderBy(x => x.Rank));
        var length = Assert.Single(checks.Lengths);
        Assert.Equal((tooLong, 368), (length.TrainingId, length.Days));
        Assert.NotEqual(atTheLimit, length.TrainingId);
        Assert.Equal(3, await service.CountAsync(None));
    }

    [Fact]
    public async Task Correcting_ChangesOnlyTheChosenPeople_AndRecountsTheirTraining()
    {
        var id = await SaveAsync(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 5), ("Nb Sub", 2), ("Sub", 2), ("Hav", 2), ("Capt", 0));
        var other = await SaveAsync(new DateOnly(2024, 2, 1), new DateOnly(2024, 2, 5), ("Ris", 2));
        await SaveAsync(new DateOnly(2024, 3, 1), new DateOnly(2024, 3, 5), ("Lt", 2));
        await using var db = new ApplicationDbContext(_options);
        var before = await db.Trainings.AsNoTracking().SingleAsync(x => x.Id == id);
        var chosen = await db.TrainingTrainees.AsNoTracking().Where(x => x.Rank == "Nb Sub" || x.Rank == "Hav").ToDictionaryAsync(x => x.Id, _ => TrainingCategory.JuniorCommissionedOfficer);
        // Shown as a JCO, but the rank has been changed to an officer's since: left alone.
        chosen.Add(await db.TrainingTrainees.Where(x => x.Rank == "Lt").Select(x => x.Id).SingleAsync(), TrainingCategory.JuniorCommissionedOfficer);

        var changed = await Writer(db).SetCategoriesFromRankAsync(chosen, "manager", None);
        var again = await Writer(db).SetCategoriesFromRankAsync(chosen, "manager", None);

        Assert.Equal((1, 0), (changed, again));
        await using var verify = new ApplicationDbContext(_options);
        var counters = await verify.TrainingCounters.SingleAsync(x => x.TrainingId == id);
        Assert.Equal((1, 1, 2, 4), (counters.Officers, counters.JuniorCommissionedOfficers, counters.OtherRanks, counters.Total));
        Assert.Equal(TrainingCounterSource.Roster, counters.Source);
        Assert.NotEqual(before.RowVersion, (await verify.Trainings.SingleAsync(x => x.Id == id)).RowVersion);
        Assert.Equal((byte)2, (await verify.TrainingTrainees.SingleAsync(x => x.TrainingId == other)).Category);
        Assert.Equal(3, await new TrainingRecordCheckService(verify).CountAsync(None));
    }

    [Fact]
    public async Task Correcting_StopsWhenSomeoneChangedTheTrainingMeanwhile()
    {
        var id = await SaveAsync(new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 5), ("Nb Sub", 2));
        await using var db = new ApplicationDbContext(_options);
        _ = await db.Trainings.Include(x => x.Counters).SingleAsync(x => x.Id == id);
        var person = await db.TrainingTrainees.AsNoTracking().SingleAsync();
        await using (var elsewhere = new ApplicationDbContext(_options))
        {
            (await elsewhere.Trainings.SingleAsync()).RowVersion = Guid.NewGuid().ToByteArray();
            await elsewhere.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Writer(db).SetCategoriesFromRankAsync(new Dictionary<int, TrainingCategory> { [person.Id] = TrainingCategory.JuniorCommissionedOfficer }, "manager", None));

        await using var verify = new ApplicationDbContext(_options);
        Assert.Equal((byte)2, (await verify.TrainingTrainees.SingleAsync()).Category);
    }

    private async Task<Guid> SaveAsync(DateOnly start, DateOnly end, params (string Rank, byte Category)[] people)
    {
        await using var db = new ApplicationDbContext(_options);
        var saved = await Writer(db).SaveAsync(
            null,
            new TrainingMutationCommand(_typeId, start, end, null, null, 0, 0, 0, null, Array.Empty<int>()),
            people.Select((x, i) => new TrainingRosterRow { Rank = x.Rank, Name = $"Demo {i}", UnitName = "Demo Unit", Category = x.Category }).ToList(),
            null, "manager", None);
        Assert.True(saved.IsSuccess, saved.ErrorMessage);

        // Rows recorded before the category followed the rank.
        var index = 0;
        foreach (var trainee in await db.TrainingTrainees.Where(x => x.TrainingId == saved.TrainingId).OrderBy(x => x.Name).ToListAsync())
        {
            trainee.Category = people[index++].Category;
        }

        await db.SaveChangesAsync();
        return saved.TrainingId!.Value;
    }

    private static TrainingWriteService Writer(ApplicationDbContext db) => new(
        db, FakeClock.AtUtc(DateTimeOffset.UtcNow), new NoNotices(), NullLogger<TrainingWriteService>.Instance);

    private sealed class NoNotices : ITrainingNotificationService
    {
        public Task NotifyDeleteRequestedAsync(TrainingDeleteNotificationContext context, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task NotifyDeleteApprovedAsync(TrainingDeleteNotificationContext context, string approverUserId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task NotifyDeleteRejectedAsync(TrainingDeleteNotificationContext context, string approverUserId, string decisionNotes, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
