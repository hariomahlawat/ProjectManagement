using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Plans;
using ProjectManagement.Services.Arpp;


namespace ProjectManagement.Services.Stages;

public sealed class StageDirectApplyService
{
    private const string PendingDecisionStatus = "Pending";
    private const string SupersededDecisionStatus = "Superseded";
    private const string SupersededNote = "Superseded by HoD direct apply";
    private const string SupersededLogAction = "Superseded";
    private const string DirectApplyLogAction = "DirectApply";
    private const string AppliedLogAction = "Applied";
    private const string AutoBackfillLogAction = "AutoBackfill";
    private const string AuthorisedCompletionNote = "Authorised completion without date by HoD; mandatory backfill created.";
    private const string AuthorisedCompletionWarning = "Stage completed through an authorised override. Add the completion date through the mandatory backfill workflow.";
    private const string AutoBackfillNoteTemplate = "Auto-backfilled (no dates) due to completion of {0}";

    // SECTION: Dependencies
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;
    private readonly IStageValidationService _validator;
    private readonly StageRulesService _stageRules;
    private readonly IProjectStageWorkflowPolicy _workflowPolicy;
    private readonly IPlanRealignment _planRealignment;
    private readonly IArppIpaStageAuthorityService _arppIpaStageAuthority;
    private readonly LifecycleChronologyObserver _chronology;

    public StageDirectApplyService(
        ApplicationDbContext db,
        IClock clock,
        IStageValidationService validator,
        StageRulesService stageRules,
        IProjectStageWorkflowPolicy workflowPolicy,
        IPlanRealignment? planRealignment = null,
        IArppIpaStageAuthorityService? arppIpaStageAuthority = null,
        ILogger<StageDirectApplyService>? logger = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _stageRules = stageRules ?? throw new ArgumentNullException(nameof(stageRules));
        _workflowPolicy = workflowPolicy ?? throw new ArgumentNullException(nameof(workflowPolicy));
        _planRealignment = planRealignment ?? new NullPlanRealignment();
        _arppIpaStageAuthority = arppIpaStageAuthority ?? new ArppIpaStageAuthorityService(db);
        _chronology = new LifecycleChronologyObserver(
            db, workflowPolicy, _arppIpaStageAuthority,
            (ILogger?)logger ?? NullLogger<StageDirectApplyService>.Instance);
    }


    public Task<DirectApplyResult> ApplyAsync(
        int projectId,
        string stageCode,
        string status,
        DateOnly? date,
        string? note,
        string hodUserId,
        bool forceBackfillPredecessors,
        CancellationToken ct)
        => ApplyCoreAsync(
            projectId,
            stageCode,
            status,
            date,
            null,
            false,
            note,
            hodUserId,
            forceBackfillPredecessors,
            ct);

    public Task<DirectApplyResult> ApplyAsync(
        int projectId,
        string stageCode,
        string status,
        DateOnly? date,
        DateOnly? startDate,
        string? note,
        string hodUserId,
        bool forceBackfillPredecessors,
        CancellationToken ct)
        => ApplyCoreAsync(
            projectId,
            stageCode,
            status,
            date,
            startDate,
            true,
            note,
            hodUserId,
            forceBackfillPredecessors,
            ct);

    private async Task<DirectApplyResult> ApplyCoreAsync(
        int projectId,
        string stageCode,
        string status,
        DateOnly? date,
        DateOnly? startDate,
        bool startDateWasSubmitted,
        string? note,
        string hodUserId,
        bool forceBackfillPredecessors,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(stageCode))
        {
            throw StageDirectApplyValidationException.FromMessages("A stage code is required.");
        }

        if (string.IsNullOrWhiteSpace(status))
        {
            throw StageDirectApplyValidationException.FromMessages("A status is required.");
        }

        if (string.IsNullOrWhiteSpace(hodUserId))
        {
            throw new ArgumentException("A valid user identifier is required.", nameof(hodUserId));
        }

        await using var transaction = await RelationalTransactionScope.CreateAsync(
            _db.Database,
            ct);
        await PlanRevisionConsistency.LockProjectAsync(_db, projectId, ct);

