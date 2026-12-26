const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { JSDOM } = require('jsdom');

// search.js boots against the global document when it is imported, and imports the shared
// combobox by a relative path. Load copies with .mjs extensions, in the same folder layout,
// after pointing the globals at a page built for each test.
const markup = `
  <header id="siteHeader"><a href="/">PRISM</a></header>
  <div data-search-page>
    <nav class="pm-gs-tabs" data-search-tabs><a href="?q=x" aria-current="page">All</a></nav>
    <section class="pm-gs-toolbar">
      <details class="pm-gs-filter" data-search-filter data-facets-loaded="true">
        <summary id="filtersToggle">Filters</summary>
        <div class="pm-gs-filter__backdrop" data-filter-dismiss></div>
        <form class="pm-gs-filter__panel" data-search-filter-form>
          <button type="button" data-filter-dismiss>Close</button>
          <p data-filter-pending></p>
          <button type="submit">Apply</button>
        </form>
      </details>
    </section>
    <section data-search-results>
      <article data-search-hit><h2><a href="/a" data-search-result data-search-rank="1">A</a></h2></article>
    </section>
    <nav data-search-pagination>
      <a id="more" href="/Common/Search?q=x&amp;Cursor=abc" data-search-load-more>Show more results <i class="bi bi-arrow-down"></i></a>
    </nav>
  </div>
  <footer id="siteFooter">Footer</footer>`;

let loaded = 0;
async function loadPage({ narrow = false, wide = false, inside = '', facetsToLoad = false, column = null, state = null, url = 'https://prism.local/Common/Search?q=x', combobox = null } = {}) {
  let page = markup.replace('<div data-search-page>', `<div data-search-page>${inside}`);
  if (facetsToLoad) {
    page = page.replace('data-facets-loaded="true"', wide ? '' : 'open')
      .replace('<p data-filter-pending>', '<div data-search-dynamic-facets></div><p data-filter-pending>');
  }
  const dom = new JSDOM(`<!doctype html><html><body>${page}</body></html>`, {
    url,
    pretendToBeVisual: true,
  });
  const { window } = dom;
  if (state) window.history.replaceState(state, '');
  const scrolled = [];
  window.scrollTo = ({ top }) => scrolled.push(top);
  if (column) window.localStorage.setItem('prism.search.filters', column);
  const createMedia = (matches) => ({
    matches,
    listeners: [],
    addEventListener(type, listener) { if (type === 'change') this.listeners.push(listener); },
    removeEventListener() {},
    set(value) { this.matches = value; this.listeners.forEach((listener) => listener({ matches: value })); },
  });
  const media = createMedia(narrow);
  const wideMedia = createMedia(wide);
  window.matchMedia = (query) => (query.includes('min-width') ? wideMedia : media);
  for (const name of ['window', 'document', 'Element', 'HTMLElement', 'HTMLAnchorElement', 'HTMLButtonElement', 'HTMLImageElement', 'HTMLInputElement', 'HTMLDetailsElement', 'HTMLFormElement', 'DOMParser', 'FormData', 'Event', 'MouseEvent', 'KeyboardEvent', 'Node', 'location', 'localStorage', 'navigator']) {
    Object.defineProperty(globalThis, name, { configurable: true, writable: true, value: window[name] });
  }

  const root = fs.mkdtempSync(path.join(os.tmpdir(), `prism-search-page-${process.pid}-${loaded++}-`));
  fs.mkdirSync(path.join(root, 'pages'));
  fs.mkdirSync(path.join(root, 'navigation'));
  const comboboxFile = path.join(root, 'navigation', 'search-combobox.mjs');
  if (combobox) fs.writeFileSync(comboboxFile, combobox);
  else fs.copyFileSync(path.join(__dirname, '..', 'navigation', 'search-combobox.js'), comboboxFile);
  const source = fs.readFileSync(path.join(__dirname, 'search.js'), 'utf8')
    .replace("'../navigation/search-combobox.js'", "'../navigation/search-combobox.mjs'");
  fs.writeFileSync(path.join(root, 'pages', 'search.mjs'), source);
  const module = await import(pathToFileURL(path.join(root, 'pages', 'search.mjs')).href);
  return { window, document: window.document, module, media, wideMedia, scrolled };
}

