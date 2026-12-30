using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ProjectManagement.Models;

namespace ProjectManagement.Areas.ProjectOfficeReports.Application;

/// <summary>
/// The ToT page's opening sentence, the completions per year for its chart, and the short texts
/// of its list. Counts come from <see cref="ProjectTotRegisterFactsBuilder"/>.
/// </summary>
public static class ProjectTotOverview
{
    /// <summary>
    /// "Of the 6 projects completed since 2024 that need it, 3 have completed Transfer of
    /// Technology." Only recently completed projects: they are the ones to follow.
    /// </summary>
    public static string Narrative(ProjectTotPosition position, int sinceYear)
    {
        ArgumentNullException.ThrowIfNull(position);

        var since = $"completed since {sinceYear.ToString(CultureInfo.InvariantCulture)}";
        var need = position.Recent.ToString(CultureInfo.InvariantCulture);
        var done = position.RecentCompleted.ToString(CultureInfo.InvariantCulture);
        return (position.Recent, position.RecentCompleted) switch
        {
            (0, _) => $"No project {since} needs Transfer of Technology yet.",
            (1, 0) => $"The one project {since} that needs Transfer of Technology has not completed it.",
            (1, _) => $"The one project {since} that needs Transfer of Technology has completed it.",
            (_, 0) => $"None of the {need} projects {since} that need Transfer of Technology has completed it.",
            var (all, finished) when all == finished => $"All {need} projects {since} that need Transfer of Technology have completed it.",
            (_, 1) => $"Of the {need} projects {since} that need it, 1 has completed Transfer of Technology.",
            _ => $"Of the {need} projects {since} that need it, {done} have completed Transfer of Technology."
        };
    }

    /// <summary>
    /// One point per year from the first to the last ToT completion, so a year with no
    /// completions shows as zero instead of being left off the axis.
    /// </summary>
    public static IReadOnlyList<(int Year, int Count)> BuildYearlyCompletions(IReadOnlyList<ProjectTotTrackerRow> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        var counts = projects
            .Where(p => p.TotStatus == ProjectTotStatus.Completed && p.TotCompletedOn.HasValue)
            .GroupBy(p => p.TotCompletedOn!.Value.Year)
            .ToDictionary(g => g.Key, g => g.Count());

        if (counts.Count == 0)
        {
            return Array.Empty<(int, int)>();
        }

        var first = counts.Keys.Min();
        var last = counts.Keys.Max();
        return Enumerable.Range(first, last - first + 1)
            .Select(year => (year, counts.GetValueOrDefault(year)))
            .ToList();
    }

    /// <summary>
    /// A request's change in a few words for a list: "In progress → Completed, Oct 2026" when the
    /// status changes, else the first changed field ("Completed: — → Oct 2026").
    /// </summary>
    public static string ChangeSummary(ProjectTotPendingChange pending)
    {
        ArgumentNullException.ThrowIfNull(pending);

        var status = pending.Changes.FirstOrDefault(change => change.Field == "Status");
        if (status is not null)
        {
            var date = pending.Changes.FirstOrDefault(change =>
                change.Field == (pending.ProposedStatus == ProjectTotStatus.Completed ? "Completed" : "Started"));
            return date is null || date.Proposed == "—"
                ? $"{status.Now} → {status.Proposed}"
                : $"{status.Now} → {status.Proposed}, {date.Proposed}";
        }

        var first = pending.Changes.FirstOrDefault();
        return first is null ? "No field changes" : $"{first.Field}: {first.Now} → {first.Proposed}";
    }

    /// <summary>
    /// The register's Note for a project, or null: a request waiting or rejected, or how long
    /// after the project's completion ToT was completed.
    /// </summary>
    public static string? RowNote(ProjectTotRegisterFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.Pending is not null)
        {
            return "Waiting for a decision";
        }

        // A rejected request is worth knowing until another one is sent; an approved one is
        // already the record, so it needs no note.
        if (facts.LastDecision is { State: ProjectTotRequestDecisionState.Rejected } rejected)
        {
            return rejected.DecidedOnUtc is { } on
                ? $"Request rejected {ProjectManagement.Infrastructure.IstClock.ToIst(DateTime.SpecifyKind(on, DateTimeKind.Utc)).ToString("dd MMM yyyy", CultureInfo.InvariantCulture)}"
                : "Request rejected";
        }

        return facts.YearsFromProjectToTot switch
        {
            null => null,
            < 0 => "Before project completion",
            0 => "Same year as completion",
            1 => "1 year after completion",
            { } years => $"{years.ToString(CultureInfo.InvariantCulture)} years after completion"
        };
    }
}
