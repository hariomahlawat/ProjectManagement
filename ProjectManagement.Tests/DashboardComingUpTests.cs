using Microsoft.EntityFrameworkCore;
using ProjectManagement.Data;
using ProjectManagement.Models;
using ProjectManagement.Models.Scheduling;
using ProjectManagement.Services.Dashboard;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>The line beside the Dashboard title. It is Monday 28 December 2026, 10:30 IST.</summary>
public sealed class DashboardComingUpTests
{
    private static readonly DateTimeOffset Now = Ist(28, 10, 30);

    [Fact]
    public async Task NothingComing_IsEmpty()
    {
        await using var db = CreateContext();
        db.Events.AddRange(
            NewEvent("Over already", Ist(28, 9), Ist(28, 10)),
            NewEvent("Beyond the week", Ist(28, 9).AddDays(8), Ist(28, 10).AddDays(8)));
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
    }

    [Fact]
    public async Task SaysWhenInPlainWordsAndLinksToTheEvent()
    {
        await using var db = CreateContext();
        var visit = NewEvent("Visit", Ist(29, 14), Ist(29, 16), EventCategory.Visit);
        visit.Location = " Bay 1 ";
        db.Events.AddRange(
            NewEvent("Review", Ist(28, 15), Ist(28, 16), EventCategory.Conference),
            visit,
            NewEvent("Inspection", Ist(30, 0), Ist(31, 0).AddDays(1), EventCategory.Insp, allDay: true));
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        Assert.Equal(new[] { "Today, 15:00", "Tomorrow, 14:00", "Wed 30 Dec, all day" }, result.Items.Select(item => item.When));
        Assert.Equal(new[] { true, true, false }, result.Items.Select(item => item.IsSoon));
        Assert.Equal(new[] { "conference", "visit", "inspection" }, result.Items.Select(item => item.Tone));
        Assert.Equal("Bay 1", result.Items[1].Location);
        Assert.Equal($"/Calendar?date=2026-12-29&event={visit.Id:N}", result.Items[1].Url);
    }

    [Fact]
    public async Task ShowsFourAndCountsThemAll()
    {
        await using var db = CreateContext();
        db.Events.AddRange(Enumerable.Range(0, 24).Select(i => NewEvent($"Event {i:00}", Ist(29, 9).AddMinutes(i), Ist(29, 10).AddMinutes(i))));
        db.Holidays.Add(new Holiday { Date = new DateOnly(2027, 1, 1), Name = "New Year's Day" });
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        Assert.Equal(new[] { "Event 00", "Event 01", "Event 02", "Event 03" }, result.Items.Select(item => item.Title));
        Assert.Equal(25, result.Total);
    }

    [Fact]
    public async Task SomethingUnderWaySinceYesterday_IsTodays()
    {
        await using var db = CreateContext();
        db.Events.AddRange(
            NewEvent("Today at eleven", Ist(28, 11), Ist(28, 12)),
            NewEvent("Night watch", Ist(27, 20), Ist(28, 18)),
            NewEvent("Exercise", Ist(27, 6), Ist(30, 18)),
            NewEvent("Camp", Ist(26, 0), Ist(30, 0), allDay: true));
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        Assert.Equal(
            new[] { "Camp|Until tomorrow", "Exercise|Until Wed 30 Dec", "Night watch|Now, until 18:00", "Today at eleven|Today, 11:00" },
            result.Items.Select(item => $"{item.Title}|{item.When}"));
        Assert.All(result.Items, item => Assert.StartsWith("/Calendar?date=2026-12-28&event=", item.Url));
    }

    [Fact]
    public async Task AnEndAtMidnight_IsSaidInWords()
    {
        await using var db = CreateContext();
        db.Events.Add(NewEvent("Late watch", Ist(28, 8), Ist(29, 0)));
        await db.SaveChangesAsync();

        Assert.Equal("Now, until midnight", Assert.Single((await DashboardComingUp.LoadAsync(db, "u", Now, default)).Items).When);
    }

    [Fact]
    public async Task ARepeatingEventInTheEveningShowsOnItsDay()
    {
        await using var db = CreateContext();
        var weekly = NewEvent("Evening class", Ist(1, 19), Ist(1, 20));
        weekly.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU";
        db.Events.Add(weekly);
        await db.SaveChangesAsync();

        var item = Assert.Single((await DashboardComingUp.LoadAsync(db, "u", Now, default)).Items);

        Assert.Equal("Tomorrow, 19:00", item.When);
        Assert.StartsWith("/Calendar?date=2026-12-29&event=", item.Url);
    }

    [Fact]
    public async Task AnAllDayEventToday_ComesBeforeHoweverManyAreUnderWay()
    {
        await using var db = CreateContext();
        db.Events.AddRange(Enumerable.Range(0, 24).Select(i => NewEvent($"Under way {i:00}", Ist(27, 9).AddMinutes(i), Ist(28, 18))));
        db.Events.Add(NewEvent("Annual day", Ist(28, 0), Ist(29, 0), allDay: true));
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        Assert.Equal("Annual day", result.Items[0].Title);
        Assert.Equal(25, result.Total);
    }

    [Fact]
    public async Task ClosedDaysShow_ARestrictedHolidayTheOfficeDoesNotKeepDoesNot()
    {
        await using var db = CreateContext();
        db.Holidays.AddRange(
            new Holiday { Date = new DateOnly(2027, 1, 1), Name = "New Year's Day", Type = HolidayType.Gazetted },
            new Holiday { Date = new DateOnly(2026, 12, 30), Name = "Restricted", Type = HolidayType.Restricted, IsObservedAsOfficeHoliday = false });
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        var item = Assert.Single(result.Items);
        Assert.Equal(("Fri 1 Jan, holiday", "New Year's Day", "holiday", "/Calendar?date=2027-01-01"), (item.When, item.Title, item.Tone, item.Url));
        Assert.Equal(1, result.Total);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task CelebrationsFollowTheViewersOwnChoice(bool shows, int expected)
    {
        await using var db = CreateContext();
        db.Users.Add(new ApplicationUser { Id = "u", UserName = "u", FullName = "Viewer", ShowCelebrationsInCalendar = shows });
        db.Celebrations.Add(new Celebration { Id = Guid.NewGuid(), EventType = CelebrationType.Birthday, Name = "Demo Officer", Day = 29, Month = 12, CreatedById = "seed" });
        await db.SaveChangesAsync();

        var result = await DashboardComingUp.LoadAsync(db, "u", Now, default);

        Assert.Equal(expected, result.Total);
        Assert.All(result.Items, item => Assert.Equal(("Tomorrow", "birthday"), (item.When, item.Tone)));
    }

    // December 2026, Indian Standard Time.
    private static DateTimeOffset Ist(int day, int hour, int minute = 0)
        => new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(5.5)).ToUniversalTime();

    private static Event NewEvent(string title, DateTimeOffset start, DateTimeOffset end, EventCategory category = EventCategory.Other, bool allDay = false)
        => new() { Id = Guid.NewGuid(), Title = title, StartUtc = start, EndUtc = end, Category = category, IsAllDay = allDay };

    private static ApplicationDbContext CreateContext()
        => new(new DbContextOptionsBuilder<ApplicationDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
}