test('a second tap on Show more while it loads does not follow the link', async () => {
  const { window, document } = await loadPage();
  const more = document.getElementById('more');
  more.setAttribute('aria-disabled', 'true');

  const click = new window.MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });
  more.dispatchEvent(click);

  assert.equal(click.defaultPrevented, true);
});

const nextPage = (rank, more = true) => `<section data-search-results><article data-search-hit><h2><a href="/r${rank}" data-search-result data-search-rank="${rank}">R${rank}</a></h2></article></section>
  ${more ? `<nav data-search-pagination><a href="/Common/Search?q=x&amp;Cursor=c${rank}" data-search-load-more>Show more</a></nav>` : ''}`;
const settle = () => new Promise((resolve) => setTimeout(resolve, 30));

test('coming back from a result loads the added pages again and returns to the same place', async () => {
  const pages = [nextPage(2), nextPage(3, false)];
  const asked = [];
  globalThis.fetch = async (url) => { asked.push(String(url)); return { ok: true, status: 200, text: async () => pages[asked.length - 1] }; };
  const first = await loadPage();
  first.document.getElementById('more').click();
  await settle();
  first.document.getElementById('more').click();
  await settle();
  assert.equal(first.window.history.state.prismSearch.pages, 2);
  first.window.scrollY = 900;
  first.window.dispatchEvent(new first.window.Event('pagehide'));
  const state = first.window.history.state;
  assert.equal(state.prismSearch.y, 900);

  asked.length = 0;
  const back = await loadPage({ state });
  await settle();
  assert.equal(asked.length, 2);
  assert.equal(back.document.querySelectorAll('[data-search-hit]').length, 3);
  assert.equal(back.document.querySelector('[data-search-pagination]'), null);
  assert.deepEqual(back.scrolled, [900]);
});

test('photos continue in place when an earlier one was removed, without showing one twice', async () => {
  const photo = (key, rank) => `<div data-search-hit><a href="/p${key}" data-search-result data-search-entity-type="Photo" data-search-entity-key="asset-${key}" data-search-rank="${rank}">P</a></div>`;
  globalThis.fetch = async () => ({ ok: true, status: 200, text: async () => `<section data-search-results>${photo(1, 1)}${photo(3, 2)}</section>` });
  const { document } = await loadPage();
  document.querySelector('[data-search-results]').innerHTML = photo(1, 1) + photo(2, 2);
  document.getElementById('more').click();
  await settle();
  const keys = Array.from(document.querySelectorAll('[data-search-entity-key]'), (link) => link.dataset.searchEntityKey);
  assert.deepEqual(keys, ['asset-1', 'asset-2', 'asset-3']);
});

test('a list that changed meanwhile stays at its first results, without leaving the page', async () => {
  globalThis.fetch = async () => ({ ok: true, status: 200, text: async () => nextPage(1) });
  const { window, document } = await loadPage({ state: { prismSearch: { pages: 2, y: 900 } } });
  await settle();
  assert.equal(document.querySelectorAll('[data-search-hit]').length, 1);
  assert.equal(document.getElementById('more').hasAttribute('aria-disabled'), false);
  assert.equal(window.history.state.prismSearch.pages, 0);
});

test('rotating to a wide screen while the sheet is open gives the page back, and back again', async () => {
  const { window, document, media } = await loadPage({ narrow: true });
  const details = document.querySelector('[data-search-filter]');
  const form = document.querySelector('[data-search-filter-form]');
  details.open = true;
  details.dispatchEvent(new window.Event('toggle'));
  assert.equal(document.getElementById('siteHeader').inert, true);

  media.set(false);

  assert.equal(document.getElementById('siteHeader').inert, false);
  assert.equal(form.hasAttribute('aria-modal'), false);
  assert.equal(document.documentElement.classList.contains('pm-gs-filter-sheet-open'), false);

  media.set(true);

  assert.equal(document.getElementById('siteHeader').inert, true);
  assert.equal(form.getAttribute('aria-modal'), 'true');
});

