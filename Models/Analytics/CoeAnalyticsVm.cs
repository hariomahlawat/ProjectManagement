using System;
using System.Collections.Generic;
using System.Linq;

namespace ProjectManagement.Models.Analytics;

// SECTION: CoE analytics view model
public sealed class CoeAnalyticsVm
{
    // SECTION: Chart datasets
    public IReadOnlyList<CoeStageBucketVm> ByStage { get; init; } = Array.Empty<CoeStageBucketVm>();

    // END SECTION

    // SECTION: Aggregate helpers
    /// <summary>Ongoing and completed projects. Cancelled ones are not shown or counted anywhere on this mode.</summary>
    public int TotalCoeProjects { get; init; }

    public bool HasCoeProjects => TotalCoeProjects > 0;

    // SECTION: Headline figures
    public int OngoingCount { get; init; }
    public int CompletedCount { get; init; }
    public int CompletedThisYearCount { get; init; }
    // END SECTION
    // END SECTION

    /// <summary>The cancelled CoE projects by name, for the slides' speaker notes only.</summary>
    public IReadOnlyList<string> CancelledProjectNames { get; init; } = Array.Empty<string>();

    // SECTION: Sub-category project listings (largest first, those with no sub-category last)
    public IReadOnlyList<CoeSubcategoryProjectsVm> SubcategoryProjects { get; init; } =
        Array.Empty<CoeSubcategoryProjectsVm>();

    /// <summary>Real sub-categories with a project; projects filed straight under a CoE parent category are not one.</summary>
    public int SubcategoryCount => SubcategoryProjects.Count(bucket => !bucket.WithoutSubcategory);

    /// <summary>Projects filed straight under a CoE parent category, with no sub-category.</summary>
    public int ProjectsWithoutSubcategoryCount => SubcategoryProjects
        .Where(bucket => bucket.WithoutSubcategory)
        .Sum(bucket => bucket.Projects.Count);

    /// <summary>Suffix on a CoE parent category's name for its projects that have no sub-category.</summary>
    public const string WithoutSubcategorySuffix = " (no sub-category)";
    // END SECTION

    // SECTION: In-page drill-down for the stage chart (ongoing CoE projects by current stage)
    public IReadOnlyList<AnalyticsBoardGroupVm> StageBoard { get; init; } = Array.Empty<AnalyticsBoardGroupVm>();
    // END SECTION

    // SECTION: AR/VR projects outside the CoE categories (by technical category), listed by name
    /// <summary>
    /// Three groups, each with completed projects first: AR/VR projects outside DCD and the CoE
    /// (started before the formal CoE (AR/VR) nomination), then the AR/VR projects under DCD as
    /// fresh projects and as repeat builds. The groups are always present,
    /// at zero when empty; they are not part of the CoE counts above.
    /// </summary>
    public IReadOnlyList<AnalyticsBoardGroupVm> ArVrOutsideCoe { get; init; } = Array.Empty<AnalyticsBoardGroupVm>();

    /// <summary>
    /// Completed AR/VR projects by where they sit: the CoE first, then the three groups above.
    /// The one source for "AR/VR projects completed" on the page and in the slides.
    /// </summary>
    public IReadOnlyList<ArVrCompletedGroupVm> ArVrCompleted { get; init; } = Array.Empty<ArVrCompletedGroupVm>();

    public int ArVrCompletedTotal => ArVrCompleted.Sum(group => group.Completed);

    public const string ArVrEarlierKey = "earlier";
    public const string ArVrDcdFreshKey = "dcd-fresh";
    public const string ArVrDcdRepeatKey = "dcd-repeat";
    // END SECTION
}
// END SECTION

/// <summary>Completed AR/VR projects in one place (the CoE, or a group outside it), by name with their completion year.</summary>
public sealed record ArVrCompletedGroupVm(string Name, IReadOnlyList<ArVrCompletedProjectVm> Projects)
{
    public int Completed => Projects.Count;
}

/// <param name="Year">The completion year (the recorded year, else the completion date's year); null when neither is recorded.</param>
public sealed record ArVrCompletedProjectVm(int Id, string Name, int? Year);

// SECTION: CoE stage dataset
public sealed record CoeStageBucketVm(
    string StageKey,
    string StageName,
    int ProjectCount);
// END SECTION

// SECTION: CoE sub-category project listing dataset
/// <summary>Projects in one CoE sub-category with their lifecycle counts, resolved once from the lifecycle status.</summary>
public sealed record CoeSubcategoryProjectsVm(
    string SubcategoryName,
    IReadOnlyList<CoeProjectSummaryVm> Projects,
    int OngoingCount = 0,
    int CompletedCount = 0,
    bool WithoutSubcategory = false);

public sealed record CoeProjectSummaryVm(
    int Id,
    string Name,
    string LifecycleStatus,
    string CurrentStage,
    string? CurrentStageCode = null,
    DateOnly? CurrentStagePdc = null);
// END SECTION
