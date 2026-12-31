const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const script = fs.readFileSync(path.join(__dirname, 'register-view.js'), 'utf8');

// Four records: a pending patent, a granted copyright, a withdrawn patent (closed) and an
// unlinked pending patent with no evidence. Row facts mirror what Index.cshtml renders.
const RECORDS = [
  { Id: 1, Title: 'Driving simulator', ApplicationNumber: 'P-001', IprType: 'Patent', Status: 'Patent pending', ProjectId: 10, ProjectName: 'Tank Sml', FiledBy: 'Lt Col A', FiledOn: '2021-06-10T00:00:00', GrantedOn: null, ExternalRemark: null, PendingAge: '5y 4m', Attachments: [{ Id: 7, FileName: 'receipt.pdf', FileSize: '1 MB', UploadedBy: 'X', UploadedAt: '01 Jan 2022' }] },
  { Id: 2, Title: 'Drill companion', ApplicationNumber: 'C-002', IprType: 'Copyright', Status: 'Copyright registered', ProjectId: 11, ProjectName: 'Drill App', FiledBy: '', FiledOn: '2022-01-18T00:00:00', GrantedOn: '2023-08-29T00:00:00', ExternalRemark: 'Registered', Attachments: [] },
  { Id: 3, Title: 'Old recoil kit', ApplicationNumber: 'P-003', IprType: 'Patent', Status: 'Withdrawn', ProjectId: 10, ProjectName: 'Tank Sml', FiledBy: '', FiledOn: '2019-02-01T00:00:00', GrantedOn: null, ExternalRemark: null, Attachments: [] },
  { Id: 4, Title: 'Remote pilot aircraft', ApplicationNumber: 'P-004', IprType: 'Patent', Status: 'Patent pending', ProjectId: null, ProjectName: 'Unassigned project', FiledBy: '', FiledOn: '2026-04-02T00:00:00', GrantedOn: null, ExternalRemark: null, PendingAge: '6m', Attachments: [] }
];

const ROWS = [
  { id: 1, type: 'Patent', status: 'Filed', counted: true, closed: false, files: 1, projectId: 10, project: 'Tank Sml', filed: 2021, granted: '', days: 1960 },
  { id: 2, type: 'Copyright', status: 'Granted', counted: true, closed: false, files: 0, projectId: 11, project: 'Drill App', filed: 2022, granted: 2023 },
  { id: 3, type: 'Patent', status: 'Withdrawn', counted: false, closed: true, files: 0, projectId: 10, project: 'Tank Sml', filed: 2019, granted: '' },
  { id: 4, type: 'Patent', status: 'Filed', counted: true, closed: false, files: 0, projectId: '', project: '', filed: 2026, granted: '', days: 200 }
];
// A different project that happens to share a name with project 10.
const NAMESAKE_ROW = { id: 5, type: 'Patent', status: 'Filed', counted: true, closed: false, files: 1, projectId: 12, project: 'Tank Sml', filed: 2024, granted: '' };
const NAMESAKE_RECORD = { Id: 5, Title: 'Namesake filing', ApplicationNumber: 'P-005', IprType: 'Patent', Status: 'Patent pending', ProjectId: 12, ProjectName: 'Tank Sml', FiledBy: '', FiledOn: '2024-01-01T00:00:00', GrantedOn: null, ExternalRemark: null, Attachments: [] };

