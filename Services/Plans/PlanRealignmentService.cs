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
            if (!string.IsNullOrWhiteSpace(sourceStageCode))
            {
                await ProposeAsync(
                    projectId,
                    new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [sourceStageCode] = delayDays },
                    triggeredByUserId,
                    cancellationToken);
            }
        }

        public async Task RecheckFinishesAsync(
            int projectId,
            IReadOnlyCollection<string> correctedStageCodes,
            string triggeredByUserId,
            CancellationToken cancellationToken = default)
        {
            // Dates of a closed project can still be corrected, but its plan is history.
            if (correctedStageCodes.Count == 0 || !await _db.Projects.AnyAsync(
                    project => project.Id == projectId && project.LifecycleStatus == Models.ProjectLifecycleStatus.Active,
                    cancellationToken))
            {
                return;
            }

            // A stage without a planned date or a finish cannot be late, so it counts as on time.
            var finished = (await _db.ProjectStages.AsNoTracking()
                    .Where(stage => stage.ProjectId == projectId && correctedStageCodes.Contains(stage.StageCode))
                    .Select(stage => new { stage.StageCode, stage.Status, stage.PlannedDue, stage.CompletedOn })
                    .ToListAsync(cancellationToken))
                .ToDictionary(
                    stage => stage.StageCode!,
                    stage => stage is { Status: StageStatus.Completed, PlannedDue: DateOnly due, CompletedOn: DateOnly finishedOn }
                        ? finishedOn.DayNumber - due.DayNumber : 0,
                    StringComparer.OrdinalIgnoreCase);
            await ProposeAsync(projectId, finished, triggeredByUserId, cancellationToken);
        }

        public Task RecalculateWaitingAsync(
            int projectId,
            string triggeredByUserId,
            CancellationToken cancellationToken = default) =>
            ProposeAsync(projectId, new Dictionary<string, int>(), triggeredByUserId, cancellationToken);

        // The stages whose finish was just recorded or corrected, with their days of delay.
        private async Task ProposeAsync(
            int projectId,
            IReadOnlyDictionary<string, int> finished,
            string triggeredByUserId,
            CancellationToken cancellationToken)
        {
            // SECTION: Guard clauses
            if (string.IsNullOrWhiteSpace(triggeredByUserId))
            {
                return;
            }

            // A stage finished on time matters only when it corrects a finish that a waiting
            // or approved automatic plan was made for.
            var finishedCodes = finished.Keys.ToArray();
            if (finished.Values.All(days => days <= 0) && !await PlanRevisionConsistency.ActionablePending(_db)
                    .AnyAsync(plan => plan.ProjectId == projectId && plan.OwnerUserId == null, cancellationToken) &&
                !await _db.PlanRealignmentAudits.AnyAsync(audit =>
                    audit.ProjectId == projectId && finishedCodes.Contains(audit.SourceStageCode) &&
                    _db.PlanVersions.Any(plan => plan.ProjectId == projectId && plan.VersionNo == audit.PlanVersionNo &&
                                                 plan.Status == PlanVersionStatus.Approved), cancellationToken))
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
            // delay stays visible. Of the others, only stages that wait for the late one move, and
            // only as far as its real finish needs. The same days are therefore never added twice,
            // whether stages run side by side or one is reopened and finished again.
            var officialStages = (await _db.ProjectStages
                    .AsNoTracking()
                    .Where(stage => stage.ProjectId == projectId)
                    .Select(stage => new { stage.StageCode, stage.Status, stage.PlannedStart, stage.PlannedDue, stage.CompletedOn })
                    .ToListAsync(cancellationToken))
                .Where(stage => !string.IsNullOrWhiteSpace(stage.StageCode))
                .ToDictionary(stage => stage.StageCode!, StringComparer.OrdinalIgnoreCase);
            var workflow = await _workflowPolicy.GetAsync(projectId, baseline.PncApplicable, cancellationToken);

            // SECTION: A plan already waiting for a decision
            // A person's submission is never pushed aside: the reviewer decides that one first.
            // An earlier automatic plan is replaced by one that covers its late stages as well.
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
            // A rejected proposal is not brought back by the next late stage. Older versions kept
            // a rejected one as a draft with its rejection date.
            var proposals = await (
                    from made in _db.PlanRealignmentAudits.AsNoTracking()
                    join plan in _db.PlanVersions.AsNoTracking()
                        on new { made.ProjectId, VersionNo = made.PlanVersionNo } equals new { plan.ProjectId, plan.VersionNo }
                    where made.ProjectId == projectId
                    select new
                    {
                        made.SourceStageCode,
                        plan.VersionNo,
                        Rejected = plan.Status == PlanVersionStatus.Rejected ||
                                   (plan.Status == PlanVersionStatus.Draft && plan.RejectedOn != null)
                    })
                .ToListAsync(cancellationToken);
            var lastRejected = proposals.Where(row => row.Rejected).Select(row => row.VersionNo).DefaultIfEmpty().Max();
            var rejectedStages = proposals
                .GroupBy(row => row.SourceStageCode, StringComparer.OrdinalIgnoreCase)
                .Where(stage => stage.Max(row => row.VersionNo) <= lastRejected)
                .Select(stage => stage.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Correcting a stage of a rejected plan changes what was rejected, so the late stages
            // recorded with it count again. A stage outside that plan does not bring it back.
            var reopenedVersions = proposals
                .Where(row => row.Rejected && finished.TryGetValue(row.SourceStageCode, out var days) && days > 0)
                .Select(row => row.VersionNo)
                .ToHashSet();
            rejectedStages.RemoveWhere(code => reopenedVersions.Contains(proposals
                .Where(row => string.Equals(row.SourceStageCode, code, StringComparison.OrdinalIgnoreCase))
                .Max(row => row.VersionNo)));

            // An older plan can lack a stage the project has; approval would refuse it.
            var approvedRows = activePlan.StagePlans
                .Where(row => !string.IsNullOrWhiteSpace(row.StageCode))
                .ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);
            var codes = approvedRows.Keys
                .Union(officialStages.Keys, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (finished.Count > 0 && !codes.Any(finished.ContainsKey))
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
            // When each late stage really finished.
            var finishes = new Dictionary<string, DateOnly?>(StringComparer.OrdinalIgnoreCase);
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

                var isExcludedPnc = !baseline.PncApplicable &&
                    string.Equals(copy.StageCode, StageCodes.PNC, StringComparison.OrdinalIgnoreCase);

                if (finished.TryGetValue(code, out var delayDays) && delayDays > 0)
                {
                    finishes[code] = official?.CompletedOn ?? copy.PlannedDue?.AddDays(delayDays);
                }
                else if (official is { Status: StageStatus.Completed } &&
                    official.CompletedOn > official.PlannedDue && !rejectedStages.Contains(code))
                {
                    finishes[code] = official.CompletedOn;
                }
                else if (!isFinished && !isExcludedPnc)
                {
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

            // SECTION: Dates that an approved automatic plan moved for a finish since corrected
            // They go back to what they were before it, and are then moved on again below as far as
            // the real finishes need. Dates changed since by anyone stay as they are, and so do those
            // of a plan whose earlier dates were not kept (approved by an older version).
            int? DaysNow(string code) =>
                officialStages.TryGetValue(code, out var stage) &&
                stage is { Status: StageStatus.Completed, PlannedDue: DateOnly plannedDue, CompletedOn: DateOnly completedOn }
                    ? completedOn.DayNumber - plannedDue.DayNumber : null;

            // The corrected stages behind each date that goes back.
            var givenBack = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var undoable = await LoadUndoableAsync(projectId, cancellationToken);
            if (undoable.Count > 0)
            {
                // A correction made while another stage of the same plan was open again counts once
                // that one is finished, unless the HoD already rejected going back.
                var candidates = finished.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                candidates.UnionWith(undoable
                    .Where(plan => plan.Sources.Keys.Any(finished.ContainsKey))
                    .SelectMany(plan => plan.Sources.Keys)
                    .Where(code => !rejectedStages.Contains(code)).ToList());
                // A waiting proposal can already rest on a correction; the next late stage keeps it.
                if (waiting is not null)
                {
                    candidates.UnionWith(await _db.PlanRealignmentAudits.AsNoTracking()
                        .Where(audit => audit.ProjectId == projectId && audit.PlanVersionNo == waiting.VersionNo)
                        .Select(audit => audit.SourceStageCode).ToListAsync(cancellationToken));
                }

                var corrected = candidates
                    .Where(code => undoable.FirstOrDefault(plan => plan.Sources.ContainsKey(code)) is { } newest &&
                                   DaysNow(code) < newest.Sources[code])
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var row in movable.Where(_ => corrected.Count > 0))
                {
                    var before = datesInForce[row.StageCode];
                    var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var plan in undoable)
                    {
                        // While a stage it was made for is open again, its dates stand.
                        if (!plan.Proposed.TryGetValue(row.StageCode, out var proposed) || proposed != before ||
                            !plan.Before.TryGetValue(row.StageCode, out var earlier) ||
                            plan.Sources.Keys.Any(code => DaysNow(code) is null))
                        {
                            break;
                        }

                        before = earlier;
                        sources.UnionWith(plan.Sources.Keys);
                    }

                    var reasonsToGoBack = sources
                        .Where(code => corrected.Contains(code) && MovesAfter(row.StageCode, code))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (reasonsToGoBack.Count == 0 ||
                        !(before.Start < row.PlannedStart || before.Due < row.PlannedDue))
                    {
                        continue;
                    }

                    (row.PlannedStart, row.PlannedDue) = before;
                    givenBack[row.StageCode] = reasonsToGoBack;
                }
            }

            // The approval check leaves out finished stages and those before the plan's first stage,
            // so neither holds a later stage back. The stages they waited for still do.
            var anchorCode = string.IsNullOrWhiteSpace(newPlan.AnchorStageCode)
                ? PlanConstants.DefaultAnchorStageCode : newPlan.AnchorStageCode;
            var openStages = movable
                .Where(row => templateOrder.TryGetValue(anchorCode, out var anchorSequence)
                    ? !templateOrder.TryGetValue(row.StageCode, out var sequence) || sequence >= anchorSequence
                    : !workflow.ContainsStage(anchorCode) ||
                      workflow.OrderOf(row.StageCode) >= workflow.OrderOf(anchorCode))
                .ToDictionary(row => row.StageCode, StringComparer.OrdinalIgnoreCase);

            // The late stages behind each date that moved.
            var causes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            // The dates a stage has to start after, each with the stage that sets it.
            List<(DateOnly Date, string By)> HeldBackBy(string code)
            {
                // A stage that went back starts from older dates, which know nothing of the finishes
                // since. So every finished stage holds it, late or not.
                var wentBack = givenBack.ContainsKey(code);
                DateOnly? FinishOf(string earlier) =>
                    finishes.TryGetValue(earlier, out var late) ? late
                        : wentBack && officialStages.TryGetValue(earlier, out var stage) && stage.Status == StageStatus.Completed
                            ? stage.CompletedOn : null;

                // A stage outside the workflow has no predecessors. It follows the late stages
                // ordered before it, and the open ones it was planned after that have moved.
                var held = finishes
                    .Where(late => !(workflow.ContainsStage(code) && workflow.ContainsStage(late.Key)) &&
                                   MovesAfter(code, late.Key))
                    .Where(late => late.Value.HasValue)
                    .Select(late => (Date: late.Value!.Value, By: late.Key)).ToList();
                if (!workflow.ContainsStage(code))
                {
                    held.AddRange(openStages.Values
                        .Where(row => SortOrderOf(row.StageCode) < SortOrderOf(code) &&
                                      (wentBack || row.PlannedDue != datesInForce[row.StageCode].Due) &&
                                      datesInForce[row.StageCode].Due < datesInForce[code].Start)
                        .Where(row => row.PlannedDue.HasValue)
                        .Select(row => (row.PlannedDue!.Value, row.StageCode)));
                    held.AddRange(officialStages.Values
                        .Where(stage => !finishes.ContainsKey(stage.StageCode!) &&
                                        SortOrderOf(stage.StageCode!) < SortOrderOf(code) &&
                                        stage.PlannedDue < datesInForce[code].Start)
                        .Select(stage => (Date: FinishOf(stage.StageCode!), By: stage.StageCode!))
                        .Where(stage => stage.Date.HasValue)
                        .Select(stage => (stage.Date!.Value, stage.By)));
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var queue = new Queue<string>(workflow.RequiredPredecessors(code));
                while (queue.TryDequeue(out var predecessor))
                {
                    if (!seen.Add(predecessor))
                    {
                        continue;
                    }

                    if (FinishOf(predecessor) is DateOnly finishedOn)
                    {
                        // A stage behind it can have finished later still, so the walk goes on.
                        held.Add((finishedOn, predecessor));
                    }

                    if (openStages.TryGetValue(predecessor, out var open) && open.PlannedDue is DateOnly due)
                    {
                        held.Add((due, predecessor));
                    }
                    else
                    {
                        foreach (var earlier in workflow.RequiredPredecessors(predecessor))
                        {
                            queue.Enqueue(earlier);
                        }
                    }
                }

                return held;
            }

            // Only a stage that went back can end up earlier than the dates in force.
            bool IsEarlier(StagePlan row) => givenBack.ContainsKey(row.StageCode) &&
                (row.PlannedStart < datesInForce[row.StageCode].Start ||
                 row.PlannedDue < datesInForce[row.StageCode].Due);

            var calendar = await BuildCalendarAsync(newPlan, givenBack.Count == 0 ? finishes.Values
                : finishes.Values.Concat(officialStages.Values.Select(stage => stage.CompletedOn)), cancellationToken);
            List<(DateOnly Date, string By)> MoveOn(StagePlan row)
            {
                var held = HeldBackBy(row.StageCode);
                foreach (var (date, _) in held)
                {
                    MoveOnTo(row, newPlan.TransitionRule == PlanTransitionRule.SameDay
                        ? date : calendar.NextWorkingDay(date));
                }

                // A stage that did not move keeps its day.
                if (row.PlannedStart is DateOnly start && start != datesInForce[row.StageCode].Start)
                {
                    MoveOnTo(row, calendar.NextWorkingDay(start.AddDays(-1)));
                }

                return held;
            }

            foreach (var row in movable
                .Where(row => givenBack.ContainsKey(row.StageCode) ||
                              finishes.Keys.Any(late => MovesAfter(row.StageCode, late)))
                .OrderBy(row => workflow.ContainsStage(row.StageCode) ? workflow.OrderOf(row.StageCode) : int.MaxValue)
                .ThenBy(row => row.SortOrder))
            {
                var held = MoveOn(row);
                // The real finishes need the dates in force after all, or later ones: the stage does
                // not go back, and moves on only for a late stage as any other does.
                if (givenBack.ContainsKey(row.StageCode) && !IsEarlier(row))
                {
                    givenBack.Remove(row.StageCode);
                    (row.PlannedStart, row.PlannedDue) = datesInForce[row.StageCode];
                    held = finishes.Keys.Any(late => MovesAfter(row.StageCode, late)) ? MoveOn(row) : new();
                }

                if (IsEarlier(row))
                {
                    causes[row.StageCode] = givenBack[row.StageCode];
                }
                else if (datesInForce[row.StageCode] != (row.PlannedStart, row.PlannedDue))
                {
                    var latest = held.Max(item => item.Date);
                    causes[row.StageCode] = held
                        .Where(item => item.Date == latest)
                        .SelectMany(item => finishes.ContainsKey(item.By) ? new[] { item.By }
                            : causes.TryGetValue(item.By, out var before) ? before : Enumerable.Empty<string>())
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }

            // Nothing left to change: a proposal made earlier for the same reason is out of date.
            if (movable.All(row => datesInForce[row.StageCode] == (row.PlannedStart, row.PlannedDue)))
            {
                if (waiting is not null)
                {
                    Supersede(waiting, "Closed because the planned dates no longer need to move.", triggeredByUserId);
                    await _db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                }

                return;
            }

            // Every late stage behind the moved dates is recorded, so that a rejection covers them all.
            // The first one is shown as the reason: a stage whose finish the dates really follow,
            // the one just finished when there is a choice.
            int DaysLate(string code) => finished.TryGetValue(code, out var days) && days > 0
                ? days
                : DaysNow(code) ?? 0;
            var movedRows = movable
                .Where(row => datesInForce[row.StageCode] != (row.PlannedStart, row.PlannedDue)).ToList();
            var behind = finishes
                .Where(late => late.Value.HasValue && movedRows.Any(row => MovesAfter(row.StageCode, late.Key)))
                .ToList();
            var followed = causes.Values.SelectMany(codes => codes).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var reasons = behind
                .OrderByDescending(late => followed.Contains(late.Key))
                .ThenByDescending(late => finished.TryGetValue(late.Key, out var days) && days > 0)
                .ThenByDescending(late => late.Value)
                .Select(late => (Code: late.Key, Days: DaysLate(late.Key)))
                .ToList();
            // A corrected stage is behind the dates that go back, even when it was on time after all.
            var back = movedRows.Where(IsEarlier).SelectMany(row => causes[row.StageCode])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(finished.ContainsKey)
                .Select(code => (Code: code, Days: DaysLate(code)))
                .ToList();
            reasons = (movedRows.All(IsEarlier) ? back.Concat(reasons) : reasons.Concat(back))
                .DistinctBy(late => late.Code, StringComparer.OrdinalIgnoreCase)
                .ToList();

            void Record(int planVersionNo, IEnumerable<(string Code, int Days)> lateStages) =>
                _db.PlanRealignmentAudits.AddRange(lateStages.Select(late => new PlanRealignmentAudit
                {
                    ProjectId = projectId,
                    PlanVersionNo = planVersionNo,
                    SourceStageCode = late.Code,
                    DelayDays = late.Days,
                    CreatedAtUtc = _clock.UtcNow.UtcDateTime,
                    CreatedByUserId = triggeredByUserId
                }));

            // Nothing new to decide when the reviewer already has the same dates for a reason that
            // still holds. A stage that is late as well is only added to the record.
            if (waiting is not null && movable.All(row =>
                    alreadyProposed.TryGetValue(row.StageCode, out var proposed) &&
                    proposed.PlannedStart == row.PlannedStart && proposed.PlannedDue == row.PlannedDue))
            {
                var recorded = await _db.PlanRealignmentAudits.AsNoTracking()
                    .Where(audit => audit.ProjectId == projectId && audit.PlanVersionNo == waiting.VersionNo)
                    .OrderBy(audit => audit.Id)
                    .Select(audit => new { audit.SourceStageCode, audit.DelayDays })
                    .ToListAsync(cancellationToken);
                var shown = recorded[0];
                if (followed.Contains(shown.SourceStageCode) && DaysLate(shown.SourceStageCode) == shown.DelayDays)
                {
                    // Older versions named whoever completed the stage. Without that name the plan
                    // is known to follow the present rule.
                    waiting.SubmittedByUserId = null;
                    Record(waiting.VersionNo, reasons.Where(late => !recorded.Any(row =>
                        string.Equals(row.SourceStageCode, late.Code, StringComparison.OrdinalIgnoreCase))));
                    await _db.SaveChangesAsync(cancellationToken);
                    await transaction.CommitAsync(cancellationToken);
                    return;
                }
            }

            var now = _clock.UtcNow;

            if (waiting is not null)
            {
                Supersede(waiting, $"Replaced by automatic plan revision {newPlan.VersionNo}.", triggeredByUserId);
            }

            // SECTION: Finalise submission metadata
            // No submitter: PRISM made this plan. The audit rows below name the late stages and who
            // recorded the finish, and are what marks the plan as automatic.
            newPlan.Status = PlanVersionStatus.PendingApproval;
            newPlan.SubmittedOn = now;

            _db.PlanVersions.Add(newPlan);

            // SECTION: Audit trail
            // Saved first, so the reason shown has the lowest id.
            Record(newPlan.VersionNo, reasons.Take(1));
            await _db.SaveChangesAsync(cancellationToken);
            Record(newPlan.VersionNo, reasons.Skip(1));

            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // The approved automatic plans whose earlier dates were kept, newest first.
        private async Task<List<UndoablePlan>> LoadUndoableAsync(int projectId, CancellationToken cancellationToken)
        {
            var audits = await _db.PlanRealignmentAudits.AsNoTracking()
                .Where(audit => audit.ProjectId == projectId)
                .Select(audit => new { audit.PlanVersionNo, audit.SourceStageCode, audit.DelayDays })
                .ToListAsync(cancellationToken);
            var versions = audits.Select(audit => audit.PlanVersionNo).Distinct().ToArray();
            var plans = versions.Length == 0 ? new List<PlanVersion>() : await _db.PlanVersions.AsNoTracking()
                .Include(plan => plan.StagePlans)
                .Where(plan => plan.ProjectId == projectId && plan.OwnerUserId == null &&
                               plan.Status == PlanVersionStatus.Approved && versions.Contains(plan.VersionNo))
                .OrderByDescending(plan => plan.VersionNo)
                .ToListAsync(cancellationToken);
            if (plans.Count == 0)
            {
                return new List<UndoablePlan>();
            }

            var snapshots = await _db.ProjectPlanSnapshots.AsNoTracking()
                .Include(snapshot => snapshot.Rows)
                .Where(snapshot => snapshot.ProjectId == projectId)
                .ToListAsync(cancellationToken);
            return plans.Select(plan => new UndoablePlan(
                    audits.Where(audit => audit.PlanVersionNo == plan.VersionNo)
                        .GroupBy(audit => audit.SourceStageCode, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(stage => stage.Key, stage => stage.Last().DelayDays, StringComparer.OrdinalIgnoreCase),
                    plan.StagePlans.Where(row => !string.IsNullOrWhiteSpace(row.StageCode))
                        .ToDictionary(row => row.StageCode, row => (row.PlannedStart, row.PlannedDue), StringComparer.OrdinalIgnoreCase),
                    (snapshots.FirstOrDefault(snapshot => snapshot.TakenAt == plan.ApprovedOn)?.Rows
                            ?? new List<ProjectPlanSnapshotRow>())
                        .ToDictionary(row => row.StageCode, row => (row.PlannedStart, row.PlannedDue), StringComparer.OrdinalIgnoreCase)))
                .ToList();
        }

        /// <param name="Sources">The late stages it was made for, with the days late recorded then.</param>
        /// <param name="Proposed">The dates it put in force.</param>
        /// <param name="Before">The dates it replaced; empty when they were not kept.</param>
        private sealed record UndoablePlan(
            IReadOnlyDictionary<string, int> Sources,
            IReadOnlyDictionary<string, (DateOnly? Start, DateOnly? Due)> Proposed,
            IReadOnlyDictionary<string, (DateOnly? Start, DateOnly? Due)> Before);

        private void Supersede(PlanVersion plan, string note, string userId)
        {
            plan.Status = PlanVersionStatus.Superseded;
            _db.PlanApprovalLogs.Add(new PlanApprovalLog
            {
                PlanVersionId = plan.Id,
                Action = "Superseded",
                Note = note,
                PerformedByUserId = userId,
                PerformedOn = _clock.UtcNow
            });
        }

        private async Task<WorkingCalendar> BuildCalendarAsync(
            PlanVersion plan, IEnumerable<DateOnly?> finishes, CancellationToken cancellationToken)
        {
            var dates = plan.StagePlans
                .SelectMany(row => new[] { row.PlannedStart, row.PlannedDue })
                .Concat(finishes)
                .OfType<DateOnly>().ToArray();
            IReadOnlySet<DateOnly> holidays = plan.SkipHolidays && dates.Length > 0
                ? await _officeCalendar.GetNonWorkingDatesAsync(
                    dates.Min(), dates.Max().AddYears(1), cancellationToken)
                : new HashSet<DateOnly>();
            return new WorkingCalendar(holidays, !plan.SkipWeekends, plan.SkipHolidays);
        }

        // The stage keeps its length: its due date moves on by as many days as its start.
        private static void MoveOnTo(StagePlan row, DateOnly earliest)
        {
            if (row.PlannedStart is not DateOnly start)
            {
                row.PlannedDue = row.PlannedDue < earliest ? earliest : row.PlannedDue;
                return;
            }

            var push = earliest.DayNumber - start.DayNumber;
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
