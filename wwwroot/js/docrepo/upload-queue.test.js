'use strict';

// Add PDFs, one at a time: the script run against the real page markup, with the viewer module,
// the duplicate check and the upload answered here.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const root = path.resolve(__dirname, '..', '..', '..');
const page = fs.readFileSync(path.join(root, 'Areas/DocumentRepository/Pages/Documents/Upload.cshtml'), 'utf8').replace(/\r\n/g, '\n');
// A classic script cannot import() inside jsdom, so the viewer module comes from window.testViewer.
const script = fs.readFileSync(path.join(__dirname, 'upload-queue.js'), 'utf8')
  .replaceAll('await import(app.dataset.viewerModule)', 'await window.testViewer');

function markup() {
  return page
    .slice(page.indexOf('<div class="library library--form"'))
    .replace('@Html.AntiForgeryToken()', '<input type="hidden" name="__RequestVerificationToken" value="token">')
    .replace(/data-keep-form="@\([^"]*"[^"]*"[^"]*"[^"]*"\)"/, 'data-keep-form="false"')
    .replace(/data-json-url="@Url\.Page\([^)]*\)"/, 'data-json-url="/json"')
    .replace(/data-check-url="@Url\.Page\([^)]*\)"/g, 'data-check-url="/check"')
    .replace(/data-max-size="@Model\.MaxFileSizeBytes"/g, 'data-max-size="1000"')
    .replace(/^\s*@if \([^)]*\)\n\s*\{\n/gm, '')
    .replace(/^\s*\}\n/gm, '')
    .replace(/(<option value="">Choose an? (type|office)<\/option>)/g, '$1<option value="7">First $2</option>');
}

// Longer than the pause before a PDF is read while stepping quickly through the list.
const settle = () => new Promise(resolve => setTimeout(resolve, 220));

function open({ facts = {}, duplicates = [], wide = true, answers = [] } = {}) {
  const dom = new JSDOM(`<!doctype html><body>${markup()}</body>`, { url: 'https://prism.test/upload', runScripts: 'outside-only', pretendToBeVisual: true });
  const { window } = dom;
  const seen = { read: [], mounted: [], destroyed: 0, sent: [], notes: [] };
  window.matchMedia = () => ({ matches: wide, addEventListener() {} });
  window.PrismToast = { show: note => seen.notes.push(note.text) };
  window.File.prototype.arrayBuffer = async function () { seen.read.push(this.name); return new TextEncoder().encode(this.name).buffer; };
  Object.defineProperty(window, 'crypto', { value: { subtle: { digest: async (_, bytes) => bytes } } });
  const hex = name => Buffer.from(name).toString('hex');
  window.fetch = async url => ({ ok: true, json: async () => duplicates.map(hex).includes(new URL(url).searchParams.get('sha256')) ? { duplicate: true, subject: 'Stored copy', url: '/doc/1' } : {} });
  window.testViewer = Promise.resolve({
    readPdfFacts: async (_, bytes) => ({ pages: 2, cover: window.document.createElement('canvas'), ...(facts[Buffer.from(bytes).toString()] || {}) }),
    mountViewer: async (host, options) => {
      seen.mounted.push({ name: Buffer.from(options.data).toString(), options });
      return { destroy: () => { seen.destroyed++; } };
    }
  });
  window.XMLHttpRequest = class {
    constructor() { this.upload = { addEventListener() {} }; this.on = {}; }
    addEventListener(type, handler) { this.on[type] = handler; }
    open() {} setRequestHeader() {}
    send(data) {
      seen.sent.push(Object.fromEntries([...data.entries()].filter(([key]) => key !== 'Input.File')));
      const answer = answers.shift() || { ok: true, url: '/doc/9' };
      if (answer.throttled) this.responseURL = 'https://prism.test/upload?throttled=true';
      this.status = answer.ok ? 200 : 422;
      this.responseText = JSON.stringify(answer);
      setTimeout(() => this.on.load(), 0);
    }
  };
  window.eval(script);
  const $ = selector => window.document.querySelector(selector);
  return {
    window, seen, $,
    async choose(...names) {
      const files = names.map(entry => {
        const { name, size = 1 } = typeof entry === 'string' ? { name: entry } : entry;
        return new window.File(['x'.repeat(size)], name, { type: name.endsWith('.pdf') ? 'application/pdf' : 'text/plain' });
      });
      Object.defineProperty($('[data-queue-input]'), 'files', { value: files, configurable: true });
      $('[data-queue-input]').dispatchEvent(new window.Event('change'));
      await settle();
    },
    set(element, value) {
      element.value = value;
      element.dispatchEvent(new window.Event('input', { bubbles: true }));
    },
    panel: () => [...window.document.querySelectorAll('[data-queue-details] > *')].filter(item => !item.hidden),
    tabs: () => [...window.document.querySelectorAll('[data-tab]')],
    states: () => [...window.document.querySelectorAll('[data-tab-state]')].map(state => state.textContent.trim())
  };
}

