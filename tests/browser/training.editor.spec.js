'use strict';

// Recording a training (docs/ux/training.md): the script of /Training/Manage on a small copy of its
// form. The server side is tested in ProjectManagement.Tests (ManageModelTests).

const { test, expect } = require('./test');
const { fulfillLikePrism } = require('./helpers');

const encode = rows => Buffer.from(JSON.stringify(rows), 'utf8').toString('base64');
const counters = ['HasRoster', 'CounterOfficers', 'CounterJcos', 'CounterOrs', 'CounterTotal', 'CounterSource', 'RosterPayload'];
const ranks = { capt: 0, ltcol: 0, nbsub: 1, sub: 1, hav: 2, nk: 2 };
const people = [
  { id: 1, rank: 'Hav', name: 'Demo One', unitName: 'Demo Unit', category: 2 },
  { id: 2, rank: 'Capt', name: 'Demo Two', unitName: '', category: 0 }
];

async function open(page, { rows = people, errors = [] } = {}) {
  await page.route('**/training-editor', route => fulfillLikePrism(route, {
    contentType: 'text/html',
    body: `<!doctype html><form class="training-editor__form" action="/saved" method="get">
      ${errors.length ? '<div data-training-refused tabindex="-1">Not saved</div>' : ''}
      ${counters.map(name => `<input type="hidden" name="Input.${name}">`).join('')}
      <div><input type="date" name="Input.StartDate" value="2024-10-07"><input type="date" name="Input.EndDate" value="2024-10-13"><p data-training-length hidden></p></div>
      <textarea name="Input.Notes"></textarea>
      <input type="checkbox" name="Input.IsLegacyRecord" value="true" aria-label="Totals only">
      <div data-legacy-fields>${['Officer', 'Jco', 'Or'].map(name => `<input name="Input.Legacy${name}Count" value="0">`).join('')}</div>
      <p data-legacy-hint><strong data-legacy-loses class="d-none"></strong></p>
      <div data-legacy-roster><span id="rosterTotalCount"></span>
        <div id="trainingRosterContext" data-rows="${encode(rows)}" data-errors='${JSON.stringify(errors)}' data-ranks='${JSON.stringify(ranks)}'>
          <table><tbody id="rosterBody"></tbody></table><p id="rosterStatus" hidden></p><button type="button" id="btnAddRosterRow">Add person</button></div></div>
      <button type="submit">Save</button></form><a href="/elsewhere">Leave</a>
      <script type="module" src="/js/project-office-reports/training/manage.js"></script>`
  }));
  await page.route(/\/(saved|elsewhere)/, route => fulfillLikePrism(route, { contentType: 'text/html', body: 'ok' }));
  await page.goto('/training-editor');
  await expect(page.locator('#rosterBody tr')).toHaveCount(rows.length);
}

const box = (page, person, field) => page.locator('#rosterBody tr').nth(person).locator(`[data-field="${field}"]`);

test('a refused save marks the box at fault until it is corrected', async ({ page }) => {
  await open(page, { errors: [{ index: 1, field: 'unitName', message: 'Person 2: enter the unit.' }] });
  await expect(page.locator('[data-training-refused]')).toBeFocused();
  await expect(box(page, 1, 'unitName')).toHaveAttribute('aria-invalid', 'true');
  await expect(box(page, 0, 'unitName')).not.toHaveAttribute('aria-invalid', 'true');
  await box(page, 1, 'unitName').fill('Demo Unit');
  await expect(box(page, 1, 'unitName')).not.toHaveAttribute('aria-invalid', 'true');
});

test('totals only starts from the roster and asks before removing the names', async ({ page }) => {
  await open(page);
  await page.evaluate(() => { window.asked = []; window.PrismConfirm = { show: options => { window.asked.push(options.message); const answer = window.answer; return new Promise(done => setTimeout(() => done(answer))); } }; });
  await page.getByLabel('Totals only').check();
  await expect(page.locator('[data-legacy-loses]')).toHaveText('Saving will remove the 2 people listed.');
  await expect(page.locator('[name="Input.LegacyOfficerCount"]')).toHaveValue('1');
  await expect(page.locator('[name="Input.LegacyOrCount"]')).toHaveValue('1');

  await page.getByRole('button', { name: 'Save' }).click();
  await expect.poll(() => page.evaluate(() => window.asked.length)).toBe(1);
  expect(page.url()).toContain('/training-editor');

  await page.evaluate(() => { window.answer = true; });
  await page.getByRole('button', { name: 'Save' }).click();
  await page.waitForURL(/\/saved/);
});

