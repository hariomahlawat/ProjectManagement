const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { JSDOM } = require('jsdom');

// SECTION: ESM loader helper for checklist editor module.
async function loadChecklistModule() {
  const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'notebook-checklist-test-'));
  fs.writeFileSync(path.join(tempDir, 'package.json'), '{"type":"module"}');
  const source = fs.readFileSync(path.resolve(__dirname, 'notebook-checklist-editor.js'), 'utf8');
  const autosizeSource = fs.readFileSync(path.resolve(__dirname, 'notebook-textarea-autosize.js'), 'utf8');
  fs.writeFileSync(path.join(tempDir, 'notebook-textarea-autosize.js'), autosizeSource);
  const modulePath = path.join(tempDir, `notebook-checklist-editor-${Date.now()}-${Math.random()}.mjs`);
  fs.writeFileSync(modulePath, source);
  return import(`file://${modulePath}`);
}

// SECTION: DOM setup helper.
async function createEditor(onChange = () => {}) {
  const dom = new JSDOM('<!doctype html><div id="root"></div>', { pretendToBeVisual: true });
  global.window = dom.window;
  global.document = dom.window.document;
  const { createChecklistEditor } = await loadChecklistModule();
  const root = document.getElementById('root');
  return { editor: createChecklistEditor(root, { onChange }), root, dom };
}

test('reconcileRows hydrates server id by client key for next getRows call', async () => {
  const { editor } = await createEditor();
  editor.setRows([{ id: null, clientKey: 'client-row-1', text: 'New item', isDone: false, sortOrder: 0 }]);

  editor.reconcileRows([{ id: 143, clientKey: 'client-row-1', text: 'New item', isDone: false, sortOrder: 0 }], [{ id: null, clientKey: 'client-row-1', text: 'New item', isDone: false, sortOrder: 0 }]);

  assert.equal(editor.getRows()[0].id, 143);
  assert.equal(editor.getRows()[0].clientKey, 'client-row-1');
});

test('reconcileRows retains focus and caret while hydrating id', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ id: null, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }]);
  const input = root.querySelector('[data-checklist-text]');
  input.focus();
  input.setSelectionRange(2, 2);

  editor.reconcileRows([{ id: 144, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }], [{ id: null, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }]);

  assert.equal(document.activeElement, root.querySelector('[data-checklist-text]'));
  assert.equal(document.activeElement.selectionStart, 2);
  assert.equal(editor.getRows()[0].id, 144);
});

test('reconcileRows preserves local text changed after submitted snapshot', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ id: null, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }]);
  root.querySelector('[data-checklist-text]').value = 'Item updated';

  editor.reconcileRows([{ id: 145, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }], [{ id: null, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }]);

  assert.equal(editor.getRows()[0].id, 145);
  assert.equal(editor.getRows()[0].text, 'Item updated');
});

test('reconcileRows does not notify onChange and cause a save loop', async () => {
  let changes = 0;
  const { editor } = await createEditor(() => { changes += 1; });
  editor.setRows([{ id: null, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }]);

  editor.reconcileRows([{ id: 146, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }], [{ id: null, clientKey: 'client-row-1', text: 'Item', isDone: false, sortOrder: 0 }]);

  assert.equal(changes, 0);
});

test('reconcileRows removes stale DOM rows that are absent from authoritative result', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([
    { id: 1, text: 'A', isDone: false, sortOrder: 0 },
    { id: 2, text: 'B', isDone: false, sortOrder: 1 },
    { id: 3, text: 'C', isDone: false, sortOrder: 2 }
  ]);

  editor.reconcileRows([
    { id: 1, text: 'A', isDone: false, sortOrder: 0 },
    { id: 3, text: 'C', isDone: false, sortOrder: 1 }
  ]);

  assert.deepEqual(editor.getRows().map((row) => row.text), ['A', 'C']);
  assert.deepEqual([...root.querySelectorAll('[data-checklist-row] [data-checklist-text]')].map((input) => input.value), ['A', 'C']);
  assert.equal(root.querySelector('[data-row-id="2"]'), null);
});

test('reconcileRows accepts an empty authoritative result and leaves only add control', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ id: 1, text: 'A', isDone: false, sortOrder: 0 }]);

  editor.reconcileRows([], [{ id: 1, text: 'A', isDone: false, sortOrder: 0 }]);

  assert.deepEqual(editor.getRows(), []);
  assert.equal(root.querySelectorAll('[data-checklist-row]').length, 0);
  assert.equal(root.querySelectorAll('[data-checklist-add]').length, 1);
});

