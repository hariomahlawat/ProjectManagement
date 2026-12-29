'use strict';

// The Calendar in a real browser (docs/ux/calendar.md): what the JSDOM tests in
// wwwroot/js/calendar.test.js cannot vouch for, because they have no layout, no real focus and a
// stand-in for FullCalendar. Two review rounds found faults only a browser shows (a "+2" list
// with blank boxes; focus thrown to the top after a mouse click); each has a test here.
// The page is the real Razor page's markup with the real scripts and stylesheets
// (calendar-page.js); the event API is answered by the test. It is Monday 28 December 2026.

const { test, expect } = require('./test');
const { openCalendar, event, guid } = require('./calendar-page');

const LINK = `https://meet.example.test/${'a'.repeat(90)}`;
const WORD = `Averyverylongunbrokenword${'x'.repeat(80)}`;

const events = () => [
  event(1, 'Demo visit by the review team', '2026-12-28T11:00:00', '2026-12-28T12:00:00', {
    location: 'Hall 2 or https://meet.example.test/room/42.',
    description: `<p>Join at ${LINK} and read the note. ${WORD}</p>`
  }),
  // Five events in one hour: more than a column holds side by side.
  event(2, 'Quarterly review of all ongoing projects with the directorate', '2026-12-29T10:00:00', '2026-12-29T12:00:00'),
  event(3, 'Vendor presentation on thermal imaging', '2026-12-29T10:00:00', '2026-12-29T11:30:00', { category: 'Conference' }),
  event(4, 'Inspection of the workshop', '2026-12-29T10:30:00', '2026-12-29T12:00:00'),
  event(5, 'Budget meeting', '2026-12-29T10:00:00', '2026-12-29T11:00:00', { category: 'Other' }),
  event(6, 'Fifth event of the same hour', '2026-12-29T10:15:00', '2026-12-29T11:45:00'),
  // And four more that day: nine in all, for the list behind "+7 more" in Month.
  ...[14, 15, 16, 17].map((hour, i) => event(30 + i, `Afternoon item ${i + 1}`, `2026-12-29T${hour}:00:00`, `2026-12-29T${hour}:45:00`)),
  event(7, 'A long title that needs several lines to show in the narrow box of a week column', '2026-12-30T14:00:00', '2026-12-30T15:10:00'),
  event(8, 'Early parade', '2026-12-30T06:00:00', '2026-12-30T07:00:00'),
  event(9, 'Evening dinner', '2026-12-30T19:00:00', '2026-12-30T21:00:00'),
  event(10, 'Closing brief of November', '2026-11-30T10:00:00', '2026-11-30T11:00:00'),
  event(11, 'Weekly stand-up', '2026-12-31T09:00:00', '2026-12-31T10:00:00', {
    isRecurring: true, recurrenceRule: 'FREQ=WEEKLY;BYDAY=TH', start: new Date('2026-12-03T03:30:00Z').toISOString(), end: new Date('2026-12-03T04:30:00Z').toISOString()
  })
];

const view = (page, name) => page.locator(`[data-view="${name}"]`).click();
const eventBox = (page, n) => page.locator(`#calendar .fc-event[data-pm-event-id="${guid(n)}"]`).first();
const toast = (page, text) => page.locator('[data-prism-toast]', { hasText: text });
const details = (page) => page.locator('#eventDetailsCanvas');
const editor = (page) => page.locator('#eventFormCanvas');
// A panel is open once it has finished sliding in: only then does Bootstrap put focus inside
// it and listen for Escape.
async function open(panel) {
  await expect(panel).toHaveClass(/(^|\s)show(\s|$)/);
  await expect(panel).not.toHaveClass(/showing/);
}
const focused = (page) => page.evaluate(() => {
  const el = document.activeElement;
  return el === document.body ? 'body' : (el.getAttribute('data-pm-event-id') || el.id || el.tagName);
});

test.beforeEach(async ({ page }) => {
  page.pageErrors = [];
  page.on('pageerror', (error) => page.pageErrors.push(error.message));
});
test.afterEach(async ({ page }) => {
  expect(page.pageErrors, 'the page raised a script error').toEqual([]);
});

