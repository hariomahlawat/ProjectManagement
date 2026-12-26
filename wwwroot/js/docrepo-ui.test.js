'use strict';

// The library page on wide screens: a document opens beside the list, the filters give way to it and
// come back, and nothing holds an empty place. Layout itself is checked in
// tests/browser/library.wide.spec.js.

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const script = fs.readFileSync(path.join(__dirname, 'docrepo-ui.js'), 'utf8');
const region = `
  <div class="library-browsing" id="libraryBrowse">
    <details class="library-side" id="libraryFilters" open data-library-filterbox>
      <summary>Filters</summary>
      <button type="button" data-library-filters-close>x</button>
      <a href="/lib?officeCategoryId=1" data-library-link>Main Office</a>
    </details>
    <div class="library-main">
      <button type="button" data-library-filters-toggle aria-expanded="false">Filters</button>
      <ol data-library-items>
        <li data-library-item data-doc-id="a" data-href="/read/a"><a href="/read/a" data-library-open>A</a></li>
        <li data-library-item data-doc-id="b" data-href="/read/b"><a href="/read/b" data-library-open>B</a></li>
      </ol>
    </div>
  </div>`;

const settle = () => new Promise(resolve => setTimeout(resolve, 20));

async function open(t, { width = 1920, url = 'https://prism.test/lib', preview = true } = {}) {
  const dom = new JSDOM(`<div data-library data-preview-url="/preview">
    <div class="library-body"><div id="libraryResults">${region}</div><aside id="libraryPane" hidden></aside></div></div>`,
  { url, runScripts: 'outside-only' });
  t.after(() => dom.window.close());
  const { window } = dom;
  const listeners = [];
  let previewHeld = null;
  window.matchMedia = query => {
    const min = /min-width: ([\d.]+)px/.exec(query);
    const max = /max-width: ([\d.]+)px/.exec(query);
    return { matches: (!min || width >= Number(min[1])) && (!max || width <= Number(max[1])), addEventListener(type, listener) { if (min?.[1] === '1600') listeners.push(listener); } };
  };
  window.CSS = { escape: String };
  window.scrollBy = () => {};
  window.Element.prototype.scrollIntoView = () => {};
  window.fetch = async target => {
    const isPreview = String(target).includes('/preview');
    if (isPreview) await previewHeld;
    return {
      ok: isPreview ? preview : true,
      status: 200,
      redirected: false,
      text: async () => isPreview
        ? '<h2 class="library-preview__title" tabindex="-1">Doc</h2><button type="button" data-library-pane-close>x</button>'
        : region
    };
  };
  window.eval(script);
  await settle();
  const $ = selector => window.document.querySelector(selector);
  return {
    window, $,
    body: $('.library-body'),
    pane: $('#libraryPane'),
    holdPreview: () => { let release; previewHeld = new Promise(resolve => { release = resolve; }); return release; },
    narrow: () => { width = 1366; listeners.forEach(listener => listener({ matches: false })); },
    click: async selector => { $(selector).click(); await settle(); },
    escape: async () => {
      (window.document.activeElement || window.document.body).dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
      await settle();
    }
  };
}

test('no empty pane before a document is chosen', async t => {
  const page = await open(t);
  assert.equal(page.pane.hidden, true);
  assert.equal(page.body.classList.contains('has-pane'), false);
});

test('a document opens beside the list, and closing it gives the place back', async t => {
  const page = await open(t);
  await page.click('[data-doc-id="a"] [data-library-open]');
  assert.equal(page.pane.hidden, false);
  assert.equal(page.body.classList.contains('has-pane'), true);
  assert.match(page.window.location.search, /open=a/);

  await page.click('[data-library-pane-close]');
  assert.equal(page.pane.hidden, true);
  assert.equal(page.body.classList.contains('has-pane'), false);
  assert.equal(page.window.location.search, '');
  assert.equal(page.window.document.activeElement, page.$('[data-doc-id="a"] [data-library-open]'));
});

test('a shared link with ?open= opens its document', async t => {
  const page = await open(t, { url: 'https://prism.test/lib?open=b' });
  assert.equal(page.pane.hidden, false);
  assert.equal(page.$('[data-doc-id="b"]').classList.contains('is-selected'), true);
});

test('a shared link whose document cannot be opened leaves no empty pane', async t => {
  const page = await open(t, { url: 'https://prism.test/lib?open=gone', preview: false });
  assert.equal(page.pane.hidden, true);
  assert.equal(page.window.location.search, '');
});

test('Filters opens over the list, stays through a filter, and Escape closes it before the document', async t => {
  const page = await open(t);
  await page.click('[data-doc-id="a"] [data-library-open]');
  await page.click('[data-library-filters-toggle]');
  assert.equal(page.body.classList.contains('is-filters-open'), true);
  assert.equal(page.$('[data-library-filters-toggle]').getAttribute('aria-expanded'), 'true');
  assert.equal(page.window.document.activeElement, page.$('[data-library-filters-close]'));

  await page.click('.library-side a');
  assert.match(page.window.location.search, /officeCategoryId=1/);
  assert.equal(page.body.classList.contains('is-filters-open'), true);
  assert.equal(page.$('[data-library-filters-toggle]').getAttribute('aria-expanded'), 'true');

  await page.escape();
  assert.equal(page.body.classList.contains('is-filters-open'), false);
  assert.equal(page.pane.hidden, false);
  await page.escape();
  assert.equal(page.pane.hidden, true);
});

test('choosing another document closes the filters over the list', async t => {
  const page = await open(t);
  await page.click('[data-doc-id="a"] [data-library-open]');
  await page.click('[data-library-filters-toggle]');
  await page.click('[data-doc-id="b"] [data-library-open]');
  assert.equal(page.body.classList.contains('is-filters-open'), false);
  assert.match(page.window.location.search, /open=b/);
});

test('a document that is on a shelf and in the list returns to the copy that was used', async t => {
  const page = await open(t);
  const shelf = page.window.document.createElement('ul');
  shelf.innerHTML = '<li data-library-item data-doc-id="a" data-href="/read/a"><a href="/read/a" data-library-open>A</a></li>';
  page.$('#libraryBrowse').prepend(shelf);
  await page.click('.library-main [data-doc-id="a"] [data-library-open]');
  await page.click('[data-library-pane-close]');
  assert.equal(page.window.document.activeElement, page.$('.library-main [data-doc-id="a"] [data-library-open]'));
});

test('narrowing the window while a document is loading cancels it', async t => {
  const page = await open(t);
  const release = page.holdPreview();
  await page.click('[data-doc-id="a"] [data-library-open]');
  assert.equal(page.pane.hidden, true);
  page.narrow();
  release();
  await settle();
  assert.equal(page.pane.hidden, true);
  assert.equal(page.body.classList.contains('has-pane'), false);
  assert.equal(page.window.location.search, '');
});