        // Lock order: project gate, stage rows, request rows. ARPP synchronization
        // does not take the gate; it locks the IPA row before completing IPA and
        // superseding its requests. Locking every stage row here, before the ARPP
        // authority check and any stage or request read, means a concurrent ARPP
        // verify is either seen in full (and refused below) or waits for us. The
        // tracked rows loaded here are the ones the later Include resolves to.
        await ActualFactPublisher.LoadProjectStagesForUpdateAsync(_db, projectId, ct);

        var normalizedStageCode = stageCode.Trim().ToUpperInvariant();
        var normalizedStatus = status.Trim();

        try
        {
            await _arppIpaStageAuthority.EnsureManualLifecycleMutationAllowedAsync(
                projectId,
                normalizedStageCode,
                ct);
        }
        catch (ArppManagedIpaStageException ex)
        {
            throw StageDirectApplyValidationException.FromMessages(ex.Message);
        }
        var isReopen = string.Equals(normalizedStatus, "Reopen", StringComparison.OrdinalIgnoreCase);
        var validationTargetStatus = isReopen
            ? (date.HasValue ? StageStatus.InProgress : StageStatus.NotStarted).ToString()
            : normalizedStatus;

        var project = await _db.Projects
            .Include(p => p.ProjectStages)
            .SingleOrDefaultAsync(p => p.Id == projectId, ct);

        if (project is null || project.IsDeleted)
        {
            throw new StageDirectApplyNotFoundException();
        }

        // Role authorisation is enforced by the HoD-only Razor Page endpoint.
        // Any user holding the HoD role may apply a direct stage change to any project;
        // project assignment is deliberately not used as an additional restriction.

        var workflow = await _workflowPolicy.GetAsync(projectId, ct);
        if (!workflow.ContainsStage(normalizedStageCode))
        {
            throw new StageDirectApplyNotFoundException();
        }

        var stageLookup = project.ProjectStages
            .Where(s => !string.IsNullOrWhiteSpace(s.StageCode))
            .ToDictionary(s => s.StageCode!, s => s, StringComparer.OrdinalIgnoreCase);

        var createdStage = false;
        foreach (var definition in workflow.Stages)
        {
            if (stageLookup.ContainsKey(definition.Code))
            {
                continue;
            }

            var newStage = new ProjectStage
            {
                ProjectId = projectId,
                StageCode = definition.Code,
                SortOrder = workflow.OrderOf(definition.Code),
                Status = StageStatus.NotStarted,
                Project = project
            };

            project.ProjectStages.Add(newStage);
            stageLookup[definition.Code] = newStage;
            createdStage = true;
        }

        if (createdStage)
        {
            await _db.SaveChangesAsync(ct);
        }

        if (!stageLookup.TryGetValue(normalizedStageCode, out var stage))
        {
            throw new StageDirectApplyNotFoundException();
        }

        stage.Project ??= project;

        var trimmedNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (normalizedStatus.Equals("Skipped", StringComparison.OrdinalIgnoreCase) &&
            (stage.ActualStart.HasValue || stage.CompletedOn.HasValue || stage.Status is StageStatus.InProgress or StageStatus.Completed))
        {
            throw StageDirectApplyValidationException.FromMessages("A stage that actually started or completed cannot be skipped. Correct its factual state through an authorised path first.");
        }
        // Preserve any recorded start, including malformed legacy Skipped rows.
        var preservesRecordedStart = isReopen || normalizedStatus.Equals(nameof(StageStatus.InProgress), StringComparison.OrdinalIgnoreCase);
        if (preservesRecordedStart && stage.ActualStart.HasValue && date.HasValue && date.Value != stage.ActualStart.Value)
        {
            throw StageDirectApplyValidationException.FromMessages("Reopening preserves the recorded actual start. Correct it separately through Correct actual dates.");
        }
        var validationDate = preservesRecordedStart && date.HasValue ? stage.ActualStart ?? date : date;
        var todayForValidation = DateOnly.FromDateTime(IstClock.ToIst(_clock.UtcNow).DateTime);
        var publishesPreservedStart = normalizedStatus.Equals(nameof(StageStatus.Blocked), StringComparison.OrdinalIgnoreCase)
            || (preservesRecordedStart && (date.HasValue || !isReopen));
        if (date > todayForValidation || startDate > todayForValidation
            || (publishesPreservedStart && stage.ActualStart > todayForValidation))
        {
            throw StageDirectApplyValidationException.FromMessages("Actual dates cannot be in the future under the operational IST date.");
        }

