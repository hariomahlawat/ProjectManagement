'use strict';

// The Calendar page for the browser tests (calendar.spec.js, calendar.phone.spec.js): the markup
// of the real Razor page, as PRISM sends it to someone who may edit events, with the stylesheets
// and scripts the layout and the page list. Nothing is copied by hand, so a change to
// Pages/Calendar/Index.cshtml is a change to what the tests see. The event API is answered by
// the test (calendarApi below); there is no server behind it.

const fs = require('node:fs');
const path = require('node:path');
const { fulfillLikePrism, productionHeaders } = require('./helpers');

// FullCalendar adds its own <style> block when it starts. PRISM allows that on /Calendar and
// nowhere else (Program.cs, "Content Security Policy"), so the test page allows it too; every
// other rule is the production one. A .NET test keeps this equal to PRISM
// (CollageBrowserFixtureTests, The_calendar_test_page_differs_only_by_allowing_inline_style_blocks).
const calendarPolicy = productionHeaders['Content-Security-Policy']
  .replace("style-src 'self';", "style-src 'self' 'unsafe-inline';")
  .replace("style-src-elem 'self';", "style-src-elem 'self' 'unsafe-inline';");

const repo = path.resolve(__dirname, '..', '..');
const read = (...parts) => fs.readFileSync(path.join(repo, ...parts), 'utf8');

