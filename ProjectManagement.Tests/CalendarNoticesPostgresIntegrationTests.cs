using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using ProjectManagement.Services.Calendar;
using ProjectManagement.Tests.Fakes;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>
/// Taking back a waiting notice is a set-based delete inside the change's transaction, which the
/// in-memory provider does not run. The test creates, migrates and drops its own database on the
/// PRISM_TEST_POSTGRES_CONNECTION server.
/// </summary>
public sealed class CalendarNoticesPostgresIntegrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 4, 0, 0, TimeSpan.Zero);

    [PostgresMigrationFact]
    public async Task AMoveIsQueuedOnceTakenBackByUndoAndRollsBackWithItsChange()
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var name = $"prism_test_notices_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = name }.ConnectionString).Options;
        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{name}\"");
        try
        {
            var id = Guid.NewGuid();
            var start = Now.AddDays(1);
            await using (var setup = new ApplicationDbContext(options))
            {
                await setup.Database.MigrateAsync();
                setup.Users.Add(new ApplicationUser { Id = "reader", UserName = "reader" });
                setup.Users.Add(new ApplicationUser { Id = "second", UserName = "second" });
                setup.Events.Add(new Event { Id = id, Title = "Visit", Category = EventCategory.Visit, StartUtc = start, EndUtc = start.AddHours(1), CreatedAt = Now.AddDays(-5), UpdatedAt = Now.AddDays(-5) });
                await setup.SaveChangesAsync();
            }

            await MoveAsync(options, id, start.AddHours(2), commit: false);
            Assert.Empty(await WaitingAsync(options));

            await MoveAsync(options, id, start.AddHours(2));
            Assert.Equal(2, (await WaitingAsync(options)).Count);
            await MoveAsync(options, id, start);
            Assert.Empty(await WaitingAsync(options));

            // One row is being delivered when the event is moved back: that one stays, the other
            // is replaced, and both people hear of the time it has now.
            await MoveAsync(options, id, start.AddHours(2));
            await using (var db = new ApplicationDbContext(options))
            {
                await db.NotificationDispatches.Where(row => row.RecipientUserId == "reader")
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.LockToken, "claimed"));
            }

            await MoveAsync(options, id, start);
            var rows = await WaitingAsync(options);
            Assert.Equal(3, rows.Count);
            Assert.Equal(2, rows.Count(summary => summary == "Now Tue 29 Dec, 09:30–10:30 (was 11:30)."));

            // Delivery picks up the notice while the event is being moved back: people will read of
            // the old move, so the correction must follow.
            await using (var clean = new ApplicationDbContext(options)) await clean.NotificationDispatches.ExecuteDeleteAsync();
            await MoveAsync(options, id, start.AddHours(2));
            await using (var delivery = new ApplicationDbContext(options))
            {
                await using var claim = await delivery.Database.BeginTransactionAsync();
                await delivery.NotificationDispatches.ExecuteUpdateAsync(set => set.SetProperty(row => row.LockToken, "claimed"));
                var movedBack = MoveAsync(options, id, start);
                await Task.Delay(1500);
                Assert.False(movedBack.IsCompleted); // It waits for the claim.
                await claim.CommitAsync();
                await movedBack;
            }

            Assert.Equal(2, (await WaitingAsync(options)).Count(summary => summary == "Now Tue 29 Dec, 09:30–10:30 (was 11:30)."));

            await using (var db = new ApplicationDbContext(options))
            {
                var morning = await CalendarNoticesTests.Notices(db, FakeClock.AtUtc(Now)).QueueMorningAsync();
                Assert.Equal((true, 0), morning); // It has had a notice of its own since eight.
            }
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    private static async Task MoveAsync(DbContextOptions<ApplicationDbContext> options, Guid id, DateTimeOffset start, bool commit = true)
    {
        await using var db = new ApplicationDbContext(options);
        await using var transaction = await RelationalTransactionScope.CreateAsync(db.Database);
        var ev = await db.Events.SingleAsync(item => item.Id == id);
        var before = CalendarNotices.Copy(ev);
        ev.StartUtc = start;
        ev.EndUtc = start.AddHours(1);
        await db.SaveChangesAsync();
        await CalendarNoticesTests.Notices(db, FakeClock.AtUtc(Now)).QueueChangeAsync(before, ev, "editor");
        if (commit) await transaction.CommitAsync();
        else await transaction.RollbackAsync();
    }

    private static async Task<List<string?>> WaitingAsync(DbContextOptions<ApplicationDbContext> options)
    {
        await using var db = new ApplicationDbContext(options);
        return await db.NotificationDispatches.Select(row => row.Summary).ToListAsync();
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