        var validation = await _validator.ValidateAsync(
            projectId,
            normalizedStageCode,
            validationTargetStatus,
            validationDate,
            string.Equals(validationTargetStatus, StageStatus.Completed.ToString(), StringComparison.OrdinalIgnoreCase)
                ? startDate
                : null,
            isHoD: true,
            ct: ct);

        var validationErrors = validation.Errors
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .ToArray();

        if (validationErrors.Length > 0)
        {
            throw new StageDirectApplyValidationException(validationErrors, validation.MissingPredecessors);
        }

        var warnings = new List<string>(validation.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)));

        StageStatus targetStatus;
        if (isReopen)
        {
            targetStatus = date.HasValue ? StageStatus.InProgress : StageStatus.NotStarted;
        }
        else if (!Enum.TryParse(validationTargetStatus, ignoreCase: true, out targetStatus))
        {
            throw StageDirectApplyValidationException.FromMessages("The new status is not recognised.");
        }

        if (targetStatus == StageStatus.InProgress && !date.HasValue)
        {
            throw StageDirectApplyValidationException.FromMessages("Start date is required for InProgress.");
        }

        if (targetStatus is StageStatus.InProgress or StageStatus.Completed or StageStatus.Skipped)
        {
            // Optional ancestors in the effective graph require an explicit
            // resolved lifecycle decision. Force backfill is reserved for the
            // existing non-optional predecessor completion flow.
            var ipaAuthority = await _arppIpaStageAuthority.ResolveAsync(projectId, ct);
            var unresolvedOptional = workflow.RequiredPredecessorClosure(normalizedStageCode)
                .Where(code => workflow.OptionalStageCodes.Contains(code))
                .Where(code =>
                {
                    stageLookup.TryGetValue(code, out var predecessor);
                    var effective = StageEffectiveState.Resolve(code,
                        predecessor is null ? null : new StageChronologyState(predecessor.Status, predecessor.CompletedOn), ipaAuthority);
                    return effective is null || effective.Status is not StageStatus.Completed and not StageStatus.Skipped;
                })
                .ToArray();
            if (unresolvedOptional.Length > 0)
            {
                throw new StageDirectApplyValidationException(
                    new[] { $"Complete or explicitly skip required optional predecessor stages first: {string.Join(", ", unresolvedOptional)}." },
                    unresolvedOptional);
            }

            var projectStages = await _db.ProjectStages
                .AsNoTracking()
                .Where(ps => ps.ProjectId == projectId)
                .ToListAsync(ct);

            var stageForWarnings = projectStages.Find(
                ps => string.Equals(ps.StageCode, normalizedStageCode, StringComparison.OrdinalIgnoreCase));

            if (stageForWarnings is not null)
            {
                StageGuardResult guard = StageGuardResult.Allow();

                if (targetStatus == StageStatus.InProgress)
                {
                    var previousStatus = stageForWarnings.Status;
                    stageForWarnings.Status = StageStatus.NotStarted;
                    var context = await _stageRules.BuildContextAsync(projectId, projectStages, ct);
                    stageForWarnings.Status = previousStatus;
                    guard = _stageRules.CanStart(context, stageForWarnings.StageCode);
                }
                else if (targetStatus == StageStatus.Completed)
                {
                    var previousStatus = stageForWarnings.Status;
                    stageForWarnings.Status = StageStatus.InProgress;
                    var context = await _stageRules.BuildContextAsync(projectId, projectStages, ct);
                    stageForWarnings.Status = previousStatus;
                    guard = _stageRules.CanComplete(context, stageForWarnings.StageCode);
                }
                else if (targetStatus == StageStatus.Skipped)
                {
                    var context = await _stageRules.BuildContextAsync(projectId, projectStages, ct);
                    guard = _stageRules.CanSkip(context, stageForWarnings.StageCode);
                }

                if (!guard.Allowed && guard.Reason is not null)
                {
                    warnings.Add(guard.Reason);
                }
            }
        }

        var now = _clock.UtcNow;
        var today = DateOnly.FromDateTime(IstClock.ToIst(now).DateTime);

        // Baseline for D-1d observability: every project stage is tracked here
        // (including any just materialized), and forced predecessor backfill
        // below mutates these same rows.
        var stagesBefore = LifecycleChronologyObserver.Snapshot(project.ProjectStages);

        var pendingRequest = await _db.StageChangeRequests
            .SingleOrDefaultAsync(
                r => r.ProjectId == stage.ProjectId
                    && r.StageCode == stage.StageCode
                    && r.DecisionStatus == PendingDecisionStatus,
                ct);

        var superseded = false;

        var originalStatus = stage.Status;
        var originalActualStart = stage.ActualStart;
        var originalCompletedOn = stage.CompletedOn;

        if (pendingRequest is not null)
        {
            if (!await SupersedeIfStillPendingAsync(pendingRequest, hodUserId, now, ct))
            {
                // Decided by another writer: never overwrite its terminal state or
                // add a second history row. Disposing the scope rolls back.
                throw StageDirectApplyValidationException.FromMessages(
                    "The pending request for this stage was decided while this change was being applied. Reload the stage and try again.");
            }

            superseded = true;

            var supersededLog = new StageChangeLog
            {
                ProjectId = stage.ProjectId,
                StageCode = stage.StageCode,
                Action = SupersededLogAction,
                FromStatus = originalStatus.ToString(),
                ToStatus = pendingRequest.RequestedStatus,
                FromActualStart = originalActualStart,
                ToActualStart = originalActualStart,
                FromCompletedOn = originalCompletedOn,
                ToCompletedOn = originalCompletedOn,
                UserId = hodUserId,
                At = now,
                Note = SupersededNote
            };

            await _db.StageChangeLogs.AddAsync(supersededLog, ct);
        }

        var missingPredecessors = validation.MissingPredecessors?.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray()
            ?? Array.Empty<string>();

        var backfilledStages = new List<string>();

        if (missingPredecessors.Length > 0)
        {
            if (!forceBackfillPredecessors)
            {
                var details = validation.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)).ToList();
                if (details.Count == 0)
                {
                    details.Add("Complete required predecessor stages first.");
                }

                throw new StageDirectApplyValidationException(details, missingPredecessors);
            }

            var predecessors = await _db.ProjectStages
                .Where(ps => ps.ProjectId == projectId && missingPredecessors.Contains(ps.StageCode))
                .ToListAsync(ct);

            var predecessorLookup = predecessors
                .ToDictionary(ps => ps.StageCode, StringComparer.OrdinalIgnoreCase);

            foreach (var predecessorCode in missingPredecessors)
            {
                if (!predecessorLookup.TryGetValue(predecessorCode, out var predecessor))
                {
                    continue;
                }

                if (string.Equals(predecessor.StageCode, StageCodes.IPA, StringComparison.OrdinalIgnoreCase)
                    && await _arppIpaStageAuthority.IsManagedAsync(projectId, ct))
                {
                    continue;
                }
                var predecessorOriginalStatus = predecessor.Status;
                var predecessorOriginalActualStart = predecessor.ActualStart;
                var predecessorOriginalCompletedOn = predecessor.CompletedOn;

                predecessor.Status = StageStatus.Completed;
                // Preserve genuine commencement; a forced completion supplies no completion date.
                predecessor.CompletedOn = null;
                predecessor.IsAutoCompleted = true;
                predecessor.AutoCompletedFromCode = stage.StageCode;
                predecessor.RequiresBackfill = true;

                backfilledStages.Add(predecessor.StageCode);

                var autoBackfillLog = new StageChangeLog
                {
                    ProjectId = predecessor.ProjectId,
                    StageCode = predecessor.StageCode,
                    Action = AutoBackfillLogAction,
                    FromStatus = predecessorOriginalStatus.ToString(),
                    ToStatus = StageStatus.Completed.ToString(),
                    FromActualStart = predecessorOriginalActualStart,
                    ToActualStart = predecessor.ActualStart,
                    FromCompletedOn = predecessorOriginalCompletedOn,
                    ToCompletedOn = null,
                    UserId = hodUserId,
                    At = now,
                    Note = string.Format(AutoBackfillNoteTemplate, stage.StageCode)
                };

                await _db.StageChangeLogs.AddAsync(autoBackfillLog, ct);
            }
        }

        bool authorisedCompletion = false;

        stage.IsAutoCompleted = false;
        stage.AutoCompletedFromCode = null;

        if (isReopen)
        {
            stage.CompletedOn = null;
            if (targetStatus == StageStatus.InProgress)
            {
                var reopenedStartDate = stage.ActualStart ?? date!.Value;
                stage.Status = StageStatus.InProgress;
                stage.ActualStart = reopenedStartDate;
                stage.RequiresBackfill = false;
            }
            else
            {
                stage.Status = StageStatus.NotStarted;
                stage.ActualStart = null;
                stage.RequiresBackfill = false;
            }
        }
        else
        {
            switch (targetStatus)
            {
                case StageStatus.NotStarted:
                    stage.Status = StageStatus.NotStarted;
                    stage.ActualStart = null;
                    stage.CompletedOn = null;
                    stage.RequiresBackfill = false;
                    break;
                case StageStatus.InProgress:
                    stage.Status = StageStatus.InProgress;
                    stage.ActualStart = preservesRecordedStart ? stage.ActualStart ?? date!.Value : date!.Value;
                    stage.CompletedOn = null;
                    stage.RequiresBackfill = false;
                    break;
                case StageStatus.Completed:
                    {
                        stage.Status = StageStatus.Completed;
                        if (!date.HasValue)
                        {
                            // Preserve any known actual start. The authorised
                            // override omits only the authoritative completion
                            // date and therefore creates mandatory backfill.
                            stage.CompletedOn = null;
                            authorisedCompletion = true;
                            stage.RequiresBackfill = true;
                            break;
                        }

                        var completionDate = date.Value;

                        if (startDateWasSubmitted)
                        {
                            // The direct-completion form owns the editable start
                            // date. A blank value deliberately leaves a stage that
                            // has never started without an ActualStart; an existing
                            // start is preserved unless the user supplies a change.
                            if (startDate.HasValue)
                            {
                                stage.ActualStart = startDate.Value;
                            }
                        }
                        stage.CompletedOn = completionDate;

                        stage.RequiresBackfill = false;

                        break;
                    }
                case StageStatus.Blocked:
                    stage.Status = StageStatus.Blocked;
                    stage.CompletedOn = null;
                    stage.RequiresBackfill = false;
                    break;
                case StageStatus.Skipped:
                    stage.Status = StageStatus.Skipped;
                    stage.ActualStart = null;
                    stage.CompletedOn = null;
                    stage.RequiresBackfill = false;
                    break;
                default:
                    stage.Status = targetStatus;
                    stage.RequiresBackfill = false;
                    break;
            }
        }

        if (stage.Status == StageStatus.Completed)
        {
            stage.RequiresBackfill = !stage.CompletedOn.HasValue;
        }

        var finalStatus = stage.Status;
        var finalActualStart = stage.ActualStart;
        var finalCompletedOn = stage.CompletedOn;

        var logNote = CombineNotes(trimmedNote, authorisedCompletion ? AuthorisedCompletionNote : null);

        var directApplyLog = new StageChangeLog
        {
            ProjectId = stage.ProjectId,
            StageCode = stage.StageCode,
            Action = DirectApplyLogAction,
            FromStatus = originalStatus.ToString(),
            ToStatus = finalStatus.ToString(),
            FromActualStart = originalActualStart,
            ToActualStart = finalActualStart,
            FromCompletedOn = originalCompletedOn,
            ToCompletedOn = finalCompletedOn,
            UserId = hodUserId,
            At = now,
            Note = logNote
        };

        var appliedLog = new StageChangeLog
        {
            ProjectId = stage.ProjectId,
            StageCode = stage.StageCode,
            Action = AppliedLogAction,
            FromStatus = originalStatus.ToString(),
            ToStatus = finalStatus.ToString(),
            FromActualStart = originalActualStart,
            ToActualStart = finalActualStart,
            FromCompletedOn = originalCompletedOn,
            ToCompletedOn = finalCompletedOn,
            UserId = hodUserId,
            At = now,
            Note = logNote
        };

        await _db.StageChangeLogs.AddAsync(directApplyLog, ct);
        await _db.StageChangeLogs.AddAsync(appliedLog, ct);
        await _db.SaveChangesAsync(ct);

        // SECTION: Realignment draft creation
        if (stage.Status == StageStatus.Completed
            && stage.PlannedDue.HasValue
            && stage.CompletedOn.HasValue)
        {
            var delayDays = stage.CompletedOn.Value.DayNumber - stage.PlannedDue.Value.DayNumber;
            // Also when it is on time: that can correct a finish a proposal is waiting for.
            await _planRealignment.CreateRealignmentDraftAsync(
                projectId,
                stage.StageCode!,
                delayDays,
                hodUserId,
                ct);
        }
        else if (originalStatus == StageStatus.Completed)
        {
            // Reopened, or its finish date is no longer known: a proposal made for it may not stand.
            await _planRealignment.RecheckFinishesAsync(projectId, new[] { stage.StageCode! }, hodUserId, ct);
        }

        if (authorisedCompletion)
        {
            warnings.Add(AuthorisedCompletionWarning);
        }

        if (superseded)
        {
            warnings.Add("Pending request was superseded by this change.");
        }

        // D-1d: warning-only; it never changes the outcome or the published state.
        await _chronology.ObserveBeforeCommitAsync(
            transaction, "DirectApply", projectId, stage.StageCode,
            stagesBefore, project.ProjectStages, ct);

        // Stage materialisation, predecessor backfill, request supersession, audit logs
        // and any realignment draft are one atomic operation.
        await transaction.CommitAsync(ct);

        return new DirectApplyResult(
            finalStatus.ToString(),
            finalActualStart,
            finalCompletedOn,
            stage.RequiresBackfill,
            backfilledStages.Count,
            backfilledStages.ToArray(),
            warnings.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>
    /// Compare-and-set supersession of the stage's pending request inside the
    /// direct-apply transaction: it changes the request only while it is still
    /// pending, so a request another writer already decided keeps that one state.
    /// </summary>
    private async Task<bool> SupersedeIfStillPendingAsync(
        StageChangeRequest pending,
        string userId,
        DateTimeOffset decidedOn,
        CancellationToken ct)
    {
        if (!_db.Database.IsRelational())
        {
            // EF's in-memory provider has no ExecuteUpdate; it runs no concurrent writers.
            pending.DecisionStatus = SupersededDecisionStatus;
            pending.DecidedByUserId = userId;
            pending.DecidedOn = decidedOn;
            pending.DecisionNote = SupersededNote;
            return true;
        }

        var superseded = await _db.StageChangeRequests
            .Where(item => item.Id == pending.Id && item.DecisionStatus == PendingDecisionStatus)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.DecisionStatus, SupersededDecisionStatus)
                    .SetProperty(item => item.DecidedByUserId, userId)
                    .SetProperty(item => item.DecidedOn, decidedOn)
                    .SetProperty(item => item.DecisionNote, SupersededNote),
                ct);

        // Keep the tracked request equal to the stored row so SaveChanges never rewrites it.
        await _db.Entry(pending).ReloadAsync(ct);
        return superseded == 1;
    }

    private static string? CombineNotes(string? primary, string? secondary)
    {
        if (string.IsNullOrWhiteSpace(primary) && string.IsNullOrWhiteSpace(secondary))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(primary))
        {
            return secondary;
        }

        if (string.IsNullOrWhiteSpace(secondary))
        {
            return primary;
        }

        return string.Create(primary.Length + secondary.Length + 3, (primary, secondary), static (span, state) =>
        {
            var (p, s) = state;
            p.AsSpan().CopyTo(span);
            span[p.Length] = ' ';
            span[p.Length + 1] = '—';
            span[p.Length + 2] = ' ';
            s.AsSpan().CopyTo(span[(p.Length + 3)..]);
        });
    }
}

public sealed record DirectApplyResult(
    string UpdatedStatus,
    DateOnly? ActualStart,
    DateOnly? CompletedOn,
    bool RequiresBackfill,
    int BackfilledCount,
    string[] BackfilledStages,
    string[] Warnings);

public sealed class StageDirectApplyNotFoundException : Exception
{
}

public sealed class StageDirectApplyValidationException : Exception
{
    public StageDirectApplyValidationException(
        IEnumerable<string> details,
        IEnumerable<string>? missingPredecessors = null)
        : base("Stage direct apply validation failed.")
    {
        Details = details?.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct().ToArray()
            ?? Array.Empty<string>();

        MissingPredecessors = missingPredecessors?.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToArray()
            ?? Array.Empty<string>();
    }

    public IReadOnlyList<string> Details { get; }
    public IReadOnlyList<string> MissingPredecessors { get; }

    public static StageDirectApplyValidationException FromMessages(params string[] messages)
        => new(messages ?? Array.Empty<string>(), Array.Empty<string>());
}
