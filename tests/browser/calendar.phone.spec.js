'use strict';

// The Calendar on a phone, in a real browser (docs/ux/calendar.md, "Phones"). See
// calendar.spec.js for how the page and the event API are stood in. It is Monday
// 28 December 2026, so today is near the foot of the month's list.

const { test, expect } = require('./test');
const { openCalendar, event, guid } = require('./calendar-page');

const events = () => [
  ...[2, 4, 7, 9, 11, 14, 16, 18, 21, 23].map((day, i) =>
    event(20 + i, `Demo briefing ${day} December`, `2026-12-${String(day).padStart(2, '0')}T10:00:00`, `2026-12-${String(day).padStart(2, '0')}T11:00:00`)),
  event(1, 'Demo visit by the review team', '2026-12-28T11:00:00', '2026-12-28T12:00:00'),
  event(2, 'Demo evening brief', '2026-12-28T16:00:00', '2026-12-28T17:00:00', { category: 'Conference' }),
  event(3, 'Demo January planning', '2027-01-05T10:00:00', '2027-01-05T11:00:00')
];

const view = (page, name) => page.locator(`[data-view="${name}"]`).click();
const agenda = (page) => page.locator('.calendar-day-agenda');
// Taps a day of the month grid and waits until the list under the grid is that day's: the
// calendar hears a tap a moment after the finger lifts.
async function chooseDay(page, iso, heading) {
  await page.locator(`.fc-daygrid-day[data-date="${iso}"]`).tap();
  await expect(agenda(page).locator('.calendar-day-agenda__heading')).toContainText(heading);
}
async function open(panel) {
  await expect(panel).toHaveClass(/(^|\s)show(\s|$)/);
  await expect(panel).not.toHaveClass(/showing/);
}

test.beforeEach(async ({ page }) => {
  page.pageErrors = [];
  page.on('pageerror', (error) => page.pageErrors.push(error.message));
});
test.afterEach(async ({ page }) => {
  expect(page.pageErrors, 'the page raised a script error').toEqual([]);
});

test('the list opens at the top with today first; earlier days are one tap away', async ({ page }) => {
  await openCalendar(page, events());
  await expect(page.locator('.calendar-page-shell')).toHaveAttribute('data-calendar-view', 'listMonth');
  const bar = page.locator('.calendar-past-bar');
  await expect(bar).toHaveText('10 earlier events this month · Show');
  // The page has not been scrolled: the title, the view buttons and New event are on screen.
  expect(await page.evaluate(() => Math.round(window.scrollY))).toBe(0);
  await expect(page.locator('.calendar-view-switch')).toBeInViewport();
  const days = page.locator('.fc-list-day:visible');
  await expect(days.first()).toHaveClass(/fc-day-today/);
  await expect(page.locator('.fc-list-event:visible')).toHaveCount(2);

  await bar.tap();
  await expect(bar).toBeHidden();
  await expect(page.locator('.fc-list-event:visible')).toHaveCount(12);
  // Another month has nothing to fold.
  await page.locator('#btnNext').click();
  await expect(page.locator('#calTitle')).toContainText('January 2027');
  await expect(bar).toBeHidden();
  await expect(page.locator('.fc-list-event:visible')).toHaveCount(1);
});

test('month: a tapped day lists its events, Week and Day open on it, and another month forgets it', async ({ page }) => {
  await openCalendar(page, events());
  await view(page, 'dayGridMonth');
  // Today is chosen to begin with, and its two events are listed under the grid.
  await expect(agenda(page).locator('.calendar-day-agenda__heading')).toContainText('28 December');
  await expect(agenda(page).locator('.calendar-day-agenda__row')).toHaveCount(2);
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), 'the page scrolls sideways').toBe(true);

  await chooseDay(page, '2026-12-16', '16 December');
  await expect(agenda(page).locator('.calendar-day-agenda__row')).toHaveCount(1);

  await view(page, 'timeGridDay');
  await expect(page.locator('#calTitle')).toContainText('16 December 2026');
  await view(page, 'dayGridMonth');
  await chooseDay(page, '2026-12-09', '9 December');
  await view(page, 'timeGridWeek');
  await expect(page.locator('#calTitle')).toContainText('7 – 13 Dec');

  // The choice belongs to its month: January does not open with a December day's list.
  await view(page, 'dayGridMonth');
  await chooseDay(page, '2026-12-28', '28 December');
  await page.locator('#btnNext').click();
  await expect(page.locator('#calTitle')).toContainText('January 2027');
  await expect(agenda(page)).not.toContainText('28 December');
  await expect(agenda(page).locator('.calendar-day-agenda__row')).toHaveCount(0);
});

