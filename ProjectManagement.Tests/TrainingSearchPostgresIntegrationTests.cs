using System;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Tests.Infrastructure;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>
/// The training search as PostgreSQL runs it (ILIKE; the other providers use a plain comparison).
/// Creates, migrates and drops its own prism_test_training_* database on the
/// PRISM_TEST_POSTGRES_CONNECTION server.
/// </summary>
public sealed class TrainingSearchPostgresIntegrationTests
{
    [PostgresMigrationFact]
    public async Task EveryWordMeetsInOnePlace_AndWildcardsAreOrdinaryCharacters()
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("PRISM_TEST_POSTGRES_CONNECTION")!);
        var databaseName = $"prism_test_training_{Guid.NewGuid():N}"[..40];
        var maintenance = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = "postgres" }.ConnectionString;
        var target = new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = databaseName }.ConnectionString;

        await ExecuteAsync(maintenance, $"CREATE DATABASE \"{databaseName}\"");
        try
        {
            await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(target).Options);
            await db.Database.MigrateAsync();
            db.Users.Add(new ApplicationUser { Id = "seed", UserName = "seed", NormalizedUserName = "SEED" });
            var type = new TrainingType
            {
                Id = Guid.NewGuid(), Name = "Demo Course", IsActive = true, DisplayOrder = 90,
                CreatedByUserId = "seed", CreatedAtUtc = DateTimeOffset.UtcNow, RowVersion = Guid.NewGuid().ToByteArray()
            };
            db.TrainingTypes.Add(type);
            db.Trainings.AddRange(
                Training(type.Id, "Night firing, 50% done", ("Asha Demo", "12 Demo Regt", "JC-100")),
                Training(type.Id, null, ("Ravi Demo", "Demo Regt", "JC-12"), ("Asha Sample", "Sample Unit", null)));
            await db.SaveChangesAsync();

            var service = new TrainingTrackerReadService(db);
            async Task<int> Count(string text) => (await service.SearchAsync(new TrainingTrackerQuery { Search = text }, default)).Count;

            Assert.Equal(2, await Count("demo regt"));
            Assert.Equal(1, await Count("REGT 12"));   // not the other unit with a 12 in an army number
            Assert.Equal(1, await Count("demo asha")); // not one trainee's name with another's surname
            Assert.Equal(1, await Count("firing night"));
            Assert.Equal(1, await Count("50%"));
            Assert.Equal(1, await Count("%"));
            Assert.Equal(0, await Count("_"));
            Assert.Equal(2, await Count("course"));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(maintenance, $"DROP DATABASE IF EXISTS \"{databaseName}\" WITH (FORCE)");
        }
    }

    private static Areas.ProjectOfficeReports.Domain.Training Training(
        Guid typeId, string? notes, params (string Name, string Unit, string? ArmyNumber)[] people)
    {
        var training = new Areas.ProjectOfficeReports.Domain.Training
        {
            Id = Guid.NewGuid(), TrainingTypeId = typeId, StartDate = new DateOnly(2026, 5, 4), EndDate = new DateOnly(2026, 5, 6),
            Notes = notes, CreatedByUserId = "seed", CreatedAtUtc = DateTimeOffset.UtcNow, RowVersion = Guid.NewGuid().ToByteArray()
        };
        foreach (var (name, unit, armyNumber) in people)
        {
            training.Trainees.Add(new TrainingTrainee
            {
                Rank = "Hav", Name = name, UnitName = unit, ArmyNumber = armyNumber, Category = 2, RowVersion = Guid.NewGuid().ToByteArray()
            });
        }

        return training;
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