test('reconcileRows hydrates duplicate text rows by client key rather than text', async () => {
  const { editor } = await createEditor();
  editor.setRows([
    { id: null, clientKey: 'client-a', text: 'Task', isDone: false, sortOrder: 0 },
    { id: null, clientKey: 'client-b', text: 'Task', isDone: false, sortOrder: 1 }
  ]);

  editor.reconcileRows([
    { id: 21, clientKey: 'client-a', text: 'Task', isDone: false, sortOrder: 0 },
    { id: 22, clientKey: 'client-b', text: 'Task', isDone: false, sortOrder: 1 }
  ], [
    { id: null, clientKey: 'client-a', text: 'Task', isDone: false, sortOrder: 0 },
    { id: null, clientKey: 'client-b', text: 'Task', isDone: false, sortOrder: 1 }
  ]);

  assert.deepEqual(editor.getRows().map((row) => row.id), [21, 22]);
});

test('destroy removes root event listeners before a new editor is created', async () => {
  let changes = 0;
  const { editor, root } = await createEditor(() => { changes += 1; });
  editor.setRows([{ id: 1, text: 'A', isDone: false, sortOrder: 0 }]);
  editor.destroy();

  const { createChecklistEditor } = await loadChecklistModule();
  const second = createChecklistEditor(root, { onChange: () => { changes += 1; } });
  second.setRows([{ id: 1, text: 'A', isDone: false, sortOrder: 0 }]);
  const input = root.querySelector('[data-checklist-text]');
  input.value = 'B';
  input.dispatchEvent(new window.Event('input', { bubbles: true }));

  assert.equal(changes, 1);
});


test('reconcileRows preserves a row added after an empty checklist was submitted', async () => {
  let changes = 0;
  const { editor, root } = await createEditor(() => { changes += 1; });
  const submittedRows = [];

  const added = editor.addRow(null, { clientKey: 'later-empty-row', text: 'Added while saving' });
  const addedClientKey = added.dataset.clientKey;

  editor.reconcileRows([], submittedRows);

  const rows = editor.getRows();
  assert.equal(rows.length, 1);
  assert.equal(rows[0].text, 'Added while saving');
  assert.equal(rows[0].clientKey, addedClientKey);
  assert.equal(rows[0].clientKey, 'later-empty-row');
  assert.equal(root.querySelectorAll('[data-checklist-row]').length, 1);
  assert.equal(root.querySelector('[data-client-key="later-empty-row"]'), added);
  assert.equal(changes, 0);
});

test('reconcileRows preserves row added after dispatch', async () => {
  const { editor } = await createEditor();
  editor.setRows([
    { id: 1, text: 'Submitted', isDone: false, sortOrder: 0 },
    { id: null, clientKey: 'later-row', text: 'Later', isDone: false, sortOrder: 1 }
  ]);

  editor.reconcileRows([
    { id: 1, text: 'Submitted', isDone: false, sortOrder: 0 }
  ], [
    { id: 1, text: 'Submitted', isDone: false, sortOrder: 0 }
  ]);

  assert.deepEqual(editor.getRows().map((row) => row.text), ['Submitted', 'Later']);
});

test('reconcileRows preserves row deleted after dispatch', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([
    { id: 1, text: 'Kept', isDone: false, sortOrder: 0 }
  ]);
  editor.removeRow(root.querySelector('[data-checklist-row]'));

  editor.reconcileRows([
    { id: 1, text: 'Kept', isDone: false, sortOrder: 0 }
  ], [
    { id: 1, text: 'Kept', isDone: false, sortOrder: 0 }
  ]);

  assert.deepEqual(editor.getRows(), []);
});

test('reconcileRows preserves checkbox changed after dispatch', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ id: 1, text: 'Task', isDone: false, sortOrder: 0 }]);
  root.querySelector('[data-checklist-done]').checked = true;

  editor.reconcileRows([
    { id: 1, text: 'Task', isDone: false, sortOrder: 0 }
  ], [
    { id: 1, text: 'Task', isDone: false, sortOrder: 0 }
  ]);

  assert.equal(editor.getRows()[0].isDone, true);
});