test('Week: a crowded hour keeps whole lines, and "+N" opens a list that can be read', async ({ page }) => {
  await openCalendar(page, events());
  await view(page, 'timeGridWeek');
  const more = page.locator('.fc-timegrid-more-link').first();
  await expect(more).toBeVisible();

  const layout = await page.evaluate(() => {
    const box = (el) => { const r = el.getBoundingClientRect(); return { left: r.left, right: r.right, top: r.top, bottom: r.bottom }; };
    const link = document.querySelector('.fc-timegrid-more-link');
    const column = link.closest('.fc-timegrid-col');
    const l = box(link);
    const covered = [...column.querySelectorAll('.fc-timegrid-event')].filter((el) => {
      const e = box(el);
      return e.left < l.right - 1 && e.right > l.left + 1 && e.top < l.bottom - 1 && e.bottom > l.top + 1;
    }).length;
    const boxes = [...column.querySelectorAll('.fc-timegrid-event')].map((el) => Math.round(el.getBoundingClientRect().width));
    const cutTimes = [...document.querySelectorAll('.fc-timegrid-event .pm-calendar-event__time')].filter((el) => el.scrollWidth > el.clientWidth).length;
    const lines = [...document.querySelectorAll('.fc-timegrid-event-harness > .fc-timegrid-event:not(.fc-timegrid-event-short) .pm-calendar-event__title')]
      .map((title) => title.clientHeight / parseFloat(getComputedStyle(title).lineHeight));
    return { covered, lines, boxes, cutTimes, link: Math.round(l.right - l.left) };
  });
  // No box is squeezed to a sliver, no time is cut to "10:00 - …", and the link can be hit.
  expect(Math.min(...layout.boxes), 'a box in the crowded hour is too narrow to read').toBeGreaterThanOrEqual(88);
  expect(layout.cutTimes, 'a time is cut short').toBe(0);
  expect(layout.link).toBeGreaterThanOrEqual(28);
  expect(layout.covered, 'the "+N" link sits beside the events, not on one').toBe(0);
  expect(layout.lines.length).toBeGreaterThanOrEqual(2);
  for (const count of layout.lines) expect(Math.abs(count - Math.round(count)), 'a title is cut through a line').toBeLessThan(0.08);

  // The list behind "+N": every event in it shows its time and title.
  await more.click();
  const listed = page.locator('.fc-popover .fc-timegrid-event');
  await expect(listed.first()).toBeVisible();
  for (const item of await listed.all()) {
    await expect(item.locator('.pm-calendar-event__title')).toBeVisible();
    expect((await item.boundingBox()).height).toBeGreaterThan(30);
    expect((await item.innerText()).trim().length).toBeGreaterThan(8);
  }
});

test('Week: the "earlier hours" and "later hours" lines sit above the grid', async ({ page }) => {
  await openCalendar(page, events());
  await view(page, 'timeGridWeek');
  const bars = page.locator('.calendar-hours-row .calendar-hours-bar:not([hidden])');
  await expect(bars).toHaveCount(2);
  const rowBottom = await page.locator('.calendar-hours-row').evaluate((el) => el.getBoundingClientRect().bottom);
  const gridTop = await page.locator('#calendar').evaluate((el) => el.getBoundingClientRect().top);
  expect(rowBottom).toBeLessThanOrEqual(gridTop + 1);
});

test('Month: shading reaches the foot of every row, and neighbouring-month days can be read', async ({ page }) => {
  await openCalendar(page, events());
  const gaps = await page.locator('.fc-daygrid-day').evaluateAll((cells) => cells.map((cell) =>
    Math.round(cell.getBoundingClientRect().height - cell.querySelector('.fc-daygrid-day-frame').getBoundingClientRect().height)));
  expect(Math.max(...gaps)).toBeLessThanOrEqual(2);
  const top = page.locator('.fc-daygrid-day.fc-day-other .fc-daygrid-day-top').first();
  await expect(top).toHaveCSS('opacity', '1');
  // The 30 November event is on screen in December's grid.
  await expect(eventBox(page, 10)).toBeVisible();
});

test('Month: the list behind "+N more" in the last week can be read to its end', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 600 });
  await openCalendar(page, events());
  // 29 December, in the last row of the grid, has nine events and shows two.
  await page.locator('.fc-daygrid-day[data-date="2026-12-29"] .fc-daygrid-more-link').click();
  const listed = page.locator('.fc-more-popover .fc-event');
  await expect(listed).toHaveCount(9);
  const last = listed.last();
  // Scroll as a person can: the page to its foot and the list to its foot. (A script could also
  // scroll the card itself, which a mouse cannot, and so would hide the fault.) Then the event
  // must really be on screen, not clipped by the card: the point at its middle is the event.
  const reached = () => last.evaluate((el) => {
    window.scrollTo(0, document.documentElement.scrollHeight);
    const body = document.querySelector('.fc-more-popover .fc-popover-body');
    body.scrollTop = body.scrollHeight;
    const r = el.getBoundingClientRect();
    return el.contains(document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2));
  });
  await expect.poll(reached, { message: 'the last event in the list is cut off', timeout: 3000 }).toBe(true);
});

