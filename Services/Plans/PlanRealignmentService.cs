using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Plans;
using ProjectManagement.Models.Scheduling;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Scheduling;
using ProjectManagement.Services.Stages;
using ProjectManagement.Infrastructure;

namespace ProjectManagement.Services.Plans
{
    // SECTION: Realignment service implementation
    public sealed class PlanRealignmentService : IPlanRealignment
    {
        private readonly ApplicationDbContext _db;
        private readonly IClock _clock;
        private readonly IProjectStageWorkflowPolicy _workflowPolicy;
        private readonly IOfficeCalendarService _officeCalendar;

        public PlanRealignmentService(
            ApplicationDbContext db,
            IClock clock,
            IProjectStageWorkflowPolicy? workflowPolicy = null,
            IOfficeCalendarService? officeCalendar = null)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _workflowPolicy = workflowPolicy
                ?? new ProjectStageWorkflowPolicy(db, new WorkflowStageMetadataProvider());
            _officeCalendar = officeCalendar ?? new OfficeCalendarService(db);
        }

        public async Task CreateRealignmentDraftAsync(
            int projectId,
            string sourceStageCode,
            int delayDays,
            string triggeredByUserId,
            CancellationToken cancellationToken = default)
        {
            // SECTION: Guard clauses
            if (delayDays <= 0)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(sourceStageCode))
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(triggeredByUserId))
            {
                return;
            }

            // One gate for draft creation, submission, approval and rejection.
            // A nested call participates in its caller's stage transaction.
            await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
            await PlanRevisionConsistency.LockProjectAsync(_db, projectId, cancellationToken);

            // SECTION: Retrieve active plan
            var activePlan = await _db.PlanVersions
                .Include(p => p.StagePlans)
                .Where(p => p.ProjectId == projectId && p.Status == PlanVersionStatus.Approved)
                .OrderByDescending(p => p.VersionNo)
                .FirstOrDefaultAsync(cancellationToken);

            if (activePlan is null)
            {
                return;
            }

            // Legacy shared globals may contain another actor's private work.
            // Resolve the accepted policy/duration/date/PNC boundary in one SQL snapshot.
            var baseline = await PublishedPlanningBaseline.LoadAsync(_db, projectId, cancellationToken);
            var settings = baseline.Settings;
            var durations = baseline.Durations.ToDictionary(d => d.StageCode, StringComparer.OrdinalIgnoreCase);
            var stageOrder = baseline.Stages.ToDictionary(s => s.StageCode, s => s.SortOrder, StringComparer.OrdinalIgnoreCase);
            // Templates are shared workflow metadata, outside the mutable published
            // baseline; materializing the version avoids a provider-specific APPLY.
            var workflowVersion = baseline.WorkflowVersion ?? PlanConstants.StageTemplateVersionV1;
            var templateOrder = await _db.StageTemplates.AsNoTracking()
                .Where(t => t.Version == workflowVersion)
                .ToDictionaryAsync(t => t.Code, t => t.Sequence, StringComparer.OrdinalIgnoreCase, cancellationToken);
            var workflowOrder = ProcurementWorkflow.BuildOrderLookup(baseline.WorkflowVersion);

            // SECTION: Prepare new plan shell
            var newPlan = new PlanVersion
            {
                ProjectId = projectId,
                PlanningInputVersion = PlanningInputVersions.Current,
                CreatedByUserId = triggeredByUserId,
                AnchorStageCode = activePlan.AnchorStageCode,
                AnchorDate = settings?.AnchorStart,
                SkipWeekends = !(settings?.IncludeWeekends ?? false),
                SkipHolidays = settings?.SkipHolidays ?? true,
                TransitionRule = settings?.NextStageStartPolicy == NextStageStartPolicies.SameDay
                    ? PlanTransitionRule.SameDay : PlanTransitionRule.NextWorkingDay,
                PncApplicable = baseline.PncApplicable,
                Status = PlanVersionStatus.Draft
            };

            var maxVersionNo = await _db.PlanVersions
                .Where(p => p.ProjectId == projectId)
                .MaxAsync(p => (int?)p.VersionNo, cancellationToken) ?? 0;

            newPlan.VersionNo = maxVersionNo + 1;

            // SECTION: Clone and shift stages
            var orderedStages = activePlan.StagePlans
                .OrderBy(sp => Array.IndexOf(StageCodes.All, sp.StageCode ?? string.Empty))
                .ToList();

            // Finished stages keep the planned dates they were measured against, so their real
            // delay stays visible. Of the others, only stages that wait for the late one move.
            var officialStages = (await _db.ProjectStages
                    .AsNoTracking()
                    .Where(stage => stage.ProjectId == projectId)
                    .Select(stage => new { stage.StageCode, stage.Status, stage.PlannedStart, stage.PlannedDue })
                    .ToListAsync(cancellationToken))
                .Where(stage => !string.IsNullOrWhiteSpace(stage.StageCode))
                .ToDictionary(stage => stage.StageCode!, StringComparer.OrdinalIgnoreCase);
            var workflow = await _workflowPolicy.GetAsync(projectId, baseline.PncApplicable, cancellationToken);

            // SECTION: A plan already waiting for a decision
            // A person's submission is never pushed aside: the reviewer decides that one first.
            // An earlier automatic plan is replaced, but keeps any later dates it proposed.
            var waiting = await PlanRevisionConsistency.ActionablePending(_db)
                .Include(plan => plan.StagePlans)
                .Where(plan => plan.ProjectId == projectId)
                .OrderByDescending(plan => plan.VersionNo)
                .FirstOrDefaultAsync(cancellationToken);
            if (waiting is not null &&
                !await PlanRevisionConsistency.IsAutomaticAsync(_db, waiting, cancellationToken))
            {
                return;
            }

            var alreadyProposed = (waiting?.StagePlans ?? new List<StagePlan>())
                .Where(row => !string.IsNullOrWhiteSpace(row.StageCode))
                .ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);

            var foundSource = false;
            var movable = new List<StagePlan>();

            foreach (var stagePlan in orderedStages)
            {
                durations.TryGetValue(stagePlan.StageCode, out var duration);
                var copy = new StagePlan
                {
                    StageCode = stagePlan.StageCode,
                    DurationDays = Math.Max(0, duration?.DurationDays ?? 0),
                    SortOrder = templateOrder.TryGetValue(stagePlan.StageCode, out var sequence) ? sequence
                        : workflowOrder.TryGetValue(stagePlan.StageCode, out var order) ? order
                        : duration?.SortOrder
                            ?? (stageOrder.TryGetValue(stagePlan.StageCode, out var officialOrder) ? officialOrder : stagePlan.Id),
                    PlannedStart = stagePlan.PlannedStart,
                    PlannedDue = stagePlan.PlannedDue
                };

                var isSource = string.Equals(stagePlan.StageCode, sourceStageCode, StringComparison.OrdinalIgnoreCase);
                var isExcludedPnc = !baseline.PncApplicable &&
                    string.Equals(copy.StageCode, StageCodes.PNC, StringComparison.OrdinalIgnoreCase);
                if (officialStages.TryGetValue(stagePlan.StageCode, out var official) &&
                    official.Status is StageStatus.Completed or StageStatus.Skipped)
                {
                    copy.PlannedStart = official.PlannedStart;
                    copy.PlannedDue = official.PlannedDue;
                }

                if (isSource)
                {
                    foundSource = true;
                }
                else if (foundSource &&
                    official?.Status is not (StageStatus.Completed or StageStatus.Skipped) &&
                    WaitsFor(workflow, stagePlan.StageCode, sourceStageCode))
                {
                    if (copy.PlannedStart.HasValue)
                    {
                        copy.PlannedStart = copy.PlannedStart.Value.AddDays(delayDays);
                    }

                    if (copy.PlannedDue.HasValue)
                    {
                        copy.PlannedDue = copy.PlannedDue.Value.AddDays(delayDays);
                    }
                }

                if (!isExcludedPnc && official?.Status is not (StageStatus.Completed or StageStatus.Skipped))
                {
                    if (alreadyProposed.TryGetValue(copy.StageCode, out var proposed))
                    {
                        copy.PlannedStart = Later(copy.PlannedStart, proposed.PlannedStart);
                        copy.PlannedDue = Later(copy.PlannedDue, proposed.PlannedDue);
                    }

                    movable.Add(copy);
                }

                // Retained official/history PNC values are not an applicability decision.
                if (isExcludedPnc)
                {
                    copy.DurationDays = 0;
                    copy.PlannedStart = null;
                    copy.PlannedDue = null;
                }

                newPlan.StagePlans.Add(copy);
            }

            if (!foundSource)
            {
                return;
            }

            await StartAfterPredecessorsAsync(newPlan, movable, workflow, cancellationToken);

            // Nothing to decide when no date differs from the plan already in front of the reviewer.
            var compareWith = (waiting ?? activePlan).StagePlans
                .Where(row => !string.IsNullOrWhiteSpace(row.StageCode))
                .ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);
            if (!movable.Any(row => !compareWith.TryGetValue(row.StageCode, out var before) ||
                                    before.PlannedStart != row.PlannedStart ||
                                    before.PlannedDue != row.PlannedDue))
            {
                return;
            }

            var now = _clock.UtcNow;

            if (waiting is not null)
            {
                waiting.Status = PlanVersionStatus.Superseded;
                _db.PlanApprovalLogs.Add(new PlanApprovalLog
                {
                    PlanVersionId = waiting.Id,
                    Action = "Superseded",
                    Note = $"Replaced by automatic plan revision {newPlan.VersionNo}.",
                    PerformedByUserId = triggeredByUserId,
                    PerformedOn = now
                });
            }

            // SECTION: Finalise submission metadata
            // No submitter: PRISM made this plan. The audit row below names the stage and who
            // completed it, and is what marks the plan as automatic.
            newPlan.Status = PlanVersionStatus.PendingApproval;
            newPlan.SubmittedOn = now;

            _db.PlanVersions.Add(newPlan);

            // SECTION: Audit trail
            var audit = new PlanRealignmentAudit
            {
                ProjectId = projectId,
                PlanVersionNo = newPlan.VersionNo,
                SourceStageCode = sourceStageCode,
                DelayDays = delayDays,
                CreatedAtUtc = now.UtcDateTime,
                CreatedByUserId = triggeredByUserId
            };

            _db.PlanRealignmentAudits.Add(audit);

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        private static DateOnly? Later(DateOnly? first, DateOnly? second) =>
            first is null ? second : second is null || first >= second ? first : second;

        // Whole days were added, so a start can land on a weekend or holiday that the approval
        // check refuses. Such a stage moves on, with its due date, to the first day allowed.
        private async Task StartAfterPredecessorsAsync(
            PlanVersion plan,
            IReadOnlyCollection<StagePlan> movable,
            ProjectStageWorkflowSnapshot workflow,
            CancellationToken cancellationToken)
        {
            var rows = plan.StagePlans.ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);
            var dueDates = plan.StagePlans.Select(row => row.PlannedDue).OfType<DateOnly>().ToArray();
            IReadOnlySet<DateOnly> holidays = plan.SkipHolidays && dueDates.Length > 0
                ? await _officeCalendar.GetNonWorkingDatesAsync(
                    dueDates.Min(), dueDates.Max().AddYears(1), cancellationToken)
                : new HashSet<DateOnly>();
            var calendar = new WorkingCalendar(holidays, !plan.SkipWeekends, plan.SkipHolidays);

            foreach (var row in movable
                .Where(row => row.PlannedStart.HasValue && workflow.ContainsStage(row.StageCode))
                .OrderBy(row => workflow.OrderOf(row.StageCode)))
            {
                foreach (var predecessor in workflow.RequiredPredecessors(row.StageCode))
                {
                    if (!rows.TryGetValue(predecessor, out var before) || before.PlannedDue is not DateOnly due)
                    {
                        continue;
                    }

                    var earliest = plan.TransitionRule == PlanTransitionRule.SameDay ? due : calendar.NextWorkingDay(due);
                    var push = earliest.DayNumber - row.PlannedStart!.Value.DayNumber;
                    if (push > 0)
                    {
                        row.PlannedStart = earliest;
                        row.PlannedDue = row.PlannedDue?.AddDays(push);
                    }
                }
            }
        }

        // Follows the workflow's predecessors back from the stage. A stage the workflow does not
        // define has none to follow, so its place after the late stage decides.
        private static bool WaitsFor(
            ProjectStageWorkflowSnapshot workflow, string stageCode, string sourceStageCode)
        {
            if (!workflow.ContainsStage(stageCode) || !workflow.ContainsStage(sourceStageCode))
            {
                return true;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>(new[] { stageCode });
            while (queue.TryDequeue(out var code))
            {
                foreach (var predecessor in workflow.RequiredPredecessors(code))
                {
                    if (string.Equals(predecessor, sourceStageCode, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (seen.Add(predecessor))
                    {
                        queue.Enqueue(predecessor);
                    }
                }
            }

            return false;
        }
    }
}
