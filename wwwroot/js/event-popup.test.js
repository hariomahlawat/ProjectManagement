const { test } = require('node:test');
const assert = require('node:assert/strict');
const { JSDOM } = require('jsdom');
const fs = require('node:fs');
const path = require('node:path');

const read = (name) => fs.readFileSync(path.resolve(__dirname, name), 'utf8');
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

async function page({ permission = 'default', answer = 'granted', stored = null, refuses = false, supported = true, bell = [], popped = null, noticesOn = true, bellSays = true } = {}) {
  const dom = new JSDOM(`<!DOCTYPE html><body>
    <div data-notification-bell data-event-notices-on="${bellSays}"><script type="application/json" data-notification-bootstrap>${JSON.stringify(bell)}</script></div>
    <div data-event-popup-row data-event-notices-on="${noticesOn}" hidden><p data-event-popup-help>The usual words.</p>
      <button type="button" role="switch" aria-checked="false"></button></div></body>`,
  { url: 'https://prism.test/', runScripts: 'outside-only' });
  const { window } = dom;
  const shown = [];
  if (supported) {
    window.Notification = class {
      constructor(title, options) {
        if (refuses) throw new TypeError('Illegal constructor');
        shown.push({ title, ...options, note: this });
        this.close = () => {};
      }
      static requestPermission() { window.Notification.permission = answer; return Promise.resolve(answer); }
    };
    window.Notification.permission = permission;
  }
  if (popped) window.localStorage.setItem('prism.calendar.popped', popped);
  const opened = [];
  window.open = (...args) => { opened.push(args); return {}; };
  if (stored) window.localStorage.setItem('prism.calendar.popup', stored);
  window.eval(read('event-popup.js'));
  await tick(); // the page finishes loading
  const $ = (selector) => window.document.querySelector(selector);
  return {
    window, shown, opened,
    row: $('[data-event-popup-row]'), help: $('[data-event-popup-help]'), button: $('[role="switch"]'),
    checked: () => $('[role="switch"]').getAttribute('aria-checked'),
    arrive: (detail) => window.document.dispatchEvent(new window.CustomEvent('prism:notification', { detail }))
  };
}

const morning = {
  id: 7, module: 'Calendar', eventType: 'EventsComing', route: '/Calendar?date=2026-12-29',
  title: 'Tomorrow, Tue 29 Dec: 2 events', summary: '14:00 Secret visit; 17:00 Rehearsal'
};

test('off until switched on; switching on asks the browser and shows a sample', async () => {
  const p = await page();
  assert.equal(p.row.hidden, false);
  assert.equal(p.checked(), 'false');
  p.arrive(morning);
  assert.equal(p.shown.length, 0);

  p.button.click();
  await tick();
  assert.equal(p.checked(), 'true');
  assert.equal(p.shown.length, 1);

  p.button.click();
  await tick();
  assert.equal(p.checked(), 'false');
  p.arrive(morning);
  assert.equal(p.shown.length, 1);
});

test('the pop-up counts events and never names them', async () => {
  const p = await page({ permission: 'granted', stored: 'on' });
  p.arrive(morning);
  p.arrive({ id: 8, module: 'Calendar', eventType: 'EventMoved', title: 'Moved: Secret visit', summary: 'Now Tue' });
  p.arrive({ id: 9, module: 'Calendar', eventType: 'EventCancelled', title: 'Cancelled: Secret visit' });
  p.arrive({ id: 10, module: 'Calendar', eventType: 'EventAdded', title: 'New: Secret visit' });
  assert.deepEqual(p.shown.map((note) => note.body),
    ['Tomorrow, Tue 29 Dec: 2 events', 'An event has moved', 'An event is cancelled', 'A new event at short notice']);
  assert.ok(!JSON.stringify(p.shown.map(({ title, body }) => ({ title, body }))).includes('Secret'));
  assert.equal(p.shown[0].tag, 'prism-calendar-7');
});

test('a click opens a new tab and leaves this page alone', async () => {
  const p = await page({ permission: 'granted', stored: 'on' });
  p.arrive(morning);
  p.shown[0].note.onclick();
  assert.deepEqual(p.opened, [['/Calendar?date=2026-12-29', '_blank']]);
  assert.equal(p.window.location.pathname, '/');
});

