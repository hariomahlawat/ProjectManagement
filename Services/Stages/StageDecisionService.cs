using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ProjectManagement.Infrastructure;
using Microsoft.Extensions.Logging;
using ProjectManagement.Data;
using ProjectManagement.Models.Execution;
using ProjectManagement.Models.Stages;
using ProjectManagement.Services;
using ProjectManagement.Services.Plans;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Authorization;
using ProjectManagement.Services.Approvals;
using ProjectManagement.Services.Arpp;
using ProjectManagement.Utilities;

namespace ProjectManagement.Services.Stages;

public sealed class StageDecisionService
{
    private const string PendingDecisionStatus = "Pending";
    private const string ApprovedDecisionStatus = "Approved";
    private const string RejectedDecisionStatus = "Rejected";
    private const string SupersededDecisionStatus = "Superseded";

    private const string ApprovedLogAction = "Approved";
    private const string RejectedLogAction = "Rejected";
    private const string AppliedLogAction = "Applied";

    // SECTION: Dependencies
    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;
    private readonly StageProgressService _stageProgressService;
    private readonly ILogger<StageDecisionService> _logger;
    private readonly IProjectStageWorkflowPolicy _workflowPolicy;
    private readonly IPlanRealignment _planRealignment;
    private readonly StageApprovalSequenceService? _sequenceService;
    private readonly IArppIpaStageAuthorityService _arppIpaStageAuthority;
    private readonly LifecycleChronologyObserver _chronology;