test('wide screen: the view buttons stay put, and the grid is as wide as its card in every view', async ({ page }) => {
  await page.setViewportSize({ width: 1920, height: 1000 });
  await openCalendar(page, events());
  const left = () => page.locator('.calendar-view-switch').evaluate((el) => Math.round(el.getBoundingClientRect().left));
  const start = await left();
  // Day is reached from Month, from List and from Week: each left a different width behind.
  for (const name of ['timeGridDay', 'listMonth', 'timeGridDay', 'timeGridWeek', 'timeGridDay', 'dayGridMonth']) {
    await view(page, name);
    await expect(page.locator('.calendar-page-shell')).toHaveAttribute('data-calendar-view', name);
    expect(await left(), `the view buttons moved in ${name}`).toBe(start);
    await expect.poll(() => page.evaluate(() => {
      const card = document.querySelector('.calendar-card').getBoundingClientRect();
      const grid = document.querySelector('#calendar .fc-view').getBoundingClientRect();
      const events = [...document.querySelectorAll('#calendar .fc-event')].map((el) => el.getBoundingClientRect().right);
      return Math.abs(grid.left - card.left) <= 2 && Math.abs(grid.right - card.right) <= 2 && Math.max(0, ...events) <= card.right;
    }), { message: `the grid does not match its card in ${name}`, timeout: 3000 }).toBe(true);
  }
});

test('Month fits a 1366 x 768 laptop: the last week is on screen without scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  await openCalendar(page, events());
  await expect(eventBox(page, 1)).toBeVisible();
  const foot = await page.locator('.fc-daygrid-body').evaluate((el) => Math.round(el.getBoundingClientRect().bottom));
  expect(foot).toBeLessThanOrEqual(768);
  // One line per event there: the time and the title side by side, and no title cut by the repeat mark.
  const chip = await eventBox(page, 1).evaluate((el) => Math.round(el.getBoundingClientRect().height));
  expect(chip).toBeLessThanOrEqual(30);
});

test('no text under 12px in Month, Week, Day or List', async ({ page }) => {
  await openCalendar(page, events());
  for (const name of ['dayGridMonth', 'timeGridWeek', 'timeGridDay', 'listMonth']) {
    await view(page, name);
    await expect(page.locator('.calendar-page-shell')).toHaveAttribute('data-calendar-view', name);
    const small = await page.locator('.calendar-page-shell').evaluate((shell) => {
      const found = [];
      const walker = document.createTreeWalker(shell, NodeFilter.SHOW_TEXT);
      for (let node = walker.nextNode(); node; node = walker.nextNode()) {
        const el = node.parentElement;
        if (!node.nodeValue.trim() || !el.checkVisibility?.({ visibilityProperty: true })) continue;
        // The one exception (docs/ux/calendar.md): the "RH" mark in the holiday guide, a symbol.
        if (el.classList.contains('calendar-holiday-guide__mark')) continue;
        const size = parseFloat(getComputedStyle(el).fontSize);
        if (size < 12) found.push(`${node.nodeValue.trim().slice(0, 24)} (${size}px)`);
      }
      return found;
    });
    expect(small, `small text in ${name}`).toEqual([]);
  }
});

test('details: a long link stays inside the panel, and web addresses can be followed', async ({ page }) => {
  await openCalendar(page, events());
  await eventBox(page, 1).click();
  await open(details(page));
  const body = details(page).locator('.calendar-details-body');
  await expect(body.locator('a.calendar-details-link')).toHaveCount(2);
  const widths = await body.evaluate((el) => ({ scroll: el.scrollWidth, client: el.clientWidth }));
  expect(widths.scroll, 'the panel scrolls sideways').toBeLessThanOrEqual(widths.client);
  const place = page.locator('#eventDetailsLocation a');
  await expect(place).toHaveAttribute('href', 'https://meet.example.test/room/42');
  await expect(place).toHaveAttribute('target', '_blank');
  await expect(place).toHaveAttribute('rel', 'noopener noreferrer');
  await expect(page.locator('#eventDetailsDescription a')).toHaveAttribute('href', LINK);
});

