using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using ProjectManagement.Models;
using ProjectManagement.Utilities;

namespace ProjectManagement.Helpers;

public static class RecurrenceExpander
{
    private static readonly TimeZoneInfo Tz = TimeZoneHelper.GetIst();

    public sealed record Occ(DateTimeOffset Start, DateTimeOffset End, string InstanceId);

    /// <summary>The start of the named occurrence when the event has one then; otherwise of the
    /// next one; otherwise (the series is over, or the event does not repeat) the event's own.</summary>
    public static DateTimeOffset StartNear(Event ev, DateTimeOffset? occurrence, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(ev.RecurrenceRule)) return ev.StartUtc;
        if (occurrence is { } asked)
        {
            // Whole seconds: that is what the page is given to send back.
            var named = Expand(ev, asked.AddMinutes(-1), asked.AddMinutes(1))
                .FirstOrDefault(o => (o.Start - asked).Duration() < TimeSpan.FromSeconds(1));
            if (named is not null) return named.Start;
        }
        return Expand(ev, now, now.AddDays(400)).OrderBy(o => o.Start).FirstOrDefault()?.Start ?? ev.StartUtc;
    }

    /// <param name="onFailure">Told when the recurrence cannot be expanded (a bad rule, a missing
    /// time-zone dependency), so the caller can log it; the event then shows as a single instance.</param>
    public static IEnumerable<Occ> Expand(Event ev, DateTimeOffset windowStart, DateTimeOffset windowEnd, Action<Exception>? onFailure = null)
    {
        // No recurrence -> just return the event if it overlaps the window
        if (string.IsNullOrWhiteSpace(ev.RecurrenceRule))
        {
            if (ev.StartUtc < windowEnd && ev.EndUtc > windowStart)
                return new[] { new Occ(ev.StartUtc, ev.EndUtc, ev.Id.ToString("N")) };
            return Array.Empty<Occ>();
        }

        try
        {
            var startLocal = TimeZoneInfo.ConvertTime(ev.StartUtc, Tz);
            var endLocal   = TimeZoneInfo.ConvertTime(ev.EndUtc, Tz);

            var ical = new CalendarEvent
            {
                DtStart = new CalDateTime(startLocal.DateTime, Tz.Id),
                DtEnd   = new CalDateTime(endLocal.DateTime, Tz.Id)
            };

            var r = new RecurrencePattern(ev.RecurrenceRule);
            if (ev.RecurrenceUntilUtc.HasValue)
            {
                var untilLocal = TimeZoneInfo.ConvertTime(ev.RecurrenceUntilUtc.Value, Tz);
                r.Until = untilLocal.DateTime;
            }
            ical.RecurrenceRules.Add(r);

            // Materialised here so a failure during enumeration is caught below, not by the caller.
            // The library compares the window with the event's own wall clock, so the window is given
            // in IST too. Given in UTC it ended five and a half hours early: a repeating event at
            // 18:30 or later was missing from the last day of the window.
            var occs = ical.GetOccurrences(
                TimeZoneInfo.ConvertTime(windowStart, Tz).DateTime,
                TimeZoneInfo.ConvertTime(windowEnd, Tz).DateTime);
            return occs.Select(o =>
            {
                var sUtc = o.Period.StartTime.AsUtc;
                var eUtc = o.Period.EndTime.AsUtc;
                var id = $"{ev.Id:N}_{sUtc:yyyyMMddTHHmmssZ}";
                return new Occ(new DateTimeOffset(sUtc), new DateTimeOffset(eUtc), id);
            }).Where(o => o.Start < windowEnd && o.End > windowStart).ToList();
        }
        catch (Exception ex)
        {
            onFailure?.Invoke(ex);
            // Bad RRULE or TZ edge case: fail soft as a single instance
            if (ev.StartUtc < windowEnd && ev.EndUtc > windowStart)
                return new[] { new Occ(ev.StartUtc, ev.EndUtc, ev.Id.ToString("N")) };
            return Array.Empty<Occ>();
        }
    }
}
