using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Helpers;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using ProjectManagement.Models.Notifications;
using ProjectManagement.Services.Notifications;

namespace ProjectManagement.Services.Calendar;

/// <summary>
/// Tells people about visits, inspections and conferences two days before and the day before,
/// without their opening the Calendar (docs/ux/calendar.md, "Notices"). One notice each morning
/// names what starts tomorrow and the day after. When an event people have been told about is
/// moved or cancelled, or one is added too late for the morning notice, a short one follows.
/// Nothing records who is attending an event, so everyone gets them unless they switch them off.
/// </summary>
public sealed class CalendarNotices(
    ApplicationDbContext db,
    INotificationOutboxWriter outbox,
    TransactionalNotificationQueue queue,
    IClock clock,
    IOptionsMonitor<CalendarNoticeOptions> options)
{
    private const string Module = "Calendar";
    private const string EventScope = "CalendarEvent";
    private const int DaysAhead = 2;
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// How long a notice about a change waits before it is delivered. A drag that is undone, or
    /// moved again, within this time gives one notice about the result, or none.
    /// </summary>
    internal static readonly TimeSpan ChangeSettles = TimeSpan.FromMinutes(2);

    /// <summary>Other events, holidays and celebrations are on the Calendar but send no notice.</summary>
    internal static readonly EventCategory[] Announced = { EventCategory.Visit, EventCategory.Insp, EventCategory.Conference };

    /// <summary>A day of an event as people know it.</summary>
    /// <param name="Place">Empty when it has none; null in a notice kept from before places were told.</param>
    private sealed record Told(DateTimeOffset Start, DateTimeOffset End, bool AllDay, string? Place);

    /// <summary>Kept with a notice about a change: what people knew before it, and know after it.</summary>
    /// <param name="Before">Null when they had not been told of the event, or knew it was cancelled.</param>
    /// <param name="CancelledBefore">They had last been told it was cancelled.</param>
    /// <param name="After">Null when the notice says it is cancelled.</param>
    private sealed record ChangePayload(Told? Before, bool CancelledBefore, Told? After);
    private sealed record Envelope(ChangePayload? Payload);
    private sealed record Notice(string EventType, string Title, string Summary, string Route, Told? Now);

    /// <summary>A copy of an event as it is now, to compare with after a change.</summary>
    public static Event Copy(Event ev) => new()
    {
        Id = ev.Id,
        Title = ev.Title,
        Category = ev.Category,
        Location = ev.Location,
        StartUtc = ev.StartUtc,
        EndUtc = ev.EndUtc,
        IsAllDay = ev.IsAllDay,
        RecurrenceRule = ev.RecurrenceRule,
        RecurrenceUntilUtc = ev.RecurrenceUntilUtc,
        RecurrenceExDates = ev.RecurrenceExDates
    };

    /// <summary>
    /// Queues this morning's notice once the hour has come. Safe to call again and from two
    /// processes: the notice carries the date, and nobody gets the same one twice. Returns false
    /// before the hour, when the day is not settled yet.
    /// </summary>
    public async Task<(bool Settled, int Recipients)> QueueMorningAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.CurrentValue;
        var now = clock.UtcNow;
        var today = Day(now);
        var morning = MorningOf(today);
        if (!settings.Enabled || now < morning) return (false, 0);

        var fingerprint = $"calendar-coming:{today:yyyy-MM-dd}";
        if (await db.NotificationDispatches.AsNoTracking().AnyAsync(item => item.Fingerprint == fingerprint, cancellationToken)
            || await db.Notifications.AsNoTracking().AnyAsync(item => item.Fingerprint == fingerprint && item.CreatedUtc >= morning.UtcDateTime, cancellationToken))
        {
            return (true, 0);
        }

        // An event with a notice of its own since the hour is not named again, so a morning with
        // nothing to say does not turn into a late one when an event is added at noon.
        var since = morning.UtcDateTime;
        var ownNotice = (await db.NotificationDispatches.AsNoTracking()
            .Where(item => item.Kind == NotificationKind.CalendarEventChanged && item.ScopeType == EventScope && item.CreatedUtc >= since)
            .Select(item => item.ScopeId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var from = StartOf(today.AddDays(1));
        var to = StartOf(today.AddDays(DaysAhead + 1));
        var events = await db.Events.AsNoTracking()
            .Where(ev => !ev.IsDeleted && Announced.Contains(ev.Category)
                && ev.StartUtc < to && (ev.RecurrenceRule != null || ev.StartUtc >= from))
            .ToListAsync(cancellationToken);
        var coming = events.Where(ev => !ownNotice.Contains(ev.Id.ToString("N")))
            .SelectMany(ev => Occurrences(ev, from, to).Select(occurrence => (Event: ev, occurrence.Start)))
            .OrderBy(item => item.Start).ThenBy(item => item.Event.Title, StringComparer.OrdinalIgnoreCase)
            .ToLookup(item => Day(item.Start));

        if (coming.Count == 0) return (true, 0);

        // The date is named as well as "tomorrow": a notice is often read a day or more later.
        // The title only counts, so it can also be shown where others may see the screen.
        string Count(DateOnly day) => $"{(day == today.AddDays(1) ? "Tomorrow, " : "")}{DayText(day)}: {coming[day].Count()} {(coming[day].Count() == 1 ? "event" : "events")}";
        var days = Enumerable.Range(1, DaysAhead).Select(today.AddDays).Where(day => coming[day].Any()).ToArray();
        var first = days[0];
        var title = string.Join(". ", days.Select(Count));
        string Names(DateOnly day) => string.Join("; ", coming[day].Select(item =>
            item.Event.IsAllDay ? item.Event.Title : $"{Clock(item.Start)} {item.Event.Title}"));
        var summary = string.Join(". ", days.Select(day => day == first ? Names(day) : $"{DayText(day)}: {Names(day)}"));

        var recipients = await RecipientsAsync(NotificationKind.CalendarEventsComing, except: null, cancellationToken);
        var queued = await outbox.QueueAsync(
            NotificationKind.CalendarEventsComing, recipients, new { Day = today },
            Module, "EventsComing", "CalendarDay", $"{today:yyyy-MM-dd}", projectId: null, actorUserId: null,
            $"/Calendar?date={first:yyyy-MM-dd}", title, summary, fingerprint, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return (true, queued);
    }

    /// <summary>
    /// Queues a notice when a change matters to what people have been told. Call inside the
    /// change's transaction, after it is saved; a failure here never fails the change.
    /// </summary>
    /// <param name="before">The event before the change; null when it is new or was deleted.</param>
    /// <param name="after">The event as saved; null when it was deleted.</param>
    /// <param name="actorId">Who made the change; they are not told about it.</param>
    public Task QueueChangeAsync(Event? before, Event? after, string? actorId, CancellationToken cancellationToken = default)
    {
        if (!options.CurrentValue.Enabled || (before ?? after) is not { } either) return Task.CompletedTask;
        return queue.QueueAfterSaveAsync("a calendar event change", token => QueueChangeCoreAsync(either, before, after, actorId, token), cancellationToken);
    }

    private async Task QueueChangeCoreAsync(Event either, Event? before, Event? after, string? actorId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var scopeId = either.Id.ToString("N");
        var (told, cancelled) = await KnownAsync(scopeId, before, now, cancellationToken);
        if (Describe(told, cancelled, either, after, now) is not { } notice) return;

        var recipients = await RecipientsAsync(NotificationKind.CalendarEventChanged, actorId, cancellationToken);
        await outbox.QueueAsync(
            NotificationKind.CalendarEventChanged, recipients, new ChangePayload(told, cancelled, notice.Now),
            Module, notice.EventType, EventScope, scopeId, projectId: null, actorId,
            notice.Route, notice.Title, notice.Summary, $"calendar-change:{scopeId}:{now.UtcTicks}", cancellationToken);

        var deliverAfter = now.UtcDateTime.Add(ChangeSettles);
        foreach (var entry in db.ChangeTracker.Entries<NotificationDispatch>()
                     .Where(entry => entry.State == EntityState.Added && entry.Entity.ScopeId == scopeId))
        {
            entry.Entity.LockedUntilUtc = deliverAfter;
        }
    }

    /// <summary>
    /// What people know of the event before this change. Takes back a notice about an earlier
    /// change that is still waiting: they are told once, from what they knew to how it now stands.
    /// </summary>
    private async Task<(Told? Told, bool Cancelled)> KnownAsync(string scopeId, Event? before, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var rows = db.NotificationDispatches.Where(item => item.Kind == NotificationKind.CalendarEventChanged
            && item.ScopeType == EventScope && item.ScopeId == scopeId);
        var last = await rows.AsNoTracking()
            .OrderByDescending(item => item.CreatedUtc).ThenByDescending(item => item.Id)
            .Select(item => new { item.Fingerprint, item.PayloadJson })
            .FirstOrDefaultAsync(cancellationToken);

        // On the database the lock is looked at again as the rows go, so one being delivered stays.
        var waiting = rows.Where(item => item.DispatchedUtc == null && item.DeadLetteredUtc == null && item.LockToken == null);
        if (db.Database.IsRelational()) await waiting.ExecuteDeleteAsync(cancellationToken);
        else
        {
            db.NotificationDispatches.RemoveRange(await waiting.ToListAsync(cancellationToken));
            await db.SaveChangesAsync(cancellationToken);
        }

        if (last is not null && JsonSerializer.Deserialize<Envelope>(last.PayloadJson, PayloadJson)?.Payload is { } payload)
        {
            // Nobody has it yet: they know what they knew before it. Once some have it, it counts
            // as known, and the ones it had not reached get the next notice instead.
            // Asked after the delete, so one picked up for delivery in between is not missed.
            var sent = await rows.AsNoTracking().AnyAsync(item => item.Fingerprint == last.Fingerprint && item.DeadLetteredUtc == null, cancellationToken);
            if (!sent) return (WithPlace(payload.Before), payload.CancelledBefore);
            if (payload.After is null) return (null, true);
            if (payload.After.End > now) return (WithPlace(payload.After), false);
        }

        return (before is null ? null : NextTold(before, now), false);

        // Not kept with an older notice: then the place it had before this change.
        Told? WithPlace(Told? known) => known is { Place: null } && before is not null ? known with { Place = Place(before) } : known;
    }

    private Notice? Describe(Told? told, bool cancelled, Event either, Event? after, DateTimeOffset now)
    {
        if (after is null) return told is null ? null : Cancelled(told);

        // For a repeating event, the day people know; when it has none that day, its next one.
        var coming = Upcoming(after, now, now.AddDays(400));
        var next = told is null ? null : coming.FirstOrDefault(item => Day(item.Start) == Day(told.Start));
        next ??= coming.FirstOrDefault()
            ?? (string.IsNullOrWhiteSpace(after.RecurrenceRule) ? new RecurrenceExpander.Occ(after.StartUtc, after.EndUtc, after.Id.ToString("N")) : null);

        if (told is null)
        {
            if (next is null || (cancelled ? next.End <= now : NextTold(after, now) is null)) return null;
            return new Notice(cancelled ? "EventRestored" : "EventAdded", $"{(cancelled ? "Back on" : "New")}: {after.Title}",
                When(next.Start, next.End, after.IsAllDay) + (Place(after) is { Length: > 0 } place ? $", {place}." : "."),
                Link(next), Known(next, after));
        }

        // A repeating event with no day left to come is over.
        if (next is null) return Cancelled(told);

        var newPlace = told.Place is null || string.Equals(Place(after), told.Place, StringComparison.OrdinalIgnoreCase) ? null
            : (Place(after), told.Place) switch
            {
                ("", var old) => $"No place is given now (was {old}).",
                (var place, "") => $"Now at: {place}.",
                var (place, old) => $"Now at: {place} (was {old})."
            };
        if (next.Start == told.Start && after.IsAllDay == told.AllDay)
        {
            var newEnd = next.End == told.End ? null
                : $"Now until {Until(next.End)} (was {Until(told.End)}).";
            if (newEnd is null && newPlace is null) return null;
            return new Notice("EventChanged", $"Changed: {after.Title}",
                $"{DayText(Day(next.Start))}. {string.Join(" ", new[] { newEnd, newPlace }.OfType<string>())}", Link(next), Known(next, after));

            // The time alone when both ends are on the first day.
            string Until(DateTimeOffset end)
            {
                var both = LastDay(next.Start, next.End) == Day(next.Start) && LastDay(told.Start, told.End) == Day(told.Start);
                return after.IsAllDay ? DayText(LastDay(next.Start, end)) : both ? Clock(end) : $"{DayText(Day(end))}, {Clock(end)}";
            }
        }

        var sameDay = Day(next.Start) == Day(told.Start);
        var was = told.AllDay ? (sameDay ? "all day" : $"{DayText(Day(told.Start))}, all day")
            : sameDay ? Clock(told.Start) : $"{DayText(Day(told.Start))}, {Clock(told.Start)}";
        return new Notice("EventMoved", $"Moved: {after.Title}", $"Now {When(next.Start, next.End, after.IsAllDay)} (was {was}).{(newPlace is null ? "" : " " + newPlace)}", Link(next), Known(next, after));

        Notice Cancelled(Told was) => new(
            "EventCancelled", $"Cancelled: {(after ?? either).Title}",
            !string.IsNullOrWhiteSpace((after ?? either).RecurrenceRule)
                ? $"Every date is cancelled. The next was {DayText(Day(was.Start))}, {(was.AllDay ? "all day" : Clock(was.Start))}."
                : LastDay(was.Start, was.End) > Day(was.Start) ? $"It was from {When(was.Start, was.End, was.AllDay)}."
                : $"It was on {DayText(Day(was.Start))}, {(was.AllDay ? "all day" : Clock(was.Start))}.",
            $"/Calendar?date={Day(was.Start):yyyy-MM-dd}", null);
    }

    private static Told Known(RecurrenceExpander.Occ occurrence, Event ev) => new(occurrence.Start, occurrence.End, ev.IsAllDay, Place(ev));

    private static string Place(Event ev) => ev.Location?.Trim() ?? string.Empty;

    /// <summary>The event's next day that a morning notice has already named, or none.</summary>
    private Told? NextTold(Event ev, DateTimeOffset now)
    {
        if (ev.IsDeleted || !Announced.Contains(ev.Category)) return null;
        var today = Day(now);
        // The notice for a day goes out in the morning two days before it.
        var lastTold = today.AddDays(now >= MorningOf(today) ? DaysAhead : DaysAhead - 1);
        return Upcoming(ev, now, StartOf(lastTold.AddDays(1))).FirstOrDefault() is { } next ? Known(next, ev) : null;
    }

    /// <summary>Its days that are not over, the next one first. One under way counts, whenever it began.</summary>
    private static List<RecurrenceExpander.Occ> Upcoming(Event ev, DateTimeOffset now, DateTimeOffset to) =>
        RecurrenceExpander.Expand(ev, StartOf(Day(now)), to).Where(item => item.End > now).OrderBy(item => item.Start).ToList();

    // Those that start in the time asked about, not ones under way.
    private static IEnumerable<RecurrenceExpander.Occ> Occurrences(Event ev, DateTimeOffset from, DateTimeOffset to) =>
        RecurrenceExpander.Expand(ev, from, to).Where(item => item.Start >= from && item.Start < to);

    private async Task<string[]> RecipientsAsync(NotificationKind kind, string? except, CancellationToken cancellationToken) =>
        await db.Users.AsNoTracking()
            .Where(user => user.AccountKind == UserAccountKind.Human && !user.IsDisabled && !user.PendingDeletion && user.Id != except)
            .Where(user => !db.UserNotificationPreferences.Any(choice => choice.UserId == user.Id && choice.Kind == kind && !choice.Allow))
            .Select(user => user.Id)
            .ToArrayAsync(cancellationToken);

    private DateTimeOffset MorningOf(DateOnly day) => StartOf(day).AddHours(Math.Clamp(options.CurrentValue.Hour, 0, 23));

    private static DateTimeOffset StartOf(DateOnly day) => CelebrationHelpers.ToLocalDateTime(day).ToUniversalTime();

    private static DateOnly Day(DateTimeOffset value) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, IstClock.TimeZone).DateTime);

    private static string Clock(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, IstClock.TimeZone).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string DayText(DateOnly day) => day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    private static string When(DateTimeOffset start, DateTimeOffset end, bool allDay)
    {
        var (from, to) = (DayText(Day(start)), DayText(LastDay(start, end)));
        if (from == to) return allDay ? $"{from}, all day" : $"{from}, {Clock(start)}–{Clock(end)}";
        return allDay ? $"{from} to {to}" : $"{from}, {Clock(start)} to {DayText(Day(end))}, {Clock(end)}";
    }

    // An end at midnight belongs to the day before.
    private static DateOnly LastDay(DateTimeOffset start, DateTimeOffset end) => Day(end > start ? end.AddTicks(-1) : start);

    private static string Link(RecurrenceExpander.Occ occurrence) =>
        $"/Calendar?date={Day(occurrence.Start):yyyy-MM-dd}&event={Uri.EscapeDataString(occurrence.InstanceId)}";
}
