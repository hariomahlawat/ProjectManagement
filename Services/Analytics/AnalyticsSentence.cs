using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ProjectManagement.Models.Analytics;
using ProjectManagement.Utilities;

namespace ProjectManagement.Services.Analytics;

/// <summary>A piece of the sentence under the Analytics title: plain, strong, or a link that opens a list on the page.</summary>
public sealed record AnalyticsSayPart(string Text, bool Strong = false, string? DrillKey = null);

/// <summary>
/// The one sentence at the top of each Analytics mode: what the mode says, in place of figure cards
/// (docs/ux/page-tops.md). Built from the mode's own figures, so it can never disagree with the page.
/// </summary>
public static class AnalyticsSentence
{
    /// <summary>The drill-down row the "past 180 days" link opens.</summary>
    public const string LongStageDrillKey = "long-stage";

    /// <param name="portfolioTotal">Every ongoing project; the figures follow the parent-category filter.</param>
    public static IReadOnlyList<AnalyticsSayPart> Ongoing(OngoingAnalyticsVm ongoing, int portfolioTotal, bool isFiltered)
    {
        var total = ongoing.TotalOngoingProjects;
        if (portfolioTotal == 0)
        {
            return Plain("No projects are ongoing.");
        }

        var parts = isFiltered
            ? new List<AnalyticsSayPart>
            {
                Strong(Number(total)),
                new($" of the {Number(portfolioTotal)} ongoing projects {(total == 1 ? "is" : "are")} in the parent categories you chose.")
            }
            : new List<AnalyticsSayPart> { Strong(Count(total, "project")), new(total == 1 ? " is ongoing." : " are ongoing.") };
        if (total == 0)
        {
            return parts;
        }

        var limit = OngoingAnalyticsVm.LongStageThresholdDays;
        var past = ongoing.ProjectsPastThreshold;
        if (past == 0)
        {
            parts.Add(new($" None has been in its current stage for more than {limit} days."));
        }
        else
        {
            parts.Add(new(" "));
            parts.Add(new(past == 1
                ? $"1 has been in its current stage for more than {limit} days"
                : $"{Number(past)} have been in their current stage for more than {limit} days", DrillKey: LongStageDrillKey));
            parts.Add(new("."));
        }

        return parts;
    }

    public static IReadOnlyList<AnalyticsSayPart> Arpp(ArppAnalyticsVm arpp)
    {
        if (!arpp.HasData)
        {
            return Plain($"No ARPP has been published for FY {arpp.FinancialYearDisplay} yet.");
        }

        var listed = arpp.ListedExcludingCancelled;
        var parts = new List<AnalyticsSayPart>
        {
            Strong(Count(listed.Count, "project")),
            new($" {(listed.Count == 1 ? "is" : "are")} listed in the FY {arpp.FinancialYearDisplay} ARPP, with IPA of "),
            Strong(IndianCurrencyFormatter.FormatCompact(listed.IpaValue)),
            new(".")
        };
        if (arpp.DelistedCount > 0)
        {
            parts.Add(new(arpp.DelistedCount == 1 ? " One more was delisted." : $" {Number(arpp.DelistedCount)} more were delisted."));
        }

        if (arpp.AsOfDate is { } asOf)
        {
            parts.Add(new($" The figures show where they stood on {asOf.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}, the end of that year."));
        }

        return parts;
    }

    public static IReadOnlyList<AnalyticsSayPart> Completed(CompletedAnalyticsVm completed)
    {
        if (completed.TotalCompletedProjects == 0)
        {
            return Plain("No projects are completed yet.");
        }

        // The figures by period stand on the chart; the sentence gives the whole and its best year.
        var parts = new List<AnalyticsSayPart> { Strong(Count(completed.TotalCompletedProjects, "project")) };
        var undated = completed.TotalCompletedProjects - completed.PerYear.Sum(point => point.Count);
        if (completed.PerYear.Count == 0)
        {
            parts.Add(new(" completed; no completion year is recorded."));
            return parts;
        }

        parts.Add(new(undated > 0 ? " completed." : $" completed since {completed.PerYear.Min(point => point.Year)}."));
        if (completed.PerYear.Count > 1)
        {
            var best = completed.PerYear.OrderByDescending(point => point.Count).ThenByDescending(point => point.Year).First();
            parts.Add(new(" The most in one year is "));
            parts.Add(Strong(Number(best.Count)));
            parts.Add(new($", in {best.Year}."));
        }

        if (undated > 0)
        {
            parts.Add(new(undated == 1 ? " One has no completion year recorded." : $" {Number(undated)} have no completion year recorded."));
        }

        return parts;
    }