test('month: after a save from the keyboard, focus is on the event in the day list', async ({ page }) => {
  await openCalendar(page, events());
  await view(page, 'dayGridMonth');
  const row = agenda(page).locator(`.calendar-day-agenda__row[data-pm-event-id="${guid(1)}"]`);
  await row.focus();
  await page.keyboard.press('Enter');
  await open(page.locator('#eventDetailsCanvas'));
  await page.locator('#btnEditEvent').focus();
  await page.keyboard.press('Enter');
  await open(page.locator('#eventFormCanvas'));
  await page.locator('#eventForm [name="title"]').fill('Demo visit, renamed');
  await page.keyboard.press('Enter');
  await expect(row).toContainText('Demo visit, renamed');
  await expect(row).toBeFocused();
});

test('month: a new event saved for another month is listed under the grid, not only a dot', async ({ page }) => {
  await openCalendar(page, events());
  await view(page, 'dayGridMonth');
  await page.locator('#btnNewEvent').tap();
  await open(page.locator('#eventFormCanvas'));
  await page.locator('#eventForm [name="title"]').fill('Demo range visit in March');
  await page.locator('#eventStartDateTimed').fill('2027-03-18');
  await page.locator('#eventEndDateTimed').fill('2027-03-18');
  await page.locator('#btnSaveEvent').tap();
  await expect(page.locator('#calTitle')).toContainText('March 2027');
  await expect(agenda(page).locator('.calendar-day-agenda__heading')).toContainText('18 March');
  await expect(agenda(page).locator('.calendar-day-agenda__row')).toContainText('Demo range visit in March');
});

test('editor: every field and button is 44px to tap, typed text is 16px, radios sit inside their pills', async ({ page }) => {
  await openCalendar(page, events());
  await page.locator('#btnNewEvent').tap();
  const editor = page.locator('#eventFormCanvas');
  await open(editor);
  await editor.locator('details.calendar-collapsible-section, details').first().evaluate((el) => { el.open = true; });
  await editor.locator('#repeatFreq').selectOption('WEEKLY');
  await expect(editor.locator('#repeatEndOn')).toBeVisible();

  const measured = await editor.evaluate((panel) => {
    const shown = (el) => el.checkVisibility();
    const short = [...panel.querySelectorAll('.form-control, .form-select, .calendar-editor-footer .btn, .calendar-weekday-picker span, .calendar-radio-option')]
      .filter(shown).filter((el) => el.getBoundingClientRect().height < 44)
      .map((el) => `${el.id || el.className} ${Math.round(el.getBoundingClientRect().height)}px`);
    const smallText = [...panel.querySelectorAll('.form-control, .form-select')].filter(shown)
      .filter((el) => parseFloat(getComputedStyle(el).fontSize) < 16).map((el) => el.id || el.name);
    const outside = [...panel.querySelectorAll('.calendar-radio-option')].filter(shown).filter((pill) => {
      const radio = pill.querySelector('input').getBoundingClientRect();
      const box = pill.getBoundingClientRect();
      return radio.left < box.left || radio.right > box.right || radio.top < box.top || radio.bottom > box.bottom;
    }).length;
    return { short, smallText, outside, sideways: panel.scrollWidth > panel.clientWidth };
  });
  expect(measured.short, 'under 44px').toEqual([]);
  expect(measured.smallText, 'typed text under 16px').toEqual([]);
  expect(measured.outside, 'radios outside their pills').toBe(0);
  expect(measured.sideways, 'the editor scrolls sideways').toBe(false);
});

test('"N more" on the Dashboard opens the same seven days, across the month end', async ({ page }) => {
  await openCalendar(page, [...events(), event(4, 'Demo visit on 2 January', '2027-01-02T10:00:00', '2027-01-02T11:00:00')], { query: '?days=7' });
  await expect(page.locator('#calTitle')).toHaveText(/28 Dec\s*–\s*3 Jan/);
  await expect(page.locator('.fc-list-event')).toHaveCount(3);
  await expect(page.locator('.fc-list-event').last()).toContainText('Demo visit on 2 January');
  await expect(page.locator('.fc-list-day').first()).toHaveClass(/fc-day-today/);
  await expect(page.locator('[data-view="listMonth"]')).toHaveClass(/active/);
  expect(new URL(page.url()).search).toBe('');
  // List itself is the month again.
  await view(page, 'listMonth');
  await expect(page.locator('#calTitle')).toContainText('December 2026');
});
