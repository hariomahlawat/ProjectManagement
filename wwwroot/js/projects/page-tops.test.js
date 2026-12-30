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
