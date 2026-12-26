'use strict';

// The Document Repository's library page on wide screens (docs/ux/document-repository.md): the
// filters can always be reached, an open document has room, and the table keeps its buttons in
// view. The page's own stylesheets lay out a small copy of its markup; no server page is needed.

const path = require('node:path');
const { test, expect } = require('@playwright/test');

const css = file => path.resolve(__dirname, '../../wwwroot/css', file);
const cell = text => `<td>${text}</td>`;
const row = `<tr>${cell('☆')}<td><span class="library-table__titleline"><a class="library-table__title">Manual for procurement of stores and services, volume one</a></span>
  <span class="library-table__sub">Policy · Main Office</span></td>${['SOP / Guidelines', 'Project Office', 'Headquarters, General Staff Branch', '30 Nov 2026', '15 MB'].map(cell).join('')}
  <td class="library-table__actions"><div class="library-table__buttons"><button class="library-iconbtn" id="more">⋮</button></div></td></tr>`;

async function show(page, width, { pane = false, home = false } = {}) {
  await page.setViewportSize({ width, height: 1000 });
  const button = '<button class="library-toolbtn library-filterbtn">Filters</button>';
  await page.setContent(`<!doctype html><main class="pm-page-shell pm-page-shell--library"><div class="library">
    <div class="library-body ${pane ? 'has-pane' : ''}"><div class="library-results"><div class="library-browsing">
      ${home ? `<a class="library-skipfilters" href="#f">Go to filters</a><div class="library-filterbar">${button}</div><div class="library-shelves"><section class="library-shelf"><div style="height:300px">Shelf</div></section></div>` : ''}
      <details class="library-side" open><summary class="library-side__toggle">Filters</summary>
        <div class="library-side__head"><h2>Filters</h2><button class="library-iconbtn">x</button></div>
        <div class="library-side__body"><div style="height:500px">Office</div></div></details>
      <div class="library-main"><div class="library-status__tools">${home ? '' : button}</div>
        <div class="library-tablecard"><div class="library-tablescroll"><table class="library-table library-table--documents">
          <thead><tr>${['', 'Title', 'Type', 'Office', 'Received from', 'Date', 'Size', ''].map(h => `<th>${h}</th>`).join('')}</tr></thead><tbody>${row.repeat(12)}</tbody></table></div></div></div>
    </div></div><aside class="library-pane" ${pane ? '' : 'hidden'}><div style="height:600px">PDF</div></aside></div></div></main>`);
  await page.addStyleTag({ content: '*,*::before,*::after{box-sizing:border-box} body{margin:0;font:16px sans-serif} [hidden]{display:none!important}' });
  await page.addStyleTag({ path: css('site.css') });
  await page.addStyleTag({ path: css('docrepo-ui.css') });
}

const box = (page, selector) => page.locator(selector).boundingBox();
const noSideways = page => page.evaluate(() => {
  const scroll = document.querySelector('.library-tablescroll');
  return { page: document.documentElement.scrollWidth - innerWidth, table: scroll.scrollWidth - scroll.clientWidth };
});

for (const width of [1600, 1920, 2560]) {
  for (const home of [false, true]) {
    test(`${width}px, ${home ? 'front page' : 'documents'}: filters stand on the left and nothing is cut off`, async ({ page }) => {
      await show(page, width, { home });
      const side = await box(page, '.library-side');
      const main = await box(page, '.library-main');
      expect(side.width).toBeGreaterThan(240);
      expect(side.x + side.width).toBeLessThanOrEqual(main.x);
      expect(side.y).toBeCloseTo((await box(page, home ? '.library-shelves' : '.library-main')).y, 0);
      await expect(page.locator('.library-filterbtn')).toBeHidden();
      await expect(page.locator('.library-pane')).toBeHidden();
      expect(await noSideways(page)).toEqual({ page: 0, table: 0 });
    });
  }
}

for (const width of [1600, 1920]) {
  test(`${width}px: an open document takes the filters' place, and Filters opens them over the list`, async ({ page }) => {
    for (const home of [false, true]) {
      await show(page, width, { pane: true, home });
      await expect(page.locator('.library-side')).toBeHidden();
      await expect(page.locator('.library-filterbtn')).toBeVisible();
      expect((await box(page, '.library-pane')).width).toBeGreaterThan(640);
      expect(await noSideways(page)).toEqual({ page: 0, table: 0 });
      await expect(page.locator('.library-table__sub').first()).toBeVisible();

      const before = await box(page, '.library-main');
      await page.evaluate(() => document.querySelector('.library-body').classList.add('is-filters-open'));
      await expect(page.locator('.library-side')).toBeVisible();
      await expect(page.locator('.library-side__head button')).toBeVisible();
      expect(await box(page, '.library-main')).toEqual(before);
      const button = await box(page, '.library-filterbtn');
      expect((await box(page, '.library-side')).y).toBeGreaterThanOrEqual(button.y + button.height);
    }
  });
}

test('2560px: filters, list and document show together', async ({ page }) => {
  await show(page, 2560, { pane: true });
  const [side, main, pane] = [await box(page, '.library-side'), await box(page, '.library-main'), await box(page, '.library-pane')];
  expect(side.x + side.width).toBeLessThanOrEqual(main.x);
  expect(main.x + main.width).toBeLessThanOrEqual(pane.x);
  expect(pane.width).toBeGreaterThan(880);
  await expect(page.locator('.library-filterbtn')).toBeHidden();
  expect(await noSideways(page)).toEqual({ page: 0, table: 0 });
});

test('1920px front page: the keyboard is offered the filters first, without moving the page', async ({ page }) => {
  await show(page, 1920, { home: true });
  const before = await box(page, '.library-shelves');
  expect((await box(page, '.library-skipfilters')).width).toBeLessThanOrEqual(1);
  await page.keyboard.press('Tab');
  await expect(page.locator('.library-skipfilters')).toBeFocused();
  expect((await box(page, '.library-skipfilters')).width).toBeGreaterThan(80);
  expect(await box(page, '.library-shelves')).toEqual(before);
});

test('1366px keeps the laptop layout: shelves first, filters beside the results', async ({ page }) => {
  await show(page, 1366, { home: true });
  const shelves = await box(page, '.library-shelves');
  const side = await box(page, '.library-side');
  expect(side.y).toBeGreaterThan(shelves.y + shelves.height);
  expect(shelves.x).toBeCloseTo(side.x, 0);
  await expect(page.locator('.library-filterbtn')).toBeHidden();
  await expect(page.locator('.library-side__head')).toBeHidden();
});

test('a link drawn as a blue button has the button\'s white text, and other links keep the text colour', async ({ page }) => {
  await show(page, 1600);
  await page.addStyleTag({ path: path.resolve(__dirname, '../../wwwroot/lib/bootstrap/dist/css/bootstrap.min.css') });
  await page.addStyleTag({ path: css('docrepo-ui.css') });
  await page.evaluate(() => document.querySelector('.library').insertAdjacentHTML('afterbegin', '<a class="btn btn-primary" id="blue" href="#">Download</a><a id="plain" href="#">Plain</a>'));
  await expect(page.locator('#blue')).toHaveCSS('color', 'rgb(255, 255, 255)');
  const colours = await page.evaluate(() => ['#plain', '.library'].map(s => getComputedStyle(document.querySelector(s)).color));
  expect(colours[0]).toBe(colours[1]);
});
