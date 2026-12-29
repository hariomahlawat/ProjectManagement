using System.Collections.Generic;
using System.Linq;
using ProjectManagement.Models.Analytics;
using ProjectManagement.Models.Stages;
using ProjectManagement.Utilities;

namespace ProjectManagement.Services.Analytics;

/// <summary>The steps above the Ongoing and ARPP stage charts. The stages of each come from <see cref="StagePhases"/>.</summary>
public static class AnalyticsSteps
{
    /// <summary>The ARPP chart's bars, and drill-down rows, that are not workflow stages.</summary>
    public const string CompletedKey = "COMPLETED";
    public const string NotKnownKey = "NOT_KNOWN";

    public static IReadOnlyList<AnalyticsStepVm> Ongoing(OngoingAnalyticsVm ongoing) => ongoing.Phases
        .Select(phase =>
        {
            var past = phase.PastThresholdCount == 0 ? "none" : phase.PastThresholdCount.ToString();
            return new AnalyticsStepVm(
                phase.Key,
                phase.Name,
                phase.Count,
                $"{past} past {OngoingAnalyticsVm.LongStageThresholdDays} days",
                $"{past} past {OngoingAnalyticsVm.LongStageThresholdDays} d",
                phase.StageCodes);
        })
        .ToList();

    /// <summary>The stages with no bar of their own in the ARPP chart: their projects are in Completed.</summary>
    public static IReadOnlyList<string> ArppFoldedStageCodes { get; } = StagePhases.Describe(StagePhase.PostDevelopment).StageCodes;

    /// <summary>
    /// Where the year's projects stand. Being at the Supply Order stage is not yet an order, so that stage belongs
    /// to "AoN to supply order"; every stage after Development counts as completed (owner, 29 Dec 2026).
    /// </summary>
    public static IReadOnlyList<AnalyticsStepVm> Arpp(ArppAnalyticsVm arpp)
    {
        IReadOnlyList<string> Stages(params StagePhase[] phases) =>
            phases.SelectMany(phase => StagePhases.Describe(phase).StageCodes).ToList();
        string? Money(decimal value) => value > 0 ? IndianCurrencyFormatter.FormatCompact(value) : null;
        var placed = Money(arpp.InDevelopmentSupplyOrderValue);
        var done = Money(arpp.DeliveredSupplyOrderValue);

        static string NoValue(int count) => count == 0 ? "none" : "value not recorded";

        return new[]
        {
            new AnalyticsStepVm("pre-aon", "Before AoN", arpp.PreAonCount, "AoN not yet completed", "AoN not completed", Stages(StagePhase.PreAon)),
            new AnalyticsStepVm("aon-to-so", "AoN to supply order", arpp.AonToSupplyOrderCount, "order not yet placed", "not yet placed", Stages(StagePhase.Procurement)),
            new AnalyticsStepVm("development", "Development", arpp.InDevelopmentCount,
                placed is null ? NoValue(arpp.InDevelopmentCount) : $"orders {placed}", placed ?? NoValue(arpp.InDevelopmentCount), Stages(StagePhase.Development)),
            new AnalyticsStepVm("completed", "Completed", arpp.DeliveredCount,
                done is null ? NoValue(arpp.DeliveredCount) : $"orders {done}", done ?? NoValue(arpp.DeliveredCount), new[] { CompletedKey })
        };
    }

    /// <summary>The ARPP chart: completed, the earlier stages, then those the records cannot place. Same rows as the standing board.</summary>
    public static IReadOnlyList<OngoingStageByParentCategoryPoint> ArppSeries(ArppAnalyticsVm arpp) => arpp.StandingBoard
        .OrderBy(group => group.Key switch { CompletedKey => 0, NotKnownKey => 2, _ => 1 })
        .SelectMany(group => arpp.StandingCategories.TryGetValue(group.Key, out var categories)
            ? categories.Select(category => new OngoingStageByParentCategoryPoint(group.Key, group.Name, category.Name, category.Count))
            : Enumerable.Empty<OngoingStageByParentCategoryPoint>())
        .ToList();
}
