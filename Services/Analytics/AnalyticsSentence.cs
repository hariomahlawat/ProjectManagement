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

        var thisYear = completed.CompletedThisYear == 0 ? "none" : Number(completed.CompletedThisYear);
        var parts = new List<AnalyticsSayPart>
        {
            Strong(Count(completed.TotalCompletedProjects, "project")),
            new($" completed, {thisYear} of them this year.")
        };

        if (completed.RecentYearlyAverage is { } recent)
        {
            var rate = Rate(recent.PerYear);
            parts.Add(new(recent.Years == 1 ? $" The year {recent.ToYear} had " : $" The {Years(recent.Years)} years to {recent.ToYear} averaged "));
            parts.Add(Strong(recent.Years == 1 ? Number(recent.Count) : $"{rate} a year"));
            if (completed.PreviousYearlyAverage is { } previous)
            {
                // Compared as printed, so "up from 7.6" never stands beside another 7.6.
                var before = Rate(previous.PerYear);
                var word = rate == before ? "the same as" : recent.PerYear > previous.PerYear ? $"up from {before} in" : $"down from {before} in";
                parts.Add(new($", {word} the {(previous.Years == 1 ? "year" : Years(previous.Years))} before"));
            }

            parts.Add(new("."));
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
        var slowest = insights.RankedHotspots.Take(3).ToList();
        var scope = categoryName is null ? string.Empty : $"In {categoryName}, ";
        if (slowest.Count == 0)
        {
            return Plain($"{(categoryName is null ? "No" : scope + "no")} stage has been finished yet, so there is no time to measure.");
        }

        var parts = new List<AnalyticsSayPart>();
        if (scope.Length > 0)
        {
            parts.Add(new(scope));
        }

        parts.Add(Strong(slowest[0].StageName));
        parts.Add(new(insights.RankedHotspots.Count == 1 ? $" typically takes {Days(slowest[0])}." : $" takes longest, typically {Days(slowest[0])}."));
        if (slowest.Count > 1)
        {
            parts.Add(new(slowest.Count == 2 ? " Next is " : " Next are "));
            parts.Add(Strong(slowest[1].StageName));
            parts.Add(new($", {Days(slowest[1])}"));
            if (slowest.Count > 2)
            {
                parts.Add(new(", and "));
                parts.Add(Strong(slowest[2].StageName));
                parts.Add(new($", {Days(slowest[2])}"));
            }

            parts.Add(new("."));
        }

        return parts;
    }

    private static string Days(StageHotspotRankVm stage)
    {
        var days = (int)Math.Round(stage.MedianDays);
        // A figure from one or two projects says so.
        var sample = stage.ProjectCount < 3 ? $" (only {Count(stage.ProjectCount, "project")})" : string.Empty;
        return Count(days, "day") + sample;
    }

    private static IReadOnlyList<AnalyticsSayPart> Plain(string text) => new[] { new AnalyticsSayPart(text) };

    private static AnalyticsSayPart Strong(string text) => new(text, Strong: true);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Count(int value, string noun) => $"{Number(value)} {noun}{(value == 1 ? string.Empty : "s")}";

    private static string Rate(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Years(int years) => years switch { 2 => "two", 3 => "three", 4 => "four", 5 => "five", _ => Number(years) };
}