test('a panel opened with the mouse leaves focus and the scroll position alone', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 500 });
  await openCalendar(page, events());
  // A toolbar button was used a moment ago and still has focus, as it would for anyone who
  // had just changed the view: closing the panel must not jump back up to it.
  await view(page, 'dayGridMonth');
  expect(await focused(page)).not.toBe('body');
  // The page is scrolled down; the click itself may nudge it to bring the event fully into
  // view, so the position is read once the panel is open.
  await page.evaluate(() => window.scrollTo(0, 200));
  await eventBox(page, 1).click();
  await open(details(page));
  const before = await page.evaluate(() => Math.round(window.scrollY));
  expect(before).toBeGreaterThan(100);
  await page.keyboard.press('Escape');
  await expect(details(page)).toBeHidden();
  expect(await page.evaluate(() => Math.round(window.scrollY))).toBe(before);
  expect(await focused(page)).toBe('body');
});

test('a panel opened from the keyboard hands focus back to the event, through Edit and Save too', async ({ page }) => {
  await openCalendar(page, events());
  await eventBox(page, 1).focus();
  await page.keyboard.press('Enter');
  await open(details(page));
  await page.keyboard.press('Escape');
  await expect(details(page)).toBeHidden();
  expect(await focused(page)).toBe(guid(1));

  // Details, then Edit, then Escape: still back on the event.
  await page.keyboard.press('Enter');
  await open(details(page));
  await page.locator('#btnEditEvent').focus();
  await page.keyboard.press('Enter');
  await open(editor(page));
  await expect(page.locator('#eventFormLabel')).toHaveText('Edit event');
  await expect(page.locator('#eventForm [name="title"]')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(editor(page)).toBeHidden();
  expect(await focused(page)).toBe(guid(1));

  // Edit and save: the event is drawn again, and the new drawing has focus.
  await page.keyboard.press('Enter');
  await open(details(page));
  await page.locator('#btnEditEvent').focus();
  await page.keyboard.press('Enter');
  await open(editor(page));
  await page.locator('#eventForm [name="title"]').fill('Demo visit, renamed');
  await page.keyboard.press('Enter');
  await expect(toast(page, 'Event saved.')).toBeVisible();
  await expect(eventBox(page, 1)).toContainText('Demo visit, renamed');
  await expect.poll(() => focused(page)).toBe(guid(1));
});

test('delete says so, moves focus to New event, and Undo brings the event back', async ({ page }) => {
  const calls = await openCalendar(page, events());
  await eventBox(page, 1).focus();
  await page.keyboard.press('Enter');
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  await page.locator('#btnDeleteEvent').click();
  await page.getByRole('button', { name: 'Delete event' }).click();

  const deleted = toast(page, 'Event deleted.');
  await expect(deleted).toBeVisible();
  await expect(eventBox(page, 1)).toHaveCount(0);
  await expect(editor(page)).toBeHidden();
  await expect(page.locator('#btnNewEvent')).toBeFocused();

  await deleted.getByRole('button', { name: 'Undo' }).click();
  await expect(eventBox(page, 1)).toBeVisible();
  expect(calls).toContain(`POST /calendar/events/${guid(1)}/restore`);
});

test('Escape on the delete question answers the question only: the editor and what was typed stay', async ({ page }) => {
  await openCalendar(page, events());
  await eventBox(page, 1).click();
  await open(details(page));
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  await page.locator('#eventForm [name="title"]').fill('Typed and not yet saved');
  await page.locator('#btnDeleteEvent').click();
  const question = page.locator('[data-prism-confirm-dialog]');
  await expect(question).toContainText('Delete this event?');
  // In PRISM the same Escape also reached the editor and closed it (this small test page has
  // no layout scripts, so the editor is asked to close directly, as that Escape asked it to).
  await page.evaluate(() => window.bootstrap.Offcanvas.getInstance(document.getElementById('eventFormCanvas')).hide());
  await page.keyboard.press('Escape');
  await expect(question).toBeHidden();
  // Longer than the editor takes to slide away, had it been told to.
  await page.waitForTimeout(600);
  await open(editor(page));
  await expect(page.locator('#eventForm [name="title"]')).toHaveValue('Typed and not yet saved');
  // Escape now closes the editor, once the typed title may go.
  await page.locator('#eventForm [name="title"]').focus();
  await page.keyboard.press('Escape');
  await expect(question).toContainText('Discard your changes?');
  await page.getByRole('button', { name: 'Discard', exact: true }).click();
  await expect(editor(page)).toBeHidden();
});

test('deleting a repeating event says the whole series goes', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#calendar .fc-event', { hasText: 'Weekly stand-up' }).first().click();
  await open(details(page));
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  await page.locator('#btnDeleteEvent').click();
  const question = page.locator('[data-prism-confirm-dialog]');
  await expect(question).toContainText('Delete this series?');
  await expect(question).toContainText('Every occurrence');
  await page.getByRole('button', { name: 'Delete series' }).click();
  await expect(toast(page, 'Series deleted.')).toBeVisible();
});