test('setReadOnly disables checklist mutation controls without hiding content', async () => {
  let changes = 0;
  const { editor, root } = await createEditor(() => { changes += 1; });
  editor.setRows([{ id: 1, text: 'Visible task', isDone: false, sortOrder: 0 }]);
  editor.setReadOnly(true);

  const text = root.querySelector('[data-checklist-text]');
  const done = root.querySelector('[data-checklist-done]');
  assert.equal(text.value, 'Visible task');
  assert.equal(text.readOnly, true);
  assert.equal(done.disabled, true);
  assert.equal(root.querySelector('[data-checklist-remove]').hidden, true);
  assert.equal(root.querySelector('[data-checklist-add]').hidden, true);

  text.value = 'Attempted change';
  text.dispatchEvent(new window.Event('input', { bubbles: true }));
  done.checked = true;
  done.dispatchEvent(new window.Event('change', { bubbles: true }));
  assert.equal(changes, 0);
  assert.equal(editor.addRow(), null);
});


test('checklist rows use wrapping auto-growing textareas', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ id: 1, text: 'A long checklist item', isDone: false, sortOrder: 0 }]);

  const textarea = root.querySelector('[data-checklist-text]');
  assert.equal(textarea.tagName, 'TEXTAREA');
  assert.equal(textarea.getAttribute('rows'), '1');
  assert.equal(textarea.style.height, '38px');

  Object.defineProperty(textarea, 'scrollHeight', { configurable: true, value: 92 });
  textarea.value = 'A much longer checklist item that wraps over multiple visual lines.';
  textarea.dispatchEvent(new window.Event('input', { bubbles: true }));

  assert.equal(textarea.style.height, '92px');
  assert.equal(textarea.style.overflowY, 'hidden');
});

test('checklist textarea caps excessive growth and enables vertical scrolling', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ text: 'Long item' }]);

  const textarea = root.querySelector('[data-checklist-text]');
  Object.defineProperty(textarea, 'scrollHeight', { configurable: true, value: 260 });
  textarea.dispatchEvent(new window.Event('input', { bubbles: true }));

  assert.equal(textarea.style.height, '150px');
  assert.equal(textarea.style.overflowY, 'auto');
});

test('Enter creates the next checklist row while Shift+Enter remains available for a line break', async () => {
  const { editor, root } = await createEditor();
  editor.setRows([{ text: 'First item' }]);

  const textarea = root.querySelector('[data-checklist-text]');
  const shiftEnter = new window.KeyboardEvent('keydown', { key: 'Enter', shiftKey: true, bubbles: true, cancelable: true });
  textarea.dispatchEvent(shiftEnter);
  assert.equal(shiftEnter.defaultPrevented, false);
  assert.equal(root.querySelectorAll('[data-checklist-row]').length, 1);

  const enter = new window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true });
  textarea.dispatchEvent(enter);
  assert.equal(enter.defaultPrevented, true);
  assert.equal(root.querySelectorAll('[data-checklist-row]').length, 2);
  assert.equal(document.activeElement, root.querySelectorAll('[data-checklist-text]')[1]);
});

test('a line that was emptied and saved is a new line when words are typed in it again', async () => {
  const { editor, root } = await createEditor();
  const all = [{ id: 1, text: 'one' }, { id: 2, text: 'two' }, { id: 3, text: 'three' }];
  editor.setRows(all);
  const second = root.querySelectorAll('[data-checklist-text]')[1];
  second.focus();
  second.value = '';

  editor.reconcileRows([all[0], all[2]], editor.getRows());
  assert.equal(document.activeElement, second, 'the cursor stays in the line');
  second.value = 'new words';

  const rows = editor.getRows();
  assert.deepEqual(rows.map((row) => [row.id, row.text]), [[1, 'one'], [null, 'new words'], [3, 'three']]);
  assert.ok(rows[1].clientKey);
});

test('an empty line put between others stays there when the note is saved', async () => {
  const { editor, root } = await createEditor();
  const all = [{ id: 1, text: 'a' }, { id: 2, text: 'b' }];
  editor.setRows(all);
  const added = editor.addRow(root.querySelector('[data-checklist-row]'));
  const first = editor.addRow(added);

  editor.reconcileRows(all, editor.getRows());
  added.querySelector('[data-checklist-text]').value = 'between';
  first.querySelector('[data-checklist-text]').value = 'and after it';

  assert.deepEqual(editor.getRows().map((row) => row.text), ['a', 'between', 'and after it', 'b']);
});

