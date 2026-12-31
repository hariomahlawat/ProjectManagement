using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Areas.ProjectOfficeReports.Application;
using ProjectManagement.Areas.ProjectOfficeReports.Domain;
using ProjectManagement.Data;
using ProjectManagement.Helpers;
using ProjectManagement.Models.Plans;
using ProjectManagement.Services.Activities;
using ProjectManagement.Services.Authorization;
using ProjectManagement.Services.Documents;
using ProjectManagement.Services.Plans;
using ProjectManagement.Services.Projects;
using ProjectManagement.Services.Stages;
using ProjectManagement.ViewModels;

namespace ProjectManagement.Services.Approvals;

/// <summary>
/// Routes central approval decisions to the owning domain service. Expected business
/// validation and concurrency failures are translated into controlled outcomes so the
/// Decision Centre never exposes an exception page for a normal decision conflict.
/// </summary>
public sealed class ApprovalDecisionService
{
    private readonly ApplicationDbContext _db;
    private readonly StageDecisionService _stageDecisionService;
    private readonly ProjectMetaChangeDecisionService _metaDecisionService;
    private readonly PlanApprovalService _planApprovalService;
    private readonly IDocumentDecisionService _documentDecisionService;
    private readonly ProjectTotService _totService;
    private readonly ProliferationSubmissionService _proliferationService;
    private readonly IActivityDeleteRequestService _activityDeleteService;
    private readonly TrainingWriteService _trainingWriteService;
    private readonly RepositoryDocumentDeleteApprovalService _repositoryDeleteService;
    private readonly ActualCorrectionProposalService? _actualCorrections;
    private readonly ILogger<ApprovalDecisionService> _logger;