test('the Save button shows a focus ring from the keyboard', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#btnNewEvent').click();
  await open(editor(page));
  await page.locator('#btnSaveEvent').focus();
  await page.keyboard.press('Shift+Tab');
  await page.keyboard.press('Tab');
  await expect(page.locator('#btnSaveEvent')).toBeFocused();
  const outline = await page.locator('#btnSaveEvent').evaluate((el) => getComputedStyle(el).outlineStyle + ' ' + parseFloat(getComputedStyle(el).outlineWidth));
  expect(outline).toBe('solid 2');
});

// Drags as a person does: press, move in steps, release.
async function drag(page, from, to) {
  await page.mouse.move(from.x, from.y);
  await page.mouse.down();
  await page.mouse.move(from.x + 8, from.y + 8, { steps: 3 });
  await page.mouse.move(to.x, to.y, { steps: 12 });
  await page.mouse.up();
}
// The calendar redraws an event after a drop, so for a moment there may be no box to measure.
async function middle(locator) {
  let b = null;
  await expect.poll(async () => { b = await locator.boundingBox({ timeout: 1000 }).catch(() => null); return !!b; }).toBe(true);
  return { x: b.x + b.width / 2, y: b.y + b.height / 2 };
}
const istTimes = (e) => [e.start, e.end].map((t) => new Date(Date.parse(t) + 5.5 * 3600000).toISOString().slice(0, 16));
const slot = (page, date, time) => page.evaluate(([d, t]) => {
  const col = document.querySelector(`.fc-timegrid-col[data-date="${d}"]`).getBoundingClientRect();
  const row = document.querySelector(`.fc-timegrid-slot-lane[data-time="${t}"]`).getBoundingClientRect();
  return { x: col.left + col.width / 2, y: row.top + 4 };
}, [date, time]);

test('an event can be dragged to the all-day row and back to a time', async ({ page }) => {
  const calls = await openCalendar(page, [event(1, 'Demo visit', '2026-12-28T11:00:00', '2026-12-28T13:00:00')]);
  await view(page, 'timeGridWeek');
  await expect(eventBox(page, 1)).toBeVisible();
  const allDay = await middle(page.locator('.fc-daygrid-day[data-date="2026-12-30"]'));
  const box = await eventBox(page, 1).boundingBox();
  await drag(page, { x: box.x + box.width / 2, y: box.y + 10 }, allDay);
  await expect(toast(page, 'Event updated.')).toBeVisible();
  expect(calls.stored(1).allDay).toBe(true);
  expect(istTimes(calls.stored(1))).toEqual(['2026-12-30T00:00', '2026-12-31T00:00']);

  await drag(page, await middle(eventBox(page, 1)), await slot(page, '2026-12-31', '09:00:00'));
  await expect.poll(() => calls.stored(1).allDay).toBe(false);
  expect(istTimes(calls.stored(1))).toEqual(['2026-12-31T09:00', '2026-12-31T10:00']);
  // Undo takes back the last move: the event is an all-day one again.
  await page.getByRole('button', { name: 'Undo' }).last().click();
  await expect.poll(() => calls.stored(1).allDay).toBe(true);
  expect(istTimes(calls.stored(1))).toEqual(['2026-12-30T00:00', '2026-12-31T00:00']);
});

test('a drag does not write over a change someone else made', async ({ page }) => {
  const calls = await openCalendar(page, [event(1, 'Demo visit', '2026-12-28T11:00:00', '2026-12-28T12:00:00')]);
  await view(page, 'timeGridWeek');
  await expect(eventBox(page, 1)).toBeVisible();
  calls.changedElsewhere(1, { title: 'Renamed by a colleague' });
  await drag(page, await middle(eventBox(page, 1)), await slot(page, '2026-12-30', '14:00:00'));
  await expect(toast(page, 'Someone else changed this event')).toBeVisible();
  expect(calls.stored(1).title).toBe('Renamed by a colleague');
  expect(istTimes(calls.stored(1))[0]).toBe('2026-12-28T11:00');
  // Their version is on screen, and it can now be moved (dropped clear of the message).
  await expect(eventBox(page, 1)).toContainText('Renamed by a');
  await drag(page, await middle(eventBox(page, 1)), await slot(page, '2026-12-30', '09:00:00'));
  await expect.poll(() => istTimes(calls.stored(1))[0].slice(0, 10)).toBe('2026-12-30');
  expect(calls.stored(1).title).toBe('Renamed by a colleague');
});