    public static IReadOnlyList<AnalyticsSayPart> Coe(CoeAnalyticsVm coe)
    {
        if (coe.TotalCoeProjects == 0)
        {
            return Plain("There are no Centre of Excellence (AR/VR) projects yet.");
        }

        // How many are ongoing and completed stands on the first chart; the sentence says where they sit.
        var text = $" Centre of Excellence (AR/VR) project{(coe.TotalCoeProjects == 1 ? string.Empty : "s")}";
        if (coe.SubcategoryCount > 0)
        {
            text += $" in {(coe.SubcategoryCount == 1 ? "one sub-category" : Number(coe.SubcategoryCount) + " sub-categories")}";
            var without = coe.ProjectsWithoutSubcategoryCount;
            if (without > 0)
            {
                text += (without == 1 ? "; one project is in " : $"; {Number(without)} projects are in ")
                    + (coe.SubcategoryCount == 2 ? "neither" : "no sub-category");
            }
        }

        return new[] { Strong(Number(coe.TotalCoeProjects)), new AnalyticsSayPart(text + ".") };
    }

    /// <param name="categoryName">The chosen category, or null for every project.</param>
    public static IReadOnlyList<AnalyticsSayPart> Insights(StageTimeInsightsPanelVm insights, string? categoryName = null)
    {
        var slowest = insights.RankedHotspots.Take(1).ToList();
        var scope = categoryName is null ? string.Empty : $"In {categoryName}, ";
        if (slowest.Count == 0)
        {
            return Plain($"{(categoryName is null ? "No" : scope + "no")} stage has been finished yet, so there is no time to measure.");
        }

        // The slowest stages and their days stand on the chart; the sentence gives the measure to read them by.
        var first = slowest[0];
        if (insights.RankedHotspots.Count == 1)
        {
            return new[] { new AnalyticsSayPart(scope), Strong(first.StageName), new($" typically takes {Days(first)}.") }
                .Where(part => part.Text.Length > 0).ToList();
        }

        var sample = first.ProjectCount < 3 ? $" (only {Count(first.ProjectCount, "project")})" : string.Empty;
        return new[]
        {
            new AnalyticsSayPart(scope.Length > 0 ? scope + "a stage typically takes " : "A stage typically takes "),
            Strong(Count(StageHotspotRankVm.WholeDays(insights.PortfolioMedianDays), "day")),
            new(". "),
            Strong(first.StageName),
            new($" takes {Times(first)}{sample}.")
        };
    }

    // "more than three times as long", or the days where it is not even twice.
    private static string Times(StageHotspotRankVm stage)
    {
        var ratio = stage.RatioToPortfolioMedian;
        if (ratio < 2)
        {
            return $"longest, {Count(StageHotspotRankVm.WholeDays(stage.MedianDays), "day")}";
        }

        var whole = (int)Math.Floor(ratio);
        var times = whole switch { 2 => "twice", 3 => "three times", 4 => "four times", 5 => "five times", _ => $"{Number(whole)} times" };
        return $"{(ratio - whole >= 0.05 ? "more than " : string.Empty)}{times} as long";
    }

    private static string Days(StageHotspotRankVm stage)
    {
        var days = StageHotspotRankVm.WholeDays(stage.MedianDays);
        // A figure from one or two projects says so.
        var sample = stage.ProjectCount < 3 ? $" (only {Count(stage.ProjectCount, "project")})" : string.Empty;
        return Count(days, "day") + sample;
    }

    private static IReadOnlyList<AnalyticsSayPart> Plain(string text) => new[] { new AnalyticsSayPart(text) };

    private static AnalyticsSayPart Strong(string text) => new(text, Strong: true);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Count(int value, string noun) => $"{Number(value)} {noun}{(value == 1 ? string.Empty : "s")}";

}
