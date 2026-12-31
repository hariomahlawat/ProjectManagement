'use strict';

// The IPR register's list at every width (docs/ux/ipr-register.md): the PDF button is always in
// view, and a phone card looks the same whichever row height was saved on a desktop. The page's
// own stylesheets lay out a small copy of its markup; no server page is needed.

const path = require('node:path');
const { test, expect } = require('@playwright/test');

const css = file => path.resolve(__dirname, '../../wwwroot', file);
const row = ([title, project, type, status, age, granted]) => `<tr data-ipr-row>
  <td><button type="button" class="ipr-table__title">${title}</button><span class="ipr-table__meta">202011012345<span class="ipr-on-small ipr-nowrap"> · Filed 06 Oct 2020</span></span></td>
  <td><span class="ipr-table__project">${project}</span></td>
  <td class="ipr-nowrap"><span class="ipr-type-dot"></span>${type}</td>
  <td><span class="ipr-status-badge">${status}</span>${age ? `<span class="ipr-table__age">${age}</span>` : ''}${granted ? `<span class="ipr-table__age ipr-on-small ipr-nowrap">${granted}</span>` : ''}</td>
  <td class="ipr-nowrap">06 Oct 2020</td><td class="ipr-nowrap">${granted || '—'}</td>
  <td class="ipr-nowrap"><a class="ipr-pdf" href="#"><i class="bi bi-file-earmark-pdf"></i>Open PDF</a></td></tr>`;
const rows = [
  ['Demo virtual reality based training simulator for vehicle crews with a long title', 'Demo weapon training simulator (rifle)', 'Patent', 'Patent pending', '12y 11m', ''],
  ['Demo planning software', 'Demo planning project', 'Copyright', 'Copyright registered', '', '31 Dec 2026'],
  ['Demo-' + 'x'.repeat(80), 'Demo project', 'Patent', 'Patent granted', '', '31 Dec 2026']
];

async function show(page, width, density = 'compact') {
  await page.setViewportSize({ width, height: 900 });
  await page.setContent(`<!doctype html><main class="pm-top-page ipr-register-page"><div class="density-${density}"><section class="ipr-register">
    <div class="ipr-table-card"><div class="ipr-table-scroll"><table class="ipr-table"><thead><tr>
      ${['IPR record', 'Project', 'Category', 'Status', 'Filed', 'Granted', 'PDF'].map(label => `<th>${label}</th>`).join('')}</tr></thead>
      <tbody>${rows.map(row).join('')}</tbody></table></div></div></section></div></main>`);
  for (const file of ['lib/bootstrap/dist/css/bootstrap.min.css', 'css/site.css', 'css/site-ipr.css', 'css/components/ipr-pdf.css', 'css/components/page-top.css']) {
    await page.addStyleTag({ path: css(file) });
  }
}

const boxes = (page, selector) => page.locator(selector).evaluateAll(all => all.map(one => {
  const box = one.getBoundingClientRect();
  return [box.left, box.top, box.width, box.height].map(Math.round);
}));

for (const width of [360, 390, 767, 768, 991, 992, 1024, 1093, 1279, 1280, 1366, 1920]) {
  test(`${width}px: Open PDF is in view without scrolling sideways`, async ({ page }) => {
    await show(page, width);
    const scroll = page.locator('.ipr-table-scroll');
    expect(await scroll.evaluate(one => one.scrollWidth - one.clientWidth)).toBeLessThanOrEqual(0);
    const edge = await scroll.evaluate(one => one.getBoundingClientRect().right);
    for (const [left, , wide] of await boxes(page, '.ipr-pdf')) {
      expect(wide).toBeGreaterThan(60);
      expect(left + wide).toBeLessThanOrEqual(Math.ceil(edge));
    }
    // The filing date is always there: in its own column, or under the title.
    await expect(page.getByText('06 Oct 2020').locator('visible=true')).toHaveCount(rows.length);
  });
}

for (const width of [360, 767]) {
  test(`${width}px: the saved row height does not change the cards`, async ({ page }) => {
    await show(page, width, 'compact');
    const compact = await boxes(page, '.ipr-table tr, .ipr-table td');
    await show(page, width, 'comfortable');
    expect(await boxes(page, '.ipr-table tr, .ipr-table td')).toEqual(compact);
  });
}
