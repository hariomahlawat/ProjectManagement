using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models.Analytics;
using ProjectManagement.Models.Stages;
using ProjectManagement.Pages.Analytics;
using ProjectManagement.Services.Analytics;
using ProjectManagement.Services.Projects;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>The sentence under the Analytics title: Insights (the typical stage and the slowest) and Completed (the total and the best year).</summary>
public sealed class AnalyticsSentenceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ApplicationDbContext _db;

    public AnalyticsSentenceTests()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
        _db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    private IndexModel Page(params (string Code, double MedianDays, int Projects)[] stages) =>
        new(_db, new StubInsights(stages), new PortfolioAnalyticsService(_db, new WorkflowStageMetadataProvider()));

    private static string Text(IndexModel page) => string.Concat(page.Say.Select(part => part.Text));

    [Fact]
    public async Task Sentence_GivesTheTypicalStageAndTheSlowest()
    {
        var page = Page((StageCodes.DEVP, 75, 12), (StageCodes.AON, 36, 30), (StageCodes.SOW, 24, 2), (StageCodes.FS, 21, 40), (StageCodes.SO, 6, 9));

        await page.OnGetAsync("insights", CancellationToken.None);

        Assert.Equal("A stage typically takes 24 days. Development takes more than three times as long.", Text(page));
        Assert.Equal(new[] { "24 days", "Development" }, page.Say.Where(part => part.Strong).Select(part => part.Text));
        Assert.Equal(24, page.Insights!.PortfolioMedianDays); // the dashed line on the chart
    }

    [Fact]
    public async Task Sentence_WithOneOrTwoStages_SaysNoMoreThanItHas()
    {
        var one = Page((StageCodes.DEVP, 1, 12));
        await one.OnGetAsync("insights", CancellationToken.None);
        Assert.Equal("Development typically takes 1 day.", Text(one));

        var two = Page((StageCodes.DEVP, 75, 12), (StageCodes.AON, 36, 1));
        await two.OnGetAsync("insights", CancellationToken.None);
        Assert.Equal("A stage typically takes 56 days. Development takes longest, 75 days.", Text(two));

        // Exactly twice, and a figure resting on one or two projects says so.
        var few = Page((StageCodes.DEVP, 40, 2), (StageCodes.AON, 20, 9), (StageCodes.FS, 20, 9));
        await few.OnGetAsync("insights", CancellationToken.None);
        Assert.Equal("A stage typically takes 20 days. Development takes twice as long (only 2 projects).", Text(few));
    }

    [Fact]
    public async Task Sentence_WithNoFinishedStages_SaysNothingIsMeasuredYet()
    {
        var page = Page();

        await page.OnGetAsync("insights", CancellationToken.None);

        Assert.Equal("No stage has been finished yet, so there is no time to measure.", Text(page));
    }

    [Fact]
    public void CompletedSentence_SaysTheTotalAndTheBestYear()
    {
        string Say(int total, params (int Year, int Count)[] years) => string.Concat(AnalyticsSentence.Completed(Completed(total, years)).Select(part => part.Text));

        Assert.Equal("41 projects completed since 1992. The most in one year is 27, in 2021.", Say(41, (1992, 7), (2021, 27), (2026, 7)));
        Assert.Equal("10 projects completed since 2020. The most in one year is 5, in 2024.", Say(10, (2020, 5), (2024, 5))); // a tie names the latest
        Assert.Equal("1 project completed since 2026.", Say(1, (2026, 1)));
        Assert.Equal("12 projects completed. The most in one year is 6, in 2025. 2 have no completion year recorded.", Say(12, (2024, 4), (2025, 6)));
        Assert.Equal("3 projects completed; no completion year is recorded.", Say(3));
        Assert.Equal("No projects are completed yet.", Say(0));
    }

    [Fact]
    public void CompletedSteps_StandOverTheirYears_AndAddUpToTheTotal()
    {
        var years = new[] { (1992, 1), (2015, 2), (2016, 3), (2020, 5), (2021, 27), (2025, 4), (2026, 7) };
        var steps = AnalyticsSteps.Completed(Completed(49, years));

        Assert.Equal(new[] { "Before 2016", "2016 to 2020", "2021 to 2025", "2026" }, steps.Select(step => step.Name));
        Assert.Equal(new[] { 3, 8, 31, 7 }, steps.Select(step => step.Count));
        Assert.Equal(new[] { "since 1992", "1.6 a year", "6.2 a year", "so far" }, steps.Select(step => step.Hint));
        // Every year has its place on the axis, latest first, also one without a completion.
        Assert.Equal(Enumerable.Range(1992, 35).Reverse().Select(year => year.ToString()), steps.Reverse().SelectMany(step => step.StageCodes));

        // The current year keeps its step before its first completion; an empty band has none.
        var quiet = AnalyticsSteps.Completed(Completed(3, (2022, 3)));
        Assert.Equal(new[] { "2021 to 2025", "2026" }, quiet.Select(step => step.Name));
        Assert.Equal(new[] { "2025", "2024", "2023", "2022" }, quiet[0].StageCodes);
        Assert.Equal(new[] { "2026" }, quiet[^1].StageCodes);
        Assert.Empty(AnalyticsSteps.Completed(Completed(0)));
    }

    [Theory]
    [InlineData(4.5, 5)]
    [InlineData(4.4, 4)]
    [InlineData(21, 21)]
    public void StageDays_RoundAsTheChartDoes(double days, int expected) => Assert.Equal(expected, StageHotspotRankVm.WholeDays(days));

    [Theory]
    [InlineData(49, 49, false, 41, "49 projects are ongoing. 41 have been in their current stage for more than 180 days.")]
    [InlineData(1, 1, false, 1, "1 project is ongoing. 1 has been in its current stage for more than 180 days.")]
    [InlineData(15, 49, true, 0, "15 of the 49 ongoing projects are in the parent categories you chose. None has been in its current stage for more than 180 days.")]
    [InlineData(0, 49, true, 0, "0 of the 49 ongoing projects are in the parent categories you chose.")]
    [InlineData(0, 0, false, 0, "No projects are ongoing.")]
    public void OngoingSentence_LeadsWithTheProjectsWaitingLongest(int total, int portfolio, bool filtered, int past, string expected)
    {
        var parts = AnalyticsSentence.Ongoing(new OngoingAnalyticsVm { TotalOngoingProjects = total, ProjectsPastThreshold = past }, portfolio, filtered);

        Assert.Equal(expected, string.Concat(parts.Select(part => part.Text)));
        // The part that needs action is a link; without such projects there is none.
        Assert.Equal(past > 0 ? 1 : 0, parts.Count(part => part.DrillKey == AnalyticsSentence.LongStageDrillKey));
    }

    private static ArppAnalyticsVm Arpp(DateOnly? asOf = null, int delisted = 1, decimal orders = 2_66_00_000m)
    {
        var board = new[] { ("COMPLETED", 4), ("AON", 7), ("SO", 2), ("DEVP", 10), ("NOT_KNOWN", 1) };
        return new ArppAnalyticsVm
        {
            FinancialYearDisplay = "2026-27",
            ListedCount = board.Sum(item => item.Item2) + 1, // one cancelled
            ListedExcludingCancelled = new ArppListingVm(board.Sum(item => item.Item2), 196_65_00_000m, 0, 0, 0),
            CancelledCount = 1,
            DelistedCount = delisted,
            AsOfDate = asOf,
            InDevelopmentSupplyOrderValue = orders,
            StandingBoard = board.Select(item => new AnalyticsBoardGroupVm(item.Item1, item.Item1, item.Item2, Array.Empty<AnalyticsBoardProjectVm>())).ToList(),
            StandingCategories = board.ToDictionary(
                item => item.Item1,
                item => (IReadOnlyList<ArppStandingCategoryVm>)new[] { new ArppStandingCategoryVm("CoE", item.Item2, Array.Empty<AnalyticsBoardProjectVm>()) })
        };
    }

    [Fact]
    public void ArppSentence_SaysTheListAndItsValue_AndThePastDate()
    {
        string Say(ArppAnalyticsVm arpp) => string.Concat(AnalyticsSentence.Arpp(arpp).Select(part => part.Text));

        Assert.Equal("24 projects are listed in the FY 2026-27 ARPP, with IPA of ₹196.65 Cr. One more was delisted.", Say(Arpp()));
        Assert.EndsWith("Cr. 2 more were delisted. The figures show where they stood on 31 March 2027, the end of that year.", Say(Arpp(new DateOnly(2027, 3, 31), delisted: 2)));
        Assert.EndsWith("with IPA of ₹196.65 Cr.", Say(Arpp(delisted: 0)));
        Assert.Equal("No ARPP has been published for FY 2027-28 yet.", Say(new ArppAnalyticsVm { FinancialYearDisplay = "2027-28" }));
    }

    [Fact]
    public void ArppSteps_StandOverTheStagesTheirProjectsAreIn()
    {
        var steps = AnalyticsSteps.Arpp(Arpp());

        Assert.Equal(new[] { 7, 2, 10, 4 }, steps.Select(step => step.Count));
        // At the Supply Order stage the order is not yet placed.
        Assert.Contains(StageCodes.SO, steps[1].StageCodes);
        Assert.Equal(new[] { StageCodes.DEVP }, steps[2].StageCodes);
        Assert.Equal(new[] { "COMPLETED" }, steps[3].StageCodes);
        // Every workflow stage is under a step or counted in Completed.
        Assert.Equal(StageCodes.All, steps.Take(3).SelectMany(step => step.StageCodes).Concat(AnalyticsSteps.ArppFoldedStageCodes));
        Assert.Equal("orders ₹2.66 Cr", steps[2].Hint);
        Assert.Equal("value not recorded", steps[3].Hint);
        Assert.Equal("none", AnalyticsSteps.Arpp(new ArppAnalyticsVm())[2].Hint);
    }

    [Fact]
    public void ArppSeries_CountsEveryShownProjectOnce_CompletedFirst()
    {
        var arpp = Arpp();
        var series = AnalyticsSteps.ArppSeries(arpp);

        Assert.Equal(arpp.ListedExcludingCancelled.Count, series.Sum(point => point.Count));
        Assert.Equal(new[] { "COMPLETED", "AON", "SO", "DEVP", "NOT_KNOWN" }, series.Select(point => point.StageCode));
    }

    private static CompletedAnalyticsVm Completed(int total, params (int Year, int Count)[] years) => new()
    {
        ByCategory = Array.Empty<AnalyticsCategoryCountPoint>(),
        ByTechnical = Array.Empty<AnalyticsCategoryCountPoint>(),
        PerYear = years.Select(year => new CompletedPerYearPoint(year.Year, year.Count)).ToList(),
        PerYearByParentCategory = Array.Empty<CompletedPerYearByParentCategoryPoint>(),
        YearBoard = Array.Empty<CompletedYearBoardItemVm>(),
        YearBands = PortfolioAnalyticsService.BuildYearBands(
            years.Select(year => new CompletedYearBoardItemVm(year.Year, year.Count, Array.Empty<CompletedYearBoardCategoryVm>())).ToList(), currentYear: 2026),
        TotalCompletedProjects = total
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class StubInsights : IProjectAnalyticsService
    {
        private readonly IReadOnlyList<StageHotspotPointVm> _points;

        public StubInsights((string Code, double MedianDays, int Projects)[] stages)
        {
            _points = stages
                .Select((stage, index) => new StageHotspotPointVm
                {
                    StageKey = stage.Code,
                    StageName = StageCodes.DisplayNameOf(stage.Code),
                    StageOrder = index,
                    MedianDays = stage.MedianDays,
                    AverageDays = stage.MedianDays,
                    ProjectCount = stage.Projects
                })
                .ToList();
        }

        public Task<StageTimeInsightsVm> GetStageTimeInsightsAsync(int? categoryId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StageTimeInsightsVm { StageHotspots = _points, SelectedCategoryId = categoryId });

        public Task<CategoryShareResult> GetCategoryShareAsync(ProjectLifecycleFilter lifecycle, int? categoryId = null, int? technicalCategoryId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CategoryShareResult(Array.Empty<CategoryShareSlice>(), 0));

        public Task<StageDistributionResult> GetStageDistributionAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StageDistributionResult(Array.Empty<StageDistributionItem>(), lifecycle));

        public Task<SlipBucketResult> GetSlipBucketsAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SlipBucketResult(Array.Empty<SlipBucketItem>()));

        public Task<IReadOnlyCollection<int>> GetProjectIdsForSlipBucketAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, string bucketKey, CancellationToken cancellationToken = default, IReadOnlyCollection<int>? expandedCategoryIds = null) =>
            Task.FromResult<IReadOnlyCollection<int>>(Array.Empty<int>());

        public Task<TopOverdueProjectsResult> GetTopOverdueProjectsAsync(ProjectLifecycleFilter lifecycle, int? categoryId, int? technicalCategoryId, int take, CancellationToken cancellationToken = default) =>
            Task.FromResult(new TopOverdueProjectsResult(Array.Empty<TopOverdueProject>()));
    }
}