test('leaving asks only when something was typed', async ({ page }) => {
  const asked = [];
  page.on('dialog', dialog => { asked.push(dialog.type()); return dialog.accept(); });
  await open(page);
  await page.getByText('Leave').click();
  await page.waitForURL(/elsewhere/);
  expect(asked).toEqual([]);

  await open(page);
  await box(page, 0, 'name').fill('Demo Changed');
  await page.getByText('Leave').click();
  await page.waitForURL(/elsewhere/);
  expect(asked).toEqual(['beforeunload']);

  await open(page);
  await box(page, 0, 'name').fill('Demo Changed');
  await page.getByRole('button', { name: 'Save' }).click();
  await page.waitForURL(/\/saved/);
  expect(asked).toHaveLength(1);
});

const paste = (page, person, field, text) => box(page, person, field).evaluate((element, value) => {
  const data = new DataTransfer();
  data.setData('text/plain', value);
  element.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true }));
}, text);
const sent = page => page.locator('[name="Input.RosterPayload"]').evaluate(input =>
  JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(input.value), c => c.charCodeAt(0))))
    .map(row => [row.armyNumber, row.rank, row.name, row.unitName, row.category].join('|')));

test('the category follows the rank until another is chosen', async ({ page }) => {
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  for (const [rank, category] of [['Lt Col', '0'], ['NB SUB', '1'], ['Sub (AIG)', '1'], ['Hav', '2'], ['Nb Sub', '1'], ['Slt', '1']]) {
    await box(page, 0, 'rank').fill(rank);
    await expect(box(page, 0, 'category')).toHaveValue(category);
  }
  await box(page, 0, 'category').selectOption('2');
  await box(page, 0, 'rank').fill('Capt');
  await expect(box(page, 0, 'category')).toHaveValue('2');
});

test('rows copied from Excel fill the roster', async ({ page }) => {
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await paste(page, 0, 'armyNumber', 'D-1\tNb Sub\tDemo One\tDemo Unit\r\nD-2\tHav\t"Demo\nTwo"\tDemo Unit\r\n');
  expect(await sent(page)).toEqual(['D-1|Nb Sub|Demo One|Demo Unit|1', 'D-2|Hav|Demo Two|Demo Unit|2']);
  await expect(page.locator('#rosterStatus')).toContainText('2 rows pasted');

  // One column, down from the box that was clicked.
  await paste(page, 0, 'unitName', 'Unit A\nUnit B\nUnit C');
  expect((await sent(page)).map(row => row.split('|')[3])).toEqual(['Unit A', 'Unit B', 'Unit C']);

  // An empty cell keeps its place: the unit after it goes to the third person, not the second.
  await paste(page, 0, 'unitName', 'Unit D\r\n\r\nUnit F\r\n');
  await expect(box(page, 0, 'unitName')).toHaveValue('Unit D');
  await expect(box(page, 1, 'unitName')).toHaveValue('');
  await expect(box(page, 2, 'unitName')).toHaveValue('Unit F');
  await expect(page.locator('#rosterBody tr')).toHaveCount(3);
  await expect(page.locator('#rosterStatus')).toContainText('2 rows pasted');

  // With headings, in any order and with a serial number; the category given wins over the rank.
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await paste(page, 0, 'armyNumber', 'S No\tRank\tName\tArmy No.\tUnit\tCategory\n1\tCapt\tDemo One\tD-1\tDemo Unit\tJCO\n2\tNk\tDemo Two\tD-2\tDemo Unit\tOR\n');
  expect(await sent(page)).toEqual(['D-1|Capt|Demo One|Demo Unit|1', 'D-2|Nk|Demo Two|Demo Unit|2']);

  // Without headings a serial number column is dropped.
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await paste(page, 0, 'armyNumber', '1\tD-1\tCapt\tDemo One\tDemo Unit\n2\tD-2\tNk\tDemo Two\tDemo Unit');
  expect(await sent(page)).toEqual(['D-1|Capt|Demo One|Demo Unit|0', 'D-2|Nk|Demo Two|Demo Unit|2']);

  // Also when filtering or sorting left gaps in the serial numbers.
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await paste(page, 0, 'armyNumber', '7\tD-1\tCapt\tDemo One\tDemo Unit\n3\tD-3\tHav\tDemo Three\tDemo Unit');
  expect(await sent(page)).toEqual(['D-1|Capt|Demo One|Demo Unit|0', 'D-3|Hav|Demo Three|Demo Unit|2']);

  // Also past 999; but army numbers that follow each other are not serial numbers.
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await paste(page, 0, 'armyNumber', '999\tD-1\tCapt\tDemo One\tDemo Unit\n1000\tD-2\tNk\tDemo Two\tDemo Unit');
  expect(await sent(page)).toEqual(['D-1|Capt|Demo One|Demo Unit|0', 'D-2|Nk|Demo Two|Demo Unit|2']);

  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await paste(page, 0, 'armyNumber', '501\tCapt\tDemo One\tDemo Unit\tOfficer\n502\tNk\tDemo Two\tDemo Unit\tOR');
  expect(await sent(page)).toEqual(['501|Capt|Demo One|Demo Unit|0', '502|Nk|Demo Two|Demo Unit|2']);
});

