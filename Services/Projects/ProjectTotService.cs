using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using ProjectManagement.Services;
using ProjectManagement.Services.Authorization;
using ProjectManagement.Utilities;
using ProjectManagement.Utilities.PartialDates;

namespace ProjectManagement.Services.Projects;

public sealed class ProjectTotService
{
    public const string PendingRequestMessage =
        "A Transfer of Technology update is already pending approval for this project. It must be approved or rejected before the ToT details can be changed.";

    private readonly ApplicationDbContext _db;
    private readonly IClock _clock;
    private readonly ProjectTotNotices? _notices;

    public ProjectTotService(ApplicationDbContext db, IClock clock, ProjectTotNotices? notices = null)
    {
        _db = db;
        _clock = clock;
        _notices = notices;
    }

    public const string ChangedElsewhereMessage =
        "Someone else changed this project's Transfer of Technology details while you were editing, so nothing was saved. Press Cancel to see the current details, then make your change again.";

    /// <summary>
    /// Identifies the recorded values a form was filled from. A save that presents an older one is
    /// refused, so two people editing one project cannot overwrite each other unseen. No record
    /// reads the same as an empty Not started one, as everywhere else.
    /// </summary>
    public static string VersionOf(ProjectTot? tot)
    {
        var values = string.Join('\u001f', new object?[]
        {
            (int)(tot?.Status ?? ProjectTotStatus.NotStarted),
            tot?.StartedOn?.DayNumber,
            (int)(tot?.StartDatePrecision ?? PartialDatePrecision.None),
            tot?.CompletedOn?.DayNumber,
            (int)(tot?.CompletionDatePrecision ?? PartialDatePrecision.None),
            tot?.MetCompletedOn?.DayNumber,
            tot?.FirstProductionModelManufactured,
            tot?.FirstProductionModelManufacturedOn?.DayNumber,
            tot?.MetDetails
        });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(values)));
    }

    // One ToT write per project at a time: the values checked are still the values replaced.
    private async Task<RelationalTransactionScope> BeginAsync(int projectId, CancellationToken cancellationToken)
    {
        var scope = await RelationalTransactionScope.CreateAsync(_db.Database, cancellationToken);
        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT 1 FROM \"Projects\" WHERE \"Id\" = {projectId} FOR UPDATE",
                cancellationToken);
        }

        return scope;
    }

    public async Task<ProjectTotUpdateResult> UpdateAsync(
        int projectId,
        ProjectTotUpdateRequest request,
        string actorUserId,
        CancellationToken cancellationToken = default,
        string? expectedVersion = null)
    {
        if (string.IsNullOrWhiteSpace(actorUserId))
        {
            throw new ArgumentException("A valid user is required to update Transfer of Technology details.", nameof(actorUserId));
        }

        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        await using var transaction = await BeginAsync(projectId, cancellationToken);
        var project = await _db.Projects
            .Include(p => p.Tot)
            .Include(p => p.TotRequest)
            .FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);

        if (project is null)
        {
            return ProjectTotUpdateResult.NotFound();
        }

        if (ProjectTotApplicabilityPolicy.GetIneligibilityReason(project) is { } eligibilityError)
        {
            return ProjectTotUpdateResult.ValidationFailed(eligibilityError);
        }

        // A direct write while a request is pending would later be overwritten when that
        // older proposal is approved, so the pending request must be decided first.
        if (project.TotRequest?.DecisionState == ProjectTotRequestDecisionState.Pending)
        {
            return ProjectTotUpdateResult.Conflict(PendingRequestMessage);
        }

        if (expectedVersion is not null && expectedVersion != VersionOf(project.Tot))
        {
            return ProjectTotUpdateResult.Conflict(ChangedElsewhereMessage);
        }

        var todayLocal = GetTodayInIst();
        var validation = ValidateRequest(request, todayLocal, out var normalizedRequest);
        if (!validation.IsSuccess)
        {
            return validation;
        }

        ApplyTotUpdate(project, normalizedRequest, actorUserId);
        WriteAudit(project.Id, ProjectTotAuditActions.Updated, actorUserId, reason: null, normalizedRequest);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ProjectTotUpdateResult.Success();
    }

    /// <summary>
    /// Saves ToT details entered on the project page. HoD and Admin can approve ToT changes,
    /// so their save is applied straight away; anyone else (the project's assigned PO) submits
    /// the same values as a request that waits for HoD or Admin approval.
    /// </summary>
    public async Task<ProjectTotSaveResult> SaveFromProjectAsync(
        int projectId,
        ProjectTotUpdateRequest request,
        string actorUserId,
        bool actorCanApprove,
        CancellationToken cancellationToken = default,
        string? expectedVersion = null)
    {
        if (actorCanApprove)
        {
            var update = await UpdateAsync(projectId, request, actorUserId, cancellationToken, expectedVersion);
            return new ProjectTotSaveResult(update.Status, SubmittedForApproval: false, update.ErrorMessage);
        }

        var submit = await SubmitRequestAsync(projectId, request, actorUserId, cancellationToken, expectedVersion);
        var status = submit.Status switch
        {
            ProjectTotRequestActionStatus.Success => ProjectTotUpdateStatus.Success,
            ProjectTotRequestActionStatus.NotFound => ProjectTotUpdateStatus.NotFound,
            ProjectTotRequestActionStatus.Conflict => ProjectTotUpdateStatus.Conflict,
            _ => ProjectTotUpdateStatus.ValidationFailed
        };

        var message = status == ProjectTotUpdateStatus.Conflict && submit.ErrorMessage != ChangedElsewhereMessage
            ? PendingRequestMessage
            : submit.ErrorMessage;
        return new ProjectTotSaveResult(status, SubmittedForApproval: status == ProjectTotUpdateStatus.Success, message);
    }

    public async Task<ProjectTotRequestActionResult> SubmitRequestAsync(
        int projectId,
        ProjectTotUpdateRequest request,
        string submittedByUserId,
        CancellationToken cancellationToken = default,
        string? expectedVersion = null)
    {
        if (string.IsNullOrWhiteSpace(submittedByUserId))
        {
            return ProjectTotRequestActionResult.ValidationFailed("Unable to identify the submitting user. Please sign in again.");
        }

        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        await using var transaction = await BeginAsync(projectId, cancellationToken);
        var project = await _db.Projects
            .Include(p => p.Tot)
            .Include(p => p.TotRequest)
            .FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);

        if (project is null)
        {
            return ProjectTotRequestActionResult.NotFound();
        }

        if (ProjectTotApplicabilityPolicy.GetIneligibilityReason(project) is { } eligibilityError)
        {
            return ProjectTotRequestActionResult.ValidationFailed(eligibilityError);
        }

        var todayLocal = GetTodayInIst();
        var validation = ValidateRequest(request, todayLocal, out var normalizedRequest);
        if (!validation.IsSuccess)
        {
            return ProjectTotRequestActionResult.ValidationFailed(validation.ErrorMessage ?? "Unable to validate Transfer of Technology details.");
        }

        var totRequest = project.TotRequest;
        if (totRequest?.DecisionState != ProjectTotRequestDecisionState.Pending
            && expectedVersion is not null
            && expectedVersion != VersionOf(project.Tot))
        {
            return ProjectTotRequestActionResult.Conflict(ChangedElsewhereMessage);
        }

        if (totRequest is null)
        {
            totRequest = new ProjectTotRequest
            {
                ProjectId = project.Id,
                RowVersion = Guid.NewGuid().ToByteArray()
            };
            project.TotRequest = totRequest;
            _db.ProjectTotRequests.Add(totRequest);
        }
        else if (totRequest.DecisionState == ProjectTotRequestDecisionState.Pending)
        {
            return ProjectTotRequestActionResult.Conflict("A Transfer of Technology update is already pending approval for this project.");
        }

        totRequest.ProposedStatus = normalizedRequest.Status;
        totRequest.ProposedStartedOn = normalizedRequest.StartedOn;
        totRequest.ProposedStartDatePrecision = normalizedRequest.StartDatePrecision;
        totRequest.ProposedCompletedOn = normalizedRequest.CompletedOn;
        totRequest.ProposedCompletionDatePrecision = normalizedRequest.CompletionDatePrecision;
        totRequest.ProposedMetDetails = normalizedRequest.MetDetails;
        totRequest.ProposedMetCompletedOn = normalizedRequest.MetCompletedOn;
        totRequest.ProposedFirstProductionModelManufactured = normalizedRequest.FirstProductionModelManufactured;
        totRequest.ProposedFirstProductionModelManufacturedOn = normalizedRequest.FirstProductionModelManufacturedOn;
        totRequest.SubmittedByUserId = submittedByUserId;
        totRequest.SubmittedOnUtc = _clock.UtcNow.UtcDateTime;
        totRequest.DecisionState = ProjectTotRequestDecisionState.Pending;
        totRequest.DecidedByUserId = null;
        totRequest.DecidedOnUtc = null;
        totRequest.DecidedByUser = null;
        totRequest.RowVersion = Guid.NewGuid().ToByteArray();
        WriteAudit(project.Id, ProjectTotAuditActions.Submitted, submittedByUserId, reason: null, normalizedRequest);

        if (_notices is null)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            await _notices.SaveSubmittedAsync(project, totRequest, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return ProjectTotRequestActionResult.Success();
    }

    public const string RejectionReasonRequiredMessage =
        "Give a reason for rejecting this Transfer of Technology update.";

    public const string StaleRequestMessage =
        "The Transfer of Technology request was modified by another user. Refresh the page to continue.";

    public async Task<ProjectTotRequestActionResult> DecideRequestAsync(
        int projectId,
        bool approve,
        string decisionUserId,
        bool isAdmin,
        bool isHoD,
        byte[]? expectedRowVersion,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (string.IsNullOrWhiteSpace(decisionUserId))
        {
            throw new ArgumentException("A valid user is required to decide on a Transfer of Technology request.", nameof(decisionUserId));
        }

        // SECTION: Authorization guard
        if (!ApprovalAuthorization.CanApproveProjectChanges(isAdmin, isHoD))
        {
            return ProjectTotRequestActionResult.Forbidden("You are not authorised to approve Transfer of Technology updates.");
        }

        await using var transaction = await BeginAsync(projectId, cancellationToken);
        var project = await _db.Projects
            .Include(p => p.Tot)
            .Include(p => p.TotRequest)
            .FirstOrDefaultAsync(p => p.Id == projectId, cancellationToken);

        if (project is null || project.TotRequest is null)
        {
            return ProjectTotRequestActionResult.NotFound();
        }

        var request = project.TotRequest;

        if (request.DecisionState != ProjectTotRequestDecisionState.Pending)
        {
            return ProjectTotRequestActionResult.Conflict("The pending Transfer of Technology request has already been decided.");
        }

        // The decider must present the version they reviewed. A missing token counts as empty, which
        // only matches legacy rows stored without a version, so those can still be decided.
        var presented = expectedRowVersion ?? Array.Empty<byte>();
        if (!(request.RowVersion ?? Array.Empty<byte>()).SequenceEqual(presented))
        {
            return ProjectTotRequestActionResult.Conflict(StaleRequestMessage);
        }

        if (!approve && normalizedReason is null)
        {
            return ProjectTotRequestActionResult.ValidationFailed(RejectionReasonRequiredMessage);
        }

        ProjectTotUpdateRequest decidedValues;

        if (approve)
        {
            if (ProjectTotApplicabilityPolicy.GetIneligibilityReason(project) is { } eligibilityError)
            {
                return ProjectTotRequestActionResult.ValidationFailed(eligibilityError);
            }

            var updateRequest = ToUpdateRequest(request);

            var todayLocal = GetTodayInIst();
            var validation = ValidateRequest(updateRequest, todayLocal, out var normalizedRequest);
            if (!validation.IsSuccess)
            {
                return ProjectTotRequestActionResult.ValidationFailed(validation.ErrorMessage ?? "Unable to approve the Transfer of Technology request.");
            }

            ApplyTotUpdate(project, normalizedRequest, decisionUserId);
            request.DecisionState = ProjectTotRequestDecisionState.Approved;
            decidedValues = normalizedRequest;
        }
        else
        {
            request.DecisionState = ProjectTotRequestDecisionState.Rejected;
            decidedValues = ToUpdateRequest(request);
        }

        request.DecidedByUserId = decisionUserId;
        request.DecidedOnUtc = _clock.UtcNow.UtcDateTime;
        request.DecidedByUser = null;
        request.RowVersion = Guid.NewGuid().ToByteArray();

        WriteAudit(
            project.Id,
            approve ? ProjectTotAuditActions.Approved : ProjectTotAuditActions.Rejected,
            decisionUserId,
            normalizedReason,
            decidedValues,
            request.SubmittedByUserId);

        if (_notices is null)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            await _notices.SaveDecidedAsync(project, request, normalizedReason, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        return ProjectTotRequestActionResult.Success();
    }

    private static ProjectTotUpdateRequest ToUpdateRequest(ProjectTotRequest request) => new(
        request.ProposedStatus,
        request.ProposedStartedOn,
        request.ProposedStartDatePrecision,
        request.ProposedCompletedOn,
        request.ProposedCompletionDatePrecision,
        request.ProposedMetDetails,
        request.ProposedMetCompletedOn,
        request.ProposedFirstProductionModelManufactured,
        request.ProposedFirstProductionModelManufacturedOn);

    // ToT history: one ProjectAudit row per submit, decision and direct edit, added to the same
    // SaveChanges as the state change so the record and the history cannot drift apart.
    private void WriteAudit(
        int projectId,
        string action,
        string actorUserId,
        string? reason,
        ProjectTotUpdateRequest values,
        string? submittedByUserId = null)
    {
        _db.ProjectAudits.Add(new ProjectAudit
        {
            ProjectId = projectId,
            Action = action,
            PerformedByUserId = actorUserId,
            PerformedAt = _clock.UtcNow,
            Reason = Truncate(reason, ProjectTotAuditActions.MaxReasonLength),
            MetadataJson = ProjectTotAuditActions.SerializeValues(values, submittedByUserId)
        });
    }

    private static string? Truncate(string? value, int maxLength)
        => value is null || value.Length <= maxLength ? value : value[..(maxLength - 1)] + "…";

    private DateOnly GetTodayInIst() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(
        _clock.UtcNow.UtcDateTime,
        TimeZoneHelper.GetIst()));

    private static bool IsEntireDateRangeInFuture(DateOnly value, PartialDatePrecision precision, DateOnly today)
    {
        var earliestDate = GetEarliestDate(value, precision);
        return earliestDate > today;
    }

    private static DateOnly GetEarliestDate(DateOnly value, PartialDatePrecision precision) => precision switch
    {
        PartialDatePrecision.Year => new DateOnly(value.Year, 1, 1),
        PartialDatePrecision.Month => new DateOnly(value.Year, value.Month, 1),
        _ => value
    };

    private ProjectTotUpdateResult ValidateRequest(
        ProjectTotUpdateRequest request,
        DateOnly todayLocal,
        out ProjectTotUpdateRequest normalizedRequest)
    {
        if (!ProjectTotPresentation.IsRecordable(request.Status))
        {
            normalizedRequest = request;
            return ProjectTotUpdateResult.ValidationFailed("That Transfer of Technology status cannot be recorded.");
        }

        var trimmedMetDetails = string.IsNullOrWhiteSpace(request.MetDetails)
            ? null
            : request.MetDetails.Trim();

        if (trimmedMetDetails is { Length: > 2000 })
        {
            normalizedRequest = request with
            {
                MetDetails = trimmedMetDetails
            };
            return ProjectTotUpdateResult.ValidationFailed("MET details must be 2000 characters or fewer.");
        }

        if (request.MetCompletedOn.HasValue && request.MetCompletedOn.Value > todayLocal)
        {
            normalizedRequest = request with
            {
                MetDetails = trimmedMetDetails
            };
            return ProjectTotUpdateResult.ValidationFailed("MET completion date cannot be in the future.");
        }

        if (request.FirstProductionModelManufactured is true && request.FirstProductionModelManufacturedOn is null)
        {
            normalizedRequest = request with
            {
                MetDetails = trimmedMetDetails
            };
            return ProjectTotUpdateResult.ValidationFailed("First production model manufacture date is required when marked as manufactured.");
        }

        if (request.FirstProductionModelManufactured is not true && request.FirstProductionModelManufacturedOn.HasValue)
        {
            normalizedRequest = request with
            {
                MetDetails = trimmedMetDetails
            };
            return ProjectTotUpdateResult.ValidationFailed("First production model manufacture date must be empty unless marked as manufactured.");
        }

        if (request.FirstProductionModelManufacturedOn.HasValue && request.FirstProductionModelManufacturedOn.Value > todayLocal)
        {
            normalizedRequest = request with
            {
                MetDetails = trimmedMetDetails
            };
            return ProjectTotUpdateResult.ValidationFailed("First production model manufacture date cannot be in the future.");
        }

        normalizedRequest = request with
        {
            MetDetails = trimmedMetDetails
        };

        if (normalizedRequest.StartedOn.HasValue !=
            (normalizedRequest.StartDatePrecision != PartialDatePrecision.None) ||
            normalizedRequest.CompletedOn.HasValue !=
            (normalizedRequest.CompletionDatePrecision != PartialDatePrecision.None))
        {
            return ProjectTotUpdateResult.ValidationFailed(
                "The supplied Transfer of Technology date precision is inconsistent with its date value.");
        }

        switch (normalizedRequest.Status)
        {
            case ProjectTotStatus.NotRequired:
            {
                normalizedRequest = normalizedRequest with
                {
                    StartedOn = null,
                    StartDatePrecision = PartialDatePrecision.None,
                    CompletedOn = null,
                    CompletionDatePrecision = PartialDatePrecision.None,
                    MetDetails = null,
                    MetCompletedOn = null,
                    FirstProductionModelManufactured = null,
                    FirstProductionModelManufacturedOn = null
                };

                break;
            }
            case ProjectTotStatus.NotStarted:
            case ProjectTotStatus.NotKnown:
            {
                normalizedRequest = normalizedRequest with
                {
                    StartedOn = null,
                    StartDatePrecision = PartialDatePrecision.None,
                    CompletedOn = null,
                    CompletionDatePrecision = PartialDatePrecision.None,
                    MetDetails = null,
                    MetCompletedOn = null,
                    FirstProductionModelManufactured = null,
                    FirstProductionModelManufacturedOn = null
                };

                break;
            }
            case ProjectTotStatus.InProgress:
            {
                if (normalizedRequest.StartedOn is null)
                {
                    return ProjectTotUpdateResult.ValidationFailed("Start date (year or month and year) is required when ToT is in progress.");
                }

                if (normalizedRequest.StartedOn.Value > todayLocal)
                {
                    return ProjectTotUpdateResult.ValidationFailed("Start date cannot be in the future.");
                }

                if (normalizedRequest.CompletedOn.HasValue)
                {
                    return ProjectTotUpdateResult.ValidationFailed(
                        "Completion date must be empty until ToT is completed.");
                }

                normalizedRequest = normalizedRequest with
                {
                    CompletionDatePrecision = PartialDatePrecision.None
                };

                break;
            }
            case ProjectTotStatus.Completed:
            {
                if (normalizedRequest.CompletedOn is null)
                {
                    return ProjectTotUpdateResult.ValidationFailed("Completion date (year or month and year) is required when ToT is completed.");
                }

                if (IsEntireDateRangeInFuture(
                        normalizedRequest.CompletedOn.Value,
                        normalizedRequest.CompletionDatePrecision,
                        todayLocal))
                {
                    return ProjectTotUpdateResult.ValidationFailed("Completion date cannot be in the future.");
                }
                
                if (normalizedRequest.StartedOn.HasValue)
                {
                    if (normalizedRequest.CompletedOn.Value < normalizedRequest.StartedOn.Value)
                    {
                        return ProjectTotUpdateResult.ValidationFailed(
                            "Completion date cannot be earlier than the start date.");
                    }

                    if (normalizedRequest.StartedOn.Value > todayLocal)
                    {
                        return ProjectTotUpdateResult.ValidationFailed("Start date cannot be in the future.");
                    }
                }
                else
                {
                    normalizedRequest = normalizedRequest with
                    {
                        StartDatePrecision = PartialDatePrecision.None
                    };
                }

                break;
            }
            default:
            {
                return ProjectTotUpdateResult.ValidationFailed("Invalid ToT status specified.");
            }
        }

        if (normalizedRequest.StartedOn.HasValue)
        {
            var start = normalizedRequest.StartedOn.Value;

            if (normalizedRequest.MetCompletedOn.HasValue && normalizedRequest.MetCompletedOn.Value < start)
            {
                return ProjectTotUpdateResult.ValidationFailed("MET completion date cannot be earlier than the ToT start date.");
            }

            if (normalizedRequest.FirstProductionModelManufacturedOn.HasValue
                && normalizedRequest.FirstProductionModelManufacturedOn.Value < start)
            {
                return ProjectTotUpdateResult.ValidationFailed("First production model date cannot be earlier than the ToT start date.");
            }
        }

        if (normalizedRequest.CompletedOn.HasValue)
        {
            var completion = normalizedRequest.CompletedOn.Value;

            if (normalizedRequest.MetCompletedOn.HasValue && normalizedRequest.MetCompletedOn.Value > completion)
            {
                return ProjectTotUpdateResult.ValidationFailed("MET completion date cannot be later than the ToT completion date.");
            }

            if (normalizedRequest.FirstProductionModelManufacturedOn.HasValue
                && normalizedRequest.FirstProductionModelManufacturedOn.Value > completion)
            {
                return ProjectTotUpdateResult.ValidationFailed("First production model date cannot be later than the ToT completion date.");
            }
        }

        return ProjectTotUpdateResult.Success();
    }

    private void ApplyTotUpdate(Project project, ProjectTotUpdateRequest request, string actorUserId)
    {
        if (project is null)
        {
            throw new ArgumentNullException(nameof(project));
        }

        if (string.IsNullOrWhiteSpace(actorUserId))
        {
            throw new ArgumentException("Actor user id is required.", nameof(actorUserId));
        }

        var tot = project.Tot;
        if (tot is null)
        {
            tot = new ProjectTot
            {
                ProjectId = project.Id
            };
            project.Tot = tot;
            _db.ProjectTots.Add(tot);
        }

        tot.Status = request.Status;
        tot.MetDetails = request.MetDetails;
        tot.MetCompletedOn = request.MetCompletedOn;
        tot.FirstProductionModelManufactured = request.FirstProductionModelManufactured;
        tot.FirstProductionModelManufacturedOn = request.FirstProductionModelManufacturedOn;

        switch (request.Status)
        {
            case ProjectTotStatus.NotRequired:
            case ProjectTotStatus.NotStarted:
            case ProjectTotStatus.NotKnown:
                tot.StartedOn = null;
                tot.StartDatePrecision = PartialDatePrecision.None;
                tot.CompletedOn = null;
                tot.CompletionDatePrecision = PartialDatePrecision.None;
                tot.MetDetails = null;
                tot.MetCompletedOn = null;
                tot.FirstProductionModelManufactured = null;
                tot.FirstProductionModelManufacturedOn = null;
                break;
            case ProjectTotStatus.InProgress:
                tot.StartedOn = request.StartedOn;
                tot.StartDatePrecision = request.StartDatePrecision;
                tot.CompletedOn = null;
                tot.CompletionDatePrecision = PartialDatePrecision.None;
                break;
            case ProjectTotStatus.Completed:
                tot.StartedOn = request.StartedOn;
                tot.StartDatePrecision = request.StartedOn.HasValue
                    ? request.StartDatePrecision
                    : PartialDatePrecision.None;
                tot.CompletedOn = request.CompletedOn;
                tot.CompletionDatePrecision = request.CompletionDatePrecision;
                break;
        }

        tot.LastApprovedByUserId = actorUserId;
        tot.LastApprovedOnUtc = _clock.UtcNow.UtcDateTime;
    }
}