    public StageDecisionService(
        ApplicationDbContext db,
        IClock clock,
        StageProgressService stageProgressService,
        ILogger<StageDecisionService> logger,
        IProjectStageWorkflowPolicy workflowPolicy,
        IPlanRealignment? planRealignment = null,
        StageApprovalSequenceService? sequenceService = null,
        IArppIpaStageAuthorityService? arppIpaStageAuthority = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _stageProgressService = stageProgressService ?? throw new ArgumentNullException(nameof(stageProgressService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _workflowPolicy = workflowPolicy ?? throw new ArgumentNullException(nameof(workflowPolicy));
        _planRealignment = planRealignment ?? new NullPlanRealignment();
        _sequenceService = sequenceService;
        _arppIpaStageAuthority = arppIpaStageAuthority ?? new ArppIpaStageAuthorityService(db);
        _chronology = new LifecycleChronologyObserver(db, workflowPolicy, _arppIpaStageAuthority, logger);
    }

    public async Task<StageDecisionResult> DecideAsync(
        StageDecisionInput input,
        string decisionUserId,
        bool isAdmin,
        bool isHoD,
        CancellationToken cancellationToken = default)
    {
        if (input is null)
        {
            throw new ArgumentNullException(nameof(input));
        }

        if (string.IsNullOrWhiteSpace(decisionUserId))
        {
            throw new ArgumentException("A valid user identifier is required.", nameof(decisionUserId));
        }

        var connectionHash = ConnectionStringHasher.Hash(
            _db.Database.IsRelational() ? _db.Database.GetConnectionString() : null);

        _logger.LogInformation(
            "Stage decision started. RequestId={RequestId}, User={UserId}, ConnHash={ConnHash}",
            input.RequestId,
            decisionUserId,
            connectionHash);

        // SECTION: Authorization guard
        // Decision authority is role-based (Admin or any HoD) and does not depend
        // on mutable project state, so it needs no in-transaction re-read.
        if (!ApprovalAuthorization.CanApproveProjectChanges(isAdmin, isHoD))
        {
            _logger.LogWarning(
                "Stage decision forbidden due to role. RequestId={RequestId}, UserId={UserId}, ConnHash={ConnHash}",
                input.RequestId,
                decisionUserId,
                connectionHash);
            return StageDecisionResult.NotHeadOfDepartment();
        }

        // Routing read only: the project to lock. Nothing decision-critical is
        // taken from it; everything below is re-read under protection.
        var projectId = await _db.StageChangeRequests
            .AsNoTracking()
            .Where(item => item.Id == input.RequestId)
            .Select(item => (int?)item.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);

        if (projectId is null)
        {
            _logger.LogWarning(
                "Stage decision request not found. RequestId={RequestId}, ConnHash={ConnHash}",
                input.RequestId,
                connectionHash);
            return StageDecisionResult.RequestNotFound();
        }

        // SECTION: Protection (lock order: project gate, then stage rows, then the request row)
        // Approval and rejection both serialize with every gated timeline writer
        // (plan publication, direct apply, direct Actual correction, lifecycle
        // request submission). Stage rows are locked FOR UPDATE on PostgreSQL so
        // writers outside the gate (ARPP synchronization) cannot change them
        // between validation and publication. The rows are loaded here, inside the
        // lock, so every later read of them in this context sees protected values.
        await using var transaction = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        await PlanRevisionConsistency.LockProjectAsync(_db, projectId.Value, cancellationToken);
        var projectStages = await ActualFactPublisher.LoadProjectStagesForUpdateAsync(_db, projectId.Value, cancellationToken);

        var request = await _db.StageChangeRequests
            .SingleOrDefaultAsync(r => r.Id == input.RequestId, cancellationToken);

        if (request is null)
        {
            return StageDecisionResult.RequestNotFound();
        }

        var stage = projectStages.SingleOrDefault(
            s => string.Equals(s.StageCode, request.StageCode, StringComparison.OrdinalIgnoreCase));

        if (stage is null)
        {
            _logger.LogWarning(
                "Stage decision stage not found. RequestId={RequestId}, ProjectId={ProjectId}, StageCode={StageCode}, ConnHash={ConnHash}",
                input.RequestId,
                request.ProjectId,
                request.StageCode,
                connectionHash);
            return StageDecisionResult.StageNotFound();
        }

        stage.Project ??= await _db.Projects.SingleOrDefaultAsync(p => p.Id == stage.ProjectId, cancellationToken);

        // A project in Trash takes no decisions; they wait until it is restored.
        if (stage.Project is { IsDeleted: true })
        {
            return StageDecisionResult.StageNotFound();
        }

        if (!string.Equals(request.DecisionStatus, PendingDecisionStatus, StringComparison.Ordinal))
        {
            _logger.LogInformation(
                "Stage decision already processed. RequestId={RequestId}, Status={DecisionStatus}, ConnHash={ConnHash}",
                input.RequestId,
                request.DecisionStatus,
                connectionHash);
            return StageDecisionResult.AlreadyDecided();
        }

        var trimmedNote = string.IsNullOrWhiteSpace(input.DecisionNote) ? null : input.DecisionNote.Trim();
        var now = _clock.UtcNow;

        var beforeStatus = stage.Status;
        var beforeActualStart = stage.ActualStart;
        var beforeCompletedOn = stage.CompletedOn;

        if (input.Action == StageDecisionAction.Reject)
        {
            if (!await TryClaimAsync(request, RejectedDecisionStatus, decisionUserId, now, trimmedNote, cancellationToken))
            {
                return StageDecisionResult.AlreadyDecided();
            }

            // Rejection publishes no lifecycle change; its history records the
            // protected stage state it was decided against.
            var rejectionLog = new StageChangeLog
            {
                ProjectId = stage.ProjectId,
                StageCode = stage.StageCode,
                Action = RejectedLogAction,
                FromStatus = stage.Status.ToString(),
                ToStatus = stage.Status.ToString(),
                FromActualStart = stage.ActualStart,
                ToActualStart = stage.ActualStart,
                FromCompletedOn = stage.CompletedOn,
                ToCompletedOn = stage.CompletedOn,
                UserId = decisionUserId,
                At = now,
                Note = trimmedNote
            };

            await _db.StageChangeLogs.AddAsync(rejectionLog, cancellationToken);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            LogPostCommitErrors(transaction, request.Id);

            _logger.LogInformation(
                "Stage decision rejected. RequestId={RequestId}, ProjectId={ProjectId}, StageCode={StageCode}, UserId={UserId}, ConnHash={ConnHash}",
                input.RequestId,
                stage.ProjectId,
                stage.StageCode,
                decisionUserId,
                connectionHash);

            return StageDecisionResult.Success(beforeStatus, beforeActualStart, beforeCompletedOn);
        }

        // SECTION: Approval validation against protected state
        if (string.Equals(stage.StageCode, StageCodes.IPA, StringComparison.OrdinalIgnoreCase) &&
            await _arppIpaStageAuthority.IsManagedAsync(stage.ProjectId, cancellationToken))
        {
            return StageDecisionResult.ValidationFailed(ArppManagedIpaStageException.UserMessage);
        }

        if (!Enum.TryParse<StageStatus>(request.RequestedStatus, ignoreCase: true, out var requestedStatus))
        {
            _logger.LogWarning(
                "Stage decision invalid status. RequestId={RequestId}, RequestedStatus={RequestedStatus}, ConnHash={ConnHash}",
                input.RequestId,
                request.RequestedStatus,
                connectionHash);
            return StageDecisionResult.ValidationFailed("The requested status is not recognised.");
        }

        if (stage.Status == requestedStatus)
        {
            _logger.LogInformation(
                "Stage decision redundant. RequestId={RequestId}, StageCode={StageCode}, Status={Status}, ConnHash={ConnHash}",
                input.RequestId,
                stage.StageCode,
                requestedStatus,
                connectionHash);
            return StageDecisionResult.ValidationFailed("The project stage already has the requested status.");
        }

        if (_sequenceService is not null)
        {
            var assessment = await _sequenceService.AssessRequestAsync(request.Id, cancellationToken);
            if (assessment is null)
            {
                return StageDecisionResult.RequestNotFound();
            }

            if (!assessment.CanApprove)
            {
                return StageDecisionResult.ValidationFailed(assessment.Message);
            }
        }

        var warnings = new List<string>();
        DateOnly? effectiveDate = request.RequestedDate;
        DateOnly? carriedForwardStart = null;

        if (requestedStatus == StageStatus.Completed)
        {
            if (!request.RequestedDate.HasValue)
            {
                return StageDecisionResult.ValidationFailed(
                    "A completion date is required when approving completion.");
            }

            carriedForwardStart = request.RequestedStartDate
                ?? stage.ActualStart
                ?? await FindCarriedForwardStartAsync(request, cancellationToken);

            if (carriedForwardStart.HasValue && request.RequestedDate.Value < carriedForwardStart.Value)
            {
                return StageDecisionResult.ValidationFailed("Completion date cannot be before the recorded or proposed start date. Revise the request; no dates were changed.");
            }
        }

        if (requestedStatus is StageStatus.InProgress or StageStatus.Completed)
        {
            var incompletePredecessors = await FindIncompletePredecessorsAsync(
                stage.ProjectId,
                stage.StageCode,
                cancellationToken);

            if (incompletePredecessors.Count > 0)
            {
                return StageDecisionResult.ValidationFailed(
                    $"Approve or resolve the required predecessor stage{(incompletePredecessors.Count == 1 ? string.Empty : "s")} first: {string.Join(", ", incompletePredecessors)}.");
            }
        }

        // Revalidate approved facts against published IPA authority. This also
        // rejects old reopen proposals that name a different start than the one
        // this transition must preserve.
        var validation = await new StageValidationService(_db, _clock, _workflowPolicy, _arppIpaStageAuthority)
            .ValidateAsync(stage.ProjectId, stage.StageCode, request.RequestedStatus,
                effectiveDate, requestedStatus == StageStatus.Completed ? carriedForwardStart
                    : requestedStatus == StageStatus.InProgress ? request.RequestedStartDate : null,
                isHoD: true, cancellationToken);
        if (!validation.IsValid)
        {
            return StageDecisionResult.ValidationFailed(string.Join(" ", validation.Errors.Concat(
                validation.MissingPredecessors.Select(code => $"Resolve required predecessor {code} first."))));
        }

        // SECTION: Atomic publication
        // Every project stage is locked and tracked, so the completion cascade
        // mutates these same rows; this is the baseline for D-1d observability.
        var stagesBefore = LifecycleChronologyObserver.Snapshot(projectStages);

        // Claim the still-pending request before changing lifecycle state. Every
        // write below (claim, stage state, cascade history, decision history and
        // any realignment proposal) commits together or rolls back together.
        if (!await TryClaimAsync(request, ApprovedDecisionStatus, decisionUserId, now, decisionNote: null, cancellationToken))
        {
            return StageDecisionResult.AlreadyDecided();
        }

        if (requestedStatus == StageStatus.Completed && carriedForwardStart.HasValue)
        {
            stage.ActualStart = carriedForwardStart;
        }

        try
        {
            await _stageProgressService.UpdateStageStatusAsync(
                stage.ProjectId,
                stage.StageCode,
                requestedStatus,
                effectiveDate,
                requestedStatus == StageStatus.Completed ? request.RequestedStartDate : null,
                preserveBlankStartOnCompletion: requestedStatus == StageStatus.Completed,
                userId: decisionUserId,
                cancellationToken: cancellationToken,
                recordHistory: false);
        }
        catch (InvalidOperationException ex)
        {
            // Disposing the scope rolls back the claim and any partial changes.
            _logger.LogWarning(
                ex,
                "Stage decision validation failed. RequestId={RequestId}, ProjectId={ProjectId}, StageCode={StageCode}",
                input.RequestId,
                stage.ProjectId,
                stage.StageCode);
            return StageDecisionResult.ValidationFailed(ex.Message);
        }

        await _db.Entry(stage).ReloadAsync(cancellationToken);

        var afterStatus = stage.Status;
        var afterActualStart = stage.ActualStart;
        var afterCompletedOn = stage.CompletedOn;
        var finalNote = CombineNoteAndWarnings(trimmedNote, warnings);

        request.DecisionStatus = ApprovedDecisionStatus;
        request.DecidedByUserId = decisionUserId;
        request.DecidedOn = now;
        request.DecisionNote = finalNote;

        var approvedLog = new StageChangeLog
        {
            ProjectId = stage.ProjectId,
            StageCode = stage.StageCode,
            Action = ApprovedLogAction,
            FromStatus = beforeStatus.ToString(),
            ToStatus = afterStatus.ToString(),
            FromActualStart = beforeActualStart,
            ToActualStart = afterActualStart,
            FromCompletedOn = beforeCompletedOn,
            ToCompletedOn = afterCompletedOn,
            UserId = decisionUserId,
            At = now,
            Note = finalNote
        };

        var appliedLog = new StageChangeLog
        {
            ProjectId = stage.ProjectId,
            StageCode = stage.StageCode,
            Action = AppliedLogAction,
            FromStatus = beforeStatus.ToString(),
            ToStatus = afterStatus.ToString(),
            FromActualStart = beforeActualStart,
            ToActualStart = afterActualStart,
            FromCompletedOn = beforeCompletedOn,
            ToCompletedOn = afterCompletedOn,
            UserId = decisionUserId,
            At = now,
            Note = finalNote
        };

        await _db.StageChangeLogs.AddAsync(approvedLog, cancellationToken);
        await _db.StageChangeLogs.AddAsync(appliedLog, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        // SECTION: Realignment draft creation
        if (stage.Status == StageStatus.Completed
            && stage.PlannedDue.HasValue
            && stage.CompletedOn.HasValue)
        {
            var delayDays = stage.CompletedOn.Value.DayNumber - stage.PlannedDue.Value.DayNumber;
            // Also when it is on time: that can correct a finish a proposal is waiting for.
            await _planRealignment.CreateRealignmentDraftAsync(
                stage.ProjectId,
                stage.StageCode!,
                delayDays,
                decisionUserId,
                cancellationToken);
        }
        else if (beforeStatus == StageStatus.Completed)
        {
            // Reopened, or its finish date is no longer known: a proposal made for it may not stand.
            await _planRealignment.RecheckFinishesAsync(stage.ProjectId, new[] { stage.StageCode! }, decisionUserId, cancellationToken);
        }

        // D-1d: warning-only; it never changes the decision or the published state.
        await _chronology.ObserveBeforeCommitAsync(
            transaction, "LifecycleApproval", stage.ProjectId, stage.StageCode,
            stagesBefore, projectStages, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        LogPostCommitErrors(transaction, request.Id);

        _logger.LogInformation(
            "Stage decision approved. RequestId={RequestId}, ProjectId={ProjectId}, StageCode={StageCode}, UserId={UserId}, ConnHash={ConnHash}, Warnings={WarningCount}",
            input.RequestId,
            stage.ProjectId,
            stage.StageCode,
            decisionUserId,
            connectionHash,
            warnings.Count);

        return StageDecisionResult.Success(afterStatus, afterActualStart, afterCompletedOn, warnings);
    }

    /// <summary>
    /// Compare-and-set claim of a still-pending request inside the decision
    /// transaction. On a relational store the conditional UPDATE also takes the
    /// request row lock, so a competing decision or supersession that observed
    /// the same Pending row cannot also succeed.
    /// </summary>
    private async Task<bool> TryClaimAsync(
        StageChangeRequest request,
        string decidedStatus,
        string decisionUserId,
        DateTimeOffset decidedOn,
        string? decisionNote,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsRelational())
        {
            // EF's in-memory provider has no ExecuteUpdate; it runs no concurrent writers.
            request.DecisionStatus = decidedStatus;
            request.DecidedByUserId = decisionUserId;
            request.DecidedOn = decidedOn;
            request.DecisionNote = decisionNote;
            return true;
        }

        var claimed = await _db.StageChangeRequests
            .Where(item => item.Id == request.Id && item.DecisionStatus == PendingDecisionStatus)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(item => item.DecisionStatus, decidedStatus)
                    .SetProperty(item => item.DecidedByUserId, decisionUserId)
                    .SetProperty(item => item.DecidedOn, decidedOn)
                    .SetProperty(item => item.DecisionNote, decisionNote),
                cancellationToken);

        if (claimed != 1)
        {
            return false;
        }

        await _db.Entry(request).ReloadAsync(cancellationToken);
        return true;
    }

    private void LogPostCommitErrors(RelationalTransactionScope transaction, int requestId)
    {
        foreach (var error in transaction.PostCommitErrors)
        {
            _logger.LogError(
                error,
                "A post-commit side effect failed after stage decision {RequestId} committed; the decision stands.",
                requestId);
        }
    }

    private Task<DateOnly?> FindCarriedForwardStartAsync(
        StageChangeRequest completionRequest,
        CancellationToken cancellationToken)
    {
        return _db.StageChangeRequests
            .AsNoTracking()
            .Where(item =>
                item.ProjectId == completionRequest.ProjectId
                && item.StageCode == completionRequest.StageCode
                && item.RequestedStatus == StageStatus.InProgress.ToString()
                && item.RequestedDate.HasValue
                && item.RequestedOn < completionRequest.RequestedOn
                && item.DecisionStatus == SupersededDecisionStatus)
            .OrderByDescending(item => item.RequestedOn)
            .ThenByDescending(item => item.Id)
            .Select(item => item.RequestedDate)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<string>> FindIncompletePredecessorsAsync(
        int projectId,
        string stageCode,
        CancellationToken cancellationToken)
    {
        var workflow = await _workflowPolicy.GetAsync(projectId, cancellationToken);
        var required = workflow.RequiredPredecessorClosure(stageCode);

        if (required.Count == 0)
        {
            return Array.Empty<string>();
        }

        var predecessors = await _db.ProjectStages
            .Where(ps => ps.ProjectId == projectId && required.Contains(ps.StageCode))
            .Select(ps => new { ps.StageCode, ps.Status })
            .ToListAsync(cancellationToken);

        var ipaAuthority = await _arppIpaStageAuthority.ResolveAsync(projectId, cancellationToken);
        var incomplete = new List<string>();

        foreach (var code in required)
        {
            var match = predecessors.FirstOrDefault(
                p => string.Equals(p.StageCode, code, StringComparison.OrdinalIgnoreCase));

            var effective = StageEffectiveState.Resolve(code,
                match is null ? null : new StageChronologyState(match.Status, null), ipaAuthority);
            if (effective is null || effective.Status is not StageStatus.Completed and not StageStatus.Skipped)
            {
                incomplete.Add(code);
            }
        }

        return incomplete;
    }

    private static string? CombineNoteAndWarnings(string? note, IReadOnlyList<string> warnings)
    {
        if (warnings.Count == 0)
        {
            return note;
        }

        var warningText = string.Join(Environment.NewLine, warnings.Select(w => $"Warning: {w}"));

        if (string.IsNullOrEmpty(note))
        {
            return warningText;
        }

        return note + Environment.NewLine + warningText;
    }
}

public sealed record StageDecisionInput(int RequestId, StageDecisionAction Action, string? DecisionNote);

public enum StageDecisionAction
{
    Approve,
    Reject
}

public sealed record StageDecisionStageSnapshot(StageStatus Status, DateOnly? ActualStart, DateOnly? CompletedOn);

public sealed record StageDecisionResult
{
    private StageDecisionResult(
        StageDecisionOutcome outcome,
        string? error,
        IReadOnlyList<string>? warnings,
        StageDecisionStageSnapshot? stage)
    {
        Outcome = outcome;
        Error = error;
        Warnings = warnings ?? Array.Empty<string>();
        Stage = stage;
    }

    public StageDecisionOutcome Outcome { get; }
    public string? Error { get; }
    public IReadOnlyList<string> Warnings { get; }

    public StageDecisionStageSnapshot? Stage { get; }

    public static StageDecisionResult Success(
        StageStatus status,
        DateOnly? actualStart,
        DateOnly? completedOn,
        IReadOnlyList<string>? warnings = null)
        => new(
            StageDecisionOutcome.Success,
            null,
            warnings,
            new StageDecisionStageSnapshot(status, actualStart, completedOn));

    public static StageDecisionResult NotHeadOfDepartment()
        => new(StageDecisionOutcome.NotHeadOfDepartment, null, Array.Empty<string>(), null);

    public static StageDecisionResult RequestNotFound()
        => new(StageDecisionOutcome.RequestNotFound, null, Array.Empty<string>(), null);

    public static StageDecisionResult StageNotFound()
        => new(StageDecisionOutcome.StageNotFound, null, Array.Empty<string>(), null);

    public static StageDecisionResult AlreadyDecided()
        => new(StageDecisionOutcome.AlreadyDecided, null, Array.Empty<string>(), null);

    public static StageDecisionResult ValidationFailed(string message)
        => new(StageDecisionOutcome.ValidationFailed, message, Array.Empty<string>(), null);
}

public enum StageDecisionOutcome
{
    Success,
    NotHeadOfDepartment,
    RequestNotFound,
    StageNotFound,
    AlreadyDecided,
    ValidationFailed
}