test('two drags of the same event, one after the other, are both kept; Undo leaves a later change alone', async ({ page }) => {
  const calls = await openCalendar(page, [event(1, 'Demo visit', '2026-12-28T11:00:00', '2026-12-28T12:00:00')]);
  await view(page, 'timeGridWeek');
  await expect(eventBox(page, 1)).toBeVisible();
  // The first move is still being saved when the second is made.
  calls.saveTakes = 1500;
  await drag(page, await middle(eventBox(page, 1)), await slot(page, '2026-12-29', '14:00:00'));
  // Shown in its new place before it is taken again, or on a slow computer the second drag misses it.
  await expect(page.locator('.fc-timegrid-col[data-date="2026-12-29"] .fc-event')).toBeVisible();
  await drag(page, await middle(eventBox(page, 1)), await slot(page, '2026-12-31', '14:00:00'));
  expect(istTimes(calls.stored(1))[0].slice(0, 10), 'the first move was already saved').toBe('2026-12-28');
  await expect.poll(() => istTimes(calls.stored(1))[0].slice(0, 10)).toBe('2026-12-31');
  await expect(toast(page, 'Someone else')).toHaveCount(0);

  calls.changedElsewhere(1, { title: 'Renamed by a colleague' });
  await page.getByRole('button', { name: 'Undo' }).last().click();
  await expect(toast(page, 'Not undone')).toBeVisible();
  expect(calls.stored(1).title).toBe('Renamed by a colleague');
  expect(istTimes(calls.stored(1))[0].slice(0, 10)).toBe('2026-12-31');
});

test('the editor does not save over a change someone else made, and can show their version', async ({ page }) => {
  const calls = await openCalendar(page, events());
  await eventBox(page, 1).click();
  await open(details(page));
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  const title = page.locator('#eventForm [name="title"]');
  await title.fill('Mine');
  calls.changedElsewhere(1, { title: 'Theirs' });
  await page.locator('#btnSaveEvent').click();
  await expect(page.locator('#eventFormAlert')).toContainText('Someone else changed this event');
  expect(calls.stored(1).title).toBe('Theirs');
  await expect(title).toHaveValue('Mine');

  await page.getByRole('button', { name: 'Discard mine and show their version' }).click();
  await expect(title).toHaveValue('Theirs');
  await expect(page.locator('#eventFormAlert')).toBeHidden();
  await title.fill('Agreed title');
  await page.locator('#btnSaveEvent').click();
  await expect(toast(page, 'Event saved.')).toBeVisible();
  expect(calls.stored(1).title).toBe('Agreed title');
});

test('closing the editor asks before typed text is lost, and only then', async ({ page }) => {
  const calls = await openCalendar(page, events());
  const title = page.locator('#eventForm [name="title"]');
  const question = page.locator('[data-prism-confirm-dialog]');
  const cancel = editor(page).getByRole('button', { name: 'Cancel' });

  // Nothing typed, or typed and taken back: it closes at once.
  await page.locator('#btnNewEvent').click();
  await open(editor(page));
  await title.fill('x');
  await title.fill('');
  await cancel.click();
  await expect(editor(page)).toBeHidden();
  await expect(question).toBeHidden();

  // Escape, Cancel and the close button each ask; "Keep editing" keeps the text.
  await page.locator('#btnNewEvent').click();
  await open(editor(page));
  await title.fill('Half typed');
  for (const close of [() => page.keyboard.press('Escape'), () => cancel.click(), () => editor(page).locator('.btn-close').click()]) {
    await close();
    await expect(question).toBeVisible();
    await expect(question).toContainText('Discard this new event?');
    await expect(page.getByRole('button', { name: 'Keep editing' })).toBeFocused();
    await page.getByRole('button', { name: 'Keep editing' }).click();
    await expect(question).toBeHidden();
    await page.waitForTimeout(400);
    await open(editor(page));
    await expect(title).toHaveValue('Half typed');
    await title.focus();
  }
  await cancel.click();
  await page.getByRole('button', { name: 'Discard', exact: true }).click();
  await expect(editor(page)).toBeHidden();
  expect(calls.filter((c) => c.startsWith('POST'))).toEqual([]);

  // Saving is not discarding.
  await page.locator('#btnNewEvent').click();
  await open(editor(page));
  await expect(title).toHaveValue('');
  await title.fill('Saved at once');
  await page.locator('#btnSaveEvent').click();
  await expect(toast(page, 'Event created.')).toBeVisible();
  await expect(editor(page)).toBeHidden();
  await expect(question).toBeHidden();
});

