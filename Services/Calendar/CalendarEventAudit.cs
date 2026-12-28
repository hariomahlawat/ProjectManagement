using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;

namespace ProjectManagement.Services.Calendar;

/// <summary>
/// Saves a change to a calendar event together with its audit log entry: both are stored, or
/// neither is. The entry says what the event was and, for an edit, what each changed detail
/// was before and is now.
/// </summary>
public static class CalendarEventAudit
{
    public const string Created = "Calendar.EventCreated";
    public const string Updated = "Calendar.EventUpdated";
    public const string Deleted = "Calendar.EventDeleted";
    public const string Restored = "Calendar.EventRestored";

    /// <summary>The details of an event a person can change, as text for the log.</summary>
    public static IReadOnlyDictionary<string, string?> Snapshot(Event ev) => new Dictionary<string, string?>
    {
        ["Title"] = ev.Title,
        ["Category"] = ev.Category.ToString(),
        ["Location"] = ev.Location,
        ["Start"] = When(ev.StartUtc),
        ["End"] = When(ev.EndUtc),
        ["AllDay"] = ev.IsAllDay ? "Yes" : "No",
        ["Repeats"] = ev.RecurrenceRule,
        ["RepeatsUntil"] = ev.RecurrenceUntilUtc is { } until ? When(until) : null,
        ["Description"] = ev.Description
    };

    /// <param name="before">For an edit: the snapshot taken before the change.</param>
    /// <param name="alongside">Work that belongs to the change, in its transaction once it is saved.</param>
    public static async Task SaveAsync(
        ApplicationDbContext db,
        IAuditService audit,
        string action,
        Event ev,
        string? userId,
        string? userName,
        IReadOnlyDictionary<string, string?>? before = null,
        Func<CancellationToken, Task>? alongside = null,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = db.Database.IsRelational()
            ? await db.Database.BeginTransactionAsync(cancellationToken)
            : null;
        await db.SaveChangesAsync(cancellationToken);

        var data = Describe(ev, before);
        if (data is not null)
        {
            var verb = action switch
            {
                Created => "created",
                Updated => "changed",
                Deleted => "deleted",
                _ => "restored"
            };
            await audit.LogAsync(action, $"Calendar event '{ev.Title}' {verb}.", userId: userId, userName: userName, data: data);
        }

        if (alongside is not null) await alongside(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    // Null when an edit changed nothing: opening an event and saving it is not worth a line.
    private static Dictionary<string, string?>? Describe(Event ev, IReadOnlyDictionary<string, string?>? before)
    {
        var now = Snapshot(ev);
        var data = new Dictionary<string, string?> { ["EventId"] = ev.Id.ToString() };
        if (before is null)
        {
            foreach (var key in new[] { "Title", "Category", "Start", "End", "Repeats" })
                if (!string.IsNullOrEmpty(now[key])) data[key] = now[key];
            return data;
        }

        var changed = now.Where(item => !string.Equals(item.Value ?? "", before[item.Key] ?? "", StringComparison.Ordinal)).ToList();
        if (changed.Count == 0) return null;
        foreach (var (key, value) in changed)
        {
            // The text itself can run to pages; that it changed is what the log needs.
            if (key == "Description")
            {
                data["Description"] = "Changed";
                continue;
            }
            data[key + "Before"] = before[key];
            data[key + "After"] = value;
        }
        return data;
    }

    private static string When(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, IstClock.TimeZone).ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture) + " IST";
}
