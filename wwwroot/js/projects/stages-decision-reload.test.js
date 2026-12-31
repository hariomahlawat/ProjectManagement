const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

// After a stage decision the server draws the page again. Text the HoD has half-written must
// survive that: notes on other requests come back, and an unsaved remark holds the reload.
const source = fs.readFileSync(path.join(__dirname, 'stages.js'), 'utf8')
  .replace('window.location.reload();\n  }\n\n  function queueStageRefresh', 'window.__reloads += 1;\n  }\n\n  function queueStageRefresh')
  .replace('window.location.reload();\r\n  }\r\n\r\n  function queueStageRefresh', 'window.__reloads += 1;\r\n  }\r\n\r\n  function queueStageRefresh');

const request = (id, code) => `<div data-stage-request-item data-request-id="${id}" data-stage-code="${code}" data-stage-label="${code} name">
  <textarea data-stage-decision-note></textarea>
  <button data-stage-decision="Approve">Approve</button><button data-stage-decision="Reject">Reject</button>
  <div class="d-none" data-stage-decision-error></div></div>`;
const inline = (id, code) => `<div class="dropdown"><button></button><ul class="dropdown-menu"><li>
  <button data-stage-decision-inline data-decision="Approve" data-stage="${code}" data-stage-name="${code} name" data-request-id="${id}">Approve</button></li></ul></div>`;

function page(reply, { stored = {} } = {}) {
  const dom = new JSDOM(`<!DOCTYPE html><body>
    <input data-stage-decision-token value="csrf">
    <section data-current-stage-card>${inline(1, 'TEC')}</section>
    <div data-stage-row="TEC">${inline(1, 'TEC')}</div>
    <section data-stage-requests-card><div data-stage-decision-list>${request(1, 'TEC')}${request(2, 'BM')}</div></section>
  </body>`, { url: 'https://prism.test/Projects/Overview/7', runScripts: 'outside-only', pretendToBeVisual: true });
  const w = dom.window;
  const calls = [];
  const toasts = [];
  w.__reloads = 0;
  w.fetch = async (url, options) => { calls.push(JSON.parse(options.body)); return { ok: reply.status === 200, status: reply.status, json: async () => reply.body }; };
  w.bootstrap = { Modal: {}, Toast: {}, Dropdown: { getOrCreateInstance: () => ({ hide() {} }) } };
  w.PrismToast = { show: (options) => toasts.push(options) };
  Object.entries(stored).forEach(([key, value]) => w.sessionStorage.setItem(key, value));
  w.eval(source);
  w.document.dispatchEvent(new w.Event('DOMContentLoaded'));
  return { w, d: w.document, calls, toasts };
}
const settle = () => new Promise((resolve) => setTimeout(resolve, 20));
const ok = { status: 200, body: { ok: true, warnings: [] } };
const flash = (w) => JSON.parse(w.sessionStorage.getItem('prism.stage.flash'));

test('approving from the current stage card reloads once, with the outcome kept for the next page', async () => {
  const { w, d, calls } = page(ok);
  const button = d.querySelector('[data-current-stage-card] [data-stage-decision-inline]');
  button.click();
  await settle();
  assert.deepEqual(calls, [{ requestId: 1, decision: 'Approve', decisionNote: null }]);
  assert.equal(w.__reloads, 1);
  assert.deepEqual(flash(w), { message: 'Approved change for TEC name.', variant: 'success' });

  // The same request cannot be decided again while the page reloads, here or on the row.
  button.click();
  d.querySelector('[data-stage-row] [data-stage-decision-inline]').click();
  await settle();
  assert.equal(calls.length, 1);
});

test('a refused decision from the current stage card says why and can be tried again', async () => {
  const { w, d, toasts } = page({ status: 422, body: { ok: false, error: 'BM needs its completion date first.' } });
  const button = d.querySelector('[data-current-stage-card] [data-stage-decision-inline]');
  button.click();
  await settle();
  assert.equal(w.__reloads, 0);
  assert.match(JSON.stringify(toasts), /BM needs its completion date first\./);
  assert.equal(button.disabled, false);
});

test('a warning from the server is part of the message', async () => {
  const { w, d } = page({ status: 200, body: { ok: true, warnings: ['Dates were inferred.'] } });
  d.querySelector('[data-request-id="1"] [data-stage-decision="Reject"]').click();
  await settle();
  assert.deepEqual(flash(w), { message: 'Rejected change for TEC name. Dates were inferred.', variant: 'warning' });
});

test('a note typed on another request comes back after the reload', async () => {
  const first = page(ok);
  first.d.querySelector('[data-stage-request-item][data-request-id="2"] textarea').value = 'Check the BM figure';
  first.d.querySelector('[data-stage-request-item][data-request-id="1"] textarea').value = 'Fine';
  first.d.querySelector('[data-stage-request-item][data-request-id="1"] [data-stage-decision="Approve"]').click();
  await settle();
  assert.equal(first.calls[0].decisionNote, 'Fine');
  const kept = first.w.sessionStorage.getItem('prism.stage.decisionNotes');
  assert.deepEqual(JSON.parse(kept), { 2: 'Check the BM figure' });

  const next = page(ok, { stored: { 'prism.stage.decisionNotes': kept } });
  assert.equal(next.d.querySelector('[data-stage-request-item][data-request-id="2"] textarea').value, 'Check the BM figure');
  assert.equal(next.w.sessionStorage.getItem('prism.stage.decisionNotes'), null);
});

test('unsaved text elsewhere on the page holds the reload and offers Refresh', async () => {
  const { w, d, toasts } = page(ok);
  w.addEventListener('beforeunload', (event) => event.preventDefault());
  d.querySelector('[data-stage-request-item][data-request-id="1"] [data-stage-decision="Approve"]').click();
  await settle();
  assert.equal(w.__reloads, 0);
  assert.equal(w.sessionStorage.getItem('prism.stage.flash'), null);
  assert.equal(d.querySelector('[data-stage-request-item][data-request-id="1"]'), null);
  assert.ok(d.querySelector('[data-stage-row] [data-stage-decision-inline]').disabled);
  assert.match(toasts[0].text, /^Approved change for TEC name\. Save what you are writing/);
  assert.equal(toasts[0].sticky, true);
  toasts[0].action.run();
  assert.equal(w.__reloads, 1);
});

test('a request someone else has decided also draws the page again', async () => {
  const { w, d } = page({ status: 409, body: {} });
  d.querySelector('[data-current-stage-card] [data-stage-decision-inline]').click();
  await settle();
  assert.equal(w.__reloads, 1);
  assert.deepEqual(flash(w), { message: 'This request has already been decided.', variant: 'warning' });
});

test('a refused decision leaves the page and its buttons as they were', async () => {
  const { w, d } = page({ status: 500, body: {} });
  const button = d.querySelector('[data-current-stage-card] [data-stage-decision-inline]');
  button.click();
  await settle();
  assert.equal(w.__reloads, 0);
  assert.equal(button.disabled, false);
});