test('a paste of 300 people counts the roster once', async ({ page }) => {
  await open(page, { rows: [] });
  await page.getByText('Add person').click();
  await page.evaluate(() => {
    window.counts = 0;
    const payload = document.querySelector('[name="Input.RosterPayload"]');
    const value = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');
    Object.defineProperty(payload, 'value', { get() { return value.get.call(this); }, set(next) { window.counts += 1; value.set.call(this, next); } });
  });
  await paste(page, 0, 'armyNumber', Array.from({ length: 300 }, (_, i) => `D-${i}\tNb Sub\tDemo ${i}\tDemo Unit`).join('\n'));
  expect(await sent(page)).toHaveLength(300);
  expect(await page.evaluate(() => window.counts)).toBeLessThan(5);
});

test('Enter goes to the next person, the unit above is offered, and a removal can be undone', async ({ page }) => {
  await open(page);
  await box(page, 0, 'name').press('Enter');
  await expect(box(page, 1, 'name')).toBeFocused();
  await box(page, 1, 'unitName').focus();
  await expect(box(page, 1, 'unitName')).toHaveValue('Demo Unit');
  await box(page, 1, 'unitName').press('Enter');
  await expect(box(page, 2, 'armyNumber')).toBeFocused();
  expect(page.url()).toContain('/training-editor');

  await page.locator('#rosterBody [data-action="delete"]').first().click();
  await expect(page.locator('#rosterStatus')).toContainText('Hav Demo One removed.');
  expect(await sent(page)).toHaveLength(1);
  await page.getByRole('button', { name: 'Undo' }).click();
  expect((await sent(page))[0]).toBe('|Hav|Demo One|Demo Unit|2');
});

test('a wrong year is questioned before it is saved', async ({ page }) => {
  await open(page);
  await expect(page.locator('[data-training-length]')).toHaveText('7 days');
  await page.locator('[name="Input.EndDate"]').fill('2025-10-13');
  await expect(page.locator('[data-training-length]')).toHaveText('372 days. Please check the month and year.');
  await page.evaluate(() => { window.asked = []; window.PrismConfirm = { show: options => { window.asked.push(options.message); const answer = window.answer; return new Promise(done => setTimeout(() => done(answer))); } }; });
  await page.getByRole('button', { name: 'Save' }).click();
  await expect.poll(() => page.evaluate(() => window.asked)).toEqual(['This training would last 372 days.']);
  await expect(page.locator('[name="Input.EndDate"]')).toBeFocused();
  await page.evaluate(() => { window.answer = true; });
  await page.getByRole('button', { name: 'Save' }).click();
  await page.waitForURL(/\/saved/);
});
