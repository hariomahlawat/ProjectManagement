using System.Globalization;
using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Services.Workspace;
using ProjectManagement.ViewModels.Workspace;

namespace ProjectManagement.Services.Dashboard;

/// <summary>What is coming up, beside the Dashboard title: the next few and how many there are in all.</summary>
public sealed record DashboardComingUpVm(IReadOnlyList<DashboardComingUpItemVm> Items, int Total)
{
    public static readonly DashboardComingUpVm Empty = new(Array.Empty<DashboardComingUpItemVm>(), 0);
}

/// <param name="When">"Today, 15:00", "Tomorrow, all day", "Wed 30 Dec, 10:30".</param>
/// <param name="IsSoon">Today or tomorrow.</param>
/// <param name="Tone">The Calendar's colour for it: visit, inspection, conference, event, birthday, anniversary or holiday.</param>
/// <param name="Url">The Calendar, open on it.</param>
public sealed record DashboardComingUpItemVm(string When, bool IsSoon, string Title, string? Location, string Tone, string Url);

/// <summary>
/// The next seven days for the line beside the Dashboard title (docs/ux/app-shell-and-dashboard.md):
/// events with their repeats, celebrations unless the viewer hides them, and the days the office is
/// closed. The events come from the query My Workspace uses, so both pages list the same ones.
/// </summary>
internal static class DashboardComingUp
{
    private const int WindowDays = 7;
    public const int MaximumItems = 4;
    // More than are shown, because the order within today differs a little from the query's.
    private const int LoadedItems = 20;

    public static async Task<DashboardComingUpVm> LoadAsync(
        ApplicationDbContext db,
        string userId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var upcoming = await WorkspaceUpcomingEventQuery.LoadResultAsync(
            db, userId, now.UtcDateTime, cancellationToken, WindowDays, LoadedItems);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, IstClock.TimeZone).Date);
        var end = today.AddDays(WindowDays);
        // A restricted holiday the office does not keep is a note on the Calendar, not a closed day.
        var holidays = await db.Holidays.AsNoTracking()
            .Where(holiday => holiday.Date >= today && holiday.Date < end && holiday.IsObservedAsOfficeHoliday)
            .OrderBy(holiday => holiday.Date).ThenBy(holiday => holiday.Name)
            .ToListAsync(cancellationToken);

        // Within a day: the holiday, then what lasts all day, then by time. Something that began on
        // an earlier day counts as today's.
        var items = holidays
            .Select(holiday => (Day: holiday.Date, Rank: 0, Start: DateTimeOffset.MinValue, Item: new DashboardComingUpItemVm(
                $"{DayText(holiday.Date, today)}, holiday", IsSoon(holiday.Date, today), holiday.Name, null, "holiday", CalendarUrl(holiday.Date, null))))
            .Concat(upcoming.Items.Select(item =>
            {
                var day = item.LocalDate < today ? today : item.LocalDate;
                return (Day: day, Rank: item.IsAllDay ? 1 : 2, Start: item.StartUtc, Item: Describe(item, day, today));
            }))
            .OrderBy(entry => entry.Day).ThenBy(entry => entry.Rank).ThenBy(entry => entry.Start)
            .Select(entry => entry.Item)
            .Take(MaximumItems)
            .ToList();

        return new DashboardComingUpVm(items, upcoming.TotalCount + holidays.Count);
    }

    private static DashboardComingUpItemVm Describe(WorkspaceUpcomingEventVm item, DateOnly day, DateOnly today)
    {
        var tone = item.IsCelebration ? item.CategoryLabel.ToLowerInvariant() : item.Tone;
        return new DashboardComingUpItemVm(
            DayText(day, today) + TimeText(item, day),
            IsSoon(day, today),
            item.Title,
            string.IsNullOrWhiteSpace(item.Location) ? null : item.Location.Trim(),
            tone,
            CalendarUrl(day, item.InstanceId));
    }

    private static string TimeText(WorkspaceUpcomingEventVm item, DateOnly day)
    {
        // "Birthday: ..." needs no time.
        if (item.IsCelebration) return string.Empty;
        if (item.IsAllDay) return ", all day";
        if (item.LocalDate == day) return ", " + Clock(item.StartUtc);

        // Under way since an earlier day: when it ends, if that is today.
        var ends = TimeZoneInfo.ConvertTime(item.EndUtc, IstClock.TimeZone);
        return DateOnly.FromDateTime(ends.Date) == day ? ", until " + Clock(item.EndUtc) : ", under way";
    }

    private static string Clock(DateTimeOffset value)
        => TimeZoneInfo.ConvertTime(value, IstClock.TimeZone).ToString("HH:mm", CultureInfo.InvariantCulture);

    private static bool IsSoon(DateOnly day, DateOnly today) => day <= today.AddDays(1);

    private static string DayText(DateOnly day, DateOnly today)
        => day <= today ? "Today"
            : day == today.AddDays(1) ? "Tomorrow"
            : day.ToString("ddd d MMM", CultureInfo.InvariantCulture);

    // calendar.js opens the Calendar on the day and shows the event's details.
    private static string CalendarUrl(DateOnly day, string? instanceId)
        => $"/Calendar?date={day:yyyy-MM-dd}" + (instanceId is null ? string.Empty : $"&event={Uri.EscapeDataString(instanceId)}");
}