test('the page outside the filter sheet is everything but the sheet and its backdrop', async () => {
  const { document, module } = await loadPage();
  const form = document.querySelector('[data-search-filter-form]');

  const outside = module.pageOutside(form);

  const ids = outside.map((node) => node.id || node.getAttribute('class') || node.tagName.toLowerCase());
  assert.ok(outside.includes(document.getElementById('siteHeader')));
  assert.ok(outside.includes(document.getElementById('siteFooter')));
  assert.ok(outside.includes(document.getElementById('filtersToggle')));
  assert.ok(outside.includes(document.querySelector('[data-search-results]')));
  assert.ok(!outside.includes(document.querySelector('.pm-gs-filter__backdrop')), ids.join(','));
  assert.ok(!outside.some((node) => node.contains(form)));
});

test('on a phone the filter sheet is a modal dialog, and closing it gives the page back', async () => {
  const { window, document } = await loadPage({ narrow: true });
  const details = document.querySelector('[data-search-filter]');
  const form = document.querySelector('[data-search-filter-form]');

  details.open = true;
  details.dispatchEvent(new window.Event('toggle'));

  assert.equal(form.getAttribute('role'), 'dialog');
  assert.equal(form.getAttribute('aria-modal'), 'true');
  assert.equal(document.getElementById('siteHeader').inert, true);
  assert.equal(document.querySelector('[data-search-results]').inert, true);

  document.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));

  assert.equal(details.open, false);
  assert.equal(document.activeElement, document.getElementById('filtersToggle'), 'focus returns to the Filters button');
  assert.equal(form.hasAttribute('role'), false);
  assert.equal(document.getElementById('siteHeader').inert, false);
  assert.equal(document.querySelector('[data-search-results]').inert, false);
});

test('the page remembers a search only when it ran and found something', async () => {
  const found = await loadPage({ inside: '<form><input data-search-record-recent="true" value="simulator"></form>' });
  assert.deepEqual(JSON.parse(found.window.localStorage.getItem('prism.search.recent')), ['simulator']);

  const empty = await loadPage({ inside: '<form><input data-search-record-recent="false" value="zzqxv"></form>' });
  assert.equal(empty.window.localStorage.getItem('prism.search.recent'), null);
});

test('a project cover that fails to load is removed and the card goes back to text only', async () => {
  const { window, document, module } = await loadPage({
    inside: '<section><article class="pm-gs-hit pm-gs-hit--with-cover" data-search-hit><div>Text</div><a class="pm-gs-hit__cover" href="/p"><img id="cover" src="/missing.webp" alt=""></a></article></section>',
  });
  const img = document.getElementById('cover');

  img.dispatchEvent(new window.Event('error'));

  assert.equal(document.querySelector('.pm-gs-hit__cover'), null);
  assert.equal(document.querySelector('[data-search-hit]').classList.contains('pm-gs-hit--with-cover'), false);
  assert.equal(typeof module.dropCover, 'function');
});

test('a photo that fails to load keeps its name and says the picture is not available', async () => {
  const { window, document } = await loadPage({
    inside: '<div class="pm-gs-photo" data-search-hit><a class="pm-gs-photo__open" href="/x"><img id="photo" src="/missing.webp" alt=""></a><a class="pm-gs-photo__name" href="/p">Kestrel</a></div>',
  });

  document.getElementById('photo').dispatchEvent(new window.Event('error'));

  assert.ok(document.querySelector('.pm-gs-photo__open').classList.contains('is-missing'));
  assert.equal(document.querySelector('.pm-gs-photo img'), null);
  assert.equal(document.querySelector('.pm-gs-photo__name').textContent, 'Kestrel');
});