test('a change to the weekdays of a series alone is asked about too', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#calendar .fc-event', { hasText: 'Weekly stand-up' }).first().click();
  await open(details(page));
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  const monday = editor(page).locator('input[type="checkbox"][value="MO"]');
  await expect(monday).not.toBeChecked();
  await editor(page).locator('.calendar-weekday-picker').getByText('Mon', { exact: true }).click();
  await editor(page).getByRole('button', { name: 'Cancel' }).click();
  const question = page.locator('[data-prism-confirm-dialog]');
  await expect(question).toBeVisible();
  await expect(question).toContainText('Discard your changes?');
  await page.getByRole('button', { name: 'Keep editing' }).click();
  await expect(monday).toBeChecked();
  // Put back, there is nothing to ask about.
  await editor(page).locator('.calendar-weekday-picker').getByText('Mon', { exact: true }).click();
  await editor(page).getByRole('button', { name: 'Cancel' }).click();
  await expect(editor(page)).toBeHidden();
  await expect(question).toBeHidden();
});

test('a link to one event opens it on its day, once', async ({ page }) => {
  // The Dashboard's "coming up" line and the event notices link like this. The day is in another month.
  await openCalendar(page, events(), { query: `?date=2026-11-30&event=${guid(10)}` });
  await open(details(page));
  await expect(details(page)).toContainText('Closing brief of November');
  await expect(eventBox(page, 10)).toBeVisible();
  // A refresh shows the Calendar, not the event again.
  expect(new URL(page.url()).search).toBe('');
  await page.keyboard.press('Escape');
  await expect(details(page)).toBeHidden();
  await view(page, 'timeGridDay');
  await expect(eventBox(page, 10)).toBeVisible();
  await expect(details(page)).toBeHidden();
});

test('a link from an older notice opens the event where it is now, and says so', async ({ page }) => {
  await openCalendar(page, [...events(), event(51, 'Demo moved visit', '2027-01-20T10:00:00', '2027-01-20T11:00:00')],
    { query: `?date=2026-12-29&event=${guid(51)}` });
  await open(details(page));
  await expect(details(page)).toContainText('Demo moved visit');
  await expect(page.locator('.prism-toast')).toContainText('That event is now on Wednesday 20 January');
  await expect(page.locator('#calTitle')).toContainText('January 2027');
});

test('a link to one day of a series opens its next day when that one is gone', async ({ page }) => {
  const series = (day) => event(50, 'Demo weekly drill', `${day}T09:00:00`, `${day}T10:00:00`, { recurrenceRule: 'FREQ=WEEKLY;BYDAY=TH' });
  await openCalendar(page, [{ ...series('2026-12-31'), id: `${guid(50)}_20261231T033000Z` }, series('2026-10-01')],
    { query: `?date=2026-12-29&event=${guid(50)}_20261229T033000Z` });
  await open(details(page));
  await expect(details(page)).toContainText('Demo weekly drill');
  await expect(details(page)).toContainText('31 Dec');
  await expect(page.locator('.prism-toast')).toContainText('no longer on Tuesday 29 December');
});

test('a link to an event that is gone says so; a wrong date just shows the Calendar', async ({ page }) => {
  await openCalendar(page, events(), { query: `?date=2026-12-29&event=${guid(77)}` });
  await expect(eventBox(page, 2)).toBeVisible();
  await expect(page.locator('.prism-toast')).toContainText('That event has been deleted.');
  await expect(details(page)).toBeHidden();
  await page.goto('/calendar-test?date=2026-13-99&event=x');
  await expect(eventBox(page, 1)).toBeVisible();
  await expect(details(page)).toBeHidden();
});