    public ApprovalDecisionService(
        ApplicationDbContext db,
        StageDecisionService stageDecisionService,
        ProjectMetaChangeDecisionService metaDecisionService,
        PlanApprovalService planApprovalService,
        IDocumentDecisionService documentDecisionService,
        ProjectTotService totService,
        ProliferationSubmissionService proliferationService,
        IActivityDeleteRequestService activityDeleteService,
        TrainingWriteService trainingWriteService,
        RepositoryDocumentDeleteApprovalService repositoryDeleteService,
        ILogger<ApprovalDecisionService> logger,
        ActualCorrectionProposalService? actualCorrections = null)
    {
        _actualCorrections = actualCorrections;
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _stageDecisionService = stageDecisionService ?? throw new ArgumentNullException(nameof(stageDecisionService));
        _metaDecisionService = metaDecisionService ?? throw new ArgumentNullException(nameof(metaDecisionService));
        _planApprovalService = planApprovalService ?? throw new ArgumentNullException(nameof(planApprovalService));
        _documentDecisionService = documentDecisionService ?? throw new ArgumentNullException(nameof(documentDecisionService));
        _totService = totService ?? throw new ArgumentNullException(nameof(totService));
        _proliferationService = proliferationService ?? throw new ArgumentNullException(nameof(proliferationService));
        _activityDeleteService = activityDeleteService ?? throw new ArgumentNullException(nameof(activityDeleteService));
        _trainingWriteService = trainingWriteService ?? throw new ArgumentNullException(nameof(trainingWriteService));
        _repositoryDeleteService = repositoryDeleteService ?? throw new ArgumentNullException(nameof(repositoryDeleteService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<ApprovalDecisionResult> DecideAsync(
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(user);

        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ApprovalDecisionResult.Forbidden("A signed-in user context is required.");
        }

        var isAdmin = user.IsInRole("Admin");
        var isHoD = user.IsInRole("HoD");
        if (!ApprovalAuthorization.CanApproveProjectChanges(isAdmin, isHoD))
        {
            return ApprovalDecisionResult.Forbidden("Only Admin or HoD users can decide approval requests.");
        }

        if (request.Decision == ApprovalDecisionAction.Reject && string.IsNullOrWhiteSpace(request.Remarks))
        {
            return ApprovalDecisionResult.ValidationFailed("A rejection reason is required.");
        }

        try
        {
            if (await IsOnTrashedProjectAsync(request, cancellationToken))
            {
                return ApprovalDecisionResult.ValidationFailed(
                    "This project is in Trash, so its requests cannot be decided. They wait here again if it is restored.");
            }

            return request.ApprovalType switch
            {
                ApprovalQueueType.StageChange => await DecideStageChangeAsync(request, userId, isAdmin, isHoD, cancellationToken),
                ApprovalQueueType.ProjectMeta => await DecideMetaChangeAsync(request, userId, isAdmin, isHoD, cancellationToken),
                ApprovalQueueType.PlanApproval => await DecidePlanApprovalAsync(request, userId, isAdmin, isHoD, cancellationToken),
                ApprovalQueueType.DocRequest => await DecideDocumentRequestAsync(request, userId, isAdmin, isHoD, cancellationToken),
                ApprovalQueueType.TotRequest => await DecideTotRequestAsync(request, userId, isAdmin, isHoD, cancellationToken),
                ApprovalQueueType.ProliferationYearly => await DecideProliferationYearlyAsync(request, user, cancellationToken),
                ApprovalQueueType.ProliferationGranular => await DecideProliferationGranularAsync(request, user, cancellationToken),
                ApprovalQueueType.ActivityDelete => await DecideActivityDeleteAsync(request, cancellationToken),
                ApprovalQueueType.TrainingDelete => await DecideTrainingDeleteAsync(request, userId, cancellationToken),
                ApprovalQueueType.RepositoryDocumentDelete => await DecideRepositoryDocumentDeleteAsync(request, userId, cancellationToken),
                ApprovalQueueType.ActualCorrection => await DecideActualCorrectionAsync(request, user, userId, cancellationToken),
                _ => ApprovalDecisionResult.ValidationFailed("Unsupported approval type.")
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DbUpdateConcurrencyException ex)
        {
            _logger.LogWarning(ex, "Concurrent approval decision detected. Type={ApprovalType}, RequestId={RequestId}", request.ApprovalType, request.RequestId);
            return ApprovalDecisionResult.AlreadyDecided("This request changed while you were reviewing it. Refresh the Decision Centre and try again.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected approval decision failure. Type={ApprovalType}, RequestId={RequestId}", request.ApprovalType, request.RequestId);
            return ApprovalDecisionResult.Error("The request could not be processed. No decision was recorded. Refresh and try again.");
        }
    }

    // The queue leaves these out; this answers a page that was open before the project went to Trash.
    private async Task<bool> IsOnTrashedProjectAsync(ApprovalDecisionRequest request, CancellationToken cancellationToken)
    {
        var isGuid = Guid.TryParse(request.RequestId, out var guid);
        if (!int.TryParse(request.RequestId, out var id) && !isGuid)
        {
            return false;
        }

        IQueryable<int>? projectIds = request.ApprovalType switch
        {
            ApprovalQueueType.StageChange => _db.StageChangeRequests.Where(r => r.Id == id).Select(r => r.ProjectId),
            ApprovalQueueType.ProjectMeta => _db.ProjectMetaChangeRequests.Where(r => r.Id == id).Select(r => r.ProjectId),
            ApprovalQueueType.PlanApproval => _db.PlanVersions.Where(r => r.Id == id).Select(r => r.ProjectId),
            ApprovalQueueType.DocRequest => _db.ProjectDocumentRequests.Where(r => r.Id == id).Select(r => r.ProjectId),
            ApprovalQueueType.ProliferationYearly => _db.ProliferationYearlies.Where(r => r.Id == guid).Select(r => r.ProjectId),
            ApprovalQueueType.ProliferationGranular => _db.ProliferationGranularEntries.Where(r => r.Id == guid).Select(r => r.ProjectId),
            _ => null
        };

        return projectIds is not null &&
            await _db.Projects.AnyAsync(project => project.IsDeleted && projectIds.Contains(project.Id), cancellationToken);
    }

    private async Task<ApprovalDecisionResult> DecideStageChangeAsync(
        ApprovalDecisionRequest request,
        string userId,
        bool isAdmin,
        bool isHoD,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid stage change request identifier.");
        }

        var input = new StageDecisionInput(
            id,
            request.Decision == ApprovalDecisionAction.Approve ? StageDecisionAction.Approve : StageDecisionAction.Reject,
            request.Remarks);

        var result = await _stageDecisionService.DecideAsync(input, userId, isAdmin, isHoD, cancellationToken);
        return result.Outcome switch
        {
            StageDecisionOutcome.Success => ApprovalDecisionResult.Success(request.Decision == ApprovalDecisionAction.Approve
                ? "Stage request approved. Dependent requests have been re-evaluated."
                : "Stage request rejected. Dependent requests have been re-evaluated."),
            StageDecisionOutcome.NotHeadOfDepartment => ApprovalDecisionResult.Forbidden("Only Admin or HoD users can decide stage changes."),
            StageDecisionOutcome.RequestNotFound => ApprovalDecisionResult.NotFound("Stage request not found."),
            StageDecisionOutcome.StageNotFound => ApprovalDecisionResult.NotFound("The requested project stage no longer exists."),
            StageDecisionOutcome.AlreadyDecided => ApprovalDecisionResult.AlreadyDecided("This request is no longer pending."),
            StageDecisionOutcome.ValidationFailed => ApprovalDecisionResult.ValidationFailed(result.Error ?? "The stage request is not ready for approval."),
            _ => ApprovalDecisionResult.Error("The stage request could not be processed.")
        };
    }

    private async Task<ApprovalDecisionResult> DecideActualCorrectionAsync(
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        string userId,
        CancellationToken cancellationToken)
    {
        if (_actualCorrections is null
            || !int.TryParse(request.RequestId, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid actual correction identifier.");
        }

        if (request.SubmittedOn is null)
        {
            return ApprovalDecisionResult.AlreadyDecided("This page is out of date. Refresh the Decision Centre and review the correction again.");
        }

        // Only to find the project gate to take; the service re-reads the revision under it
        // and refuses a revision of any other project.
        var projectId = await _db.ActualCorrectionRevisions.AsNoTracking()
            .Where(revision => revision.Id == id)
            .Select(revision => (int?)revision.ProjectId)
            .SingleOrDefaultAsync(cancellationToken);
        if (projectId is null)
        {
            return ApprovalDecisionResult.NotFound("Actual correction not found.");
        }

        var decision = new ActualCorrectionDecision(projectId.Value, id, request.SubmittedOn.Value, Remarks: request.Remarks);
        var reviewer = ActualWriteActor.FromPrincipal(user, userId);
        var result = request.Decision == ApprovalDecisionAction.Approve
            ? await _actualCorrections.ApproveAsync(decision, reviewer, cancellationToken)
            : await _actualCorrections.RejectAsync(decision, reviewer, cancellationToken);

        return ToApprovalResult(result);
    }

    /// <summary>Decision Centre wording for an Actual correction decision; success only when committed.</summary>
    internal static ApprovalDecisionResult ToApprovalResult(ActualCorrectionDecisionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var details = result.Errors is { Count: > 0 } errors ? " " + string.Join(" ", errors) : string.Empty;
        var stages = result.StageCodes is { Count: > 0 } codes ? string.Join(", ", codes) : null;
        return result.Outcome switch
        {
            ActualCorrectionDecisionOutcome.Approved => ApprovalDecisionResult.Success(
                $"Actual correction revision {result.Revision!.RevisionNo} approved. Official dates were updated for {stages}."),
            ActualCorrectionDecisionOutcome.Rejected => ApprovalDecisionResult.Success(
                $"Actual correction revision {result.Revision!.RevisionNo} rejected. Official dates are unchanged."),
            ActualCorrectionDecisionOutcome.NotActionable => ApprovalDecisionResult.AlreadyDecided(
                "This correction was withdrawn, replaced or already decided. Refresh the Decision Centre and review the latest version."),
            ActualCorrectionDecisionOutcome.SourceChanged => ApprovalDecisionResult.ValidationFailed(
                $"Official dates changed after this correction was submitted{(stages is null ? "" : $" ({stages})")}. Nothing was approved. The Project Officer must revise it, or you can reject it."),
            ActualCorrectionDecisionOutcome.Invalid => ApprovalDecisionResult.ValidationFailed(
                "The proposed dates are no longer valid. Nothing was approved." + details),
            ActualCorrectionDecisionOutcome.LifecycleConflict => ApprovalDecisionResult.ValidationFailed(
                "This correction conflicts with a pending lifecycle update. Decide that update first, or ask the Project Officer to revise. Nothing was approved." + details),
            ActualCorrectionDecisionOutcome.SelfDecisionForbidden => ApprovalDecisionResult.Forbidden(
                "You submitted this correction. Another HoD or Admin must decide it."),
            ActualCorrectionDecisionOutcome.ProjectUnavailable => ApprovalDecisionResult.NotFound("The project was not found or has been deleted."),
            _ => ApprovalDecisionResult.Forbidden("Only Admin or HoD users can decide actual corrections.")
        };
    }

    private async Task<ApprovalDecisionResult> DecideMetaChangeAsync(
        ApprovalDecisionRequest request,
        string userId,
        bool isAdmin,
        bool isHoD,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid project information request identifier.");
        }

        var result = await _metaDecisionService.DecideAsync(
            new ProjectMetaDecisionInput(
                id,
                request.Decision == ApprovalDecisionAction.Approve ? ProjectMetaDecisionAction.Approve : ProjectMetaDecisionAction.Reject,
                request.Remarks),
            new ProjectMetaDecisionUser(userId, isAdmin, isHoD),
            cancellationToken);

        return result.Outcome switch
        {
            ProjectMetaDecisionOutcome.Success => ApprovalDecisionResult.Success(),
            ProjectMetaDecisionOutcome.Forbidden => ApprovalDecisionResult.Forbidden("You are not authorised to decide this request."),
            ProjectMetaDecisionOutcome.RequestNotFound => ApprovalDecisionResult.NotFound("Project information request not found."),
            ProjectMetaDecisionOutcome.AlreadyDecided => ApprovalDecisionResult.AlreadyDecided("This request is no longer pending."),
            ProjectMetaDecisionOutcome.ValidationFailed => ApprovalDecisionResult.ValidationFailed(result.Error ?? "The requested project changes are no longer valid."),
            _ => ApprovalDecisionResult.Error("The project information request could not be processed.")
        };
    }

    private async Task<ApprovalDecisionResult> DecidePlanApprovalAsync(
        ApprovalDecisionRequest request,
        string userId,
        bool isAdmin,
        bool isHoD,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid timeline approval identifier.");
        }

        var selectedPlan = await _db.PlanVersions
            .AsNoTracking()
            .Where(plan => plan.Id == id)
            .Select(plan => new { plan.Id, plan.ProjectId, plan.Status })
            .SingleOrDefaultAsync(cancellationToken);

        if (selectedPlan is null)
        {
            return ApprovalDecisionResult.NotFound("Timeline request not found.");
        }

        if (selectedPlan.Status != PlanVersionStatus.PendingApproval)
        {
            return ApprovalDecisionResult.AlreadyDecided("This timeline request is no longer pending.");
        }

        // Preserve the Decision Centre's specific supersession feedback. The exact-version
        // service repeats the actionability check inside the decision transaction.
        var currentPendingId = await PlanRevisionConsistency.ActionablePending(_db)
            .AsNoTracking()
            .Where(plan => plan.ProjectId == selectedPlan.ProjectId)
            .OrderByDescending(plan => plan.SubmittedOn)
            .ThenByDescending(plan => plan.VersionNo)
            .Select(plan => (int?)plan.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (currentPendingId != selectedPlan.Id)
        {
            return ApprovalDecisionResult.ValidationFailed("A newer timeline submission exists. Open the latest request before deciding.");
        }

        try
        {
            if (request.Decision == ApprovalDecisionAction.Approve)
            {
                var approved = await _planApprovalService.ApproveVersionAsync(
                    selectedPlan.Id, userId, isAdmin, isHoD, cancellationToken,
                    expectedProjectId: selectedPlan.ProjectId,
                    verifySubmissionIdentity: true, expectedSubmittedOn: request.SubmittedOn);
                return approved
                    ? ApprovalDecisionResult.Success("Timeline approved and activated.")
                    : ApprovalDecisionResult.AlreadyDecided("This timeline submission changed or is no longer actionable. Refresh and review it again.");
            }

            var isAutomatic = await _planApprovalService.IsAutomaticAsync(selectedPlan.Id, cancellationToken);
            var rejected = await _planApprovalService.RejectVersionAsync(
                selectedPlan.Id,
                userId,
                isAdmin,
                isHoD,
                request.Remarks,
                cancellationToken,
                expectedProjectId: selectedPlan.ProjectId,
                verifySubmissionIdentity: true, expectedSubmittedOn: request.SubmittedOn);

            return rejected
                ? ApprovalDecisionResult.Success(isAutomatic
                    ? "Revised dates rejected. The current plan is unchanged."
                    : "Timeline returned to the Project Officer.")
                : ApprovalDecisionResult.AlreadyDecided("This timeline submission changed or is no longer actionable. Refresh and review it again.");
        }
        catch (PlanApprovalValidationException ex)
        {
            return ApprovalDecisionResult.ValidationFailed(ex.Errors.Count > 0 ? string.Join(" ", ex.Errors) : ex.Message);
        }
        catch (ForbiddenException ex)
        {
            return ApprovalDecisionResult.Forbidden(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return ApprovalDecisionResult.ValidationFailed(ex.Message);
        }
    }

    private async Task<ApprovalDecisionResult> DecideDocumentRequestAsync(
        ApprovalDecisionRequest request,
        string userId,
        bool isAdmin,
        bool isHoD,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid project document request identifier.");
        }

        try
        {
            if (request.Decision == ApprovalDecisionAction.Approve)
            {
                await _documentDecisionService.ApproveAsync(id, userId, isAdmin, isHoD, request.Remarks, cancellationToken);
            }
            else
            {
                await _documentDecisionService.RejectAsync(id, userId, isAdmin, isHoD, request.Remarks, cancellationToken);
            }

            return ApprovalDecisionResult.Success();
        }
        catch (ForbiddenException ex)
        {
            return ApprovalDecisionResult.Forbidden(ex.Message);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
        {
            return ApprovalDecisionResult.NotFound("Project document request not found.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("submitted", StringComparison.OrdinalIgnoreCase))
        {
            return ApprovalDecisionResult.AlreadyDecided("This document request is no longer pending.");
        }
        catch (InvalidOperationException ex)
        {
            return ApprovalDecisionResult.ValidationFailed(ex.Message);
        }
    }

    private async Task<ApprovalDecisionResult> DecideTotRequestAsync(
        ApprovalDecisionRequest request,
        string userId,
        bool isAdmin,
        bool isHoD,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid Transfer of Technology request identifier.");
        }

        if (!TryDecodeRowVersion(request.RowVersion, out var rowVersion))
        {
            return ApprovalDecisionResult.ValidationFailed("The request changed or the concurrency token is invalid. Refresh and try again.");
        }

        var projectId = await _db.ProjectTotRequests
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => item.ProjectId)
            .FirstOrDefaultAsync(cancellationToken);

        if (projectId == 0)
        {
            return ApprovalDecisionResult.NotFound("Transfer of Technology request not found.");
        }

        var result = await _totService.DecideRequestAsync(
            projectId,
            request.Decision == ApprovalDecisionAction.Approve,
            userId,
            isAdmin,
            isHoD,
            rowVersion,
            request.Remarks,
            cancellationToken);

        return result.Status switch
        {
            ProjectTotRequestActionStatus.Success => ApprovalDecisionResult.Success(),
            ProjectTotRequestActionStatus.NotFound => ApprovalDecisionResult.NotFound("Transfer of Technology request not found."),
            ProjectTotRequestActionStatus.Forbidden => ApprovalDecisionResult.Forbidden(result.ErrorMessage ?? "You are not authorised to decide this request."),
            ProjectTotRequestActionStatus.Conflict => ApprovalDecisionResult.AlreadyDecided(result.ErrorMessage ?? "This request changed while you were reviewing it."),
            ProjectTotRequestActionStatus.ValidationFailed => ApprovalDecisionResult.ValidationFailed(result.ErrorMessage ?? "The Transfer of Technology request is not valid."),
            _ => ApprovalDecisionResult.Error("The Transfer of Technology request could not be processed.")
        };
    }

    private async Task<ApprovalDecisionResult> DecideProliferationYearlyAsync(
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid yearly proliferation request identifier.");
        }

        var status = await _db.ProliferationYearlies
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => (int?)item.ApprovalStatus)
            .FirstOrDefaultAsync(cancellationToken);

        if (!status.HasValue)
        {
            return ApprovalDecisionResult.NotFound("Yearly proliferation request not found.");
        }

        if (status.Value != (int)ApprovalStatus.Pending)
        {
            return ApprovalDecisionResult.AlreadyDecided("This proliferation request is no longer pending.");
        }

        var result = await _proliferationService.DecideYearlyAsync(
            id,
            request.Decision == ApprovalDecisionAction.Approve,
            request.RowVersion,
            request.Remarks,
            user,
            cancellationToken);

        return result.Success
            ? ApprovalDecisionResult.Success()
            : ApprovalDecisionResult.ValidationFailed(result.Error ?? "The proliferation request could not be processed.");
    }

    private async Task<ApprovalDecisionResult> DecideProliferationGranularAsync(
        ApprovalDecisionRequest request,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid unit-wise proliferation request identifier.");
        }

        var status = await _db.ProliferationGranularEntries
            .AsNoTracking()
            .Where(item => item.Id == id)
            .Select(item => (int?)item.ApprovalStatus)
            .FirstOrDefaultAsync(cancellationToken);

        if (!status.HasValue)
        {
            return ApprovalDecisionResult.NotFound("Unit-wise proliferation request not found.");
        }

        if (status.Value != (int)ApprovalStatus.Pending)
        {
            return ApprovalDecisionResult.AlreadyDecided("This proliferation request is no longer pending.");
        }

        var result = await _proliferationService.DecideGranularAsync(
            id,
            request.Decision == ApprovalDecisionAction.Approve,
            request.RowVersion,
            request.Remarks,
            user,
            cancellationToken);

        return result.Success
            ? ApprovalDecisionResult.Success()
            : ApprovalDecisionResult.ValidationFailed(result.Error ?? "The proliferation request could not be processed.");
    }

