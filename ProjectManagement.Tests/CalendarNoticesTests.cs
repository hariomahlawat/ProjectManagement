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
        await Notices().QueueMorningAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");

        Assert.Equal(expected, await _db.NotificationDispatches.AnyAsync(row => row.Kind == NotificationKind.CalendarEventChanged));
    }

    [Fact]
    public async Task WordsAlone_SendNothing()
    {
        var ev = AddEvent("Study group", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.Title = "Study group visit"; item.Description = "Bring the file."; });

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
        Assert.Equal("Now Tue 29 Dec, 20:00–21:00 (was 19:00). Later dates change too.", moved.Summary);
        Assert.StartsWith("/Calendar?date=2026-12-29&event=", moved.Route);
    }

    [Fact]
    public async Task OnTheDayItself_AnAllDayEvent_IsStillKnown()
    {
        var ev = AddEvent("Inspection", Ist(28, 0), EventCategory.Insp, allDay: true);
        await _db.SaveChangesAsync();
        _clock.UtcNow = Ist(28, 9);

        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");
        Assert.Equal(("Cancelled: Inspection", "It was on Mon 28 Dec, all day."), await WaitingAsync());

        await Notices().QueueChangeAsync(null, ev, "a");
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 0); item.EndUtc = Ist(30, 0); });
        Assert.Equal(("Moved: Inspection", "Now Tue 29 Dec, all day (was Mon 28 Dec, all day)."), await WaitingAsync());

        var added = AddEvent("Second", Ist(28, 0), EventCategory.Visit, allDay: true);
        await Notices().QueueChangeAsync(null, added, "a");
        Assert.True(await _db.NotificationDispatches.AnyAsync(row => row.Title == "New: Second" && row.Summary == "Mon 28 Dec, all day."));
    }

    [Fact]
    public async Task SeveralDaysAndSeries_AreSaidInFull()
    {
        var ev = AddEvent("Exhibition", Ist(29, 0), EventCategory.Visit, allDay: true);
        ev.EndUtc = Ist(31, 0).AddDays(1);
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(null, ev, "a");
        Assert.Equal(("New: Exhibition", "Tue 29 Dec to Thu 31 Dec."), await WaitingAsync());
        await DeliverAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");
        Assert.Equal(("Cancelled: Exhibition", "It was from Tue 29 Dec to Thu 31 Dec."), await WaitingAsync());
        await DeliverAsync();

        var weekly = AddEvent("Review", Ist(1, 19), EventCategory.Conference);
        weekly.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU";
        await Notices().QueueChangeAsync(CalendarNotices.Copy(weekly), null, "a");
        Assert.Equal(("Cancelled: Review", "Every date is cancelled. The next was Tue 29 Dec, 19:00."), await WaitingAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("FREQ=WEEKLY;BYDAY=SU")]
    public async Task CancelledWhileUnderWaySinceYesterday_IsTold(string? rule)
    {
        var ev = AddEvent("Exhibition", Ist(27, 0), EventCategory.Visit, allDay: true);
        ev.EndUtc = Ist(30, 0);
        ev.RecurrenceRule = rule;
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");

        Assert.Equal(("Cancelled: Exhibition", rule is null
            ? "It was from Sun 27 Dec to Tue 29 Dec."
            : "Every date is cancelled. The next was Sun 27 Dec, all day."), await WaitingAsync());
    }

    [Theory]
    [InlineData("Bay 1", "Bay 9", 11, "Tue 29 Dec. Now at: Bay 9 (was Bay 1).")]
    [InlineData(null, "Bay 9", 13, "Tue 29 Dec. Now until 13:00 (was 11:00). Now at: Bay 9.")]
    [InlineData("Bay 1", " ", 11, "Tue 29 Dec. No place is given now (was Bay 1).")]
    [InlineData("Bay 1", " bay 1 ", 11, null)]
    public async Task ANewPlaceOrEnd_IsTold(string? place, string newPlace, int end, string? expected)
    {
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        ev.Location = place;
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.Location = newPlace; item.EndUtc = Ist(29, end); });

        if (expected is null) Assert.Empty(await _db.NotificationDispatches.ToListAsync());
        else Assert.Equal(("Changed: Visit", expected), await WaitingAsync());
    }

    [Fact]
    public async Task ALongerRun_AndAMoveToAnotherPlace_AreSaidInOneNotice()
    {
        var ev = AddEvent("Exhibition", Ist(29, 0), EventCategory.Visit, allDay: true);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.EndUtc = Ist(31, 0).AddDays(1));
        Assert.Equal(("Changed: Exhibition", "Tue 29 Dec. Now until Thu 31 Dec (was Tue 29 Dec)."), await WaitingAsync());

        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(30, 0); item.Location = "Hall 2"; });
        Assert.Equal(("Moved: Exhibition", "Now Wed 30 Dec to Thu 31 Dec (was Tue 29 Dec, all day). Now at: Hall 2."), await WaitingAsync());
    }

    [Fact]
    public async Task AnEndAtMidnight_IsNamedByItsOwnDay()
    {
        var ev = AddEvent("Exercise", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.EndUtc = Ist(31, 0));
        Assert.Equal(("Changed: Exercise", "Tue 29 Dec. Now until Thu 31 Dec, 00:00 (was Tue 29 Dec, 11:00)."), await WaitingAsync());

        await ChangeAsync(ev, "a", item => item.StartUtc = Ist(29, 12));
        Assert.Equal(("Moved: Exercise", "Now Tue 29 Dec, 12:00 to Thu 31 Dec, 00:00 (was 10:00)."), await WaitingAsync());
    }

    [Fact]
    public async Task AnOlderNoticeWithoutThePlace_IsComparedWithThePlaceBeforeTheChange()
    {
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        ev.Location = "Bay 1";
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.StartUtc = Ist(29, 9));
        await DeliverAsync();
        foreach (var row in await _db.NotificationDispatches.ToListAsync()) row.PayloadJson = row.PayloadJson.Replace(",\"place\":\"Bay 1\"", "");
        await _db.SaveChangesAsync();
        Assert.All(await _db.NotificationDispatches.ToListAsync(), row => Assert.DoesNotContain("Bay 1", row.PayloadJson));
        var sent = await _db.NotificationDispatches.CountAsync();

        await ChangeAsync(ev, "a", item => item.Title = "Study visit");
        Assert.Equal(sent, await _db.NotificationDispatches.CountAsync());
        await ChangeAsync(ev, "a", item => item.Location = null);
        Assert.Equal(("Changed: Study visit", "Tue 29 Dec. No place is given now (was Bay 1). It was called “Visit”."), await WaitingAsync());
    }

    [Fact]
    public async Task PutBackAfterItShouldHaveBegun_IsAMove()
    {
        var ev = AddEvent("Visit", Ist(28, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        _clock.UtcNow = Ist(28, 10, 5);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(28, 14); item.EndUtc = Ist(28, 15); });

        Assert.Equal(("Moved: Visit", "Now Mon 28 Dec, 14:00–15:00 (was 10:00)."), await WaitingAsync());
    }

    [Fact]
    public async Task MovedOutOfTheTwoDays_ThenCancelled_IsStillTold()
    {
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(31, 10).AddDays(3); item.EndUtc = Ist(31, 11).AddDays(3); });
        await DeliverAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");

        Assert.Equal(("Cancelled: Visit", "It was on Sun 3 Jan, 10:00."), await WaitingAsync());
    }

    [Fact]
    public async Task CancelledAndDelivered_ThenPutBack_IsBackOn()
    {
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");
        await DeliverAsync();
        await Notices().QueueChangeAsync(null, ev, "a");

        Assert.Equal(("Back on: Visit", "Tue 29 Dec, 10:00–11:00."), await WaitingAsync());

        // Taken away again before anyone heard: they still believe it is cancelled.
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");
        Assert.False(await _db.NotificationDispatches.AnyAsync(row => row.DispatchedUtc == null));
    }

    [Fact]
    public async Task MovedBackWhenOnlySomeHaveTheNotice_TellsEveryone()
    {
        AddUser("c");
        var ev = AddEvent("Visit", Ist(29, 10, 30), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        (await _db.NotificationDispatches.SingleAsync(row => row.RecipientUserId == "b")).DispatchedUtc = _clock.UtcNow.UtcDateTime;
        await _db.SaveChangesAsync();
        _clock.UtcNow = _clock.UtcNow.AddMinutes(3);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 10, 30); item.EndUtc = Ist(29, 11, 30); });

        var rows = await _db.NotificationDispatches.Where(row => row.DispatchedUtc == null).OrderBy(row => row.RecipientUserId).ToListAsync();
        Assert.Equal(new[] { "b", "c" }, rows.Select(row => row.RecipientUserId));
        Assert.All(rows, row => Assert.Equal("Now Tue 29 Dec, 10:30–11:30 (was 14:00).", row.Summary));
    }

    [Fact]
    public async Task Morning_StillNamesAnEventWhoseWordsWereJustEdited()
    {
        var ev = AddEvent("Study group visit", Ist(29, 14), EventCategory.Visit);
        ev.UpdatedAt = Ist(28, 8, 0).AddSeconds(30);
        await _db.SaveChangesAsync();

        Assert.Equal((true, 2), await Notices().QueueMorningAsync());
    }

    [Fact]
    public async Task MovedAndMadeAnOtherEvent_IsStillAMove_ButTheKindAloneIsNot()
    {
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.Category = EventCategory.Other);
        Assert.Empty(await _db.NotificationDispatches.ToListAsync());

        ev.Category = EventCategory.Visit;
        await ChangeAsync(ev, "a", item => { item.Category = EventCategory.Other; item.StartUtc = Ist(29, 12); item.EndUtc = Ist(29, 13); });
        Assert.Equal(("Moved: Visit", "Now Tue 29 Dec, 12:00–13:00 (was 10:00)."), await WaitingAsync());
    }

    [Fact]
    public async Task ASeriesOnSeveralDays_IsComparedOnTheDayPeopleKnow()
    {
        var ev = AddEvent("Drill", Ist(1, 9), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU";
        await _db.SaveChangesAsync();
        _clock.UtcNow = Ist(28, 10, 30);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(1, 11); item.EndUtc = Ist(1, 12); });

        Assert.Equal(("Moved: Drill", "Now Tue 29 Dec, 11:00–12:00 (was 09:00). Later dates change too."), await WaitingAsync());
    }

    [Fact]
    public async Task MovedJustBeforeTheMorningNotice_AndUndoneJustAfter_LeavesNobodyWithAWrongTime()
    {
        var tomorrow = AddEvent("Tomorrow", Ist(29, 10), EventCategory.Visit);
        var dayAfter = AddEvent("Day after", Ist(30, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        _clock.UtcNow = Ist(28, 7, 59);
        await ChangeAsync(tomorrow, "a", item => item.StartUtc = Ist(29, 9));
        await ChangeAsync(dayAfter, "a", item => item.StartUtc = Ist(30, 9));
        _clock.UtcNow = Ist(28, 8);
        await Notices().QueueMorningAsync();
        // Tomorrow's has its own notice, which was taken back; the other was named as it then was.
        Assert.Equal("09:00 Day after", await MorningAsync());
        await ChangeAsync(tomorrow, "a", item => item.StartUtc = Ist(29, 10));
        Assert.False(await _db.NotificationDispatches.AnyAsync(row => row.Kind == NotificationKind.CalendarEventChanged));
        await ChangeAsync(dayAfter, "a", item => item.StartUtc = Ist(30, 10));
        Assert.Equal("Now Wed 30 Dec, 10:00–11:00 (was 09:00).",
            (await _db.NotificationDispatches.SingleAsync(row => row.Kind == NotificationKind.CalendarEventChanged)).Summary);
    }

    [Fact]
    public async Task MovedAfterTheHourButBeforeTheMorningNotice_AndUndone_IsStillAnnounced()
    {
        var ev = AddEvent("Visit", Ist(30, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        _clock.UtcNow = Ist(28, 8);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(30, 14); item.EndUtc = Ist(30, 15); });
        Assert.Equal((true, 0), await Notices().QueueMorningAsync());
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(30, 10); item.EndUtc = Ist(30, 11); });

        Assert.Equal(("New: Visit", "Wed 30 Dec, 10:00–11:00."), await WaitingAsync());
    }

    [Fact]
    public async Task AddedShortlyBeforeTheMorningNotice_IsToldOnce()
    {
        _clock.UtcNow = Ist(28, 7);
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await Notices().QueueChangeAsync(null, ev, "a");
        await DeliverAsync();
        _clock.UtcNow = Ist(28, 8);

        Assert.Equal((true, 0), await Notices().QueueMorningAsync());
        Assert.Equal("New: Visit", (await _db.NotificationDispatches.SingleAsync()).Title);
    }

    [Fact]
    public async Task WordsEditedWhileANoticeIsGoingOut_DoNotTakeItFromTheRest()
    {
        AddUser("c");
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        (await _db.NotificationDispatches.SingleAsync(row => row.RecipientUserId == "b")).DispatchedUtc = _clock.UtcNow.UtcDateTime;
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.Description = "Bring the file.");

        Assert.Equal("c", (await _db.NotificationDispatches.SingleAsync(row => row.DispatchedUtc == null)).RecipientUserId);
    }

    [Fact]
    public async Task ANameCorrectedByAnother_DoesNotTellTheMoverOfTheirOwnMove()
    {
        var ev = AddEvent("Vist", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        await ChangeAsync(ev, "b", item => item.Title = "Visit");

        var row = await _db.NotificationDispatches.SingleAsync();
        Assert.Equal(("b", "Moved: Visit", "Now Tue 29 Dec, 14:00–15:00 (was 10:00). It was called “Vist”."), (row.RecipientUserId, row.Title, row.Summary));

        // Moved again by the other: now it is theirs, and the first is told.
        await ChangeAsync(ev, "b", item => { item.StartUtc = Ist(29, 16); item.EndUtc = Ist(29, 17); });
        Assert.Equal("a", (await _db.NotificationDispatches.SingleAsync()).RecipientUserId);
    }

    [Theory]
    [InlineData("FREQ=WEEKLY;BYDAY=TU,TH", "Not on Wed 30 Dec any more.")]
    [InlineData("FREQ=WEEKLY;BYDAY=TU,WE,TH", null)]
    [InlineData("FREQ=WEEKLY;BYDAY=WE", "Now Wed 30 Dec, 09:00–10:00 (was Tue 29 Dec, 09:00). Later dates change too.")]
    public async Task ADayTakenOutOfASeries_IsTold(string rule, string? expected)
    {
        var ev = AddEvent("Drill", Ist(1, 9), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU,WE";
        await _db.SaveChangesAsync();
        await Notices().QueueMorningAsync();
        await DeliverAsync();
        await ChangeAsync(ev, "a", item => item.RecurrenceRule = rule);
        if (expected is null)
        {
            Assert.False(await _db.NotificationDispatches.AnyAsync(row => row.DispatchedUtc == null));
            return;
        }

        Assert.Equal(expected, (await WaitingAsync()).Item2);
        // Another edit before it goes out does not lose it; putting the day back does away with it.
        await ChangeAsync(ev, "a", item => item.Description = "x");
        Assert.Equal(expected, (await WaitingAsync()).Item2);
        await ChangeAsync(ev, "a", item => item.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU,WE");
        Assert.False(await _db.NotificationDispatches.AnyAsync(row => row.DispatchedUtc == null));
    }

    [Fact]
    public async Task ADayAddedToASeriesTooLateForTheMorning_IsTold()
    {
        var ev = AddEvent("Drill", Ist(2, 9), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=WE";
        await _db.SaveChangesAsync();
        await Notices().QueueMorningAsync();
        await DeliverAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(1, 9); item.EndUtc = Ist(1, 10); item.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU,WE"; });

        Assert.Equal(("Changed: Drill", "Also on Tue 29 Dec."), await WaitingAsync());
    }

    [Fact]
    public async Task MadeAnOtherEvent_ThenCancelled_IsToldToThoseWhoHeardOfIt()
    {
        var ev = AddEvent("Visit", Ist(30, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await Notices().QueueMorningAsync();
        await DeliverAsync();
        await ChangeAsync(ev, "a", item => { item.Category = EventCategory.Other; item.Title = "Open day"; });
        Assert.False(await _db.NotificationDispatches.AnyAsync(row => row.DispatchedUtc == null));
        await Notices().QueueChangeAsync(CalendarNotices.Copy(ev), null, "a");

        Assert.Equal(("Cancelled: Open day", "It was on Wed 30 Dec, 10:00. It was called “Visit”."), await WaitingAsync());
    }

    [Fact]
    public async Task SeveralDaysMoved_GiveTheOldDatesInFull_AndASeriesSaysItRepeats()
    {
        var ev = AddEvent("Exhibition", Ist(30, 0), EventCategory.Visit, allDay: true);
        ev.EndUtc = Ist(31, 0).AddDays(1);
        await _db.SaveChangesAsync();
        await Notices().QueueMorningAsync();
        await DeliverAsync();
        await ChangeAsync(ev, "a", item => item.StartUtc = Ist(29, 0));
        Assert.Equal("Now Tue 29 Dec to Thu 31 Dec (was Wed 30 Dec to Thu 31 Dec).", (await WaitingAsync()).Item2);
        await DeliverAsync();

        var weekly = AddEvent("Review", Ist(1, 19), EventCategory.Conference);
        weekly.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU";
        await Notices().QueueChangeAsync(null, weekly, "a");
        Assert.Equal("Tue 29 Dec, 19:00–20:00. It repeats every week.", (await WaitingAsync()).Item2);
    }

    [Theory]
    [InlineData("FREQ=WEEKLY;INTERVAL=2;BYDAY=TU", "It repeats every 2 weeks.")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=29", "It repeats every month.")]
    [InlineData("FREQ=MONTHLY;INTERVAL=3;BYMONTHDAY=29", "It repeats every 3 months.")]
    [InlineData("FREQ=DAILY", "It repeats.")]
    public async Task ANewRepeatingEvent_SaysHowOften(string rule, string expected)
    {
        var ev = AddEvent("Review", Ist(29, 19), EventCategory.Conference);
        ev.RecurrenceRule = rule;
        await Notices().QueueChangeAsync(null, ev, "a");

        Assert.Equal("Tue 29 Dec, 19:00–20:00. " + expected, (await WaitingAsync()).Item2);
    }

    [Fact]
    public async Task ARealChangeByAnother_IsToldToTheFirst_NotToTheOneWhoMadeIt()
    {
        AddUser("c");
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        await ChangeAsync(ev, "b", item => item.Location = "Bay 9");

        var rows = await _db.NotificationDispatches.ToListAsync();
        Assert.Equal(new[] { "a", "c" }, rows.Select(row => row.RecipientUserId).Order());
        Assert.All(rows, row => Assert.Equal("Now Tue 29 Dec, 14:00–15:00 (was 10:00). Now at: Bay 9.", row.Summary));
    }

    [Fact]
    public async Task ASeriesChangedBeforeTheHour_HasItsOtherDayNamedInTheMorning()
    {
        _clock.UtcNow = Ist(28, 7, 59);
        var ev = AddEvent("Drill", Ist(1, 9), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU,WE";
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.Location = "Bay 9");
        _clock.UtcNow = Ist(28, 8);
        await Notices().QueueMorningAsync();
        Assert.Equal("09:00 Drill", await MorningAsync());

        // Another edit does not tell of that day twice, nor lose the change that is waiting.
        await ChangeAsync(ev, "a", item => item.Description = "x");
        Assert.Equal("Tue 29 Dec. Now at: Bay 9. Later dates change too.", (await ChangedAsync()).Summary);
        // Taken back: Tuesday stands as people knew it, Wednesday was just named with the place.
        await ChangeAsync(ev, "a", item => item.Location = null);
        Assert.Equal("Wed 30 Dec. No place is given now (was Bay 9). Later dates change too.", (await ChangedAsync()).Summary);
        // And given again: Tuesday is still news.
        await ChangeAsync(ev, "a", item => item.Location = "Bay 9");
        Assert.Equal("Tue 29 Dec. Now at: Bay 9. Later dates change too.", (await ChangedAsync()).Summary);
    }

    [Fact]
    public async Task TodayAddedToASeries_IsTold_AlsoAfterAnotherEdit()
    {
        var ev = AddEvent("Drill", Ist(1, 14), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU";
        await _db.SaveChangesAsync();
        await Notices().QueueMorningAsync();
        await DeliverAsync();
        await ChangeAsync(ev, "a", item => item.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU");
        Assert.Equal(("Changed: Drill", "Also on Mon 28 Dec."), await WaitingAsync());
        await ChangeAsync(ev, "a", item => item.Description = "x");
        Assert.Equal(("Changed: Drill", "Also on Mon 28 Dec."), await WaitingAsync());
    }

    [Fact]
    public async Task ASecondMoveUndone_StillGivesTheFirstToThoseItHadNotReached()
    {
        AddUser("c");
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });
        (await _db.NotificationDispatches.SingleAsync(row => row.RecipientUserId == "b")).DispatchedUtc = _clock.UtcNow.UtcDateTime;
        await _db.SaveChangesAsync();
        _clock.UtcNow = _clock.UtcNow.AddSeconds(10);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 16); item.EndUtc = Ist(29, 17); });
        _clock.UtcNow = _clock.UtcNow.AddSeconds(10);
        await ChangeAsync(ev, "a", item => item.Description = "x");
        _clock.UtcNow = _clock.UtcNow.AddSeconds(10);
        await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, 14); item.EndUtc = Ist(29, 15); });

        var row = await _db.NotificationDispatches.SingleAsync(item => item.DispatchedUtc == null);
        Assert.Equal(("c", "Now Tue 29 Dec, 14:00–15:00 (was 10:00)."), (row.RecipientUserId, row.Summary));
        Assert.NotNull(row.LockedUntilUtc);
        // And it counts as the notice people have: words alone leave it be.
        await ChangeAsync(ev, "a", item => item.Description = "y");
        Assert.Equal("c", (await _db.NotificationDispatches.SingleAsync(item => item.DispatchedUtc == null)).RecipientUserId);
    }

    [Fact]
    public async Task AChangeToASeriesUndoneOnceTodayIsOver_SaysNothing()
    {
        _clock.UtcNow = Ist(28, 10, 29);
        var ev = AddEvent("Drill", Ist(1, 9, 30), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU";
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.Location = "Bay 9");
        Assert.True(await _db.NotificationDispatches.AnyAsync());
        _clock.UtcNow = Ist(28, 10, 31);
        await ChangeAsync(ev, "a", item => item.Location = null);

        Assert.False(await _db.NotificationDispatches.AnyAsync());
    }

    [Fact]
    public async Task ADayAddedAfterAMorningWithNothingToName_IsTold()
    {
        _clock.UtcNow = Ist(28, 9);
        var ev = AddEvent("Drill", Ist(1, 9), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TU";
        await _db.SaveChangesAsync();
        await ChangeAsync(ev, "a", item => item.RecurrenceRule = "FREQ=WEEKLY;BYDAY=TH");
        await DeliverAsync();
        Assert.Contains("Thu 31 Dec", (await ChangedAsync()).Summary);
        await ChangeAsync(ev, "a", item => item.RecurrenceRule = "FREQ=WEEKLY;BYDAY=WE,TH");

        Assert.Contains("Wed 30 Dec", (await WaitingAsync()).Item2);
    }

    [Fact]
    public async Task ASeriesMadeOtherAndBack_SaysNothing()
    {
        AddMorningClock(27);
        var ev = AddEvent("Drill", Ist(1, 14), EventCategory.Conference);
        ev.RecurrenceRule = "FREQ=WEEKLY;BYDAY=MO,TU";
        await _db.SaveChangesAsync();
        await Notices().QueueMorningAsync();
        AddMorningClock(28);
        await Notices().QueueMorningAsync();
        await DeliverAsync();
        await ChangeAsync(ev, "a", item => item.Category = EventCategory.Other);
        await ChangeAsync(ev, "a", item => item.Category = EventCategory.Conference);

        Assert.False(await _db.NotificationDispatches.AnyAsync(row => row.Kind == NotificationKind.CalendarEventChanged));

        void AddMorningClock(int day) => _clock.UtcNow = Ist(day, 8);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedDelivery_NeitherLosesNorMisstatesTheMove(bool deadLettered)
    {
        AddUser("c");
        var ev = AddEvent("Visit", Ist(29, 10), EventCategory.Visit);
        await _db.SaveChangesAsync();
        async Task MoveAsync(int hour)
        {
            _clock.UtcNow = _clock.UtcNow.AddSeconds(5);
            await ChangeAsync(ev, "a", item => { item.StartUtc = Ist(29, hour); item.EndUtc = Ist(29, hour + 1); });
        }

        await MoveAsync(14);
        var first = await _db.NotificationDispatches.ToListAsync();
        first.Single(row => row.RecipientUserId == "b").DispatchedUtc = _clock.UtcNow.UtcDateTime;
        if (!deadLettered) first.Single(row => row.RecipientUserId == "c").LockToken = "delivery";
        await _db.SaveChangesAsync();
        await MoveAsync(16);
        // Either the second notice fails for good, or the first one's delivery to c fails and waits again.
        if (deadLettered) foreach (var row in await _db.NotificationDispatches.Where(row => row.DispatchedUtc == null).ToListAsync()) row.DeadLetteredUtc = _clock.UtcNow.UtcDateTime;
        else first.Single(row => row.RecipientUserId == "c").LockToken = null;
        await _db.SaveChangesAsync();
        if (deadLettered) await MoveAsync(17);
        await MoveAsync(14);

        var waiting = await _db.NotificationDispatches.SingleAsync(row => row.DispatchedUtc == null && row.DeadLetteredUtc == null);
        Assert.Equal(("c", "Now Tue 29 Dec, 14:00–15:00 (was 10:00)."), (waiting.RecipientUserId, waiting.Summary));
    }

    private Task<NotificationDispatch> ChangedAsync() =>
        _db.NotificationDispatches.SingleAsync(row => row.Kind == NotificationKind.CalendarEventChanged);

    private async Task<string?> MorningAsync() =>
        (await _db.NotificationDispatches.FirstAsync(row => row.Kind == NotificationKind.CalendarEventsComing)).Summary;

    private async Task<(string?, string?)> WaitingAsync()
    {
        var row = await _db.NotificationDispatches.SingleAsync(item => item.DispatchedUtc == null);
        return (row.Title, row.Summary);
    }

    private async Task DeliverAsync()
    {
        foreach (var row in await _db.NotificationDispatches.ToListAsync()) row.DispatchedUtc ??= _clock.UtcNow.UtcDateTime;
        await _db.SaveChangesAsync();
        _clock.UtcNow = _clock.UtcNow.AddMinutes(10);
    }

    private CalendarNotices Notices() => Notices(_db, _clock, _options);

    internal static CalendarNotices Notices(ApplicationDbContext db, IClock clock, CalendarNoticeOptions? options = null) => new(
        db,
        new NotificationPublisher(db, clock, NullLogger<NotificationPublisher>.Instance),
        new TransactionalNotificationQueue(db),
        clock,
        new FixedOptions(options ?? new CalendarNoticeOptions()));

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
