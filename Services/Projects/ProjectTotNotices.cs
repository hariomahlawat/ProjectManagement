using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Notifications;
using ProjectManagement.Services.Notifications;

namespace ProjectManagement.Services.Projects;

/// <summary>
/// Notices about ToT updates: the HoD learns that one waits for a decision, and its sender what was
/// decided. Rows are written with the change they describe (<see cref="TransactionalNotificationQueue"/>);
/// a notice that fails never stops the change.
/// </summary>
public sealed class ProjectTotNotices
{
    private readonly ApplicationDbContext _db;
    private readonly INotificationOutboxWriter _outbox;
    private readonly INotificationPreferenceService _preferences;
    private readonly TransactionalNotificationQueue _queue;

    public ProjectTotNotices(
        ApplicationDbContext db,
        INotificationOutboxWriter outbox,
        INotificationPreferenceService preferences,
        ILogger<TransactionalNotificationQueue>? logger = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _preferences = preferences ?? throw new ArgumentNullException(nameof(preferences));
        _queue = new TransactionalNotificationQueue(db, logger);
    }

    /// <summary>Saves the submitted request and tells every active HoD account except the sender's.</summary>
    public Task SaveSubmittedAsync(Project project, ProjectTotRequest request, CancellationToken cancellationToken)
        => _queue.SaveAndQueueAsync("ToT update submitted", async ct =>
        {
            var hods = await (
                    from link in _db.UserRoles
                    join role in _db.Roles on link.RoleId equals role.Id
                    where role.Name == RoleNames.HoD
                    select link.UserId)
                .Distinct()
                .ToListAsync(ct);
            await QueueAsync(
                NotificationKind.TotUpdateSubmitted,
                hods.ToArray(),
                project,
                request,
                request.SubmittedByUserId,
                $"{project.Name}: ToT update for your decision",
                $"Proposed: {Proposed(request)}.",
                ct);
        }, cancellationToken);

    /// <summary>
    /// Saves the decision, tells the person who sent the update, and closes the HoDs' notices that
    /// asked for it: nothing waits for them any more, whoever decided and on whichever page.
    /// </summary>
    public Task SaveDecidedAsync(Project project, ProjectTotRequest request, string? reason, CancellationToken cancellationToken)
        => _queue.SaveAndQueueAsync("ToT update decided", async ct =>
        {
            await CloseSubmittedNoticesAsync(project.Id, request.DecidedOnUtc ?? DateTime.UtcNow, ct);
            var approved = request.DecisionState == ProjectTotRequestDecisionState.Approved;
            await QueueAsync(
                approved ? NotificationKind.TotUpdateApproved : NotificationKind.TotUpdateRejected,
                new[] { request.SubmittedByUserId },
                project,
                request,
                request.DecidedByUserId,
                $"{project.Name}: ToT update {(approved ? "approved" : "rejected")}",
                approved || reason is null ? $"Proposed: {Proposed(request)}." : $"Reason: {reason}",
                ct);
        }, cancellationToken);

    // Drop the ones still waiting to be sent, then read the delivered ones: in this order a notice
    // being delivered right now is either withdrawn or found here (see NotificationDispatcher).
    private async Task CloseSubmittedNoticesAsync(int projectId, DateTime decidedOnUtc, CancellationToken ct)
    {
        var decided = DateTime.SpecifyKind(decidedOnUtc, DateTimeKind.Utc);
        var delivered = _db.Notifications.Where(notice =>
            notice.Kind == NotificationKind.TotUpdateSubmitted && notice.ProjectId == projectId && notice.ReadUtc == null);
        var queued = _db.NotificationDispatches.Where(notice =>
            notice.Kind == NotificationKind.TotUpdateSubmitted && notice.ProjectId == projectId
            && notice.DispatchedUtc == null && notice.DeadLetteredUtc == null);

        if (_db.Database.IsRelational())
        {
            await queued.ExecuteUpdateAsync(set => set
                .SetProperty(notice => notice.DispatchedUtc, decided)
                .SetProperty(notice => notice.LockToken, (string?)null)
                .SetProperty(notice => notice.LockedUntilUtc, (DateTime?)null), ct);
            await delivered.ExecuteUpdateAsync(set => set
                .SetProperty(notice => notice.ReadUtc, decided)
                .SetProperty(notice => notice.SeenUtc, notice => notice.SeenUtc ?? decided), ct);
            return;
        }

        foreach (var notice in await queued.ToListAsync(ct))
        {
            notice.DispatchedUtc = decided;
        }

        foreach (var notice in await delivered.ToListAsync(ct))
        {
            notice.ReadUtc = decided;
            notice.SeenUtc ??= decided;
        }
    }

    private async Task QueueAsync(
        NotificationKind kind,
        string?[] candidates,
        Project project,
        ProjectTotRequest request,
        string? actorUserId,
        string title,
        string summary,
        CancellationToken ct)
    {
        var active = await _db.Users.AsNoTracking()
            .Where(user => candidates.Contains(user.Id) && user.Id != actorUserId)
            .Where(user => user.AccountKind == UserAccountKind.Human && !user.IsDisabled && !user.PendingDeletion)
            .Select(user => user.Id)
            .ToListAsync(ct);
        var recipients = new System.Collections.Generic.List<string>();
        foreach (var userId in active)
        {
            if (await _preferences.AllowsAsync(kind, userId, project.Id, ct))
            {
                recipients.Add(userId);
            }
        }

        if (recipients.Count == 0)
        {
            return;
        }

        var id = project.Id.ToString(CultureInfo.InvariantCulture);
        await _outbox.QueueAsync(
            kind,
            recipients,
            new { projectId = project.Id, proposedStatus = request.ProposedStatus.ToString() },
            module: "Transfer of Technology",
            eventType: kind.ToString(),
            scopeType: "Project",
            scopeId: id,
            projectId: project.Id,
            actorUserId: actorUserId,
            // Opens the panel, where the HoD decides and the sender sees the history.
            route: $"/ProjectOfficeReports/Tot?SelectedProjectId={id}",
            title: title,
            summary: summary,
            // One per decision or submission: the request's version changes with each.
            fingerprint: $"tot:{id}:{kind}:{Convert.ToHexString(request.RowVersion)}",
            cancellationToken: ct);
    }

    private static string Proposed(ProjectTotRequest request)
    {
        var label = ProjectTotPresentation.StatusLabel(request.ProposedStatus);
        var date = request.ProposedStatus switch
        {
            ProjectTotStatus.Completed when request.ProposedCompletedOn is { } done => ProjectTotPresentation.FormatDate(done, request.ProposedCompletionDatePrecision),
            ProjectTotStatus.InProgress when request.ProposedStartedOn is { } start => $"started {ProjectTotPresentation.FormatDate(start, request.ProposedStartDatePrecision)}",
            _ => null
        };
        return date is null ? label : $"{label}, {date}";
    }
}