test('an end before the start gives one message, the right one', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#btnNewEvent').click();
  await open(editor(page));
  await page.locator('#eventForm [name="title"]').fill('Backwards');
  const messages = () => editor(page).locator('.invalid-feedback, #eventDateRangeError').filter({ visible: true }).allInnerTexts();
  await page.locator('#eventStartTimeTimed').fill('14:00');
  await page.locator('#eventEndTimeTimed').fill('13:00');
  await page.locator('#btnSaveEvent').click();
  await expect.poll(messages).toEqual(['End time must be after the start time.']);
  // Left empty, the field's own message is the right one.
  await page.locator('#eventEndTimeTimed').fill('');
  await page.locator('#btnSaveEvent').click();
  await expect.poll(messages).toEqual(['Select a valid end time.']);
  await page.locator('#eventEndTimeTimed').fill('15:00');
  await expect.poll(messages).toEqual([]);
});

test('a new event saved for another month is shown, not only announced', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#btnNewEvent').click();
  await open(editor(page));
  await page.locator('#eventForm [name="title"]').fill('Range visit in March');
  await page.locator('#eventStartDateTimed').fill('2027-03-18');
  await page.locator('#eventEndDateTimed').fill('2027-03-18');
  await page.locator('#btnSaveEvent').click();
  await expect(toast(page, 'Event created.')).toBeVisible();
  await expect(page.locator('#calTitle')).toHaveText('March 2027');
  await expect(page.locator('#calendar .fc-event', { hasText: 'Range visit in March' })).toBeVisible();
});

test('an edit to an event that is on screen leaves the calendar where it is', async ({ page }) => {
  await openCalendar(page, events());
  // The 30 November event shows as a grey day in December's grid.
  await eventBox(page, 10).click();
  await open(details(page));
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  await page.locator('#eventForm [name="title"]').fill('Closing brief, renamed');
  await page.locator('#btnSaveEvent').click();
  await expect(toast(page, 'Event saved.')).toBeVisible();
  await expect(eventBox(page, 10)).toContainText('Closing brief, renamed');
  await expect(page.locator('#calTitle')).toHaveText('December 2026');
});

test('Undo of a save that moved the calendar goes back to where the event is again', async ({ page }) => {
  await openCalendar(page, events());
  await eventBox(page, 1).click();
  await open(details(page));
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  await page.locator('#eventStartDateTimed').fill('2027-03-18');
  await page.locator('#eventEndDateTimed').fill('2027-03-18');
  await page.locator('#btnSaveEvent').click();
  const saved = toast(page, 'Event saved.');
  await expect(saved).toBeVisible();
  await expect(page.locator('#calTitle')).toHaveText('March 2027');
  await expect(eventBox(page, 1)).toBeVisible();

  await saved.getByRole('button', { name: 'Undo' }).click();
  await expect(page.locator('#calTitle')).toHaveText('December 2026');
  await expect(eventBox(page, 1)).toBeVisible();
});

test('the editor of a repeating event says it changes the whole series', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#calendar .fc-event', { hasText: 'Weekly stand-up' }).first().click();
  await open(details(page));
  await expect(page.locator('#btnEditEvent')).toHaveText(/Edit series/);
  await page.locator('#btnEditEvent').click();
  await open(editor(page));
  await expect(page.locator('#eventFormLabel')).toHaveText('Edit series');
  await expect(page.locator('#eventFormHint')).toContainText('every occurrence');
});

for (const theme of ['light', 'dark']) {
  test(`editor helper text can be read in ${theme}`, async ({ page }) => {
    await openCalendar(page, events(), { theme });
    await page.locator('#btnNewEvent').click();
    await open(editor(page));
    const ratios = await editor(page).evaluate((panel) => {
      const lum = (rgb) => {
        const [r, g, b] = rgb.match(/[\d.]+/g).slice(0, 3).map((v) => { const c = v / 255; return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4; });
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
      };
      const background = (el) => {
        for (let node = el; node; node = node.parentElement) {
          const colour = getComputedStyle(node).backgroundColor;
          const alpha = colour.match(/[\d.]+/g)[3];
          if (alpha === undefined || Number(alpha) === 1) return colour;
        }
        return 'rgb(255, 255, 255)';
      };
      return ['.calendar-optional', '.calendar-editor-hint', '.calendar-editor-eyebrow', '.calendar-form-section-header p'].map((selector) => {
        const el = [...panel.querySelectorAll(selector)].find((node) => node.checkVisibility());
        const text = lum(getComputedStyle(el).color);
        const back = lum(background(el));
        return { selector, ratio: (Math.max(text, back) + 0.05) / (Math.min(text, back) + 0.05) };
      });
    });
    for (const { selector, ratio } of ratios) expect(ratio, `${selector} is too faint`).toBeGreaterThanOrEqual(4.5);
  });
}
