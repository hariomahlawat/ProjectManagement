const { test } = require('node:test');
const assert = require('node:assert/strict');
const { JSDOM } = require('jsdom');
const fs = require('node:fs');
const path = require('node:path');

const source = fs.readFileSync(path.resolve(__dirname, 'account-notices.js'), 'utf8');
const address = 'https://prism.test/Identity/Account/Manage';

function page(answer) {
  const { window } = new JSDOM(`<!DOCTYPE html><body><form method="post" action="${address}?handler=EventNotices" data-event-notices>
    <input type="hidden" name="on" value="false"><button type="submit" role="switch" aria-checked="true"></button></form></body>`,
  { url: address, runScripts: 'outside-only' });
  const state = { sent: [], posted: 0, told: [] };
  window.fetch = async (url, options) => { state.sent.push(options.body.get('on')); return answer; };
  window.HTMLFormElement.prototype.submit = () => { state.posted += 1; };
  window.document.addEventListener('prism:event-notices', (event) => state.told.push(event.detail.on));
  window.eval(source);
  const button = window.document.querySelector('button');
  return { ...state, state, button, click: async () => { button.click(); await new Promise((resolve) => setTimeout(resolve, 0)); } };
}

test('saves in place, off and on again', async () => {
  const p = page({ ok: true, url: address });
  await p.click();
  assert.equal(p.button.getAttribute('aria-checked'), 'false');
  await p.click();
  assert.equal(p.button.getAttribute('aria-checked'), 'true');
  assert.deepEqual(p.state.sent, ['false', 'true']);
  assert.deepEqual(p.state.told, [false, true]);
  assert.equal(p.state.posted, 0);
});

test('a save that cannot be confirmed changes nothing here and posts the form', async () => {
  for (const answer of [{ ok: false, url: address }, { ok: true, url: 'https://prism.test/Identity/Account/Login' }]) {
    const p = page(answer);
    await p.click();
    assert.equal(p.button.getAttribute('aria-checked'), 'true');
    assert.equal(p.state.posted, 1);
  }
});
