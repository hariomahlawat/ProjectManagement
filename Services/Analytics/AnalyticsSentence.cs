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

        var cancelled = coe.TotalCoeProjects - coe.OngoingCount - coe.CompletedCount;
        var rest = $"{Number(coe.CompletedCount)} {(coe.CompletedCount == 1 ? "is" : "are")} completed";
        if (cancelled > 0)
        {
            rest += $" and {Number(cancelled)} {(cancelled == 1 ? "is" : "are")} cancelled";
        }

        return new[]
        {
            Strong(Number(coe.OngoingCount)),
            new AnalyticsSayPart($" of the {Number(coe.TotalCoeProjects)} Centre of Excellence (AR/VR) projects {(coe.OngoingCount == 1 ? "is" : "are")} ongoing{(cancelled > 0 ? "," : " and")} {rest}.")
        };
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
