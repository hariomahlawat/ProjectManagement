const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { JSDOM } = require('jsdom');

const settle = () => new Promise((resolve) => setTimeout(resolve, 5));

async function openManager(labels, renameLabel) {
  const markup = fs.readFileSync(path.resolve(__dirname, '../../../Pages/Notebook/_NotebookLabelManager.cshtml'), 'utf8').replace(/^.*@model.*$/m, '');
  const { window } = new JSDOM(`<button id="opener"></button>${markup}<dialog></dialog>`, { url: 'https://prism.test/Notebook' });
  const { document } = window;
  const calls = [];
  const toasts = [];
  const source = fs.readFileSync(path.join(__dirname, 'notebook-label-manager.js'), 'utf8')
    .replace(/^\uFEFF/, '').replace(/^import .*$/gm, '').replace('export function', 'function');
  const context = vm.createContext({
    document, window, location: window.location, URL, queueMicrotask, Promise, module: {},
    NotebookApi: { renameLabel: (id, name) => { calls.push([id, name]); return renameLabel(id, name); } },
    announceNotebookLabelChange() {}, confirmNotebookAction: async () => true, showNotebookToast: (toast) => toasts.push(toast.message),
    getNotebookLabelCatalog: () => labels, refreshNotebookLabelCatalog: async () => labels, setNotebookLabelCatalog() {},
    normaliseLabelName: (value) => String(value ?? '').trim().replace(/\s+/g, ' ')
  });
  vm.runInContext(`${source}\nmodule.exports = initNotebookLabelManager;`, context);
  const root = document.querySelector('[data-notebook-label-manager]');
  document.querySelector('#opener').focus();
  const manager = context.module.exports(root);
  await manager.open();
  await settle();
  const names = () => [...root.querySelectorAll('[data-label-id] input')];
  const press = (target, key) => target.dispatchEvent(new window.KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
  const type = (input, value) => { input.focus(); input.value = value; input.dispatchEvent(new window.Event('input', { bubbles: true })); };
  const leave = (input) => { input.dispatchEvent(new window.Event('change', { bubbles: true })); input.blur(); };
  return { document, root, names, press, type, leave, calls, toasts, feedback: () => root.querySelector('[data-label-manager-feedback]').textContent };
}

const LABELS = [{ id: 1, name: 'Admin', count: 2 }, { id: 2, name: 'Ideas', count: 1 }];
const renamed = async (id, name) => ({ labels: LABELS.map((label) => (label.id === id ? { ...label, name } : label)) });

test('Enter saves a new label name, and the tick shows only while the name is changed', async () => {
  const ui = await openManager(LABELS, renamed);
  const [first] = ui.names();
  const tick = first.parentElement.querySelector('[data-label-rename]');
  assert.equal(tick.hidden, true);

  ui.type(first, 'Office');
  assert.equal(tick.hidden, false);
  ui.press(first, 'Enter');
  await settle();

  assert.deepEqual(ui.calls, [[1, 'Office']]);
  assert.equal(tick.hidden, true);
  assert.equal(ui.feedback(), 'Label updated.');
});

test('leaving the box saves once and keeps what is being typed in the next row', async () => {
  const ui = await openManager(LABELS, renamed);
  const [first, second] = ui.names();
  ui.type(first, 'Office');
  ui.leave(first);
  ui.type(second, 'Ideas for');
  await settle();

  assert.deepEqual(ui.calls, [[1, 'Office']]);
  assert.equal(ui.names()[1], second);
  assert.equal(second.value, 'Ideas for');
});

test('a refused name goes back to the old one and says why', async () => {
  const ui = await openManager(LABELS, async () => { throw new Error('Not allowed.'); });
  const [first] = ui.names();
  ui.type(first, 'Office');
  ui.press(first, 'Enter');
  await settle();
  assert.equal(first.value, 'Admin');
  assert.equal(ui.feedback(), 'Not allowed.');

  ui.type(first, '  ');
  ui.press(first, 'Enter');
  await settle();
  assert.equal(first.value, 'Admin');
  assert.equal(ui.calls.length, 1);
});

test('Escape first undoes a changed name, then closes the window and returns to its button', async () => {
  const ui = await openManager(LABELS, renamed);
  const [first] = ui.names();
  ui.type(first, 'Office');
  ui.press(first, 'Escape');
  assert.equal(first.value, 'Admin');
  assert.equal(ui.root.hidden, false);

  ui.document.querySelector('dialog').setAttribute('open', '');
  ui.press(first, 'Escape');
  assert.equal(ui.root.hidden, false, 'a question on top closes by itself');

  ui.document.querySelector('dialog').removeAttribute('open');
  ui.press(first, 'Escape');
  assert.equal(ui.root.hidden, true);
  assert.equal(ui.document.activeElement.id, 'opener');
  assert.deepEqual(ui.calls, []);
});

test('Tab stays inside the window', async () => {
  const ui = await openManager(LABELS, renamed);
  const stops = [...ui.root.querySelectorAll('section input, section button')].filter((element) => !element.hidden);
  stops.at(-1).focus();
  ui.press(stops.at(-1), 'Tab');
  assert.equal(ui.document.activeElement, stops[0]);
});