    private async Task<ApprovalDecisionResult> DecideActivityDeleteAsync(
        ApprovalDecisionRequest request,
        CancellationToken cancellationToken)
    {
        if (!int.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid activity deletion request identifier.");
        }

        try
        {
            if (request.Decision == ApprovalDecisionAction.Approve)
            {
                await _activityDeleteService.ApproveAsync(id, cancellationToken);
                return ApprovalDecisionResult.Success("Activity deleted.");
            }

            await _activityDeleteService.RejectAsync(id, request.Remarks, cancellationToken);
            return ApprovalDecisionResult.Success("Activity deletion request rejected.");
        }
        catch (ActivityAuthorizationException ex)
        {
            return ApprovalDecisionResult.Forbidden(ex.Message);
        }
        catch (KeyNotFoundException)
        {
            return ApprovalDecisionResult.NotFound("Activity deletion request not found.");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("no longer pending", StringComparison.OrdinalIgnoreCase))
        {
            return ApprovalDecisionResult.AlreadyDecided("This activity deletion request is no longer pending.");
        }
        catch (InvalidOperationException ex)
        {
            return ApprovalDecisionResult.ValidationFailed(ex.Message);
        }
    }

    private async Task<ApprovalDecisionResult> DecideTrainingDeleteAsync(
        ApprovalDecisionRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(request.RequestId, out var id))
        {
            return ApprovalDecisionResult.ValidationFailed("Invalid training deletion request identifier.");
        }

