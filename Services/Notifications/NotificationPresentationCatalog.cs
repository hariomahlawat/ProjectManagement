using System;
using System.Collections.Generic;
using System.Linq;
using ProjectManagement.Models.Notifications;

namespace ProjectManagement.Services.Notifications;

/// <summary>
/// Central presentation catalogue for notification categories, iconography and urgency.
/// Producers remain responsible for event-specific title and summary text; this class keeps
/// the visual and behavioural treatment consistent across every module.
/// </summary>
public static class NotificationPresentationCatalog
{
    /// <summary>
    /// Every notification kind the catalogue marks as requiring the recipient's action. This is
    /// the single source used by inbox folders, priority ordering and retention so that the
    /// "needs action" treatment cannot drift between the UI and the background workers.
    /// </summary>
    public static IReadOnlyList<NotificationKind> ActionRequiredKinds { get; } = Enum
        .GetValues<NotificationKind>()
        .Where(kind => Resolve(kind, module: null, eventType: null).IsActionRequired)
        .ToArray();

    public static NotificationPresentation Resolve(
        NotificationKind? kind,
        string? module,
        string? eventType)
    {
        if (kind.HasValue)
        {
            return kind.Value switch
            {
                NotificationKind.MentionedInRemark => new("Collaboration", "bi bi-at", "High", true),
                NotificationKind.RemarkCreated => new("Collaboration", "bi bi-chat-left-text", "Normal", false),

                NotificationKind.PlanSubmitted => new("Approvals", "bi bi-send-check", "High", true),
                NotificationKind.PlanApproved => new("Approvals", "bi bi-check2-circle", "Normal", false),
                NotificationKind.PlanRejected => new("Approvals", "bi bi-x-circle", "High", true),
                NotificationKind.PlanWithdrawn => new("Approvals", "bi bi-arrow-return-left", "Normal", false),
                NotificationKind.PlanSuperseded => new("Approvals", "bi bi-arrow-repeat", "Normal", false),

                NotificationKind.StageStatusChanged => new("Project lifecycle", "bi bi-diagram-3", "Normal", false),
                NotificationKind.StageAssigned => new("Project lifecycle", "bi bi-person-check", "High", true),

                NotificationKind.DocumentPublished => new("Documents", "bi bi-file-earmark-check", "Normal", false),
                NotificationKind.DocumentReplaced => new("Documents", "bi bi-file-earmark-arrow-up", "Normal", false),
                NotificationKind.DocumentArchived => new("Documents", "bi bi-archive", "Normal", false),
                NotificationKind.DocumentRestored => new("Documents", "bi bi-arrow-counterclockwise", "Normal", false),
                NotificationKind.DocumentDeleted => new("Documents", "bi bi-trash3", "High", false),

                NotificationKind.RoleAssignmentsChanged => new("Administration", "bi bi-people", "Normal", false),
                NotificationKind.ProjectAssignmentChanged => new("Assignments", "bi bi-person-workspace", "Normal", false),

                NotificationKind.TrainingDeleteRequested => new("Approvals", "bi bi-mortarboard", "High", true),
                NotificationKind.TrainingDeleteApproved => new("Approvals", "bi bi-check2-circle", "Normal", false),
                NotificationKind.TrainingDeleteRejected => new("Approvals", "bi bi-x-circle", "High", true),
                NotificationKind.ActivityDeleteRequested => new("Approvals", "bi bi-calendar2-x", "High", true),
                NotificationKind.ActivityDeleteApproved => new("Approvals", "bi bi-check2-circle", "Normal", false),
                NotificationKind.ActivityDeleteRejected => new("Approvals", "bi bi-x-circle", "High", true),

                NotificationKind.TotUpdateSubmitted => new("Approvals", "bi bi-send-check", "High", true),
                NotificationKind.TotUpdateApproved => new("Approvals", "bi bi-check2-circle", "Normal", false),
                NotificationKind.TotUpdateRejected => new("Approvals", "bi bi-x-circle", "High", true),

                NotificationKind.ActionTaskAssigned => new("Action tracker", "bi bi-person-check", "High", true),
                NotificationKind.ActionTaskProgressUpdated => new("Action tracker", "bi bi-activity", "Normal", false),
                NotificationKind.ActionTaskStatusChanged => new("Action tracker", "bi bi-arrow-repeat", "Normal", false),
                NotificationKind.ActionTaskBlocked => new("Action tracker", "bi bi-exclamation-octagon", "Urgent", true),
                NotificationKind.ActionTaskSubmittedForClosure => new("Action tracker", "bi bi-send-check", "High", true),
                NotificationKind.ActionTaskClosed => new("Action tracker", "bi bi-check2-circle", "Normal", false),
                NotificationKind.ActionTaskDueDateChanged => new("Action tracker", "bi bi-calendar-event", "High", true),
                NotificationKind.ActionTaskMovedToBacklog => new("Action tracker", "bi bi-inbox", "Normal", false),
                NotificationKind.ActionTaskRemovedFromSprint => new("Action tracker", "bi bi-dash-circle", "Normal", false),
                NotificationKind.ActionTaskAddedToSprint => new("Action tracker", "bi bi-plus-circle", "Normal", false),

                NotificationKind.NotebookShared => new("Notebook", "bi bi-journal-arrow-down", "High", true),
                NotificationKind.NotebookAccessRemoved => new("Notebook", "bi bi-person-x", "High", false),
                NotificationKind.NotebookCollaborationLeft => new("Notebook", "bi bi-box-arrow-left", "Normal", false),
                NotificationKind.NotebookAccessChanged => new("Notebook", "bi bi-shield-check", "Normal", false),

                NotificationKind.ChatFilesRemoved => new("Chat", "bi bi-paperclip", "Normal", false),

                NotificationKind.CalendarEventsComing => new("Calendar", "bi bi-calendar3", "Normal", false),
                NotificationKind.CalendarEventChanged => new("Calendar", eventType switch
                {
                    "EventCancelled" => "bi bi-calendar-x",
                    "EventAdded" or "EventRestored" => "bi bi-calendar-plus",
                    _ => "bi bi-calendar2-week"
                }, "Normal", false),

                _ => Default(module, eventType),
            };
        }

        return Default(module, eventType);
    }

    private static NotificationPresentation Default(string? module, string? eventType)
    {
        if (Contains(module, "document") || Contains(eventType, "document"))
        {
            return new("Documents", "bi bi-file-earmark-text", "Normal", false);
        }

        if (Contains(module, "stage") || Contains(eventType, "stage"))
        {
            return new("Project lifecycle", "bi bi-diagram-3", "Normal", false);
        }

        if (Contains(module, "approval") || Contains(eventType, "approved") || Contains(eventType, "rejected"))
        {
            return new("Approvals", "bi bi-clipboard-check", "High", true);
        }

        if (Contains(module, "action") || Contains(eventType, "task"))
        {
            return new("Action tracker", "bi bi-list-check", "Normal", false);
        }

        if (Contains(module, "notebook") || Contains(eventType, "notebook"))
        {
            return new("Notebook", "bi bi-journal-text", "Normal", false);
        }

        return new("General", "bi bi-bell", "Normal", false);
    }

    private static bool Contains(string? value, string fragment)
        => !string.IsNullOrWhiteSpace(value)
           && value.Contains(fragment, StringComparison.OrdinalIgnoreCase);
}

public sealed record NotificationPresentation(
    string Category,
    string IconCssClass,
    string Priority,
    bool IsActionRequired);