test('one PDF: the preview and its details, without the strip or the shared box', async () => {
  const app = open({ facts: { 'a.pdf': { title: 'Training plan', date: '2026-11-12' } } });
  await app.choose('a.pdf');
  assert.equal(app.$('[data-queue-drop]').hidden, true);
  assert.equal(app.$('[data-queue-add]').hidden, false);
  assert.equal(app.$('[data-queue-pick]').hidden, true);
  assert.equal(app.$('[data-queue-next]').hidden, true);
  assert.equal(app.panel().length, 1);
  assert.equal(app.panel()[0].querySelector('[data-field="Subject"]').value, 'Training plan');
  assert.equal(app.panel()[0].querySelector('[data-field="DocumentDate"]').value, '2026-11-12');
  assert.deepEqual(app.seen.mounted.map(entry => entry.name), ['a.pdf']);
});

test('the preview gets the chosen file itself, and nothing about it is remembered', async () => {
  const app = open();
  await app.choose('a.pdf');
  const { options } = app.seen.mounted[0];
  assert.ok(options.data);
  assert.equal(options.url, undefined);
  assert.equal(options.documentId, undefined);
  const viewer = fs.readFileSync(path.join(__dirname, 'viewer.mjs'), 'utf8');
  assert.match(viewer, /if \(documentId\) writeStore\(memoryKey/);
  assert.match(page, /pdf_viewer\.css/, 'without it pages are drawn at the wrong size');
  assert.match(viewer, /const remembered = documentId \?/);
});

test('several PDFs: Next and the strip switch both the PDF and its details, one viewer at a time', async () => {
  const app = open();
  await app.choose('a.pdf', 'b.pdf', 'c.pdf');
  assert.equal(app.$('[data-queue-pick]').hidden, false);
  app.$('[data-queue-next]').click();
  await settle();
  assert.equal(app.panel()[0].querySelector('[data-item-name]').textContent, 'b.pdf');
  app.tabs()[2].click();
  await settle();
  assert.equal(app.panel().length, 1);
  assert.equal(app.tabs()[2].getAttribute('aria-current'), 'true');
  assert.equal(app.$('[data-queue-next]').disabled, true);
  assert.deepEqual(app.seen.mounted.map(entry => entry.name), ['a.pdf', 'b.pdf', 'c.pdf']);
  assert.equal(app.seen.destroyed, 2);
  assert.equal(app.window.document.querySelectorAll('.library-queue__viewer').length, 1);
});

test('switching while a PDF is still opening keeps only the last one', async () => {
  const app = open();
  await app.choose('a.pdf', 'b.pdf');
  app.tabs()[1].click();
  app.tabs()[0].click();
  await settle();
  assert.equal(app.window.document.querySelectorAll('.library-queue__viewer').length, 1);
  assert.equal(app.seen.mounted.at(-1).name, 'a.pdf');
  assert.equal(app.seen.mounted.length - app.seen.destroyed, 1);
});

test('details set for every PDF fill those not changed by hand', async () => {
  const app = open();
  await app.choose('a.pdf', 'b.pdf');
  assert.deepEqual(app.states(), ['Needs details', 'Needs details']);
  app.set(app.panel()[0].querySelector('[data-field="ReceivedFrom"]'), 'Mine');
  app.set(app.$('[data-shared="DocumentCategoryId"]'), '7');
  app.set(app.$('[data-shared="OfficeCategoryId"]'), '7');
  app.set(app.$('[data-shared="ReceivedFrom"]'), 'Shared');
  assert.deepEqual(app.states(), ['Ready', 'Ready']);
  assert.equal(app.$('[data-queue-shared-text]').textContent, 'First type · First office · from Shared');
  assert.equal(app.panel()[0].querySelector('[data-field="ReceivedFrom"]').value, 'Mine');
});

test('a duplicate says so, and is never sent', async () => {
  const app = open({ duplicates: ['b.pdf'] });
  await app.choose('a.pdf', 'b.pdf');
  assert.equal(app.states()[1], 'Already in the library');
  app.set(app.$('[data-shared="DocumentCategoryId"]'), '7');
  app.set(app.$('[data-shared="OfficeCategoryId"]'), '7');
  app.$('[data-queue-upload]').click();
  await settle();
  assert.equal(app.seen.sent.length, 1);
  assert.equal(app.seen.sent[0]['Input.Subject'], 'A');
  assert.deepEqual(app.states(), ['Added', 'Already in the library']);
  assert.equal(app.$('[data-queue-done]').hidden, false);
});

test('adding with details missing opens the first PDF that needs them, at the field', async () => {
  const app = open({ facts: { 'b.pdf': { scanned: true } } });
  await app.choose('a.pdf', 'b.pdf');
  app.set(app.$('[data-shared="DocumentCategoryId"]'), '7');
  app.set(app.$('[data-shared="OfficeCategoryId"]'), '7');
  app.tabs()[1].click();
  assert.equal(app.panel()[0].querySelector('[data-item-scan]').hidden, false);
  app.set(app.panel()[0].querySelector('[data-field="Subject"]'), '');
  app.tabs()[0].click();
  app.$('[data-queue-upload]').click();
  await settle();
  assert.equal(app.seen.sent.length, 0);
  assert.equal(app.tabs()[1].getAttribute('aria-current'), 'true');
  assert.equal(app.window.document.activeElement.dataset.field, 'Subject');
});

test('a PDF the server refuses comes back on screen with its reason', async () => {
  const app = open({ answers: [{ ok: true, url: '/doc/1' }, { ok: false, errors: { Tags: ['Too many tags.'] } }] });
  await app.choose('a.pdf', 'b.pdf');
  app.set(app.$('[data-shared="DocumentCategoryId"]'), '7');
  app.set(app.$('[data-shared="OfficeCategoryId"]'), '7');
  app.$('[data-queue-upload]').click();
  await settle();
  assert.deepEqual(app.states(), ['Added', 'Not added: see why']);
  assert.equal(app.panel()[0].querySelector('[data-error="Tags"]').textContent, 'Too many tags.');
  assert.equal(app.$('[data-queue-upload]').disabled, false);
});

test('a PDF over the size limit is refused without being read', async () => {
  const app = open();
  await app.choose({ name: 'huge.pdf', size: 2000 });
  assert.deepEqual(app.seen.read, []);
  assert.equal(app.seen.mounted.length, 0);
  assert.match(app.$('[data-viewer-status]').textContent, /over the size limit/);
});

test('stepping quickly through the list opens only the PDF it stops at', async () => {
  const app = open();
  await app.choose('a.pdf', 'b.pdf', 'c.pdf', 'd.pdf', 'e.pdf');
  for (let i = 0; i < 4; i++) app.$('[data-queue-next]').click();
  await settle();
  assert.ok(app.seen.mounted.length <= 3, app.seen.mounted.map(entry => entry.name).join());
  assert.equal(app.seen.mounted.at(-1).name, 'e.pdf');
});

test('a throttled upload says so in the bar and the strip, whichever PDF is on screen', async () => {
  const app = open({ answers: [{ throttled: true }] });
  await app.choose('a.pdf', 'b.pdf');
  app.set(app.$('[data-shared="DocumentCategoryId"]'), '7');
  app.set(app.$('[data-shared="OfficeCategoryId"]'), '7');
  app.tabs()[1].click();
  app.$('[data-queue-upload]').click();
  await settle();
  assert.equal(app.states()[0], 'Waiting to send');
  assert.match(app.$('[data-queue-total]').textContent, /Too many uploads/);
  assert.match(app.$('[data-queue-progress]').textContent, /^\d+s$/);
  assert.equal(app.$('[data-queue-total]').contains(app.$('[data-queue-progress]')), false);
  app.window.close();
});

test('the scan note goes once a title is typed', async () => {
  const app = open({ facts: { 'a.pdf': { scanned: true } } });
  await app.choose('a.pdf');
  const note = app.panel()[0].querySelector('[data-item-scan]');
  assert.equal(note.hidden, false);
  app.set(app.panel()[0].querySelector('[data-field="Subject"]'), 'Typed');
  assert.equal(note.hidden, true);
});

test('focus moves to the PDF when the first ones are chosen', async () => {
  const app = open();
  await app.choose('a.pdf');
  assert.equal(app.window.document.activeElement.textContent, 'a.pdf');
});

test('the viewer ends its worker when a PDF cannot be opened', () => {
  const viewer = fs.readFileSync(path.join(__dirname, 'viewer.mjs'), 'utf8');
  assert.match(viewer, /lifetime\.abort\(\);\s*loading\.destroy\(\);\s*throw error;/);
});

test('removing the last PDF brings the drop area back', async () => {
  const app = open();
  await app.choose('a.pdf', 'notes.txt');
  assert.equal(app.states()[1], 'Not a PDF');
  app.panel()[0].querySelector('[data-item-remove]').click();
  assert.equal(app.panel()[0].querySelector('[data-item-name]').textContent, 'notes.txt');
  assert.equal(app.$('[data-queue-pick]').hidden, true);
  app.panel()[0].querySelector('[data-item-remove]').click();
  assert.equal(app.$('[data-queue-workspace]').hidden, true);
  assert.equal(app.$('[data-queue-drop]').hidden, false);
  assert.equal(app.$('[data-queue-preview]').children.length, 0);
});

test('on a narrow window the PDF opens only when asked for', async () => {
  const app = open({ wide: false });
  await app.choose('a.pdf');
  assert.equal(app.seen.mounted.length, 0);
  app.$('[data-queue-show]').click();
  await settle();
  assert.equal(app.seen.mounted.length, 1);
  assert.equal(app.$('[data-queue-show]').getAttribute('aria-expanded'), 'true');
  app.$('[data-queue-show]').click();
  assert.equal(app.seen.destroyed, 1);
});
