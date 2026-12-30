using System;
using System.Collections.Generic;
using System.Linq;
using ProjectManagement.Models.Analytics;
using ProjectManagement.Models.Stages;
using ProjectManagement.Utilities;

namespace ProjectManagement.Services.Analytics;

/// <summary>The steps above the Ongoing, CoE and ARPP stage charts. The stages of each come from <see cref="StagePhases"/>.</summary>
public static class AnalyticsSteps
{
    /// <summary>The ARPP chart's bars, and drill-down rows, that are not workflow stages.</summary>
    public const string CompletedKey = "COMPLETED";
    public const string UnassignedKey = "UNASSIGNED";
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
                phase.StageCodes,
                // A project with no stage at all counts as Pre-AoN but has its own row and bar.
                phase.Key == StagePhases.Describe(StagePhase.PreAon).Key ? UnassignedKey : null);
        })
        .ToList();

    /// <summary>Where the ongoing CoE projects stand, counted from the rows each step opens.</summary>
    public static IReadOnlyList<AnalyticsStepVm> Coe(CoeAnalyticsVm coe)
    {
        AnalyticsStepVm Step(StagePhase phase, string name, string? alsoOpens = null)
        {
            var definition = StagePhases.Describe(phase);
            var count = coe.StageBoard.Where(group => StagePhases.Of(group.Key == UnassignedKey ? null : group.Key) == phase).Sum(group => group.Count);
            return new AnalyticsStepVm(definition.Key, name, count, definition.Span, definition.Span, definition.StageCodes, alsoOpens);
        }

        return new[]
        {
            // A project with no stage at all counts here but has its own row and bar.
            Step(StagePhase.PreAon, "Before AoN", UnassignedKey),
            Step(StagePhase.Procurement, "AoN to supply order"),
            Step(StagePhase.Development, "Development"),
            Step(StagePhase.PostDevelopment, "After development")
        };
    }

    /// <summary>The stages with no bar of their own in the ARPP chart: their projects are in Completed.</summary>
    public static IReadOnlyList<string> ArppFoldedStageCodes { get; } = StagePhases.Describe(StagePhase.PostDevelopment).StageCodes;

    /// <summary>
    /// Where the year's projects stand. Being at the Supply Order stage is not yet an order, so that stage belongs
    /// to "AoN to supply order"; every stage after Development counts as completed (owner, 29 Dec 2026).
    /// </summary>
    public static IReadOnlyList<AnalyticsStepVm> Arpp(ArppAnalyticsVm arpp)
    {
        // Counted from the rows the step opens, so a step, its bars and its list always say the same.
        int At(IReadOnlyList<string> keys) => arpp.StandingBoard
            .Where(group => keys.Contains(group.Key, StringComparer.OrdinalIgnoreCase))
            .Sum(group => group.Count);
        AnalyticsStepVm Stages(string key, string name, StagePhase phase)
        {
            var definition = StagePhases.Describe(phase);
            return new AnalyticsStepVm(key, name, At(definition.StageCodes), definition.Span, definition.Span, definition.StageCodes);
        }
        AnalyticsStepVm WithOrders(AnalyticsStepVm step, decimal value)
        {
            var orders = value > 0 ? IndianCurrencyFormatter.FormatCompact(value) : null;
            var without = step.Count == 0 ? "none" : "value not recorded";
            return step with { Hint = orders is null ? without : $"orders {orders}", ShortHint = orders ?? without };
        }
        var completed = new[] { CompletedKey };

        return new[]
        {
            Stages("pre-aon", "Before AoN", StagePhase.PreAon),
            Stages("aon-to-so", "AoN to supply order", StagePhase.Procurement),
            WithOrders(Stages("development", "Development", StagePhase.Development), arpp.InDevelopmentSupplyOrderValue),
            WithOrders(new AnalyticsStepVm("completed", "Completed", At(completed), "", "", completed), arpp.CompletedSupplyOrderValue)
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
