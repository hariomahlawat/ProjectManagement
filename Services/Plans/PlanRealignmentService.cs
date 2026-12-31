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
            // The dates in force are the project's own: the HoD can save dates directly, and those
            // never reach the approved plan. Finished stages keep them as they are, so their real
            // delay stays visible. Of the others, only stages that wait for the late one move.
            var officialStages = (await _db.ProjectStages
                    .AsNoTracking()
                    .Where(stage => stage.ProjectId == projectId)
                    .Select(stage => new { stage.StageCode, stage.Status, stage.PlannedStart, stage.PlannedDue, stage.SortOrder })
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
            // The late stages behind that automatic plan. Older versions moved every later stage,
            // so only the dates of stages that wait for one of these are carried forward.
            var earlierSources = waiting is null
                ? new List<string>()
                : await _db.PlanRealignmentAudits.AsNoTracking()
                    .Where(audit => audit.ProjectId == projectId && audit.PlanVersionNo > activePlan.VersionNo)
                    .Select(audit => audit.SourceStageCode)
                    .Distinct()
                    .ToListAsync(cancellationToken);

            // An older plan can lack a stage the project has; approval would refuse it.
            var approvedRows = activePlan.StagePlans
                .Where(row => !string.IsNullOrWhiteSpace(row.StageCode))
                .ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);
            var codes = approvedRows.Keys
                .Union(officialStages.Keys, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!codes.Contains(sourceStageCode, StringComparer.OrdinalIgnoreCase))
            {
                return;
            }

            int SortOrderOf(string code) =>
                templateOrder.TryGetValue(code, out var sequence) ? sequence
                    : workflowOrder.TryGetValue(code, out var order) ? order
                    : durations.TryGetValue(code, out var row) ? row.SortOrder
                    : stageOrder.TryGetValue(code, out var officialOrder) ? officialOrder
                    : approvedRows.TryGetValue(code, out var planRow) ? planRow.Id : 0;

            bool MovesAfter(string code, string lateCode) =>
                workflow.ContainsStage(code) && workflow.ContainsStage(lateCode)
                    ? WaitsFor(workflow, code, lateCode)
                    : SortOrderOf(code) > SortOrderOf(lateCode);

            var movable = new List<StagePlan>();
            var datesInForce = new Dictionary<string, (DateOnly? Start, DateOnly? Due)>(StringComparer.OrdinalIgnoreCase);

            foreach (var code in codes)
            {
                durations.TryGetValue(code, out var duration);
                approvedRows.TryGetValue(code, out var approvedRow);
                officialStages.TryGetValue(code, out var official);
                var copy = new StagePlan
                {
                    StageCode = approvedRow?.StageCode ?? code,
                    DurationDays = Math.Max(0, duration?.DurationDays ?? 0),
                    SortOrder = SortOrderOf(code),
                    PlannedStart = official is not null ? official.PlannedStart : approvedRow?.PlannedStart,
                    PlannedDue = official is not null ? official.PlannedDue : approvedRow?.PlannedDue
                };
                datesInForce[code] = (copy.PlannedStart, copy.PlannedDue);
                var isFinished = official?.Status is StageStatus.Completed or StageStatus.Skipped;

                var isSource = string.Equals(code, sourceStageCode, StringComparison.OrdinalIgnoreCase);
                var isExcludedPnc = !baseline.PncApplicable &&
                    string.Equals(copy.StageCode, StageCodes.PNC, StringComparison.OrdinalIgnoreCase);

                if (!isSource && !isFinished && MovesAfter(code, sourceStageCode))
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

                if (!isExcludedPnc && !isFinished)
                {
                    if (alreadyProposed.TryGetValue(copy.StageCode, out var proposed) &&
                        earlierSources.Any(earlier => MovesAfter(code, earlier)))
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

            // The approval check leaves out finished stages and those before the plan's first stage.
            // The late stage itself still holds back the stages after it.
            var anchorCode = string.IsNullOrWhiteSpace(newPlan.AnchorStageCode)
                ? PlanConstants.DefaultAnchorStageCode : newPlan.AnchorStageCode;
            var binding = newPlan.StagePlans
                .Where(row => !officialStages.TryGetValue(row.StageCode, out var stage) ||
                              stage.Status is not (StageStatus.Completed or StageStatus.Skipped) ||
                              (stage.Status == StageStatus.Completed &&
                               string.Equals(row.StageCode, sourceStageCode, StringComparison.OrdinalIgnoreCase)))
                .Where(row => templateOrder.TryGetValue(anchorCode, out var anchorSequence)
                    ? !templateOrder.TryGetValue(row.StageCode, out var sequence) || sequence >= anchorSequence
                    : !workflow.ContainsStage(anchorCode) ||
                      workflow.OrderOf(row.StageCode) >= workflow.OrderOf(anchorCode))
                .ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);
            await StartOnAllowedDaysAsync(newPlan, movable, binding, datesInForce, workflow, cancellationToken);

            // Nothing to decide when no date differs from what the reviewer already has.
            if (!movable.Any(row =>
                {
                    var before = waiting is null ? datesInForce[row.StageCode]
                        : alreadyProposed.TryGetValue(row.StageCode, out var proposed)
                            ? (proposed.PlannedStart, proposed.PlannedDue)
                            : (null, null);
                    return before != (row.PlannedStart, row.PlannedDue);
                }))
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

        // Whole days were added, so a moved start can land on a weekend or holiday, or too early
        // after its predecessor for the approval check. Such a stage moves on, with its due date,
        // to the first day allowed. A stage that did not move keeps its day.
        private async Task StartOnAllowedDaysAsync(
            PlanVersion plan,
            IReadOnlyCollection<StagePlan> movable,
            IReadOnlyDictionary<string, StagePlan> binding,
            IReadOnlyDictionary<string, (DateOnly? Start, DateOnly? Due)> datesInForce,
            ProjectStageWorkflowSnapshot workflow,
            CancellationToken cancellationToken)
        {
            var dates = plan.StagePlans
                .SelectMany(row => new[] { row.PlannedStart, row.PlannedDue })
                .OfType<DateOnly>().ToArray();
            IReadOnlySet<DateOnly> holidays = plan.SkipHolidays && dates.Length > 0
                ? await _officeCalendar.GetNonWorkingDatesAsync(
                    dates.Min(), dates.Max().AddYears(1), cancellationToken)
                : new HashSet<DateOnly>();
            var calendar = new WorkingCalendar(holidays, !plan.SkipWeekends, plan.SkipHolidays);

            foreach (var row in movable
                .Where(row => row.PlannedStart.HasValue && workflow.ContainsStage(row.StageCode))
                .OrderBy(row => workflow.OrderOf(row.StageCode)))
            {
                if (!binding.ContainsKey(row.StageCode))
                {
                    continue;
                }

                foreach (var predecessor in workflow.RequiredPredecessors(row.StageCode))
                {
                    if (!binding.TryGetValue(predecessor, out var before) || before.PlannedDue is not DateOnly due)
                    {
                        continue;
                    }

                    MoveOnTo(row, plan.TransitionRule == PlanTransitionRule.SameDay ? due : calendar.NextWorkingDay(due));
                }

                var start = row.PlannedStart!.Value;
                if (start != datesInForce[row.StageCode].Start && !calendar.IsWorkingDay(start))
                {
                    MoveOnTo(row, calendar.NextWorkingDay(start));
                }
            }
        }

        private static void MoveOnTo(StagePlan row, DateOnly earliest)
        {
            var push = earliest.DayNumber - row.PlannedStart!.Value.DayNumber;
            if (push > 0)
            {
                row.PlannedStart = earliest;
                row.PlannedDue = row.PlannedDue?.AddDays(push);
            }
        }

        // Follows the workflow's predecessors back from the stage.
        private static bool WaitsFor(
            ProjectStageWorkflowSnapshot workflow, string stageCode, string sourceStageCode)
        {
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
