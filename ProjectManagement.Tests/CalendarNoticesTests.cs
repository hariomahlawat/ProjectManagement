using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ProjectManagement.Configuration;
using ProjectManagement.Data;
using ProjectManagement.Infrastructure;
using ProjectManagement.Models;
using ProjectManagement.Models.Notifications;
using ProjectManagement.Services;
using ProjectManagement.Services.Calendar;
using ProjectManagement.Services.Notifications;
using Xunit;

namespace ProjectManagement.Tests;

/// <summary>Notices about coming events. It is Monday 28 December 2026 unless a test says otherwise.</summary>
public sealed class CalendarNoticesTests : IDisposable
{
    private readonly SettableClock _clock = new() { UtcNow = Ist(28, 8, 1) };
    private readonly CalendarNoticeOptions _options = new();
    private readonly ApplicationDbContext _db = new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    public CalendarNoticesTests()
    {
        AddUser("a");
        AddUser("b");
        _db.SaveChanges();
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Morning_NamesTomorrowAndTheDayAfter_OnceForEveryone()
    {
        AddUser("gone", disabled: true);
        AddUser("machine", kind: UserAccountKind.Service);
        AddEvent("Rehearsal", Ist(29, 17), EventCategory.Conference);
        AddEvent("Study group", Ist(29, 14), EventCategory.Visit);
        AddEvent("Annual inspection", Ist(30, 0), EventCategory.Insp, allDay: true);
        AddEvent("Stock check", Ist(29, 9), EventCategory.Other);
        AddEvent("Today", Ist(28, 15), EventCategory.Visit);
        AddEvent("Three days off", Ist(31, 9), EventCategory.Visit);
        await _db.SaveChangesAsync();

        Assert.Equal((true, 2), await Notices().QueueMorningAsync());
        Assert.Equal((true, 0), await Notices().QueueMorningAsync());

        var rows = await _db.NotificationDispatches.OrderBy(row => row.RecipientUserId).ToListAsync();
        Assert.Equal(new[] { "a", "b" }, rows.Select(row => row.RecipientUserId));
        Assert.All(rows, row =>
        {
            Assert.Equal(NotificationKind.CalendarEventsComing, row.Kind);
            Assert.Equal("Tomorrow, Tue 29 Dec: 2 events. Wed 30 Dec: 1 event", row.Title);
            Assert.Equal("14:00 Study group; 17:00 Rehearsal. Wed 30 Dec: Annual inspection", row.Summary);
            Assert.Equal("/Calendar?date=2026-12-29", row.Route);
            Assert.Null(row.LockedUntilUtc);
        });
    }

    [Fact]
    public async Task Morning_WithOnlyTheDayAfter_NamesThatDay()
    {
        AddEvent("Annual inspection", Ist(30, 10), EventCategory.Insp);
        await _db.SaveChangesAsync();

        await Notices().QueueMorningAsync();

        var row = await _db.NotificationDispatches.FirstAsync();
        Assert.Equal(("Wed 30 Dec: 1 event", "10:00 Annual inspection"), (row.Title, row.Summary));
    }

    [Fact]
    public async Task Morning_WaitsForTheHour_AndIsSentLateWhenTheServerWasOff()
    {
        AddEvent("Study group", Ist(29, 14), EventCategory.Visit);
        await _db.SaveChangesAsync();

        _clock.UtcNow = Ist(28, 7, 59);
        Assert.Equal((false, 0), await Notices().QueueMorningAsync());
        _clock.UtcNow = Ist(28, 11);
        Assert.Equal((true, 2), await Notices().QueueMorningAsync());
    }

    [Fact]
    public async Task Morning_WithNothingToSay_IsSilent_AndAnEventAddedLaterIsNotSentTwice()
    {
        Assert.Equal((true, 0), await Notices().QueueMorningAsync());

        _clock.UtcNow = Ist(28, 12);
        var late = AddEvent("Late visit", Ist(29, 14), EventCategory.Visit);
        late.UpdatedAt = _clock.UtcNow;
        await Notices().QueueChangeAsync(null, late, "a");
        Assert.Equal((true, 0), await Notices().QueueMorningAsync());

        var row = Assert.Single(await _db.NotificationDispatches.ToListAsync());
        Assert.Equal(NotificationKind.CalendarEventChanged, row.Kind);
    }

    [Fact]
    public async Task Morning_FollowsTheSwitchAndTheSetting()
    {
        AddEvent("Study group", Ist(29, 14), EventCategory.Visit);
        await _db.SaveChangesAsync();
        var choice = new CalendarNoticePreference(_db);
        Assert.True(await choice.IsOnAsync("a"));
        await choice.SetAsync("a", false);
        Assert.False(await choice.IsOnAsync("a"));

        _options.Enabled = false;
        Assert.Equal((false, 0), await Notices().QueueMorningAsync());
        _options.Enabled = true;
        Assert.Equal((true, 1), await Notices().QueueMorningAsync());
        Assert.Equal("b", (await _db.NotificationDispatches.SingleAsync()).RecipientUserId);

        await choice.SetAsync("a", true);
        Assert.True(await choice.IsOnAsync("a"));
    }

    [Fact]
    public async Task Moved_SaysWhereToAndFrom_ToEveryoneButThePersonWhoDidIt_AfterAPause()
    {
        var ev = AddEvent("Study group", Ist(29, 10, 30), EventCategory.Visit, hours: 2);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 16, 30); });

        var row = await _db.NotificationDispatches.SingleAsync();
        Assert.Equal("b", row.RecipientUserId);
        Assert.Equal("Moved: Study group", row.Title);
        Assert.Equal("Now Tue 29 Dec, 14:00–16:30 (was 10:30).", row.Summary);
        Assert.Equal($"/Calendar?date=2026-12-29&event={ev.Id:N}", row.Route);
        Assert.Equal(_clock.UtcNow.UtcDateTime + CalendarNotices.ChangeSettles, row.LockedUntilUtc);
    }

    [Fact]
    public async Task Moved_ThenUndoneBeforeItIsDelivered_SendsNothing()
    {
        var ev = AddEvent("Study group", Ist(29, 10, 30), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 10, 30); item.EndUtc = Ist(29, 11, 30); });

        Assert.Empty(await _db.NotificationDispatches.ToListAsync());
    }

    [Fact]
    public async Task MovedTwice_GivesOneNoticeFromWhatPeopleKnew()
    {
        var ev = AddEvent("Study group", Ist(29, 10, 30), EventCategory.Visit);
        await _db.SaveChangesAsync();
        // Out of the two days, then on again: the second change alone would not have needed a notice.
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(31, 9).AddDays(5); item.EndUtc = Ist(31, 10).AddDays(5); });
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(31, 9).AddDays(6); item.EndUtc = Ist(31, 10).AddDays(6); });

        var row = await _db.NotificationDispatches.SingleAsync();
        Assert.Equal("Now Wed 6 Jan, 09:00–10:00 (was Tue 29 Dec, 10:30).", row.Summary);
    }

    [Fact]
    public async Task Moved_AfterTheFirstNoticeWentOut_SendsAnother()
    {
        var ev = AddEvent("Study group", Ist(29, 10, 30), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        (await _db.NotificationDispatches.SingleAsync()).DispatchedUtc = _clock.UtcNow.UtcDateTime;
        await _db.SaveChangesAsync();
        _clock.UtcNow = _clock.UtcNow.AddMinutes(10);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 15); item.EndUtc = Ist(29, 16); });

        Assert.Equal("Now Tue 29 Dec, 15:00–16:00 (was 14:00).",
            (await _db.NotificationDispatches.SingleAsync(row => row.DispatchedUtc == null)).Summary);
    }

    [Theory]
    [InlineData(30, 8, 1, true)]   // Two days off, after this morning's notice.
    [InlineData(30, 7, 59, false)] // The same day, before it: the notice will have the new time.
    [InlineData(31, 8, 1, false)]  // Nobody has been told about the third day yet.
    public async Task Changes_MatterOnlyOnceThePeopleKnow(int day, int hour, int minute, bool expected)
    {
        _clock.UtcNow = Ist(28, hour, minute);
        var ev = AddEvent("Study group", Ist(day, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");

        Assert.Equal(expected, await _db.NotificationDispatches.AnyAsync());
    }

    [Fact]
    public async Task WordsPlaceAndLength_AreNotAMove()
    {
        var ev = AddEvent("Study group", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.Title = "Study group visit"; item.Location = "Bay 1"; item.EndUtc = Ist(29, 13); });

        Assert.Empty(await _db.NotificationDispatches.ToListAsync());
    }

    [Fact]
    public async Task Cancelled_ThenPutBack()
    {
        var ev = AddEvent("Safety walk", Ist(29, 9), EventCategory.Insp);
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");

        var row = await _db.NotificationDispatches.SingleAsync();
        Assert.Equal(("Cancelled: Safety walk", "It was on Tue 29 Dec, 09:00.", "EventCancelled"), (row.Title, row.Summary, row.EventType));

        await Notices().QueueChangeAsync(null, ev, "a");
        Assert.Empty(await _db.NotificationDispatches.ToListAsync());
    }

    [Fact]
    public async Task AddedTooLateForTheMorning_IsTold_AndTakenAwayAgainIsNot()
    {
        var ev = AddEvent("Study group", Ist(28, 16), EventCategory.Visit);
        ev.Location = "Bay 1";
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(null, ev, "a");

        var row = await _db.NotificationDispatches.SingleAsync();
        Assert.Equal(("New: Study group", "Mon 28 Dec, 16:00–17:00, Bay 1."), (row.Title, row.Summary));

        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");
        Assert.Empty(await _db.NotificationDispatches.ToListAsync());
    }

    [Fact]
    public async Task OtherEventsAndPastOnes_SendNothing()
    {
        var other = AddEvent("Stock check", Ist(29, 9), EventCategory.Other);
        var past = AddEvent("Yesterday", Ist(27, 9), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(null, other, "a");
        await Notices().QueueChangeAsync(CalendarNotices.Copy(other), null, "a");
        await Notices().QueueChangeAsync(null, past, "a");
        await Notices().QueueChangeAsync(CalendarNotices.Copy(past), null, "a");

        Assert.Empty(await _db.NotificationDispatches.ToListAsync());
    }

    [Fact]
    public async Task ARepeatingEvent_IsToldByItsNextDay()
    {
        var weekly = AddEvent("Weekly review", Ist(1, 19), EventCategory.Conference);
        weekly.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU";
        await _db.SaveChangesAsync();

        await Notices().QueueMorningAsync();
        Assert.Equal("19:00 Weekly review", (await _db.NotificationDispatches.FirstAsync()).Summary);

        await ChangeAsync(weekly, "a", item => { item.StartUtc = Ist(1, 20); item.EndUtc = Ist(1, 21); });
        var moved = await _db.NotificationDispatches.SingleAsync(row => row.Kind == NotificationKind.CalendarEventChanged);
        Assert.Equal("Now Tue 29 Dec, 20:00–21:00 (was 19:00).", moved.Summary);
        Assert.StartsWith("/Calendar?date=2026-12-29&event=", moved.Route);
    }

    private CalendarNotices Notices() => new(
        _db,
        new NotificationPublisher(_db, _clock, NullLogger<NotificationPublisher>.Instance),
        new TransactionalNotificationQueue(_db),
        _clock,
        new FixedOptions(_options));

    private async Task ChangeAsync(Event ev, string actor, Action<Event> change)
    {
        var before = CalendarNotices.Copy(ev);
        change(ev);
        ev.UpdatedAt = _clock.UtcNow;
        await Notices().QueueChangeAsync(before, ev, actor);
    }

    private void AddUser(string id, bool disabled = false, UserAccountKind kind = UserAccountKind.Human) =>
        _db.Users.Add(new ApplicationUser { Id = id, UserName = id, FullName = id, IsDisabled = disabled, AccountKind = kind });

    private Event AddEvent(string title, DateTimeOffset start, EventCategory category, double hours = 1, bool allDay = false)
    {
        var ev = new Event
        {
            Id = Guid.NewGuid(), Title = title, Category = category, IsAllDay = allDay,
            StartUtc = start, EndUtc = allDay ? start.AddDays(1) : start.AddHours(hours),
            CreatedAt = Ist(1, 9), UpdatedAt = Ist(1, 9)
        };
        _db.Events.Add(ev);
        return ev;
    }

    // December 2026, Indian Standard Time.
    private static DateTimeOffset Ist(int day, int hour, int minute = 0) =>
        new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.FromHours(5.5)).ToUniversalTime();

    private sealed class SettableClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; }
    }

    private sealed class FixedOptions(CalendarNoticeOptions value) : IOptionsMonitor<CalendarNoticeOptions>
    {
        public CalendarNoticeOptions CurrentValue => value;
        public CalendarNoticeOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<CalendarNoticeOptions, string?> listener) => null;
    }
}
