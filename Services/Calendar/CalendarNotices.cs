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
/// changed or cancelled, or one is added too late for the morning notice, a short one follows.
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
    private const string DayScope = "CalendarDay";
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
    /// <param name="Title">What it was called when they were told; null in an older notice.</param>
    private sealed record Told(DateTimeOffset Start, DateTimeOffset End, bool AllDay, string? Place, string? Title = null);

    /// <summary>Kept with a notice about a change: what people knew before it, and know after it.</summary>
    /// <param name="Before">Null when they had not been told of the event, or knew it was cancelled.</param>
    /// <param name="CancelledBefore">They had last been told it was cancelled.</param>
    /// <param name="After">Null when the notice says it is cancelled.</param>
    /// <param name="DaysBefore">The days they had been told of, for an event that repeats.</param>
    /// <param name="OverBefore">A day of it, known, that was over already.</param>
    /// <param name="Missed">Those the notice before this one had not reached when this one replaced it.</param>
    /// <param name="NamedBefore">Another day of it, as a morning notice gave it while a change was waiting.</param>
    private sealed record ChangePayload(
        Told? Before, bool CancelledBefore, Told? After, DateOnly[]? DaysBefore = null, DateOnly? OverBefore = null, string[]? Missed = null, Told? NamedBefore = null);
    private sealed record Envelope(ChangePayload? Payload);

    /// <summary>Kept with a morning notice: each event as it was named.</summary>
    private sealed record MorningPayload(DateOnly Day, Dictionary<string, Told[]>? Named);
    private sealed record MorningEnvelope(MorningPayload? Payload);

    /// <param name="Days">The days they have been told of; more than one only when it repeats.</param>
    /// <param name="LastTold">The last day the morning notices so far were for.</param>
    /// <param name="Over">A day of it that is over already, today: there is no news in it.</param>
    /// <param name="Named">What a morning notice said since a notice that is still waiting.</param>
    private sealed record Knowledge(Told? Told, bool Cancelled, DateOnly[] Days, DateOnly LastTold, DateOnly? Over = null, Told? Named = null);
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

        // The day an event's own notice gave today is not named again: not twice within the hour,
        // and a morning with nothing to say does not turn into a late one when one is added at noon.
        var since = StartOf(today).UtcDateTime;
        var ownNotice = (await db.NotificationDispatches.AsNoTracking()
                .Where(item => item.Kind == NotificationKind.CalendarEventChanged && item.ScopeType == EventScope && item.CreatedUtc >= since)
                .GroupBy(item => new { item.ScopeId, item.Fingerprint })
                .Select(item => new { item.Key.ScopeId, CreatedUtc = item.Max(row => row.CreatedUtc), PayloadJson = item.Min(row => row.PayloadJson) })
                .ToListAsync(cancellationToken))
            .GroupBy(item => item.ScopeId!)
            .ToDictionary(item => item.Key, item => PayloadOf(item.MaxBy(row => row.CreatedUtc)!.PayloadJson)?.After is { } told ? Day(told.Start) : (DateOnly?)null);
        var from = StartOf(today.AddDays(1));
        var to = StartOf(today.AddDays(DaysAhead + 1));
        var events = await db.Events.AsNoTracking()
            .Where(ev => !ev.IsDeleted && Announced.Contains(ev.Category)
                && ev.StartUtc < to && (ev.RecurrenceRule != null || ev.StartUtc >= from))
            .ToListAsync(cancellationToken);
        var coming = events
            .SelectMany(ev => Occurrences(ev, from, to).Where(item => ownNotice.GetValueOrDefault(ev.Id.ToString("N")) != Day(item.Start)).Select(occurrence => (Event: ev, occurrence.Start, Told: Known(occurrence, ev))))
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
            NotificationKind.CalendarEventsComing, recipients,
            new MorningPayload(today, coming.SelectMany(day => day).GroupBy(item => item.Event.Id.ToString("N")).ToDictionary(item => item.Key, item => item.Select(one => one.Told).ToArray())),
            Module, "EventsComing", DayScope, $"{today:yyyy-MM-dd}", projectId: null, actorUserId: null,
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
        var rows = await LockNoticesAsync(scopeId, cancellationToken);
        var last = rows.OrderByDescending(row => row.CreatedUtc).ThenByDescending(row => row.Id).FirstOrDefault();
        var waiting = rows.Where(row => row.DispatchedUtc == null && row.DeadLetteredUtc == null && row.LockToken == null).ToList();
        // Once one person has the last notice, or it is on its way to them, it counts as known.
        var sent = last is not null && rows.Any(row => row.Fingerprint == last.Fingerprint && row.DeadLetteredUtc == null && !waiting.Contains(row));

        var known = await KnownAsync(scopeId, last, sent, before, now, cancellationToken);
        var notice = Describe(known, either, after, now);
        if (notice is null && known.Named is { } named)
        {
            // Taken back, but another day of it was named this morning as it then stood. What they
            // knew before is still what the next change is measured from.
            notice = Describe(known with { Told = named, Cancelled = false }, either, after, now);
        }

        // Nothing new to say to those who have the last notice: the others are still to get it.
        if (notice is null && sent) return;

        var missed = sent ? waiting.Select(row => row.RecipientUserId).ToArray() : (PayloadOf(last?.PayloadJson)?.Missed ?? Array.Empty<string>())
            // Its delivery had begun when the last change was made, and failed.
            .Union(waiting.Where(row => row.Fingerprint != last?.Fingerprint).Select(row => row.RecipientUserId)).ToArray();

        // Otherwise one that is still waiting is taken back. People are told once, from what they
        // knew to how it now stands.
        if (waiting.Count > 0)
        {
            db.NotificationDispatches.RemoveRange(waiting);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (notice is null)
        {
            // It stands as the notice before that one said, which some have and some were still to get.
            var stands = rows.Where(row => row.Fingerprint != last?.Fingerprint && row.DeadLetteredUtc == null && !waiting.Contains(row)).MaxBy(row => row.CreatedUtc);
            if (missed.Length == 0 || stands is null || PayloadOf(stands.PayloadJson) is not { } payload) return;
            var still = (await RecipientsAsync(NotificationKind.CalendarEventChanged, stands.ActorUserId, cancellationToken)).Intersect(missed).ToArray();
            await outbox.QueueAsync(
                NotificationKind.CalendarEventChanged, still, payload,
                Module, stands.EventType, EventScope, scopeId, projectId: null, stands.ActorUserId,
                stands.Route, stands.Title, stands.Summary, stands.Fingerprint, cancellationToken);
        }
        else
        {
            // Someone else corrected the words of an event that was just moved: the notice is still
            // about the move, so it is the one who moved it who is not told.
            var actor = !sent && last is not null && last.EventType == notice.EventType && SameButForWords(before, after) ? last.ActorUserId : actorId;
            var recipients = await RecipientsAsync(NotificationKind.CalendarEventChanged, actor, cancellationToken);
            await outbox.QueueAsync(
                NotificationKind.CalendarEventChanged, recipients,
                new ChangePayload(known.Told, known.Cancelled, notice.Now, known.Days, known.Over, missed.Length == 0 ? null : missed, known.Named),
                Module, notice.EventType, EventScope, scopeId, projectId: null, actor,
                notice.Route, notice.Title, notice.Summary, $"calendar-change:{scopeId}:{now.UtcTicks}", cancellationToken);
        }

        var deliverAfter = now.UtcDateTime.Add(ChangeSettles);
        foreach (var entry in db.ChangeTracker.Entries<NotificationDispatch>()
                     .Where(entry => entry.State == EntityState.Added && entry.Entity.ScopeId == scopeId))
        {
            entry.Entity.LockedUntilUtc = deliverAfter;
        }
    }

    /// <summary>
    /// The notices about changes to the event. They are locked on the database, so delivery cannot
    /// pick one up between looking at it and taking it back.
    /// </summary>
    private Task<List<NotificationDispatch>> LockNoticesAsync(string scopeId, CancellationToken cancellationToken)
    {
        var kind = NotificationKind.CalendarEventChanged;
        if (!db.Database.IsNpgsql())
        {
            return db.NotificationDispatches
                .Where(item => item.Kind == kind && item.ScopeType == EventScope && item.ScopeId == scopeId)
                .ToListAsync(cancellationToken);
        }

        return db.NotificationDispatches.FromSql(
            $"SELECT * FROM \"NotificationDispatches\" WHERE \"Kind\" = {kind.ToString()} AND \"ScopeType\" = {EventScope} AND \"ScopeId\" = {scopeId} ORDER BY \"CreatedUtc\", \"Id\" FOR UPDATE")
            .ToListAsync(cancellationToken);
    }

    private static ChangePayload? PayloadOf(string? json) => json is null ? null : JsonSerializer.Deserialize<Envelope>(json, PayloadJson)?.Payload;

    private static bool SameButForWords(Event? before, Event? after) => before is not null && after is not null
        && before.StartUtc == after.StartUtc && before.EndUtc == after.EndUtc && before.IsAllDay == after.IsAllDay && Place(before) == Place(after)
        && before.RecurrenceRule == after.RecurrenceRule && before.RecurrenceUntilUtc == after.RecurrenceUntilUtc && before.RecurrenceExDates == after.RecurrenceExDates;

    /// <summary>What people know of the event before this change.</summary>
    private async Task<Knowledge> KnownAsync(
        string scopeId, NotificationDispatch? last, bool sent, Event? before, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var today = Day(now);
        var mornings = new[] { $"{today:yyyy-MM-dd}", $"{today.AddDays(-1):yyyy-MM-dd}" };
        var morning = (await db.NotificationDispatches.AsNoTracking()
                .Where(item => item.Kind == NotificationKind.CalendarEventsComing && item.ScopeType == DayScope && mornings.Contains(item.ScopeId))
                .GroupBy(item => item.ScopeId)
                .Select(day => new { Day = day.Key, PayloadJson = day.Min(item => item.PayloadJson), CreatedUtc = day.Min(item => item.CreatedUtc) })
                .ToListAsync(cancellationToken))
            .OrderByDescending(item => item.Day, StringComparer.Ordinal)
            .ToList();
        var namedDays = morning
            .Select(item => (item.CreatedUtc, Days: JsonSerializer.Deserialize<MorningEnvelope>(item.PayloadJson!, PayloadJson)?.Payload?.Named?.GetValueOrDefault(scopeId)))
            .Where(item => item.Days is { Length: > 0 }).ToList();
        var named = namedDays.FirstOrDefault();

        // The notice for a day goes out in the morning two days before it, if it has gone out yet.
        // A morning with nothing to name leaves none behind, so well past the hour counts as well.
        var lastTold = today.AddDays(morning.Any(item => item.Day == mornings[0]) || now >= MorningOf(today).AddMinutes(10) ? DaysAhead : DaysAhead - 1);
        var days = before is null ? new() : Upcoming(before, now, StartOf(lastTold.AddDays(1)));
        DateOnly? over = before is { IsDeleted: false } && Announced.Contains(before.Category) && days.All(item => Day(item.Start) != today)
            && Occurrences(before, StartOf(today), StartOf(today.AddDays(1))).Any() ? today : null;

        if (last is not null && PayloadOf(last.PayloadJson) is { } payload)
        {
            // Nobody has it yet: they know what they knew before it, and what a morning notice said since.
            if (!sent)
            {
                var since = named.Days is { } read && named.CreatedUtc > last.CreatedUtc ? read.Where(item => item.End > now).ToArray() : Array.Empty<Told>();
                var knew = payload.DaysBefore ?? DaysOf(days);
                return new(Complete(StillToCome(payload.Before, knew)), payload.CancelledBefore,
                    knew.Union(since.Select(item => Day(item.Start))).Order().ToArray(), lastTold, payload.OverBefore,
                    since.FirstOrDefault() ?? (payload.NamedBefore is { } earlier && earlier.End > now ? earlier : null));
            }

            if (payload.After is null) return new(null, true, Array.Empty<DateOnly>(), lastTold);
            if (payload.After.End > now) return new(Complete(payload.After), false, DaysOf(days), lastTold, over);
        }

        if (before is null || before.IsDeleted) return new(null, false, Array.Empty<DateOnly>(), lastTold);

        // No longer a kind that is announced, but people were told of it while it was.
        if (!Announced.Contains(before.Category))
        {
            var still = namedDays.SelectMany(item => item.Days!).DistinctBy(item => Day(item.Start))
                .Where(item => item.End > now).OrderBy(item => item.Start).ToArray();
            return new(still.FirstOrDefault(), false, still.Select(item => Day(item.Start)).Distinct().ToArray(), lastTold);
        }

        return new(days.Count == 0 ? null : Complete(Known(days[0], before) with { Title = null }), false, DaysOf(days), lastTold, over);

        // The day of a series they knew is over since: the next one they knew, at the same time.
        Told? StillToCome(Told? told, DateOnly[] knew)
        {
            if (told is null || told.End > now || string.IsNullOrWhiteSpace(before?.RecurrenceRule)) return told;
            var day = Day(told.Start);
            var following = knew.Where(item => item > day && item >= today).Order().Cast<DateOnly?>().FirstOrDefault();
            if (following is not { } then) return null;
            var by = TimeSpan.FromDays(then.DayNumber - day.DayNumber);
            return told with { Start = told.Start + by, End = told.End + by };
        }

        static DateOnly[] DaysOf(List<RecurrenceExpander.Occ> occurrences) => occurrences.Select(item => Day(item.Start)).Distinct().ToArray();

        // The name they last read. A place not kept with an older notice is the one it had before this change.
        Told? Complete(Told? told)
        {
            if (told is null) return null;
            var title = named.Days is { } read && (last is null || told.Title is null || named.CreatedUtc > last.CreatedUtc) ? read[0].Title : told.Title;
            return told with { Title = title ?? before?.Title, Place = told.Place ?? (before is null ? null : Place(before)) };
        }
    }

    private Notice? Describe(Knowledge known, Event either, Event? after, DateTimeOffset now)
    {
        var (told, cancelled, days, lastTold, over, _) = known;
        if (after is null) return told is null ? null : Cancelled(told);

        // For a repeating event, the day people know; when it has none that day, its next one.
        var coming = Upcoming(after, now, now.AddDays(400));
        var next = told is null ? null : coming.FirstOrDefault(item => Day(item.Start) == Day(told.Start));
        next ??= coming.FirstOrDefault()
            ?? (string.IsNullOrWhiteSpace(after.RecurrenceRule) ? new RecurrenceExpander.Occ(after.StartUtc, after.EndUtc, after.Id.ToString("N")) : null);

        if (told is null)
        {
            if (next is null || (cancelled ? next.End <= now : !TooLateForTheMorning(after, next, now))) return null;
            return new Notice(cancelled ? "EventRestored" : "EventAdded", $"{(cancelled ? "Back on" : "New")}: {after.Title}",
                When(next.Start, next.End, after.IsAllDay) + (Place(after) is { Length: > 0 } place ? $", {place}." : ".")
                + (coming.Count > 1 ? $" It repeats{HowOften(after.RecurrenceRule!)}." : ""),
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
        var later = coming.Count > 1 ? "Later dates change too." : null;

        // The other days they were told of, and the ones added too late for a morning notice.
        var has = coming.Select(item => Day(item.Start)).ToHashSet();
        var gone = days.Where(day => day >= Day(now) && day != Day(told.Start) && !has.Contains(day)
                && !(day == Day(now) && Occurrences(after, StartOf(day), StartOf(day.AddDays(1))).Any())).Select(DayText).ToArray();
        var off = gone.Length == 0 ? null : $"Not on {string.Join(" or ", gone)} any more.";
        var extra = has.Where(day => Announced.Contains(after.Category) && day >= Day(now) && day != over && day <= lastTold && day != Day(next.Start) && !days.Contains(day))
            .Order().Select(DayText).ToArray();
        var also = extra.Length == 0 ? null : $"Also on {string.Join(" and ", extra)}.";

        if (next.Start == told.Start && after.IsAllDay == told.AllDay)
        {
            var newEnd = next.End == told.End ? null
                : $"Now until {Until(next.End)} (was {Until(told.End)}).";
            if (newEnd is null && newPlace is null && off is null && also is null) return null;
            var same = newEnd is null && newPlace is null;
            return new Notice("EventChanged", $"Changed: {after.Title}",
                Say(same ? null : $"{DayText(Day(next.Start))}.", newEnd, newPlace, same ? null : later, off, also, Called(told, after)), Link(next), Known(next, after));

            // The time alone when both ends are on the first day.
            string Until(DateTimeOffset end)
            {
                var both = LastDay(next.Start, next.End) == Day(next.Start) && LastDay(told.Start, told.End) == Day(told.Start);
                return after.IsAllDay ? DayText(LastDay(next.Start, end)) : both ? Clock(end) : $"{DayText(Day(end))}, {Clock(end)}";
            }
        }

        var sameDay = Day(next.Start) == Day(told.Start);
        var several = LastDay(told.Start, told.End) > Day(told.Start) && (told.AllDay || next.End != told.End);
        var was = several ? When(told.Start, told.End, told.AllDay)
            : told.AllDay ? (sameDay ? "all day" : $"{DayText(Day(told.Start))}, all day")
            : sameDay ? Clock(told.Start) : $"{DayText(Day(told.Start))}, {Clock(told.Start)}";
        return new Notice("EventMoved", $"Moved: {after.Title}",
            Say($"Now {When(next.Start, next.End, after.IsAllDay)} (was {was}).", newPlace, later, off, also, Called(told, after)), Link(next), Known(next, after));

        Notice Cancelled(Told was) => new(
            "EventCancelled", $"Cancelled: {(after ?? either).Title}",
            Say(!string.IsNullOrWhiteSpace((after ?? either).RecurrenceRule)
                ? $"Every date is cancelled. The next was {DayText(Day(was.Start))}, {(was.AllDay ? "all day" : Clock(was.Start))}."
                : LastDay(was.Start, was.End) > Day(was.Start) ? $"It was from {When(was.Start, was.End, was.AllDay)}."
                : $"It was on {DayText(Day(was.Start))}, {(was.AllDay ? "all day" : Clock(was.Start))}.", Called(was, after ?? either)),
            $"/Calendar?date={Day(was.Start):yyyy-MM-dd}", null);

        static string Say(params string?[] sentences) => string.Join(" ", sentences.OfType<string>());

        // Its new name alone means nothing to someone who was told the old one.
        static string? Called(Told told, Event ev) =>
            told.Title is null || string.Equals(told.Title.Trim(), ev.Title.Trim(), StringComparison.OrdinalIgnoreCase) ? null : $"It was called “{told.Title.Trim()}”.";
    }

    /// <summary>It starts within the days the last morning notice was for, so the next would not name it in time.</summary>
    private bool TooLateForTheMorning(Event ev, RecurrenceExpander.Occ next, DateTimeOffset now)
    {
        var today = Day(now);
        return !ev.IsDeleted && Announced.Contains(ev.Category) && next.End > now
            && Day(next.Start) <= today.AddDays(now >= MorningOf(today) ? DaysAhead : DaysAhead - 1);
    }

    private static Told Known(RecurrenceExpander.Occ occurrence, Event ev) => new(occurrence.Start, occurrence.End, ev.IsAllDay, Place(ev), ev.Title);

    /// <summary>" every week", " every 2 months"; nothing for a rule the Calendar's editor does not make.</summary>
    private static string HowOften(string rule)
    {
        var pattern = new Ical.Net.DataTypes.RecurrencePattern(rule);
        var unit = pattern.Frequency switch { Ical.Net.FrequencyType.Weekly => "week", Ical.Net.FrequencyType.Monthly => "month", _ => null };
        return unit is null ? "" : pattern.Interval > 1 ? $" every {pattern.Interval} {unit}s" : $" every {unit}";
    }

    private static string Place(Event ev) => ev.Location?.Trim() ?? string.Empty;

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