        if (!TryDecodeRowVersion(request.RowVersion, out var rowVersion))
        {
            return ApprovalDecisionResult.ValidationFailed("The approval form was out of date. Please check the training again.");
        }

        var result = request.Decision == ApprovalDecisionAction.Approve
            ? await _trainingWriteService.ApproveDeleteAsync(id, userId, cancellationToken, rowVersion)
            : await _trainingWriteService.RejectDeleteAsync(id, request.Remarks ?? string.Empty, userId, cancellationToken);

        if (result.IsSuccess)
        {
            return ApprovalDecisionResult.Success(request.Decision == ApprovalDecisionAction.Approve
                ? "Training record deleted."
                : "Training deletion request rejected.");
        }

        return result.FailureCode switch
        {
            TrainingDeleteFailureCode.RequestNotFound => ApprovalDecisionResult.NotFound(result.ErrorMessage ?? "Training deletion request not found."),
            TrainingDeleteFailureCode.RequestNotPending => ApprovalDecisionResult.AlreadyDecided(result.ErrorMessage ?? "This training deletion request is no longer pending."),
            TrainingDeleteFailureCode.MissingUserId => ApprovalDecisionResult.Forbidden(result.ErrorMessage ?? "A signed-in approver is required."),
            TrainingDeleteFailureCode.ConcurrencyConflict => ApprovalDecisionResult.AlreadyDecided(result.ErrorMessage ?? "This request changed while you were reviewing it."),
            _ => ApprovalDecisionResult.ValidationFailed(result.ErrorMessage ?? "The training deletion request could not be processed.")
        };
    }

    private Task<ApprovalDecisionResult> DecideRepositoryDocumentDeleteAsync(
        ApprovalDecisionRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(request.RequestId, out var id))
        {
            return Task.FromResult(ApprovalDecisionResult.ValidationFailed("Invalid repository document request identifier."));
        }

        return _repositoryDeleteService.DecideAsync(
            id,
            request.Decision,
            userId,
            request.Remarks,
            cancellationToken);
    }

    private static bool TryDecodeRowVersion(string? encoded, out byte[]? rowVersion)
    {
        rowVersion = null;
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return true;
        }

        try
        {
            rowVersion = Convert.FromBase64String(encoded);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
