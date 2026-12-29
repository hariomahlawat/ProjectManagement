const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const source = fs.readFileSync(path.join(__dirname, 'notebook-rail-sheet.js'), 'utf8').replace('export function', 'function');

test('the sheet holds the whole menu as the rail shows it now', () => {
  const item = (view, text, extra = '') => `<a class="notebook-rail__item" href="/Notebook?view=${view}" ${extra}><span>${text}</span><b data-notebook-count="${view}">1</b></a>`;
  const dom = new JSDOM(`<div class="shell"><aside class="notebook-rail">${item('home', 'All Notes')}${item('overdue', 'Overdue', 'hidden')}
    <div><div class="labels"><a class="notebook-rail__item notebook-rail__item--label" href="/Notebook?view=labels&tag=trash"><span>trash</span></a></div></div>
    ${item('trash', 'Trash')}<div><button data-notebook-rail-more></button></div></aside><dialog data-notebook-rail-sheet></dialog></div>`, { runScripts: 'outside-only' });
  const { document } = dom.window;
  const sheet = document.querySelector('dialog');
  sheet.showModal = () => { sheet.open = true; };
  sheet.close = () => { sheet.open = false; };
  let managerOpened = 0;
  dom.window.eval(`${source}; window.init = initNotebookRailSheet;`);
  dom.window.init(document.querySelector('.shell'), { openLabelManager: () => { managerOpened += 1; } });
  const open = () => document.querySelector('[data-notebook-rail-more]').click();
  const links = () => [...sheet.querySelectorAll('a span')].map((node) => node.textContent);

  open();
  assert.equal(sheet.open, true);
  assert.deepEqual(links(), ['All Notes', 'trash', 'Trash']);
  assert.equal(sheet.querySelector('[data-notebook-count]'), null, 'live counts are updated in the rail only');

  sheet.querySelector('[aria-label="Edit labels"]').click();
  assert.deepEqual([sheet.open, managerOpened], [false, 1]);

  document.querySelector('.labels').innerHTML = '';
  open();
  assert.deepEqual(links(), ['All Notes', 'Trash']);
  assert.ok(sheet.querySelector('[aria-label="Create label"]'));
});