test('opening PRISM later in the day shows the morning once, unless it was seen', async () => {
  const on = { permission: 'granted', stored: 'on' };
  const waiting = { ...morning, createdUtc: new Date(Date.now() - 3600e3).toISOString(), seenUtc: null, readUtc: null };
  const late = await page({ ...on, bell: [{ id: 9, module: 'Projects' }, waiting] });
  assert.equal(late.shown.length, 1);
  // However many came after it, it is remembered; what is too old to pop up again is dropped.
  for (let id = 100; id < 130; id += 1) late.arrive({ ...morning, id, eventType: 'EventMoved' });
  const popped = late.window.localStorage.getItem('prism.calendar.popped');
  assert.equal(Object.keys(JSON.parse(popped)).length, 31);
  assert.equal((await page({ ...on, bell: [waiting], popped })).shown.length, 0);
  const old = await page({ ...on, bell: [waiting], popped: JSON.stringify({ 3: Date.now() - 24 * 3600e3 }) });
  assert.deepEqual(Object.keys(JSON.parse(old.window.localStorage.getItem('prism.calendar.popped'))), ['7']);

  for (const quiet of [
    { ...on, bell: [waiting], bellSays: false },
    { ...on, bell: [{ ...waiting, seenUtc: waiting.createdUtc }] },
    { ...on, bell: [{ ...waiting, createdUtc: new Date(Date.now() - 24 * 3600e3).toISOString() }] },
    { ...on, bell: [{ ...waiting, eventType: 'EventMoved' }] },
    { permission: 'granted', bell: [waiting] }
  ]) assert.equal((await page(quiet)).shown.length, 0);
});

test('while the live connection is down, a notice found by reading the list again pops up once', async () => {
  const at = new Date().toISOString();
  const old = { id: 5, module: 'Calendar', eventType: 'EventMoved', title: 'x', createdUtc: at };
  const p = await page({ permission: 'granted', stored: 'on', bell: [old] });
  const list = (...items) => p.window.document.dispatchEvent(new p.window.CustomEvent('prism:notifications', { detail: items }));
  const moved = { ...old, id: 9 };
  const cancelled = { ...old, id: 8, eventType: 'EventCancelled' };
  list(moved, cancelled, { ...old, id: 7, seenUtc: at }, old);
  assert.deepEqual(p.shown.map((note) => note.body), ['An event is cancelled', 'An event has moved']);
  list(moved, cancelled, old);
  p.arrive(moved); // and by the live connection, once it is back
  assert.equal(p.shown.length, 2);
  // One missed while the connection was down is found, though a newer one came by it first.
  p.arrive({ id: 12, module: 'Projects', eventType: 'x', title: 'x' });
  list({ ...old, id: 11 }, moved);
  assert.equal(p.shown.length, 3);
});

test('it cannot be switched on while Event notices is off', async () => {
  const p = await page({ permission: 'granted', stored: 'on', noticesOn: false });
  assert.equal(p.button.disabled, true);
  assert.equal(p.checked(), 'false');
  assert.equal(p.help.textContent, 'Turn on Event notices first.');
  p.window.document.dispatchEvent(new p.window.CustomEvent('prism:event-notices', { detail: { on: true } }));
  assert.equal(p.button.disabled, false);
  assert.equal(p.checked(), 'true');
  assert.equal(p.help.textContent, 'The usual words.');
});

test('only Calendar notices of a known kind pop up', async () => {
  const p = await page({ permission: 'granted', stored: 'on' });
  p.arrive({ id: 1, module: 'Projects', eventType: 'EventMoved', title: 'x' });
  p.arrive({ id: 2, module: 'Calendar', eventType: 'SomethingNew', title: 'Secret visit' });
  assert.equal(p.shown.length, 0);
});

test('a browser that blocks, or cannot show one, says so and stays off', async () => {
  const blocked = await page({ answer: 'denied' });
  blocked.button.click();
  await tick();
  assert.equal(blocked.checked(), 'false');
  assert.match(blocked.help.textContent, /Blocked by this browser/);

  const cannot = await page({ refuses: true });
  cannot.button.click();
  await tick();
  assert.equal(cannot.checked(), 'false');
  assert.match(cannot.help.textContent, /cannot show pop-ups/);
});

test('the question closed without an answer decides nothing', async () => {
  const p = await page({ answer: 'default' });
  p.button.click();
  await tick();
  assert.equal(p.checked(), 'false');
  assert.equal(p.help.textContent, 'The usual words.');
});

test('without browser notifications the row stays hidden', async () => {
  assert.equal((await page({ supported: false })).row.hidden, true);
});

test('the bell passes on a notice that arrives, and only that', () => {
  const source = read('notifications.js');
  const handler = source.slice(source.indexOf('handleNewNotification(raw) {'), source.indexOf('handleNotificationList(raw) {'));
  assert.match(handler, /'prism:notification'/);
  assert.equal(source.split("'prism:notification'").length, 2);
  const refresh = source.slice(source.indexOf('class NotificationBellView'), source.indexOf('async markAllRead() {', source.indexOf('class NotificationBellView')));
  assert.match(refresh, /'prism:notifications', \{ detail: page\.items \}/);
});
