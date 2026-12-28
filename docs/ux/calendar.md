# Calendar: how the page looks and why

The Calendar (`/Calendar`) is drawn by FullCalendar 6 from `wwwroot/lib/fullcalendar`, set up in
`wwwroot/js/calendar.js` and styled in `wwwroot/css/calendar.css`. This page records the look
agreed with the owner in December 2026 (PRs #3538, #3539 and the two that follow them) so a later
change does not undo it by accident. It covers the look only. The event API is in `Program.cs`.

## The four views

| View | Desktop and tablet | Phone (under 576px) |
| --- | --- | --- |
| Month | Chips: time above, up to two title lines, two chips a day, then "+n more" | A dot per event (up to three), and the tapped day's events listed under the grid |
| Week | Hour grid | A list by day (`listWeek`), because seven columns cannot hold a title |
| Day | Hour grid | Hour grid |
| List | The month as a list by day | The same, without the category tag |

A phone opens on List. Only a real change of width moves the view (Week to the week list and
back); someone reading List on a desktop stays in it.

## Rules that keep it readable

- **Week and Day event boxes:** the time on top, then the title wrapped inside the box, then the
  place when there is room. Nothing may spill into the next day's column. A half-hour event is
  one line (`eventShortHeight: 44`); in a narrow column the title wins and the time is left to
  the tooltip.
- **Whole lines only.** A title is cut after the last line that fits, never through the middle
  of one, and a place that does not fit is left out. This uses `round()`, `lh` and container
  units inside `@supports`; an older browser keeps the plain cut at the box edge.
- **Crowded hours.** Events in the same hour sit side by side (`slotEventOverlap: false`). When
  a column cannot give each about 70px, the rest go behind a "+2" link that lists them
  (`eventMaxStack`, set from the column's width). The link has a strip of its own at the right
  of the day so it covers no event, and the list it opens shows each event's time and title.
- **Month shading** (weekends, holidays) is drawn on the day's frame, so the frame is as tall
  as its row: `min-height: max(112px, 100%)`.
- **Category classes come from `eventClassNames`.** FullCalendar rewrites an event's class list
  when it finds the event is short, so classes added only in `eventDidMount` are lost and the
  event shows in the default blue.
- **Hours:** Week and Day show 08:00 to 18:00. Events outside that are not hidden: a line above
  the grid says how many there are and opens the grid as far as they need. Both lines (before
  08:00, after 18:00) sit above the grid so the evening one is seen without scrolling.
- **List:** day headings are plain text with the weekday first and today marked. The dot and the
  tag take the category's colour; the place sits under the title. An empty period says so and
  offers New event to people who may add one. The message does not name the month, because
  FullCalendar keeps that content when moving between two empty months.
- **Holidays** are tinted days with a badge in Month, Week and Day, and rows of their own in
  List. The phone month names the holiday in the day list.
- **Phones:** every control on the page and in its two panels is at least 44px to tap.
- **Text** is never under 12px. The one exception is the "RH" mark in the holiday guide, which
  is a small badge with its meaning written beside it.
- **Days of the neighbouring month** keep a readable number (the muted text colour at full
  strength), because they carry real events. FullCalendar's own 30% fade is switched off.
- **Details panel:** a long link or unbroken word breaks inside the panel. Web addresses typed
  into Location or Details become links (`linkifyText`: http and https only, opened in a new
  tab, built from text nodes so typed markup stays text).
- **Editor:** helper text uses the muted text colour (5.3:1 in Light), not a fainter grey. On
  phones every field and button is at least 44px and typed text is 16px, below which an iPhone
  zooms the page in on focus. The "Ends" radios sit inside their pills.
- **A crowded hour in Week and Day:** a box is never narrower than about 88px (`MIN_EVENT_BOX_WIDTH`,
  measured after the "+N" link's 32px strip is taken off the column); the rest sit behind the
  link. A box under 84px keeps the start time and drops the end, and a long word in a title
  breaks with a hyphen.
- **The list behind "+N more" in Month** is never clipped by the card (the card does not hide
  overflow) and scrolls inside itself beyond 420px or 70% of the window.
- **One page width in every view.** The header and toolbar never change width, so the view
  buttons stay under the pointer. Only the card is narrower in Day (1472px) and List (1332px),
  and `calendar.js` asks FullCalendar to measure again after the view changes.
- **A short desktop window** (under 820px high, such as a 1366 x 768 laptop): Month rows are
  96px and a timed event is one line, so a five-week month fits without scrolling.
- **Focus:** one ring everywhere, the 2px blue outline of the top bar. When the details or the
  editor panel closes, focus goes back to the event it was opened from (found again by
  `data-pm-event-key` after a redraw), or to New event when that event is gone. A panel
  opened with the mouse moves no focus on closing, because a click does not focus an event and
  the page must not jump. The editor opens with focus in Title.
- **Toolbar:** Previous, Today and Next stay together at the left with the period beside them.
  When the two halves do not fit on one row the second drops below; labels never fold.
- **Legend counts** are for the period named in the title (this month, week or day), not for
  everything the calendar has loaded. Grey days of the neighbouring months are not counted.

## What the page does after an action

- **Saving a one-off event none of which is on screen** moves the calendar to its start, so
  the event is seen and not only announced (on the phone month its day is chosen too). An event
  any part of which is on screen, a grey day of the neighbouring month included, leaves the
  calendar where it is; so does a repeating event. Undo of that save goes back as well.
- **Deleting** shows "Event deleted." with Undo, as creating, editing and moving do. Undo calls
  `POST /calendar/events/{id}/restore`, which lets the person who deleted an event put it back;
  anyone else's deleted event is restored from Admin > Recovery.
- **Editing a repeating event** is titled "Edit series" and says that every occurrence changes
  and that the dates shown are the first one.
- **Deleting a repeating event** asks "Delete this series?" and says every occurrence goes.
  Escape on that question answers the question only; the editor behind it stays open with
  what was typed.
- **Nobody's change is written over.** An edit or a drag names the version it was made from
  (`expectedUpdatedAt`, the event's `UpdatedAt` as the page read it). If someone else saved
  since, `PUT /calendar/events/{id}` answers 409: a dragged event goes back and the calendar
  shows their version; the editor keeps what was typed and offers "Discard mine and show their
  version". Undo is refused the same way. `UpdatedAt` is also the concurrency token in the
  database, so two saves at the same moment cannot both win; every write must set it. A
  request without a version (a page loaded before this existed) is accepted as before.
- **Dragging between the all-day row and a time** works both ways: FullCalendar gives such an
  event no end, so it is saved as it is drawn, one day or one hour long.
- **Add to My Tasks** on a repeating event makes a task due on the date that was open, which the
  task address names (`?occurrence=`). Without one, or with one the series no longer has, it is
  the next date.
- **The audit log** has a line for every event created, changed, deleted and brought back by
  Undo, saved in the same transaction as the change. An edit lists each changed detail before
  and after; a save that changed nothing writes no line.
- **Closing the editor with unsaved changes** (the close button, Cancel, Escape, a click beside
  it) asks "Discard your changes?" or "Discard this new event?". With nothing changed, or
  changed back, it closes at once.
- **An end before the start** gives one message, "End time must be after the start time." The
  field's own "Select a valid end time." is for an empty field.
- **A link to one event**, `/Calendar?date=yyyy-MM-dd&event=<occurrence id>`, opens the Calendar on that
  day with the event's details. The address goes back to `/Calendar` at once, so a refresh does not
  open it again. An event that has moved since opens where it is now, and one that is gone gives a line
  saying so. A wrong date just shows the Calendar.
- **`/Calendar?days=7`** ("N more" on the Dashboard): on a phone, a list of the seven days from today,
  also when they run into the next month. Wider screens open as usual.
- **Phones:** List opens at the top of the page with today first. In the current month the
  days before today are folded behind one line above the list ("10 earlier events this month ·
  Show"), only when there is something earlier and something still to come. A day chosen in the
  month is where Week and Day open; the choice does not follow to another month.

## Notices

People are told about visits, inspections and conferences in the bell, without opening the
Calendar (`Services/Calendar/CalendarNotices.cs`). Other events, holidays and celebrations send
nothing. An event does not say who attends, so everyone with a person's account is told.

- **Morning notice**, 08:00 IST (`Hosted/CalendarNoticeWorker.cs`): one notice naming what starts
  tomorrow and the day after, so each event is named two days before and the day before. A morning
  with nothing to name sends nothing. A server that was off at 08:00 sends it when it is back.
- **Moved, Changed, Cancelled, New, Back on**: a short notice when an event people have been told
  about gets another start or is deleted, when one is added too late for the morning notice, or when
  one they heard was cancelled is restored (also from Admin > Recovery). Not to the person who made
  the change. "Changed" is a new place or end time, or a day taken out of a series or put into it; a
  change of words alone sends nothing. An event counts as coming until it ends.
- **What people know** is the last notice about the event, kept in that notice's payload, or else the
  morning notices that have gone out; each keeps the events as it named them. The day that an
  event's own notice gave is not named again in the same morning's notice; its other days are. An event made an "Other" event is
  still one people were told of. When a notice goes out under a new name, it gives the old one too.
- **A repeating event** is compared on the day people know; the other days they were told of are
  looked at as well. The notice says that it repeats, or that later dates change too.
- **Two minutes' wait** before a change is delivered (`LockedUntilUtc` on the outbox row). A second
  change replaces the waiting notice and is measured from what people knew, so a drag that is
  undone sends nothing. Once some people have the notice, everyone gets the next one; if there is
  nothing new to say, the others still get the one that was waiting, also when a second change
  replaced it and was undone.
- **Windows pop-up** (`wwwroot/js/event-popup.js`): off until switched on, on My account, for that
  browser. It is the browser's own notification and shows only while PRISM is open. Someone who
  opens PRISM after 08:00 gets that morning's pop-up then, once, unless they have looked in the
  bell. It gives the counts, or "An event has moved", never a name. A click opens a new tab, so
  nothing being typed is lost. While the live connection is down, a notice found when the bell's list
  is read again pops up too. With Event notices off nothing pops up. It needs https, and its row is hidden without it.
- **Off for one person:** Event notices on My account (`UserNotificationPreferences`, both kinds).
  **Off for all:** `Calendar:Notices:Enabled`.
- **In the bell** each keeps its own row and up to three lines of its text; other updates of a day
  are folded together.
- No migration: the kinds are stored by name in existing tables. A morning notice is one per person
  and date by its fingerprint, so two processes at once are harmless.

## Tests

- `ProjectManagement.Tests/CalendarNoticesTests.cs`: who is told what, and when.
- `wwwroot/js/event-popup.test.js` (in `npm test`): the pop-up and its switch.

- `wwwroot/js/calendar.test.js` (in `npm test`): the page's own logic, with a stand-in for
  FullCalendar and no layout.
- `tests/browser/calendar.spec.js` and `calendar.phone.spec.js` (in `npm run test:browser`): the
  real page, scripts and stylesheets in a browser. A rule above that is about layout, focus or
  what a tap does belongs here; see `docs/build-and-test.md`.

## Not covered here

The look of the editor and details panels beyond the rules above, and the recovery page for
deleted events.