/** The page body: the Razor page between its Styles and Scripts sections, with the model filled in. */
function calendarBody() {
  const source = read('Pages', 'Calendar', 'Index.cshtml');
  const from = source.indexOf('<div class="calendar-page-shell"');
  const to = source.indexOf('@section Scripts');
  if (from < 0 || to < from) throw new Error('Pages/Calendar/Index.cshtml no longer has the shape calendar-page.js reads.');
  const body = source.slice(from, to).split(/\r?\n/)
    // Every @if on the page asks "may this person edit?"; the test user may.
    .filter((line) => !/^\s*@if\b/.test(line) && !/^\s*[{}]\s*$/.test(line))
    .join('\n')
    .replace(/@Model\.CelebrationManagementLabel/g, 'Celebrations')
    .replace(/asp-page="\/Celebrations\/Index"/g, 'href="/Celebrations"')
    .replace(/@Url\.Content\("~([^"]*)"\)/g, '$1')
    .replace(/@Html\.AntiForgeryToken\(\)/g, '')
    .replace(/@\(Model\.ShowCelebrations \? "checked" : null\)/g, '')
    .replace(/@Model\.CanEdit\.ToString\(\)\.ToLowerInvariant\(\)/g, 'true')
    .replace(/@Model\.ShowCelebrations\.ToString\(\)\.ToLowerInvariant\(\)/g, 'false');
  const left = body.match(/@(?:Model|Html|Url|if|\()[^\n]*/);
  if (left) throw new Error(`calendar-page.js does not know this part of the Calendar page: ${left[0].trim()}`);
  return body;
}

/** The confirmation dialog the layout renders once for every page. */
const confirmDialog = () => read('Pages', 'Shared', '_PrismConfirmDialog.cshtml').replace(/@\*[\s\S]*?\*@/g, '');

function buildCalendarPage({ theme = 'light' } = {}) {
  const styles = [
    'lib/bootstrap/dist/css/bootstrap.min.css', 'lib/bootstrap-icons/font/bootstrap-icons.min.css', 'css/fonts/mulish.css',
    'css/site.css', 'css/components/prism-confirm-dialog.css', 'css/components/prism-toast.css', 'css/calendar.css'
  ];
  const scripts = [
    'lib/bootstrap/dist/js/bootstrap.bundle.min.js', 'js/components/prism-confirm-dialog.js', 'js/components/prism-toast.js',
    'lib/fullcalendar/bundle/index.global.min.js', 'js/calendar.js'
  ];
  return `<!doctype html><html lang="en" data-bs-theme="${theme}"><head><meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1"><title>Calendar - PRISM</title>
  ${styles.map((href) => `<link rel="stylesheet" href="/${href}">`).join('\n  ')}</head>
  <body><main class="container-fluid">${calendarBody()}</main>
  ${confirmDialog()}
  ${scripts.map((src) => `<script src="/${src}"></script>`).join('\n  ')}</body></html>`;
}

// Times are typed as Indian Standard Time, as people read them; the API speaks UTC instants.
const ist = (wall) => new Date(Date.parse(`${wall}Z`) - 5.5 * 3600000).toISOString();
const guid = (n) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;

/** One stored event, as GET /calendar/events lists it. */
function event(n, title, start, end, extra = {}) {
  return {
    id: guid(n), seriesId: guid(n), title, start: ist(start), end: ist(end), allDay: false, category: 'Visit',
    location: null, isRecurring: false, isCelebration: false, celebrationId: null, taskUrl: null,
    description: null, recurrenceRule: null, recurrenceUntilUtc: null, ...extra
  };
}

/**
 * Serves the page at /calendar-test and answers the event API from `events`, which the calls
 * change as PRISM's own API would (create, edit, delete, restore). Returns the list of calls.
 */
async function calendarApi(page, events, { theme = 'light' } = {}) {
  // PRISM stamps every write; the stamp is the version a later edit must name.
  let stamp = 0;
  const version = () => `2026-12-28T05:00:00.${String(stamp += 1).padStart(6, '0')}+00:00`;
  const store = events.map((e) => ({ ...e, updatedAt: version(), deleted: false }));
  const calls = [];
  // A save by someone else, from another computer.
  calls.changedElsewhere = (n, change) => Object.assign(store.find((e) => e.id === guid(n)), change, { updatedAt: version() });
  calls.stored = (n) => store.find((e) => e.id === guid(n));
  let next = 900;
  await page.route(/\/calendar-test(\?|$)/, (route) => fulfillLikePrism(route, {
    contentType: 'text/html; charset=utf-8', body: buildCalendarPage({ theme }), headers: { 'Content-Security-Policy': calendarPolicy }
  }));
  await page.route('**/calendar/events**', async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();
    const json = (body, status = 200) => fulfillLikePrism(route, { status, body });
    calls.push(`${method} ${url.pathname}`);
    if (url.pathname.endsWith('/holidays')) return json([]);
    if (url.pathname.endsWith('/calendar/events')) {
      if (method === 'POST') {
        const dto = request.postDataJSON();
        const id = guid(next += 1);
        store.push({ ...event(0, dto.title, '2000-01-01T00:00:00', '2000-01-01T00:00:00'), id, seriesId: id, start: dto.startUtc, end: dto.endUtc, allDay: !!dto.isAllDay, category: dto.category, location: dto.location, description: dto.description, updatedAt: version(), deleted: false });
        return json({ id });
      }
      if (url.searchParams.get('includeCelebrations') === 'true') return json([]);
      const from = Date.parse(url.searchParams.get('start'));
      const to = Date.parse(url.searchParams.get('end'));
      return json(store.filter((e) => !e.deleted && Date.parse(e.end) > from && Date.parse(e.start) < to).map(({ deleted, description, recurrenceRule, recurrenceUntilUtc, ...listed }) => listed));
    }
    const match = url.pathname.match(/\/calendar\/events\/([\w-]+)(\/restore)?$/);
    const found = match && store.find((e) => e.id === match[1]);
    if (!found) return json({}, 404);
    if (match[2]) { found.deleted = false; return json({}); }
    if (found.deleted) return json({}, 404);
    if (method === 'DELETE') { found.deleted = true; return json({}); }
    if (method === 'PUT') {
      if (calls.saveTakes) await new Promise((resolve) => setTimeout(resolve, calls.saveTakes));
      const dto = request.postDataJSON();
      if (dto.expectedUpdatedAt && dto.expectedUpdatedAt !== found.updatedAt) return json({ message: 'Someone else changed this event after you opened it.' }, 409);
      if (Date.parse(dto.endUtc) <= Date.parse(dto.startUtc)) return json('End date/time must be after the start date/time.', 400);
      Object.assign(found, { title: dto.title, start: dto.startUtc, end: dto.endUtc, allDay: !!dto.isAllDay, category: dto.category, location: dto.location, updatedAt: version() });
      if (dto.description != null) found.description = dto.description;
      return json({ updatedAt: found.updatedAt });
    }
    // One event, as the details panel and the editor read it.
    return json({ id: found.id, title: found.title, start: found.start, end: found.end, allDay: found.allDay, category: found.category, location: found.location, description: found.description, rawDescription: found.description, recurrenceRule: found.recurrenceRule, recurrenceUntilUtc: found.recurrenceUntilUtc, updatedAt: found.updatedAt });
  });
  return calls;
}

/** Opens the Calendar as it is on Monday 28 December 2026, 10:30 IST. */
async function openCalendar(page, events, options) {
  const calls = await calendarApi(page, events, options);
  await page.clock.setFixedTime(new Date(ist('2026-12-28T10:30:00')));
  await page.goto(`/calendar-test${options?.query || ''}`);
  await page.locator('#calendar .fc-view').waitFor();
  return calls;
}

module.exports = { buildCalendarPage, calendarApi, openCalendar, event, ist, guid };
