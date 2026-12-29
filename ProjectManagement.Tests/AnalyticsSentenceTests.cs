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

/// <summary>The sentence under the Analytics title: Insights (the three slowest stages) and Completed (the total and the yearly rate).</summary>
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
    public async Task Sentence_NamesTheThreeSlowestStages()
    {
        var page = Page((StageCodes.DEVP, 75, 12), (StageCodes.AON, 36, 30), (StageCodes.SOW, 24, 2), (StageCodes.FS, 21, 40), (StageCodes.SO, 6, 9));

        await page.OnGetAsync("insights", CancellationToken.None);

        // A figure resting on one or two projects says so.
        Assert.Equal("Development takes longest, typically 75 days. Next are Acceptance of Necessity, 36 days, and SOW Vetting, 24 days (only 2 projects).", Text(page));
        Assert.Equal(new[] { "Development", "Acceptance of Necessity", "SOW Vetting" }, page.Say.Where(part => part.Strong).Select(part => part.Text));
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
        Assert.Equal("Development takes longest, typically 75 days. Next is Acceptance of Necessity, 36 days (only 1 project).", Text(two));
    }

    [Fact]
    public async Task Sentence_WithNoFinishedStages_SaysNothingIsMeasuredYet()
    {
        var page = Page();

        await page.OnGetAsync("insights", CancellationToken.None);

        Assert.Equal("No stage has been finished yet, so there is no time to measure.", Text(page));
    }

    [Theory]
    [InlineData(158, 7, "158 projects completed, 7 of them this year. The five years to 2025 averaged 12.2 a year, up from 7.6 in the five before.")]
    [InlineData(1, 0, "1 project completed, none of them this year. The five years to 2025 averaged 12.2 a year, up from 7.6 in the five before.")]
    [InlineData(0, 0, "No projects are completed yet.")]
    public void CompletedSentence_SaysTheTotalAndTheYearlyRate(int total, int thisYear, string expected)
    {
        var vm = Completed(total, thisYear, new CompletedYearlyAverageVm(2021, 2025, 61, 12.2), new CompletedYearlyAverageVm(2016, 2020, 38, 7.6));

        Assert.Equal(expected, string.Concat(AnalyticsSentence.Completed(vm).Select(part => part.Text)));
    }

    [Fact]
    public void CompletedSentence_ComparesTheRatesAsPrinted_AndShorterHistoriesByTheirYears()
    {
        string Say(CompletedYearlyAverageVm? recent, CompletedYearlyAverageVm? previous) =>
            string.Concat(AnalyticsSentence.Completed(Completed(9, 2, recent, previous)).Select(part => part.Text));

        Assert.EndsWith(" averaged 7.6 a year, the same as the five before.", Say(new(2021, 2025, 38, 7.61), new(2016, 2020, 38, 7.58)));
        Assert.EndsWith(" averaged 2.0 a year, down from 4.0 in the two before.", Say(new(2021, 2025, 10, 2), new(2019, 2020, 8, 4)));
        Assert.EndsWith(" averaged 2.0 a year, down from 4.0 in the year before.", Say(new(2021, 2025, 10, 2), new(2020, 2020, 4, 4)));
        Assert.Equal("9 projects completed, 2 of them this year. The year 2025 had 7.", Say(new(2025, 2025, 7, 7), null));
        Assert.Equal("9 projects completed, 2 of them this year.", Say(null, null));
    }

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
            PreAonCount = 7,
            AonToSupplyOrderCount = 2,
            InDevelopmentCount = 10,
            InDevelopmentSupplyOrderValue = orders,
            DeliveredCount = 4,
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

    private static CompletedAnalyticsVm Completed(int total, int thisYear, CompletedYearlyAverageVm? recent, CompletedYearlyAverageVm? previous) => new()
    {
        ByCategory = Array.Empty<AnalyticsCategoryCountPoint>(),
        ByTechnical = Array.Empty<AnalyticsCategoryCountPoint>(),
        PerYear = Array.Empty<CompletedPerYearPoint>(),
        PerYearByParentCategory = Array.Empty<CompletedPerYearByParentCategoryPoint>(),
        YearBoard = Array.Empty<CompletedYearBoardItemVm>(),
        TotalCompletedProjects = total,
        CompletedThisYear = thisYear,
        RecentYearlyAverage = recent,
        PreviousYearlyAverage = previous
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