async function paste(value, text, { selection } = {}) {
  const { editor, root, dom } = await createEditor();
  editor.setRows([{ id: 1, text: value, isDone: false }, { id: 2, text: 'last', isDone: false }]);
  const input = root.querySelector('[data-checklist-text]');
  input.setSelectionRange(...(selection || [value.length, value.length]));
  const event = new dom.window.Event('paste', { bubbles: true, cancelable: true });
  event.clipboardData = { getData: () => text };
  input.dispatchEvent(event);
  return { rows: editor.getRows(), handled: event.defaultPrevented };
}

test('a pasted list becomes one line for each of its lines, with its ticks', async () => {
  const { rows } = await paste('', '- milk\r\n\r\n• bread\n☑ eggs\n2. tea');
  assert.deepEqual(rows.map((row) => [row.text, row.isDone]), [['milk', false], ['bread', false], ['eggs', true], ['2. tea', false], ['last', false]]);
  assert.equal(rows[0].id, 1);
});

test('text around the place of pasting stays, and an ordinary paste is left to the browser', async () => {
  const { rows } = await paste('buy now', 'milk\nbread', { selection: [4, 4] });
  assert.deepEqual(rows.map((row) => row.text), ['buy milk', 'breadnow', 'last']);
  assert.equal((await paste('buy ', 'milk')).handled, false);
});

test('a pasted line longer than one box loses no word', async () => {
  const words = Array.from({ length: 200 }, (_, index) => `word${index}`).join(' ');
  const { rows } = await paste('', words);
  assert.ok(rows.length > 2);
  assert.ok(rows.every((row) => row.text.length <= 500));
  assert.equal(rows.slice(0, -1).map((row) => row.text).join(' '), words);
});

test('a save answer does not move lines that are already in place', async () => {
  const { editor, root } = await createEditor();
  const rows = [{ id: 1, text: 'one', isDone: false }, { id: 2, text: 'two', isDone: false }];
  editor.setRows(rows);
  let moved = 0;
  const original = root.insertBefore.bind(root);
  root.insertBefore = (...args) => { moved += 1; return original(...args); };
  editor.reconcileRows(rows, editor.getRows());
  assert.equal(moved, 0);
  editor.reconcileRows([rows[1], rows[0]], editor.getRows());
  assert.deepEqual([...root.querySelectorAll('[data-checklist-text]')].map((input) => input.value), ['two', 'one']);
});

test('text turned into a checklist keeps every word within the limit of a line', async () => {
  const built = await require('esbuild').build({ entryPoints: [path.resolve(__dirname, 'notebook-editor.js')], bundle: true, write: false, format: 'cjs' });
  const module = { exports: {} };
  new Function('module', 'exports', built.outputFiles[0].text)(module, module.exports);
  const long = Array.from({ length: 200 }, (_, index) => `word${index}`).join(' ');
  const { checklistRows } = module.exports.fitDraftToType({ type: 'Note', body: `short\n${long}`, checklistRows: [] }, 'Checklist');
  assert.equal(checklistRows[0].text, 'short');
  assert.ok(checklistRows.every((row) => row.text.length <= 500));
  assert.equal(checklistRows.slice(1).map((row) => row.text).join(' '), long);
});

test('pasting more lines than a checklist can have changes nothing and says why', async () => {
  const dom = new JSDOM('<!doctype html><div id="root"></div>', { pretendToBeVisual: true });
  global.window = dom.window;
  global.document = dom.window.document;
  const { createChecklistEditor } = await loadChecklistModule();
  const root = document.getElementById('root');
  const refused = [];
  const editor = createChecklistEditor(root, { onRefused: (message) => refused.push(message) });
  editor.setRows([{ id: 1, text: 'keep', isDone: false }, { id: null, text: '', isDone: false }]);
  const pasteLines = (count) => {
    const event = new dom.window.Event('paste', { bubbles: true, cancelable: true });
    event.clipboardData = { getData: () => Array.from({ length: count }, (_, index) => `line ${index}`).join('\n') };
    root.querySelectorAll('[data-checklist-text]')[1].dispatchEvent(event);
  };
  pasteLines(200);
  assert.match(refused[0], /at most 200/);
  assert.deepEqual(editor.getRows().map((row) => row.text), ['keep']);
  pasteLines(199);
  assert.equal(editor.getRows().length, 200);
  assert.equal(refused.length, 1);
});
