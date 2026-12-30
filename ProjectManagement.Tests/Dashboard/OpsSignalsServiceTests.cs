using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Areas.ProjectOfficeReports.Proliferation.ViewModels;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Services.Dashboard;
using ProjectManagement.Utilities.PartialDates;
using Xunit;

namespace ProjectManagement.Tests.Dashboard;

public sealed class OpsSignalsServiceTests
{
    private static readonly DateOnly From = new(2025, 11, 1);
    private static readonly DateOnly To = new(2026, 10, 23);

    [Fact]
    public async Task Tiles_SayTheirTotalsAreAllTime_AndWhatTheChangeCompares()
    {
        await using var db = NewDb();

        var signals = await NewService(db).GetAsync(From, To, "hod", CancellationToken.None);

        Assert.All(signals.Tiles, tile =>
        {
            Assert.Equal("All time", tile.Caption);
            Assert.Equal("Aug–Oct 2026 compared with May–Jul 2026", tile.DeltaPeriods);
        });
        // No activity at all: the worded label says the period itself, so no "vs previous 3 months".
        Assert.All(signals.Tiles.Where(tile => tile.Key != "ipr"), tile =>
        {
            Assert.Equal("None in the last 6 months", tile.DeltaLabel);
            Assert.Null(tile.DeltaBasis);
        });
        Assert.Equal("No filings in the last 6 months", signals.Tiles.Single(tile => tile.Key == "ipr").DeltaLabel);
        Assert.Equal("Nov 2025", signals.Tiles[0].SparklineLabels![0]);
    }

    [Fact]
    public async Task Proliferation_CountsApprovedUnits_NeverEntries()
    {
        await using var db = NewDb();
        db.Projects.AddRange(
            new Project { Id = 1, Name = "Simulator", CreatedByUserId = "seed", RowVersion = new byte[] { 1 } },
            new Project { Id = 2, Name = "Deleted simulator", CreatedByUserId = "seed", IsDeleted = true, RowVersion = new byte[] { 1 } });
        db.ProliferationGranularEntries.AddRange(
            Entry(new DateOnly(2026, 9, 10), 5, ApprovalStatus.Approved),
            Entry(new DateOnly(2026, 9, 12), 9, ApprovalStatus.Pending),
            Entry(new DateOnly(2026, 10, 2), 4, ApprovalStatus.Rejected),
            // Approved, but its project is deleted: it no longer counts anywhere.
            Entry(new DateOnly(2026, 9, 20), 7, ApprovalStatus.Approved, projectId: 2));
        await db.SaveChangesAsync();

        // The summary has no approved totals: the headline is 0 units, not 3 entries.
        var signals = await NewService(db).GetAsync(From, To, "hod", CancellationToken.None);
        var proliferation = signals.Tiles.Single(tile => tile.Key == "proliferation");

        Assert.Equal(0, proliferation.Value);
        Assert.Equal(5, proliferation.Sparkline!.Sum());
        // Units in Aug–Oct against none in May–Jul.
        Assert.Equal("New in the last 3 months", proliferation.DeltaLabel);
        Assert.Null(proliferation.DeltaBasis);
    }

    [Fact]
    public async Task TotCompletedInAYearOnly_CountsInTheTotal_NotInAMonth()
    {
        await using var db = NewDb();
        Project Done(int id, DateOnly on, PartialDatePrecision precision) => new()
        {
            Id = id, Name = $"Project {id}", CreatedByUserId = "seed", RowVersion = new byte[] { 1 },
            LifecycleStatus = ProjectLifecycleStatus.Completed,
            Tot = new ProjectTot { ProjectId = id, Status = ProjectTotStatus.Completed, CompletedOn = on, CompletionDatePrecision = precision }
        };
        db.Projects.AddRange(
            Done(1, new DateOnly(2025, 12, 31), PartialDatePrecision.Year),
            Done(2, new DateOnly(2025, 12, 31), PartialDatePrecision.Month),
            Done(3, new DateOnly(2026, 3, 4), PartialDatePrecision.Day));
        await db.SaveChangesAsync();

        var tot = (await NewService(db).GetAsync(From, To, "hod", CancellationToken.None)).Tiles.Single(tile => tile.Key == "tot");

        Assert.Equal(3, tot.Value);
        Assert.Equal(2, tot.Sparkline!.Sum());
    }

    private static ProliferationGranular Entry(DateOnly on, int quantity, ApprovalStatus status, int projectId = 1) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = projectId,
        Source = ProliferationSource.Sdd,
        UnitName = "Unit",
        ProliferationDate = on,
        Quantity = quantity,
        ApprovalStatus = status,
        SubmittedByUserId = "po",
        CreatedOnUtc = DateTime.UtcNow,
        LastUpdatedOnUtc = DateTime.UtcNow,
        RowVersion = new byte[] { 1 }
    };

    private static ApplicationDbContext NewDb()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);

    private static OpsSignalsService NewService(ApplicationDbContext db)
        => new(db, NullLogger<OpsSignalsService>.Instance, new MemoryCache(new MemoryCacheOptions()), new EmptySummary());

    private sealed class EmptySummary : IProliferationSummaryReadService
    {
        public Task<ProliferationSummaryViewModel> GetSummaryAsync(CancellationToken cancellationToken)
            => Task.FromResult(ProliferationSummaryViewModel.Empty);

        public Task<ProliferationOperationalSnapshot> GetOperationalSnapshotAsync(int recentProliferationLimit, int recentActivityLimit, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }
}
