using System;
using System.Linq.Expressions;
using ProjectManagement.Models;
using ProjectManagement.Utilities.PartialDates;

namespace ProjectManagement.Services.Projects;

/// <summary>
/// Defines the single business rule for whether Transfer of Technology is
/// operationally applicable to a project. Repeat-build/remanufacture projects
/// are outside the ToT universe and must not own any ToT state, requests or
/// ToT-scoped child data.
/// </summary>
public static class ProjectTotApplicabilityPolicy
{
    public static readonly Expression<Func<Project, bool>> EligibleProjectPredicate = project =>
        !project.IsDeleted
        && !project.IsArchived
        && !project.IsBuild
        && project.LifecycleStatus == ProjectLifecycleStatus.Completed;

    public static readonly Expression<Func<ProjectTot, bool>> EligibleTotPredicate = tot =>
        !tot.Project.IsDeleted
        && !tot.Project.IsArchived
        && !tot.Project.IsBuild
        && tot.Project.LifecycleStatus == ProjectLifecycleStatus.Completed;

    /// <summary>
    /// ToT completed on or after this date. A date known only to the month counts by the month's
    /// last day, as it is stored; one known only to the year counts only when the whole year is
    /// inside, so a year is never read as 31 December.
    /// </summary>
    public static Expression<Func<ProjectTot, bool>> CompletedFromPredicate(DateOnly from)
    {
        var yearEndsAfter = from.DayOfYear == 1 ? from : new DateOnly(from.Year, 12, 31);
        return tot => tot.CompletedOn != null
            && tot.CompletedOn >= from
            && (tot.CompletionDatePrecision != PartialDatePrecision.Year || tot.CompletedOn > yearEndsAfter);
    }

    public static bool IsApplicable(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return GetIneligibilityReason(project) is null;
    }

    public static string? GetIneligibilityReason(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);

        if (project.IsDeleted)
        {
            return "Transfer of Technology cannot be changed for a deleted project.";
        }

        if (project.IsArchived)
        {
            return "Transfer of Technology cannot be changed while the project is archived.";
        }

        if (project.IsBuild)
        {
            return "Transfer of Technology is not applicable to Repeat Build projects.";
        }

        return project.LifecycleStatus == ProjectLifecycleStatus.Completed
            ? null
            : "Transfer of Technology can be changed only after the project is completed.";
    }
}
