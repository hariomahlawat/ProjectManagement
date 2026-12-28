const { test } = require('node:test');
const assert = require('node:assert/strict');
const { JSDOM } = require('jsdom');
const fs = require('node:fs');
const path = require('node:path');

const read = (name) => fs.readFileSync(path.resolve(__dirname, name), 'utf8');
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

async function page({ permission = 'default', answer = 'granted', stored = null, refuses = false, supported = true } = {}) {
  const dom = new JSDOM(`<!DOCTYPE html><body>
    <div data-event-popup-row hidden><p data-event-popup-help>The usual words.</p>
      <button type="button" role="switch" aria-checked="false"></button></div></body>`,
  { url: 'https://prism.test/', runScripts: 'outside-only' });
  const { window } = dom;
  const shown = [];
  if (supported) {
    window.Notification = class {
      constructor(title, options) {
        if (refuses) throw new TypeError('Illegal constructor');
        shown.push({ title, ...options });
      }
      static requestPermission() { window.Notification.permission = answer; return Promise.resolve(answer); }
    };
    window.Notification.permission = permission;
  }
  if (stored) window.localStorage.setItem('prism.calendar.popup', stored);
  window.eval(read('event-popup.js'));
  await tick(); // the page finishes loading
  const $ = (selector) => window.document.querySelector(selector);
  return {
    window, shown,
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
  assert.ok(!JSON.stringify(p.shown).includes('Secret'));
  assert.equal(p.shown[0].tag, 'prism-calendar-7');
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
});
