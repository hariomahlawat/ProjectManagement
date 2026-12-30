const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

const root = path.resolve(__dirname, '..', '..', '..');
const read = rel => fs.readFileSync(path.join(root, rel), 'utf8');

const totViews = [
  'Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml',
  'Areas/ProjectOfficeReports/Pages/Tot/Summary.cshtml',
  'Pages/Projects/_ProjectTotDrawer.cshtml'
];

test('ToT text is at least 13px (0.8125rem) and labels are not uppercase', () => {
  for (const rel of ['wwwroot/css/tot.css', 'wwwroot/css/pages/project-tot-drawer.css']) {
    const css = read(rel);
    for (const match of css.matchAll(/font-size:\s*(\d*\.?\d+)rem/g)) {
      assert.ok(Number(match[1]) >= 0.8125, `${rel}: font-size ${match[1]}rem is below 13px`);
    }
    assert.doesNotMatch(css, /text-transform:\s*uppercase/, `${rel} has an uppercase label`);
  }
});

test('ToT pages use one date style', () => {
  for (const rel of totViews) {
    assert.doesNotMatch(read(rel), /dd\/MM\/yyyy/, `${rel} uses dd/MM/yyyy`);
  }
});

test('ToT is one page with one name', () => {
  const index = read('Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml');
  assert.doesNotMatch(index, /ToT tracker dashboard|ToT records|Transfer of Technology summary|Transfer of Technology tracker|asp-page="Summary"/);
  assert.match(index, /<h1>Transfer of Technology<\/h1>/);
  // The old summary address only redirects to the one page.
  const summaryModel = read('Areas/ProjectOfficeReports/Pages/Tot/Summary.cshtml.cs');
  assert.match(summaryModel, /RedirectToPage\("\/Tot\/Index"/);
  assert.doesNotMatch(summaryModel, /TrackerReadService|ApplicationDbContext/);
});

test('the register keeps its search box when nothing matches', () => {
  const index = read('Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml');
  const register = read('Areas/ProjectOfficeReports/Pages/Tot/_TotRegister.cshtml');
  // The search form is outside the swapped register, so it stays (and keeps focus) whatever matches.
  const search = index.indexOf('data-tot-search');
  const partial = index.indexOf('<partial name="_TotRegister"');
  assert.ok(search > 0 && partial > search, 'the search form comes before the register');
  assert.doesNotMatch(register, /data-tot-search/);
  assert.match(register, /No projects match the current search and filters\./);
  assert.doesNotMatch(register, /No request/);
  // One way into the rarer filters.
  assert.equal(index.match(/data-bs-target="#tot-filter-modal"/g)?.length, 1);
});

test('the chosen view survives the filter and export dialogs', () => {
  const filters = read('Areas/ProjectOfficeReports/Pages/Tot/_TotFiltersModal.cshtml');
  const index = read('Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml');
  // The dialog carries the register's own route (filters in use, scope and sort), dropping only
  // what it edits itself.
  assert.match(filters, /Model\.RegisterRouteWith\(/);
  assert.doesNotMatch(filters, /nameof\(Model\.Show\), null/);
  const exportForm = index.slice(index.indexOf('asp-page-handler="Export"'));
  assert.match(exportForm, /<input type="hidden" asp-for="Show" \/>/);
  // The search form carries the register's route too (the chosen view included), never empty booleans.
  const search = index.slice(index.indexOf('data-tot-search'), index.indexOf('data-tot-live-search'));
  assert.match(search, /Model\.RegisterRouteWith\(\(nameof\(Model\.SearchTerm\), null\)\)/);
  assert.doesNotMatch(search, /value="@\(Model\.\w+ \? "true" : null\)"/);
});

test('on a phone each register row is a labelled card and empty values drop out', () => {
  const register = read('Areas/ProjectOfficeReports/Pages/Tot/_TotRegister.cshtml');
  const css = read('wwwroot/css/tot.css');
  for (const label of ['ToT status', 'Started', 'ToT completed', 'Project completed', 'MET']) {
    assert.ok(register.includes(`"${label}"`), `a ${label} cell carries its label`);
  }
  assert.match(register, /td\.Attributes\["data-label"\] = label/);
  assert.match(register, /AddCssClass\("is-empty"\)/);
  // Only the sortable headers stay, as a "sort by" row.
  assert.equal(register.match(/class="tot-table__plain-head"/g)?.length, 3);
  // The latest request is told in the Note, not a column of its own.
  assert.doesNotMatch(register, />Request<\/th>/);

  const phone = css.slice(css.indexOf('@media (max-width: 575.98px)'));
  assert.ok(phone.length > 0, 'tot.css has the phone rules');
  assert.match(phone, /td\[data-label\]::before \{\s*content: attr\(data-label\);/);
  assert.match(phone, /td\.is-empty \{\s*display: none;/);
  assert.match(phone, /\.tot-status-buttons \{\s*flex-wrap: nowrap;\s*overflow-x: auto;/);
  // The years are a list there: an axis that narrow cannot be read.
  assert.match(phone, /\.tot-summary__chart-host,\s*\.tot-summary__chart-btn \{\s*display: none;/);
});

test('the old tracker styles are gone', () => {
  const site = read('wwwroot/css/site.css');
  const tot = read('wwwroot/css/tot.css');
  assert.doesNotMatch(site, /\.tot-/, 'site.css keeps no ToT rules; tot.css owns them');
  for (const old of ['.tot-list-item', '.tot-row', '.tot-detail-panel', '.tot-summary__card', '.tot-workspace']) {
    assert.ok(!tot.includes(old), `${old} is removed`);
  }
});

test('the list comes first: no figures or cards above it, and the chart has its own tab', () => {
  const index = read('Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml');
  const register = read('Areas/ProjectOfficeReports/Pages/Tot/_TotRegister.cshtml');
  const chart = read('wwwroot/js/pages/project-office-reports/tot-chart.js');

  assert.doesNotMatch(index, /pm-split|tot-attention|LongWaiting|over five years/);
  assert.match(index, /<nav class="pm-module-tabs"/);
  // The waiting line takes no space when nothing waits.
  assert.match(index, /@if \(Model\.WaitingForDecision\.Count > 0 && [^\n]*\)\s*\{/);
  // A year is a link for the keyboard and the phone, and a bar opens the same list.
  assert.match(index, /<ol class="tot-years"/);
  assert.match(index, /data-tot-year-url="@YearUrl\(0\)"/);
  assert.match(chart, /totYearUrl/);

  // The sort mark is the app's icon, not a text arrow.
  assert.match(register, /bi-arrow-up/);
  assert.doesNotMatch(register, /[↑↓]/);

  // Short bars sit square on the axis.
  assert.match(chart, /borderSkipped: "start"/);
});

test('the panel closes with Esc on both pages and says the status once', () => {
  for (const rel of ['Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml', 'Pages/Projects/_ProjectWorkspaceHosts.cshtml']) {
    const view = read(rel);
    assert.match(view.slice(view.indexOf('id="offcanvasTot"')), /^[^>]*data-bs-keyboard="true"/, rel);
  }
  assert.doesNotMatch(read('Pages/Projects/_ProjectTotDrawer.cshtml'), /data-tot-status-badge/);
});

test('the list keeps its address, and Export is only for those who may use it', () => {
  const index = read('Areas/ProjectOfficeReports/Pages/Tot/Index.cshtml');
  const register = read('Areas/ProjectOfficeReports/Pages/Tot/_TotRegister.cshtml');
  assert.match(index, /<section class="tot-register-section" id="tot-register"/);
  // Only the shared helper and the project links build an address themselves.
  assert.equal(register.match(/Url\.Page\(/g).length, 2);
  assert.match(index, /@if \(Model\.CanSubmit && !Model\.ShowYears\)\s*\{\s*<div class="pm-top__actions">/);
  assert.match(index, /@if \(Model\.CanSubmit && !Model\.ShowYears\)\s*\{\s*<div class="modal fade" id="tot-export-modal"/);
});
