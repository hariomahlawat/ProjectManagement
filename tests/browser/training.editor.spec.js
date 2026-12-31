'use strict';

// Recording a training (docs/ux/training.md): the script of /Training/Manage on a small copy of its
// form. The server side is tested in ProjectManagement.Tests (ManageModelTests).

const { test, expect } = require('./test');
const { fulfillLikePrism } = require('./helpers');

const encode = rows => Buffer.from(JSON.stringify(rows), 'utf8').toString('base64');
const counters = ['HasRoster', 'CounterOfficers', 'CounterJcos', 'CounterOrs', 'CounterTotal', 'CounterSource', 'RosterPayload'];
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
      <textarea name="Input.Notes"></textarea>
      <input type="checkbox" name="Input.IsLegacyRecord" value="true" aria-label="Totals only">
      <div data-legacy-fields>${['Officer', 'Jco', 'Or'].map(name => `<input name="Input.Legacy${name}Count" value="0">`).join('')}</div>
      <p data-legacy-hint><strong data-legacy-loses class="d-none"></strong></p>
      <div data-legacy-roster><span id="rosterTotalCount"></span>
        <div id="trainingRosterContext" data-rows="${encode(rows)}" data-errors='${JSON.stringify(errors)}'>
          <table><tbody id="rosterBody"></tbody></table><button type="button" id="btnAddRosterRow">Add person</button></div></div>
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
