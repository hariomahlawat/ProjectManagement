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

    /// <summary>What a notice about a change was measured from: when people had been told the event is, if they had.</summary>
    private sealed record ChangePayload(DateTimeOffset? ToldStart, bool? ToldAllDay);
    private sealed record Envelope(ChangePayload? Payload);
    private sealed record Told(DateTimeOffset Start, bool AllDay);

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

        // Anything saved since the hour has had its own notice (QueueChangeAsync), so a morning
        // with nothing to say does not turn into a late one when an event is added at noon.
        var from = StartOf(today.AddDays(1));
        var to = StartOf(today.AddDays(DaysAhead + 1));
        var events = await db.Events.AsNoTracking()
            .Where(ev => !ev.IsDeleted && Announced.Contains(ev.Category) && ev.UpdatedAt < morning
                && ev.StartUtc < to && (ev.RecurrenceRule != null || ev.StartUtc >= from))
            .ToListAsync(cancellationToken);
        var coming = events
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
        var told = before is null ? null : NextTold(before, now);

        // A notice about an earlier change that is still waiting is replaced: people are told
        // once, from what they knew to how it now stands.
        var waiting = db.NotificationDispatches.Where(item => item.Kind == NotificationKind.CalendarEventChanged
            && item.ScopeType == EventScope && item.ScopeId == scopeId
            && item.DispatchedUtc == null && item.DeadLetteredUtc == null && item.LockToken == null);
        if (await waiting.AsNoTracking().Select(item => item.PayloadJson).FirstOrDefaultAsync(cancellationToken) is { } json)
        {
            var payload = JsonSerializer.Deserialize<Envelope>(json, PayloadJson)?.Payload;
            told = payload?.ToldStart is { } start ? new Told(start, payload.ToldAllDay ?? false) : null;
            // On the database the lock is looked at again as the rows go, so one being delivered stays.
            if (db.Database.IsRelational()) await waiting.ExecuteDeleteAsync(cancellationToken);
            else db.NotificationDispatches.RemoveRange(await waiting.ToListAsync(cancellationToken));
        }

        if (Describe(told, either, after, now) is not { } notice)
        {
            return;
        }

        var recipients = await RecipientsAsync(NotificationKind.CalendarEventChanged, actorId, cancellationToken);
        await outbox.QueueAsync(
            NotificationKind.CalendarEventChanged, recipients, new ChangePayload(told?.Start, told?.AllDay),
            Module, notice.EventType, EventScope, scopeId, projectId: null, actorId,
            notice.Route, notice.Title, notice.Summary, $"calendar-change:{scopeId}:{now.UtcTicks}", cancellationToken);

        var deliverAfter = now.UtcDateTime.Add(ChangeSettles);
        foreach (var entry in db.ChangeTracker.Entries<NotificationDispatch>()
                     .Where(entry => entry.State == EntityState.Added && entry.Entity.ScopeId == scopeId))
        {
            entry.Entity.LockedUntilUtc = deliverAfter;
        }
    }

    private (string EventType, string Title, string Summary, string Route)? Describe(Told? told, Event either, Event? after, DateTimeOffset now)
    {
        if (after is null) return told is null ? null : Cancelled(told);
        // Changed to a kind that sends no notices: nothing is wrong with what people were told.
        if (!Announced.Contains(after.Category)) return null;

        if (told is null)
        {
            if (NextTold(after, now) is null) return null;
            var added = NextOccurrence(after, now)!;
            return ("EventAdded", $"New: {after.Title}",
                When(added, after.IsAllDay) + (string.IsNullOrWhiteSpace(after.Location) ? "." : $", {after.Location.Trim()}."), Link(added));
        }

        // A repeating event with no day left to come is over.
        if (NextOccurrence(after, now) is not { } next) return Cancelled(told);
        if (next.Start == told.Start && after.IsAllDay == told.AllDay) return null;

        var sameDay = Day(next.Start) == Day(told.Start);
        var was = told.AllDay ? (sameDay ? "all day" : $"{DayText(Day(told.Start))}, all day")
            : sameDay ? Clock(told.Start) : $"{DayText(Day(told.Start))}, {Clock(told.Start)}";
        return ("EventMoved", $"Moved: {after.Title}", $"Now {When(next, after.IsAllDay)} (was {was}).", Link(next));

        (string, string, string, string)? Cancelled(Told was) => (
            "EventCancelled", $"Cancelled: {(after ?? either).Title}",
            $"It was on {DayText(Day(was.Start))}, {(was.AllDay ? "all day" : Clock(was.Start))}.",
            $"/Calendar?date={Day(was.Start):yyyy-MM-dd}");
    }

    /// <summary>The event's next day that a morning notice has already named, or none.</summary>
    private Told? NextTold(Event ev, DateTimeOffset now)
    {
        if (ev.IsDeleted || !Announced.Contains(ev.Category)) return null;
        var today = Day(now);
        // The notice for a day goes out in the morning two days before it.
        var lastTold = today.AddDays(now >= MorningOf(today) ? DaysAhead : DaysAhead - 1);
        var next = Occurrences(ev, now, StartOf(lastTold.AddDays(1))).OrderBy(item => item.Start).FirstOrDefault();
        return next is null ? null : new Told(next.Start, ev.IsAllDay);
    }

    private static RecurrenceExpander.Occ? NextOccurrence(Event ev, DateTimeOffset now) =>
        string.IsNullOrWhiteSpace(ev.RecurrenceRule)
            ? new RecurrenceExpander.Occ(ev.StartUtc, ev.EndUtc, ev.Id.ToString("N"))
            : Occurrences(ev, now, now.AddDays(400)).OrderBy(item => item.Start).FirstOrDefault();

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

    private static string When(RecurrenceExpander.Occ occurrence, bool allDay)
    {
        var day = DayText(Day(occurrence.Start));
        if (allDay) return $"{day}, all day";
        return Day(occurrence.End) == Day(occurrence.Start)
            ? $"{day}, {Clock(occurrence.Start)}–{Clock(occurrence.End)}"
            : $"{day}, {Clock(occurrence.Start)}";
    }

    private static string Link(RecurrenceExpander.Occ occurrence) =>
        $"/Calendar?date={Day(occurrence.Start):yyyy-MM-dd}&event={Uri.EscapeDataString(occurrence.InstanceId)}";
}