// What search-combobox.js exported in v1.0.0. Its address carries no version, so after an update a
// browser may still use that file with the new search.js. Add a name only once it has been in a
// release that production has run for some weeks.
const RELEASED_COMBOBOX_EXPORTS = ['SUGGESTION_ENDPOINT', 'RESULTS_PAGE', 'RECENT_KEY', 'RECENT_LIMIT', 'readRecentSearches',
  'rememberSearch', 'clearRecentSearches', 'sameOriginUrl', 'resultsUrl', 'iconFor', 'isApplePlatform', 'shortcutLabel',
  'appendHighlighted', 'createSearchCombobox', 'initSearchShortcuts'];

test('the page works with the search box script of the previous release still in the browser cache', async () => {
  const combobox = RELEASED_COMBOBOX_EXPORTS.map((name) => `export function ${name}() { return []; }`).join('\n');
  const { window, document } = await loadPage({ narrow: true, combobox });
  const details = document.querySelector('[data-search-filter]');
  details.open = true;
  details.dispatchEvent(new window.Event('toggle'));
  details.querySelector('button[data-filter-dismiss]').click();
  assert.equal(details.open, false);
});

test('dates typed the wrong way round are not a change that waits to be applied', async () => {
  const dates = '<input type="date" name="DateFrom" value="2026-01-01"><input type="date" name="DateTo" value="2026-12-31">';
  const url = 'https://prism.local/Common/Search?q=x&DateFrom=2026-12-31&DateTo=2026-01-01';
  const { window, document } = await loadPage({ url });
  const form = document.querySelector('[data-search-filter-form]');
  form.insertAdjacentHTML('afterbegin', dates);
  const details = document.querySelector('[data-search-filter]');
  const from = form.querySelector('[name="DateFrom"]');
  from.dispatchEvent(new window.Event('change', { bubbles: true }));
  assert.equal(details.classList.contains('has-pending'), false);
  from.value = '2026-02-01';
  from.dispatchEvent(new window.Event('change', { bubbles: true }));
  assert.equal(details.classList.contains('has-pending'), true);
});

test('the filters offer to sign in after the sign-in expired', async () => {
  globalThis.fetch = async () => ({ ok: true, status: 200, redirected: true, url: 'https://prism.local/Identity/Account/Login?ReturnUrl=x', json: async () => JSON.parse('<') });
  const { window } = await loadPage({ facetsToLoad: true });
  await new Promise((resolve) => setTimeout(resolve, 20));

  const alert = window.document.querySelector('[data-search-dynamic-facets] [role="alert"]');
  assert.match(alert.textContent, /sign-in has expired/i);
  assert.equal(alert.querySelector('a').href, window.location.href);
});

// -----------------------------------------------------------------------------
// Wide screens: the filters are a column beside the results
// -----------------------------------------------------------------------------

const facetValues = (prefix, count) => Array.from({ length: count }, (_, index) => ({ value: `${prefix}${index + 1}`, count: 1 }));

async function loadWide({ projects = 0, wide = true, column = 'open' } = {}) {
  let requests = 0;
  globalThis.fetch = async () => {
    requests += 1;
    return {
      ok: true, status: 200, redirected: false, url: 'https://prism.local/Common/Search?q=x&handler=Facets',
      json: async () => ({
        ok: true, detailedLoaded: true,
        sources: facetValues('S', 9), projects: facetValues('P', projects), statuses: facetValues('T', 7), fileTypes: [], stages: facetValues('G', 2),
      }),
    };
  };
  const page = await loadPage({ wide, column, facetsToLoad: true });
  await new Promise((resolve) => setTimeout(resolve, 20));
  const details = page.document.querySelector('[data-search-filter]');
  const lists = (name) => Array.from(page.document.querySelectorAll(`input[name="${name}"]`));
  return { ...page, details, lists, requests: () => requests };
}

