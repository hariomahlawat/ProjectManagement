'use strict';

// The top of a module page (docs/ux/page-tops.md): a title, one sentence, the actions; no row of
// figure cards that repeats what the page already shows.
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..', '..', '..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const reports = 'Areas/ProjectOfficeReports/Pages/';
const pages = ['Ipr/Index', 'Proliferation/Summary', 'Proliferation/Index', 'Proliferation/Reports', 'Proliferation/Manage', 'Proliferation/Project', 'Tot/Index', 'Visits/Index', 'VisitTypes/Index'];

test('module pages share one top, one width and one stylesheet, loaded after their own', () => {
  for (const page of pages) {
    const source = read(`${reports}${page}.cshtml`);
    assert.match(source, /ViewData\["UseFullWidth"\] = true;/, page);
    assert.match(source, /<div class="pm-top-page /, page);
    assert.equal(source.match(/<header class="pm-top">/g)?.length, 1, page);
    assert.equal(source.match(/<h1/g)?.length, 1, page);
    const links = [...source.matchAll(/<link rel="stylesheet" href="([^"]+)"/g)].map(match => match[1]);
    assert.equal(links.at(-1), '~/css/components/page-top.css', page);
    assert.doesNotMatch(source, /kpi-grid|summary-card/i, page);
  }
});

test('Analytics uses the same top, says one sentence and marks the Insights chart', () => {
  const source = read('Pages/Analytics/Index.cshtml');
  assert.equal(source.match(/<header class="pm-top">/g)?.length, 1);
  assert.match(source, /<nav class="pm-module-tabs"/);
  assert.match(source, /<p class="pm-top__say">@say<\/p>/);
  const links = [...source.matchAll(/<link rel="stylesheet" href="([^"]+)"/g)].map(match => match[1]);
  assert.equal(links.at(-1), '~/css/components/page-top.css');
  assert.doesNotMatch(source, /analytics-figure|Headlines/);
  assert.match(source, /link\.Attributes\["data-open-drill"\]/);
  const script = read('wwwroot/js/analytics-projects.js');
  assert.match(script, /slowestColors\(values, tokens\)/);
  // The downloaded picture grows the line with everything else.
  assert.match(script, /exportConfig\.options\.plugins\.pmTypicalStage = \{ \.\.\.exportConfig/);
  // The caption of a downloaded chart names the open mode from the tabs.
  assert.match(source, /<span data-mode-label>@mode\.Label/);
  assert.match(script, /\[data-analytics-modes\] \[aria-current="page"\] \[data-mode-label\]/);
  assert.match(read('Pages/Analytics/Partials/_ProjectManagementInsights.cshtml'), /data-typical-days=/);
});

test('the Proliferation overview shows one total split by source, and the project search', () => {
  const source = read(`${reports}Proliferation/Summary.cshtml`);
  assert.match(source, /class="pf-total__sum">\s*<strong>@Model\.GrandTotal/);
  assert.match(source, /style="flex-grow:@Model\.GrandSdd"/);
  assert.match(source, /style="flex-grow:@Model\.GrandAbw"/);
  // The script finds the project search by these ids.
  for (const id of ['', '-clear', '-open', '-id', '-suggestions', '-status']) {
    assert.ok(source.includes(`id="pf-project-search${id}"`), `pf-project-search${id}`);
  }
  // The data review is one line with one link, not a banner.
  assert.match(source, /class="pf-review"/);
  assert.doesNotMatch(source, /alert-warning/);
});

test('Visits: one line of filters, larger photos, and no empty tile for a visit without one', () => {
  const source = read(`${reports}Visits/Index.cshtml`);
  const css = read('wwwroot/css/project-office-reports/visits-register.css');
  assert.doesNotMatch(source + css, /visit-stat(__|")/);
  assert.match(source, /class="visit-find" role="search"/);
  for (const name of ['Q', 'VisitTypeId', 'From', 'To']) {
    assert.match(source.slice(source.indexOf('class="visit-find"')), new RegExp(`name="${name}"`), name);
  }
  assert.doesNotMatch(source, /bi bi-image"/);
  // The photo's width stays, so names line up with and without a photo.
  assert.match(css, /\.visit-entry__thumb--none \{\s*height: 0;\s*visibility: hidden;/);
});

test('IPR: the granted total stands beside the tabs with its emblem and opens those records', () => {
  const source = read(`${reports}Ipr/Index.cshtml`);
  assert.match(source, /@if \(Model\.Kpis\.Granted > 0\)/);
  assert.match(source, /class="ipr-granted" asp-page="\.\/Index" asp-route-tab="records" asp-route-statuses="Granted"/);
  assert.match(source, /class="ipr-granted__total">@Model\.Kpis\.Granted</);
  const emblem = read('wwwroot/img/ipr/granted-emblem.svg');
  assert.match(emblem, /^<svg xmlns="http:\/\/www\.w3\.org\/2000\/svg" viewBox="0 0 200 260"/);
  assert.doesNotMatch(emblem, /<script|https?:\/\/(?!www\.w3\.org)/);
});

test('Module tabs are one rounded bar with the open tab raised, not an underline', () => {
  const css = read('wwwroot/css/components/page-top.css').replace(/\r\n/g, '\n');
  assert.match(css, /\n\.pm-module-tabs \{[^}]*border-radius: 999px;/);
  assert.match(css, /\.pm-module-tabs a\.is-active \{\s*background: var\(--tabs-active\);/);
  assert.match(css, /data-bs-theme="dark"\] \.pm-module-tabs \{/);
  assert.doesNotMatch(css, /\.pm-module-tabs a[^{]*\{[^}]*border-bottom/);
});

test('project names on Analytics open the project itself, in a new tab', () => {
  const folder = path.join(root, 'Pages/Analytics/Partials');
  let links = 0;
  for (const file of fs.readdirSync(folder)) {
    const source = fs.readFileSync(path.join(folder, file), 'utf8');
    for (const [, tag] of source.matchAll(/<a ([^>]*)>@project\.(?:Project)?Name</g)) {
      links += 1;
      assert.match(tag, /asp-page="\/Projects\/Overview" asp-route-id="@project\.(?:ProjectId|Id)" target="_blank" rel="noopener"/, file);
    }
  }
  assert.equal(links, 9);
});

// The Overview address holds the project id, so without one Url.Page returns nothing and links built on it go nowhere.
test('no page builds a project address without the project id', () => {
  for (const folder of ['Pages', 'Areas']) {
    for (const file of fs.readdirSync(path.join(root, folder), { recursive: true }).filter((name) => /\.cshtml(\.cs)?$/.test(name))) {
      const source = fs.readFileSync(path.join(root, folder, file), 'utf8');
      assert.doesNotMatch(source, /Url\.Page\("\/Projects\/Overview"\)/, file);
    }
  }
});

test('one routine brings rows into view, below the sticky header and with the keyboard focus', () => {
  const script = read('wwwroot/js/analytics-projects.js');
  assert.equal(script.match(/scrollIntoView/g).length, 2); // the rows, and the CoE cards
  assert.doesNotMatch(script, /block: 'center'/);
  assert.match(read('wwwroot/css/analytics.css'), /\.analytics-drill__row, \.analytics-card \{ scroll-margin-top: 112px; \}/);
});

test('a number inside a bar is dark on a light tint and stays white on the category colours', async () => {
  const { readableOn } = await import(`data:text/javascript,${encodeURIComponent(read('wwwroot/js/charts/pm-chart-defaults.js'))}`);
  const light = { label: '#0f172a', labelOnFill: '#ffffff' };
  for (const fill of ['#2563eb', '#16a34a', '#d97706']) assert.equal(readableOn(fill, light), '#ffffff', fill);
  for (const fill of ['#93b4f6', '#9aa3b2']) assert.equal(readableOn(fill, light), '#0f172a', fill);
  assert.equal(readableOn('#3f5f94', { label: '#f0f2f4', labelOnFill: '#0e0f11' }), '#f0f2f4');
  assert.equal(readableOn('not a colour', light), '#ffffff');
});

const analyticsFunction = async (name) => {
  const source = read('wwwroot/js/analytics-projects.js').replace(/\r/g, '');
  const text = source.slice(source.indexOf(`function ${name}(`)).match(/^function [\s\S]*?\n}\n/)[0];
  return (await import(`data:text/javascript,${encodeURIComponent(`export ${text}`)}`))[name];
};

test('a step counts only the series that are switched on, on the page and in the picture', async () => {
  const count = await analyticsFunction('visibleStepCount');
  const indexOf = new Map([['SOW', 0], ['AON', 1], ['UNASSIGNED', 2], ['NOT_KNOWN', 3]]);
  const coe = { label: 'CoE', data: [1, 2, 4, 5] };
  const step = { count: 20, stageCodes: ['SOW', 'AON'] };
  assert.equal(count(step, [], indexOf), 20);
  assert.equal(count(step, [coe], indexOf), 17);
  assert.equal(count({ ...step, alsoOpens: 'UNASSIGNED' }, [coe], indexOf), 13);
  // Of the Not known bar only this step's own projects, by category.
  assert.equal(count({ ...step, alsoOpens: 'NOT_KNOWN', alsoCounts: { CoE: 2 } }, [coe], indexOf), 15);
  // The page's figures and the picture's brackets both ask it.
  assert.equal(read('wwwroot/js/analytics-projects.js').match(/visibleStepCount\((?:phase|\{)/g).length, 2);
});

test('the year under a bar shortens with the room it has', async () => {
  const label = await analyticsFunction('yearLabel');
  assert.equal(label(1992, 35), '1992');
  assert.equal(label(1992, 22), "'92");
  assert.equal(label(1992, 9), '');
  assert.equal(label(1995, 9), "'95");
});