const AGE_BANDS = JSON.stringify({
  UnderOneYear: { min: 0, max: 365, label: 'Pending under 1 year' },
  OverFiveYears: { min: 1825, max: null, label: 'Pending over 5 years' }
}).replace(/"/g, '&quot;');

const GRANT_MODAL = `<div data-ipr-grant-modal data-max-bytes="1000" data-max-label="1 KB"><form data-ipr-grant-form>
  <div data-ipr-grant-state></div><input type="hidden" data-ipr-grant-id><h2 data-ipr-grant-title></h2><p data-ipr-grant-record></p>
  <label data-ipr-grant-date-label></label><input type="date" required data-ipr-grant-date>
  <span data-ipr-grant-file-label></span><input type="file" data-ipr-grant-file><p data-ipr-grant-file-error hidden></p>
  <span data-ipr-grant-status></span><button type="submit" data-ipr-grant-save></button></form></div>`;

function createDom(state = {}, url = 'http://localhost/ProjectOfficeReports/Ipr?tab=records', { rowsData = ROWS, recordsData = RECORDS, editor = false, grant = false } = {}) {
  const rows = rowsData.map(row => {
    const record = recordsData.find(item => item.Id === row.id);
    return `<tr data-ipr-row data-id="${row.id}" data-type="${row.type}" data-status="${row.status}"
        data-counted="${row.counted}" data-closed="${row.closed}" data-files="${row.files}"
        data-project-id="${row.projectId}" data-project="${row.project}" data-filed-year="${row.filed}"
        data-granted-year="${row.granted}" data-filed-on="${(record.FiledOn || '').slice(0, 10)}" data-granted-on="${(record.GrantedOn || '').slice(0, 10)}"
        data-pending-days="${row.days ?? ''}" data-search="${record.Title}&#10;${record.ApplicationNumber}&#10;${row.project}">
        <td><button type="button" data-ipr-open="${row.id}">${record.Title}</button></td></tr>`;
  }).join('');
  const stateJson = JSON.stringify(Object.assign({ query: '', types: [], statuses: [], year: '', dateBasis: 'Filed', linkage: 'All', evidence: 'All', projectId: '', group: '', selectedRecordId: '' }, state))
    .replace(/"/g, '&quot;');

  const dom = new JSDOM(`<!doctype html><html><body>
    <a data-ipr-export href="/ProjectOfficeReports/Ipr?handler=Export">Export</a><a data-ipr-export href="/ProjectOfficeReports/Ipr?handler=Export">Export</a>
    <nav><a data-ipr-view="records" href="/ProjectOfficeReports/Ipr?tab=records">Register</a><a data-ipr-view="followup" href="/ProjectOfficeReports/Ipr?tab=followup">Action list</a><a data-ipr-view="analytics" href="/ProjectOfficeReports/Ipr?tab=analytics">Insights</a></nav>
    <section data-ipr-register data-ipr-state="${stateJson}" data-ipr-age-bands="${AGE_BANDS}" data-ipr-project-base-url="/Projects/Overview" data-ipr-download-url="/ProjectOfficeReports/Ipr/Download">
      <input data-ipr-filter-query />
      <button data-ipr-filter-toggle aria-expanded="false"><span data-ipr-filter-total hidden></span></button><span data-ipr-order hidden></span>
      <button data-ipr-filter-type="all"></button>
      <button data-ipr-filter-type="Patent"><span data-ipr-count></span></button>
      <button data-ipr-filter-type="Copyright"><span data-ipr-count></span></button>
      <button data-ipr-filter-status="counted"><span data-ipr-count></span></button>
      <button data-ipr-filter-status="Filed"><span data-ipr-count></span></button>
      <button data-ipr-filter-status="Granted"><span data-ipr-count></span></button>
      <button data-ipr-filter-status="closed"><span data-ipr-count></span></button>
      <button data-ipr-filter-flag="missing"><span data-ipr-count></span></button>
      <button data-ipr-filter-flag="unassigned"><span data-ipr-count></span></button>
      <select data-ipr-filter-year><option value="">Any year</option><option value="2021">2021</option></select>
      <span data-ipr-year-label></span>
      <select data-ipr-group><option value=""></option><option value="project">Project</option><option value="status">Status</option><option value="year">Year</option></select>
      <select data-ipr-sort-choice><option value="-filed">Newest first</option><option value="filed">Oldest first</option><option value="title">Title</option></select>
      <span data-ipr-age-chip class="d-none"><span data-ipr-age-chip-label></span><button data-ipr-age-chip-clear></button></span>
      <span data-ipr-project-chip class="d-none"><span data-ipr-project-chip-label></span><button data-ipr-project-chip-clear></button></span>
      <span data-ipr-range-chip class="d-none"><span data-ipr-range-chip-label></span><button data-ipr-range-chip-clear></button></span>
      <span data-ipr-result-count></span>
      <button data-ipr-clear class="d-none"></button>
      <table><thead><tr>${['title', 'project', 'type', 'status', 'filed', 'granted'].map(key => `<th><button data-ipr-sort="${key}"><i></i></button></th>`).join('')}</tr></thead><tbody data-ipr-rows>${rows}</tbody></table>
      <div data-ipr-empty class="d-none"><h3 data-ipr-empty-title></h3><p data-ipr-empty-hint></p></div>
      <div data-ipr-panel-scrim hidden></div>
      <aside data-ipr-panel hidden tabindex="-1">
        <span data-ipr-panel-dot></span><span data-ipr-panel-eyebrow></span>
        <h2 data-ipr-panel-title></h2><span data-ipr-panel-status></span>
        <button data-ipr-panel-close></button>
        <a data-ipr-panel-edit href="#"></a><a data-ipr-panel-grant href="#"></a><a data-ipr-panel-evidence href="#"></a>
        <dd data-ipr-panel-number></dd><dd data-ipr-panel-type></dd><dd data-ipr-panel-filed></dd>
        <dt data-ipr-panel-granted-label></dt><dd data-ipr-panel-granted></dd><dd data-ipr-panel-by></dd>
        <dd data-ipr-panel-project></dd>
        <span data-ipr-panel-progress-filed></span>
        <li data-ipr-panel-progress-outcome><strong data-ipr-panel-outcome-title></strong><span data-ipr-panel-outcome-text></span></li>
        <div data-ipr-panel-files></div><p data-ipr-panel-notes></p>
      </aside>
      <script type="application/json" id="iprRecordData">${JSON.stringify(recordsData)}</script>
    </section>
    ${editor ? '<aside id="iprRecordEditor"></aside>' : ''}
    ${grant ? GRANT_MODAL : ''}
  </body></html>`, { url, runScripts: 'outside-only', pretendToBeVisual: true });
  dom.window.HTMLElement.prototype.scrollIntoView = function scrollIntoView() {};
  if (grant) {
    dom.window.shown = 0;
    dom.window.bootstrap = { Modal: { getOrCreateInstance: () => ({ show: () => { dom.window.shown += 1; } }) } };
  }
  dom.window.eval(script);
  return dom;
}

const visibleIds = dom => Array.from(dom.window.document.querySelectorAll('[data-ipr-row]'))
  .filter(row => !row.hidden)
  .map(row => Number(row.dataset.id));

const count = (dom, selector) => dom.window.document.querySelector(`${selector} [data-ipr-count]`).textContent;

test('register shows the positive count by default and counts each status', () => {
  const dom = createDom();
  assert.deepEqual(visibleIds(dom), [4, 2, 1]);
  assert.equal(count(dom, '[data-ipr-filter-status="counted"]'), '3');
  assert.equal(count(dom, '[data-ipr-filter-status="Filed"]'), '2');
  assert.equal(count(dom, '[data-ipr-filter-status="Granted"]'), '1');
  assert.equal(count(dom, '[data-ipr-filter-status="closed"]'), '1');
  assert.equal(count(dom, '[data-ipr-filter-flag="missing"]'), '2');
  assert.equal(count(dom, '[data-ipr-filter-flag="unassigned"]'), '1');
  assert.equal(dom.window.document.querySelector('[data-ipr-result-count]').textContent, '3 records');
});

test('closed status lists history only and keeps the server parameter names in the URL and export', () => {
  const dom = createDom();
  dom.window.document.querySelector('[data-ipr-filter-status="closed"]').click();
  assert.deepEqual(visibleIds(dom), [3]);
  const url = new URL(dom.window.location.href);
  assert.deepEqual(url.searchParams.getAll('statuses'), ['Rejected', 'Withdrawn']);
  const exportUrl = new URL(dom.window.document.querySelector('[data-ipr-export]').href);
  assert.equal(exportUrl.searchParams.get('handler'), 'Export');
  assert.deepEqual(exportUrl.searchParams.getAll('statuses'), ['Rejected', 'Withdrawn']);
});

test('Insights carries the register filters, the Action list opens whole; search and Group by stay with the Register', async () => {
  const dom = createDom();
  const doc = dom.window.document;
  doc.querySelector('[data-ipr-filter-type="Patent"]').click();
  doc.querySelector('[data-ipr-filter-flag="missing"]').click();
  const query = doc.querySelector('[data-ipr-filter-query]');
  query.value = 'sim';
  query.dispatchEvent(new dom.window.Event('input', { bubbles: true }));
  await new Promise(resolve => setTimeout(resolve, 400));

  const tab = view => new URL(doc.querySelector(`[data-ipr-view="${view}"]`).href);
  const register = tab('records');
  assert.equal(register.searchParams.get('tab'), 'records');
  assert.equal(register.searchParams.get('query'), 'sim');
  const insights = tab('analytics');
  assert.equal(insights.searchParams.get('tab'), 'analytics');
  assert.deepEqual(insights.searchParams.getAll('types'), ['Patent']);
  assert.equal(insights.searchParams.get('evidence'), 'Missing');
  assert.equal(insights.searchParams.has('query'), false);
  assert.equal(insights.searchParams.has('group'), false);
  assert.equal(tab('followup').search, '?tab=followup');
});

test('the record panel stays closed behind the editor, also after a refused save', () => {
  const state = { selectedRecordId: '1' };
  const refused = 'http://localhost/ProjectOfficeReports/Ipr?handler=Edit';
  const panel = dom => dom.window.document.querySelector('[data-ipr-panel]');

  assert.equal(panel(createDom(state, refused, { editor: true })).hidden, true);
  assert.equal(panel(createDom(state)).hidden, false);
});

test('a project link is not left grey by the unlinked record shown before it', () => {
  const doc = createDom().window.document;
  doc.querySelector('[data-ipr-open="4"]').click();
  assert.equal(doc.querySelector('[data-ipr-panel-project]').classList.contains('is-muted'), true);
  doc.querySelector('[data-ipr-open="1"]').click();
  assert.equal(doc.querySelector('[data-ipr-panel-project]').classList.contains('is-muted'), false);
});

test('category, flags and year combine and map to linkage and evidence parameters', () => {
  const dom = createDom();
  const doc = dom.window.document;
  doc.querySelector('[data-ipr-filter-flag="missing"]').click();
  assert.deepEqual(visibleIds(dom), [4, 2]);
  doc.querySelector('[data-ipr-filter-type="Patent"]').click();
  assert.deepEqual(visibleIds(dom), [4]);
  doc.querySelector('[data-ipr-filter-flag="unassigned"]').click();
  const url = new URL(dom.window.location.href);
  assert.equal(url.searchParams.get('evidence'), 'Missing');
  assert.equal(url.searchParams.get('linkage'), 'Unassigned');
  assert.deepEqual(url.searchParams.getAll('types'), ['Patent']);
  assert.deepEqual(visibleIds(dom), [4]);
});

// A Command desk drill-down arrives with an inclusive date window on the basis date. The script
// applies it to the rows, shows it as a chip and keeps from/to and the basis in every URL it writes.
test('a date window narrows the rows by filed date, shows as a chip and stays in the URL', () => {
  const dom = createDom(
    { from: '2026-01-01', to: '2026-04-02', rangeLabel: 'Filed 01 Jan – 02 Apr 2026' },
    'http://localhost/ProjectOfficeReports/Ipr?tab=records&from=2026-01-01&to=2026-04-02');
  const doc = dom.window.document;
  assert.deepEqual(visibleIds(dom), [4]); // filed on the last day of the window
  const chip = doc.querySelector('[data-ipr-range-chip]');
  assert.equal(chip.classList.contains('d-none'), false);
  assert.equal(chip.querySelector('[data-ipr-range-chip-label]').textContent, 'Filed 01 Jan – 02 Apr 2026');
  assert.equal(doc.querySelector('[data-ipr-clear]').classList.contains('d-none'), false);

  doc.querySelector('[data-ipr-filter-type="Patent"]').click();
  const url = new URL(dom.window.location.href);
  assert.equal(url.searchParams.get('from'), '2026-01-01');
  assert.equal(url.searchParams.get('to'), '2026-04-02');
  assert.equal(url.searchParams.has('dateBasis'), false);

  // Removing the chip restores the full register in place.
  doc.querySelector('[data-ipr-range-chip-clear]').click();
  assert.deepEqual(visibleIds(dom), [4, 1]);
  assert.equal(new URL(dom.window.location.href).searchParams.has('from'), false);
});

test('a granted window uses the grant date and keeps the Protected basis', () => {
  const dom = createDom(
    { from: '2023-08-01', to: '2023-08-31', dateBasis: 'Protected', statuses: ['Granted'], rangeLabel: 'Granted 01 Aug – 31 Aug 2023' },
    'http://localhost/ProjectOfficeReports/Ipr?tab=records&statuses=Granted&dateBasis=Protected&from=2023-08-01&to=2023-08-31');
  assert.deepEqual(visibleIds(dom), [2]);
  dom.window.document.querySelector('[data-ipr-filter-type="Copyright"]').click();
  const url = new URL(dom.window.location.href);
  assert.equal(url.searchParams.get('dateBasis'), 'Protected');
  assert.equal(url.searchParams.get('from'), '2023-08-01');
});

test('search matches title, filing number and project', async () => {
  const dom = createDom();
  const input = dom.window.document.querySelector('[data-ipr-filter-query]');
  input.value = 'drill';
  input.dispatchEvent(new dom.window.Event('input'));
  await new Promise(resolve => setTimeout(resolve, 200));
  assert.deepEqual(visibleIds(dom), [2]);
  assert.equal(new URL(dom.window.location.href).searchParams.get('query'), 'drill');

  // Like the server: every word must appear, in any order and in any field.
  input.value = ' simulator  driving P-001';
  input.dispatchEvent(new dom.window.Event('input'));
  await new Promise(resolve => setTimeout(resolve, 200));
  assert.deepEqual(visibleIds(dom), [1]);

  input.value = 'simulator P-004';
  input.dispatchEvent(new dom.window.Event('input'));
  await new Promise(resolve => setTimeout(resolve, 200));
  assert.deepEqual(visibleIds(dom), []);

  input.value = 'p-001';
  input.dispatchEvent(new dom.window.Event('input'));
  await new Promise(resolve => setTimeout(resolve, 200));
  assert.deepEqual(visibleIds(dom), [1]);
});

test('a heading sorts the list, a second click turns it around, and the address keeps it', () => {
  const dom = createDom();
  const doc = dom.window.document;
  const heading = key => doc.querySelector(`[data-ipr-sort="${key}"]`);
  const sortParam = () => new URL(dom.window.location.href).searchParams.get('sort');
  assert.deepEqual(visibleIds(dom), [4, 2, 1]);
  assert.equal(heading('filed').closest('th').getAttribute('aria-sort'), 'descending');
  assert.equal(sortParam(), null);

  heading('title').click();
  assert.deepEqual(visibleIds(dom), [2, 1, 4]);
  assert.equal(sortParam(), 'title');
  assert.equal(heading('filed').closest('th').hasAttribute('aria-sort'), false);
  heading('title').click();
  assert.deepEqual(visibleIds(dom), [4, 1, 2]);
  assert.equal(sortParam(), '-title');

  // Records without a project or grant date stay last both ways.
  heading('project').click();
  assert.deepEqual(visibleIds(dom), [2, 1, 4]);
  heading('project').click();
  assert.deepEqual(visibleIds(dom), [1, 2, 4]);
  heading('granted').click();
  assert.equal(visibleIds(dom)[0], 2);
  assert.equal(sortParam(), '-granted');
  heading('granted').click();
  assert.equal(visibleIds(dom)[0], 2);

  assert.deepEqual(visibleIds(createDom({ sort: 'filed' })), [1, 2, 4]);
  assert.deepEqual(visibleIds(createDom({ sort: 'nonsense' })), [4, 2, 1]);
});

test('Record grant opens its dialog for the chosen record and starts clean each time', () => {
  const dom = createDom({ selectedRecordId: '1' }, undefined, { grant: true });
  const doc = dom.window.document;
  const part = name => doc.querySelector(`[data-ipr-grant-${name}]`);
  const button = doc.querySelector('[data-ipr-panel-grant]');
  const click = init => {
    const event = new dom.window.MouseEvent('click', Object.assign({ bubbles: true, cancelable: true }, init));
    button.dispatchEvent(event);
    return event.defaultPrevented;
  };

  assert.equal(click(), true);
  assert.equal(dom.window.shown, 1);
  assert.equal(part('id').value, '1');
  assert.equal(part('record').textContent, 'Driving simulator · P-001');
  assert.equal(part('date').min, '2021-06-10');
  assert.equal(part('title').textContent, 'Record grant');
  part('date').value = '2022-01-01';
  click();
  assert.equal(part('date').value, '');

  // A modified click still opens the editor in a new tab.
  assert.equal(click({ ctrlKey: true }), false);
});

test('Record grant sends the filters on screen, not those the page was loaded with', () => {
  const dom = createDom({ selectedRecordId: '1', statuses: ['Filed'] }, undefined, { grant: true });
  const doc = dom.window.document;
  const sent = () => {
    doc.querySelector('[data-ipr-panel-grant]').click();
    return Array.from(doc.querySelectorAll('[data-ipr-grant-state] input')).map(input => `${input.name}=${input.value}`);
  };
  assert.deepEqual(sent(), ['statuses=Filed']);
  doc.querySelector('[data-ipr-filter-status="counted"]').click();
  doc.querySelector('[data-ipr-filter-type="Patent"]').click();
  doc.querySelector('[data-ipr-sort="title"]').click();
  assert.deepEqual(sent(), ['types=Patent', 'sort=title']);
});

test('Record grant refuses a file that is not a PDF or is too large before anything is sent', () => {
  const dom = createDom({ selectedRecordId: '1' }, undefined, { grant: true });
  const doc = dom.window.document;
  const part = name => doc.querySelector(`[data-ipr-grant-${name}]`);
  const submit = file => {
    Object.defineProperty(part('file'), 'files', { value: file ? [file] : [], configurable: true });
    const event = new dom.window.Event('submit', { bubbles: true, cancelable: true });
    // jsdom cannot send a form; stop it after the script has decided.
    let refused;
    doc.addEventListener('submit', late => { refused = late.defaultPrevented; late.preventDefault(); }, { once: true });
    part('form').dispatchEvent(event);
    return refused;
  };
  assert.equal(submit({ name: 'photo.jpg', size: 10 }), true);
  assert.equal(part('file-error').hidden, false);
  assert.equal(submit({ name: 'big.pdf', size: 2000 }), true);
  assert.equal(part('save').disabled, false);
  assert.equal(submit({ name: 'grant.PDF', size: 10 }), false);
  assert.equal(part('save').disabled, true);
  assert.equal(submit(null), false);
});

test('Escape in an open dialog leaves the record panel open', () => {
  const dom = createDom({ selectedRecordId: '1' }, undefined, { grant: true });
  const doc = dom.window.document;
  const escape = () => doc.dispatchEvent(new dom.window.KeyboardEvent('keydown', { key: 'Escape' }));
  doc.body.classList.add('modal-open');
  escape();
  assert.equal(doc.querySelector('[data-ipr-panel]').hidden, false);
  doc.body.classList.remove('modal-open');
  escape();
  assert.equal(doc.querySelector('[data-ipr-panel]').hidden, true);
});

test('the phone Filters button opens the filters and says how many are on', () => {
  const dom = createDom({ query: 'sim' });
  const doc = dom.window.document;
  const toggle = doc.querySelector('[data-ipr-filter-toggle]');
  const total = doc.querySelector('[data-ipr-filter-total]');
  const register = doc.querySelector('[data-ipr-register]');
  assert.equal(total.hidden, true);
  toggle.click();
  assert.equal(register.classList.contains('is-filters-open'), true);
  assert.equal(toggle.getAttribute('aria-expanded'), 'true');
  doc.querySelector('[data-ipr-filter-type="Patent"]').click();
  doc.querySelector('[data-ipr-filter-status="closed"]').click();
  assert.equal(total.textContent, '2');
  assert.equal(total.hidden, false);
  toggle.click();
  assert.equal(register.classList.contains('is-filters-open'), false);
});

test('Sort by orders the list, follows the headings and names the order', () => {
  const dom = createDom();
  const doc = dom.window.document;
  const note = doc.querySelector('[data-ipr-order]');
  const choice = doc.querySelector('[data-ipr-sort-choice]');
  assert.equal(note.hidden, false);
  assert.equal(note.textContent, 'newest first');
  choice.value = 'title';
  choice.dispatchEvent(new dom.window.Event('change'));
  assert.deepEqual(visibleIds(dom), [2, 1, 4]);
  assert.equal(note.textContent, 'by title');
  assert.equal(new URL(dom.window.location.href).searchParams.get('sort'), 'title');
  // The heading's second click gives an order the list does not offer by itself.
  doc.querySelector('[data-ipr-sort="title"]').click();
  assert.equal(choice.value, '-title');
  assert.equal(note.textContent, 'by title, reversed');
  choice.value = '-filed';
  choice.dispatchEvent(new dom.window.Event('change'));
  assert.deepEqual(visibleIds(dom), [4, 2, 1]);
  assert.equal(new URL(dom.window.location.href).searchParams.has('sort'), false);
});

test('Export takes the order on screen', () => {
  const dom = createDom();
  const doc = dom.window.document;
  const sort = () => new URL(doc.querySelector('[data-ipr-export]').href).searchParams.get('sort');
  assert.equal(sort(), null);
  doc.querySelector('[data-ipr-sort="project"]').click();
  assert.equal(sort(), 'project');
});

test('Record grant leaves a record without a filing date to the editor', () => {
  const recordsData = RECORDS.map(record => (record.Id === 4 ? { ...record, FiledOn: null } : record));
  const dom = createDom({ selectedRecordId: '4' }, undefined, { grant: true, recordsData });
  const button = dom.window.document.querySelector('[data-ipr-panel-grant]');
  const click = new dom.window.MouseEvent('click', { bubbles: true, cancelable: true });
  // Seen after the page's own handler; the test page cannot follow links.
  let taken = null;
  dom.window.document.addEventListener('click', event => { taken = event.defaultPrevented; event.preventDefault(); });
  button.dispatchEvent(click);
  assert.equal(taken, false);
  assert.equal(dom.window.shown, 0);
  assert.match(button.href, /mode=edit/);
});

test('every Export link follows the filters', () => {
  const dom = createDom();
  const doc = dom.window.document;
  doc.querySelector('[data-ipr-filter-type="Patent"]').click();
  const links = Array.from(doc.querySelectorAll('[data-ipr-export]'));
  assert.equal(links.length, 2);
  links.forEach(link => assert.equal(new URL(link.href).searchParams.get('types'), 'Patent'));
});

test('the PDF menu does not open the record', () => {
  const dom = createDom();
  const doc = dom.window.document;
  const cell = doc.querySelector('[data-ipr-row] td');
  cell.insertAdjacentHTML('beforeend', '<div data-ipr-pdf-menu><button type="button">2 PDFs</button></div>');
  cell.querySelector('[data-ipr-pdf-menu] button').click();
  assert.equal(doc.querySelector('[data-ipr-panel]').hidden, true);
});

test('group by project inserts one header per project, unlinked first', () => {
  const dom = createDom({ group: 'project' });
  const headers = Array.from(dom.window.document.querySelectorAll('[data-ipr-group-row] span')).map(item => item.textContent);
  assert.deepEqual(headers, ['Not linked to a project', 'Drill App', 'Tank Sml']);
  assert.equal(new URL(dom.window.location.href).searchParams.get('group'), 'project');
});

test('pending age band keeps pending filings of that age and maps to the pendingAge parameter', () => {
  const dom = createDom({ pendingAge: 'OverFiveYears' });
  assert.deepEqual(visibleIds(dom), [1]);
  assert.equal(dom.window.document.querySelector('[data-ipr-age-chip-label]').textContent, 'Pending over 5 years');
  assert.equal(new URL(dom.window.location.href).searchParams.get('pendingAge'), 'OverFiveYears');
  dom.window.document.querySelector('[data-ipr-age-chip-clear]').click();
  assert.deepEqual(visibleIds(dom), [4, 2, 1]);
  assert.equal(new URL(dom.window.location.href).searchParams.get('pendingAge'), null);
});

test('group by project keeps same-named projects apart', () => {
  const dom = createDom({ group: 'project' }, undefined, { rowsData: ROWS.concat(NAMESAKE_ROW), recordsData: RECORDS.concat(NAMESAKE_RECORD) });
  const headers = Array.from(dom.window.document.querySelectorAll('[data-ipr-group-row]'))
    .map(row => `${row.querySelector('span').textContent} (${row.querySelector('small').textContent})`);
  assert.deepEqual(headers, ['Not linked to a project (1 filing)', 'Drill App (1 filing)', 'Tank Sml (1 filing)', 'Tank Sml (1 filing)']);
});

test('row click opens the record panel with escaped text; Escape closes it', () => {
  const dom = createDom();
  const doc = dom.window.document;
  doc.querySelector('[data-ipr-row][data-id="1"] td').click();
  const panel = doc.querySelector('[data-ipr-panel]');
  assert.equal(panel.hidden, false);
  assert.equal(doc.querySelector('[data-ipr-panel-title]').textContent, 'Driving simulator');
  assert.equal(doc.querySelector('[data-ipr-panel-filed]').textContent, '10 Jun 2021');
  assert.equal(doc.querySelector('[data-ipr-panel-outcome-text]').textContent, 'Pending for 5y 4m');
  assert.match(doc.querySelector('[data-ipr-panel-files] a').href, /Download\?iprRecordId=1&attachmentId=7/);
  assert.match(doc.querySelector('[data-ipr-panel-edit]').href, /mode=edit&id=1/);
  assert.equal(new URL(dom.window.location.href).searchParams.get('selectedRecordId'), '1');

  doc.dispatchEvent(new dom.window.KeyboardEvent('keydown', { key: 'Escape' }));
  assert.equal(panel.hidden, true);
  assert.equal(new URL(dom.window.location.href).searchParams.get('selectedRecordId'), null);
});

test('a selected record in the URL opens its panel on load', () => {
  const dom = createDom({ selectedRecordId: '2' });
  const doc = dom.window.document;
  assert.equal(doc.querySelector('[data-ipr-panel]').hidden, false);
  assert.equal(doc.querySelector('[data-ipr-panel-granted-label]').textContent, 'Registered on');
  assert.equal(doc.querySelector('[data-ipr-panel-files] p').textContent, 'No filing receipt or grant certificate uploaded yet.');
});

test('register script builds the panel with textContent, never innerHTML', () => {
  assert.doesNotMatch(script, /innerHTML/);
});