test('on a wide screen the filters start closed and load nothing; the button opens the column and it is remembered', async () => {
  const { window, document, details, requests } = await loadWide({ column: null });
  const column = () => document.documentElement.classList.contains('pm-gs-filters-open');
  assert.equal(details.open, false);
  assert.equal(column(), false);
  assert.equal(requests(), 0);

  document.getElementById('filtersToggle').click();
  await new Promise((resolve) => setTimeout(resolve, 20));
  assert.equal(details.open, true);
  assert.equal(column(), true);
  assert.equal(requests(), 1);
  assert.equal(window.localStorage.getItem('prism.search.filters'), 'open');
  assert.equal(document.activeElement, document.querySelector('[data-search-filter-form]'));

  document.querySelector('button[data-filter-dismiss]').click();
  assert.equal(details.open, false);
  assert.equal(column(), false);
  assert.equal(window.localStorage.getItem('prism.search.filters'), 'closed');
  assert.equal(document.activeElement, document.getElementById('filtersToggle'));
});

test('a column left open opens again with the next search, and a click elsewhere or Escape leaves it open', async () => {
  const { window, document, details, requests } = await loadWide();
  assert.equal(details.open, true);
  assert.equal(details.classList.contains('is-docked'), true);
  assert.equal(requests(), 1);

  document.getElementById('siteFooter').dispatchEvent(new window.Event('pointerdown', { bubbles: true }));
  document.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
  assert.equal(details.open, true);

  const open = Array.from(document.querySelectorAll('[data-filter-section]')).filter((section) => section.open).map((section) => section.querySelector('input').name);
  assert.deepEqual(open, ['Source', 'Status'], 'Stage waits for a click');
});

test('a long list in the column shows six choices and those chosen, then all of them', async () => {
  const { document, lists } = await loadWide();
  const extra = () => lists('Source').filter((input) => input.closest('label').classList.contains('is-extra')).length;
  assert.equal(extra(), 3);
  assert.equal(lists('Status').some((input) => input.closest('label').classList.contains('is-extra')), false, 'no button to save one line');

  const more = document.querySelector('.pm-gs-filter__list-more');
  assert.equal(more.textContent, 'Show all 9');
  more.click();
  assert.equal(extra(), 0);
  assert.equal(more.getAttribute('aria-expanded'), 'true');
});

test('up to eight projects have no Show all button, so none is left out', async () => {
  const { lists } = await loadWide({ projects: 8 });
  assert.equal(lists('Project').some((input) => input.closest('label').classList.contains('is-collapsed')), false);
});

test('Apply shows in the column only while a choice waits to be applied', async () => {
  const { window, details, lists } = await loadWide();
  assert.equal(details.classList.contains('has-pending'), false);
  const [first] = lists('Source');
  first.checked = true;
  first.dispatchEvent(new window.Event('change', { bubbles: true }));
  assert.equal(details.classList.contains('has-pending'), true);
  first.checked = false;
  first.dispatchEvent(new window.Event('change', { bubbles: true }));
  assert.equal(details.classList.contains('has-pending'), false);
});

test('making the window narrow closes the column and keeps the button; wide again reopens it', async () => {
  const { details, wideMedia } = await loadWide();
  wideMedia.set(false);
  assert.equal(details.classList.contains('is-docked'), false);
  assert.equal(details.open, false);
  wideMedia.set(true);
  assert.equal(details.open, true);
});

test('the pop-up on a narrower screen does not change the remembered choice', async () => {
  const { window, document, details } = await loadWide({ wide: false, column: null });
  details.open = true;
  await new Promise((resolve) => setTimeout(resolve, 20));
  document.querySelector('button[data-filter-dismiss]').click();
  assert.equal(details.open, false);
  assert.equal(window.localStorage.getItem('prism.search.filters'), null);
});

test('the script that runs before the page is drawn uses the same key and class as search.js', () => {
  const early = fs.readFileSync(path.join(__dirname, 'search-filters-early.js'), 'utf8');
  const main = fs.readFileSync(path.join(__dirname, 'search.js'), 'utf8');
  for (const name of ["'prism.search.filters'", "'pm-gs-filters-open'"]) {
    assert.ok(early.includes(name) && main.includes(name), name);
  }
});
