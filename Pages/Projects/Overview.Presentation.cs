using ProjectManagement.ViewModels;

namespace ProjectManagement.Pages.Projects;

public partial class OverviewModel
{
    public ProjectPortfolioPresentationVm Portfolio =>
        ProjectPortfolioPresentationVm.Create(Project, Timeline, HasBackfill);

    public ProjectOverviewAccessVm Access
    {
        get
        {
            return new ProjectOverviewAccessVm
            {
                IsAdmin = Roles.IsAdmin,
                IsHoD = Roles.IsHoD,
                IsAssignedProjectOfficer = Roles.IsAssignedProjectOfficer,
                CanEditTimeline = Roles.IsAdmin || Roles.IsHoD || Roles.IsAssignedProjectOfficer
            };
        }
    }

    public ProjectTimelinePanelVm TimelinePanel => new()
    {
        Timeline = Timeline,
        Access = Access,
        LifecycleStatus = Project?.LifecycleStatus ?? ProjectManagement.Models.ProjectLifecycleStatus.Active,
        IsLegacy = Project?.IsLegacy == true,
        CanManageHistoricalStageHistory = CanManageHistoricalStageHistory,
        CurrentUserId = CurrentUserId,
        TotExemption = ProjectPortfolioPresentationVm.TotExemption(Project),
        PlanStatus = Portfolio.PlanStatus,
        PlanApprovedOn = Portfolio.PlanStatus == "Approved" && Project?.PlanApprovedAt is DateTimeOffset approvedAt
            ? DateOnly.FromDateTime(approvedAt.ToLocalTime().DateTime)
            : null,
        CanSupplyCompletionDates = CanPublishActualsDirectly || CanSubmitActualProposals,
        CompletionDetailsRevisionId = CompletionDatesAwaitingDecision?.RevisionId,
        CompletionDetailsSubmittedStages = CompletionDatesAwaitingDecision is not null
            ? CompletionStagesAwaitingDecision
            : Backfill.PendingProposal is { NeedsResubmission: false }
            ? Backfill.Stages
                .Where(stage => stage.HasProposal && stage.CompletedOn.HasValue)
                .Select(stage => stage.StageCode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    };

    /// <summary>
    /// Missing completion dates the Project Officer already sent, for the HoD or Admin who
    /// decides them. Without this they would be asked to type dates that are in their queue.
    /// </summary>
    public ProjectManagement.ViewModels.ActualProposalSummaryVm? CompletionDatesAwaitingDecision =>
        CanPublishActualsDirectly && CompletionStagesAwaitingDecision.Count > 0 &&
        ActualsEditor.PendingProposal is { ChangedStageCodes.Count: 0 } pending
            ? pending
            : null;

    /// <summary>The officer sent dates, but official ones changed since, so they cannot be approved.</summary>
    public bool SentCompletionDatesAreOutOfDate =>
        CanPublishActualsDirectly && CompletionStagesAwaitingDecision.Count > 0 &&
        ActualsEditor.PendingProposal is { ChangedStageCodes.Count: > 0 };

    public IReadOnlySet<string> CompletionStagesAwaitingDecision =>
        (ActualsEditor.PendingProposal?.CompletionStageCodes ?? Array.Empty<string>())
            .Where(code => Backfill.Stages.Any(stage =>
                string.Equals(stage.StageCode, code, StringComparison.OrdinalIgnoreCase)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public bool CanManageHistoricalStageHistory =>
        Project is { IsLegacy: true, IsDeleted: false } project &&
        (project.LifecycleStatus is ProjectManagement.Models.ProjectLifecycleStatus.Completed
            or ProjectManagement.Models.ProjectLifecycleStatus.Cancelled) &&
        (Roles.IsAdmin || Roles.IsHoD);
}
