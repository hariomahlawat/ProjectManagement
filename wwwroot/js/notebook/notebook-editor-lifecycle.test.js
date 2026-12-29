const { test, before, afterEach } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const esbuild = require('esbuild');
const { JSDOM } = require('jsdom');

// The real editor with its real modules; only the server is played by the test.
const root = path.resolve(__dirname, '../../..');
let code;
before(async () => {
  const built = await esbuild.build({ entryPoints: [path.join(__dirname, 'notebook-editor.js')], bundle: true, write: false, format: 'iife', globalName: 'NotebookEditor' });
  code = built.outputFiles[0].text;
});

const V1 = '11111111-1111-4111-8111-111111111111';
const V2 = '22222222-2222-4222-8222-222222222222';
const V3 = '33333333-3333-4333-8333-333333333333';
const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

let current;
afterEach(() => { current?.window.close(); current = null; });

async function openEditor({ item, answer, beforeAnswer, confirm = true, storedDraft = null }) {
  const part = (name) => fs.readFileSync(path.join(root, `Pages/Notebook/${name}.cshtml`), 'utf8');
  const template = part('_NotebookEditorTemplate')
    .replace(/<partial name="_NotebookColourPicker"[^>]*>/, '<div data-notebook-colour-picker><button data-colour-picker-toggle></button><div data-colour-picker-popover hidden><button data-colour-choice="green"></button></div></div>')
    .replace(/<partial name="_NotebookLabelPicker"[^>]*>/, part('_NotebookLabelPicker'));
  const dom = new JSDOM(`<!doctype html><body><div class="notebook-shell"></div>
    <div id="notebook-antiforgery-token"><input name="__RequestVerificationToken" value="token"></div>${template}</body>`,
  { url: 'https://prism.test/Notebook', runScripts: 'outside-only', pretendToBeVisual: true });
  current = dom;
  const { window } = dom;
  const note = {
    title: 'Plan', body: 'Original text', type: 'Note', version: V1, accessLevel: 'Owner', checklistRows: [], labels: [],
    updatedAtUtc: '2026-12-29T05:00:00Z', ...item, id: 'note-1'
  };
  const server = { note, calls: [], confirms: [] };
  Object.assign(window, { TextEncoder, Headers, structuredClone });
  window.PrismConfirm = { show: async (options) => { server.confirms.push(options); return confirm; } };
  window.fetch = async (url, options = {}) => {
    const call = { url, method: options.method, body: options.body ? JSON.parse(options.body) : null, keepalive: options.keepalive === true };
    server.calls.push(call);
    if (call.method !== 'GET') await beforeAnswer?.();
    const reply = (call.method !== 'GET' && answer?.(call, server)) || { status: 200, json: call.method === 'GET' ? (server.others?.[url.split('/').at(-1)] ?? server.note) : null };
    if (!reply.json) {
      server.note = { ...server.note, ...call.body, version: V3 };
      reply.json = { item: server.note, cardHtml: '<article></article>' };
    }
    return new Response(JSON.stringify(reply.json), { status: reply.status, headers: { 'content-type': 'application/json' } });
  };
  if (storedDraft) window.sessionStorage.setItem('notebook-draft:note-1', JSON.stringify(storedDraft));
  window.eval(`${code}; window.NotebookEditor = NotebookEditor;`);
  const board = { findCard: () => null, upsertCard: () => {} };
  const editor = window.NotebookEditor.initNotebookEditor(board, 'home', {});
  await editor.open('note-1');
  const find = (selector) => window.document.querySelector(`[data-notebook-editor]:not(template *) ${selector}`);
  const type = (selector, value) => {
    find(selector).value = value;
    find(selector).dispatchEvent(new window.Event('input', { bubbles: true }));
  };
  const leaving = () => {
    const event = new window.Event('beforeunload', { cancelable: true });
    window.dispatchEvent(event);
    return event.defaultPrevented;
  };
  return { window, editor, server, find, type, leaving, draft: () => JSON.parse(window.sessionStorage.getItem('notebook-draft:note-1')) };
}

test('applying a setting after a conflict keeps the newer text of the note', async () => {
  const t = await openEditor({
    answer: (call, server) => {
      if (!call.url.endsWith('/colour') || call.body.version !== V1) return null;
      server.note = { ...server.note, body: 'Text improved by a colleague', version: V2 };
      // An older server answers with its own field names; the editor must not depend on them.
      return { status: 409, json: { code: 'notebook_concurrency_conflict', message: 'Changed', currentVersion: V2, currentItem: { id: 'note-1', title: 'Plan', bodyMarkdown: 'Text improved by a colleague', type: 'Note', version: V2, accessLevel: 'Owner' } } };
    }
  });
  t.find('[data-colour-choice="green"]').click();
  await wait(30);
  assert.equal(t.find('[data-notebook-conflict]').hidden, false);

  t.find('[data-notebook-use-local]').click();
  await wait(30);

  assert.equal(t.find('[data-modal-body]').value, 'Text improved by a colleague');
  assert.equal(t.server.calls.at(-1).body.version, V2);
  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
});

test('"Use my changes" works when the other person deleted a row, and refuses a changed type', async () => {
  const rows = [{ id: 1, text: 'Kept', isDone: false }, { id: 2, text: 'Deleted by the other', isDone: true }];
  const run = async (latest) => {
    const t = await openEditor({
      item: { type: 'Checklist', checklistRows: rows },
      answer: (call, server) => {
        if (call.body.version !== V1) return null;
        server.note = { ...server.note, ...latest, version: V2 };
        return { status: 409, json: { code: 'notebook_concurrency_conflict', message: 'Changed', currentVersion: V2 } };
      }
    });
    t.type('[data-modal-body]', 'Mine');
    await t.editor.requestClose();
    t.find('[data-notebook-use-local]').click();
    await wait(30);
    return t;
  };

  const saved = (await run({ checklistRows: [rows[0]] })).server.calls.at(-1).body;
  assert.equal(saved.version, V2);
  assert.deepEqual(saved.checklistRows.map((row) => [row.id, row.text, row.isDone]), [[1, 'Kept', false], [null, 'Deleted by the other', true]]);

  const refused = await run({ type: 'Note', checklistRows: [], body: 'Kept' });
  assert.match(refused.find('[data-notebook-conflict-message]').textContent, /shown or hidden meanwhile/);
  assert.equal(refused.find('[data-modal-body]').value, 'Mine');
});

test('leaving the page within the autosave delay sends what was typed', async () => {
  const t = await openEditor({});
  t.type('[data-modal-body]', 'Typed just before leaving');
  assert.equal(t.leaving(), false, 'nothing would be lost, so no question');
  t.window.dispatchEvent(new t.window.Event('pagehide'));
  await wait(0);

  const save = t.server.calls.at(-1);
  assert.match(save.url, /\/content$/);
  assert.equal(save.body.body, 'Typed just before leaving');
  assert.equal(save.keepalive, true);
});

test('text typed while an earlier save is still running asks before leaving', async () => {
  let answerNow;
  const held = new Promise((resolve) => { answerNow = resolve; });
  const t = await openEditor({ beforeAnswer: () => held });
  t.type('[data-modal-body]', 'First');
  t.window.dispatchEvent(new t.window.Event('pagehide'));
  await wait(0);
  assert.equal(t.leaving(), false, 'the running save carries everything');
  t.type('[data-modal-body]', 'First and second');
  assert.equal(t.leaving(), true, 'the second part has to wait');

  answerNow();
  await wait(900);
  assert.equal(t.server.note.body, 'First and second');
  assert.equal(t.leaving(), false);
});

test('text too long to send while the page closes asks before leaving', async () => {
  const t = await openEditor({ item: { type: 'Checklist', checklistRows: [] } });
  t.type('[data-modal-body]', 'ह'.repeat(19_900)); // 3 bytes a letter
  assert.equal(t.leaving(), false);
  t.type('[data-modal-title]', 'ह'.repeat(200));
  assert.equal(t.leaving(), true);
});

test('closing after a refused save asks first and keeps the text', async () => {
  const t = await openEditor({ confirm: false, answer: () => ({ status: 400, json: { code: 'x', message: 'The note was refused.' } }) });
  t.type('[data-modal-body]', 'Typed but refused');
  await t.editor.requestClose();

  assert.equal(t.editor.isOpen(), true);
  assert.equal(t.server.confirms.length, 1);
  assert.match(t.server.confirms[0].message, /not saved\. The note was refused\./);
  assert.equal(t.find('[data-modal-body]').value, 'Typed but refused');
  assert.equal(t.draft().body, 'Typed but refused');
  assert.equal(t.leaving(), true, 'leaving the page asks as well');
});

test('closing without saving is possible and keeps the text for the next opening', async () => {
  const t = await openEditor({ answer: () => ({ status: 404, json: { code: 'x', message: 'Gone' } }) });
  t.type('[data-modal-body]', 'Typed but refused');
  await t.editor.requestClose();

  assert.equal(t.editor.isOpen(), false);
  assert.equal(t.draft().body, 'Typed but refused');
});

test('Back during a failed save keeps the note open and its address', async () => {
  const t = await openEditor({ confirm: false, answer: () => ({ status: 400, json: { code: 'x', message: 'No' } }) });
  t.type('[data-modal-body]', 'Typed');
  t.window.history.replaceState(null, '', '/Notebook');
  await t.editor.requestClose({ fromHistory: true });

  assert.equal(t.editor.isOpen(), true);
  assert.match(t.window.location.search, /note=note-1/);
});

test('a second Escape while the question shows does not ask twice', async () => {
  const t = await openEditor({ confirm: false, answer: () => ({ status: 400, json: { code: 'x', message: 'No' } }) });
  t.type('[data-modal-body]', 'Typed');
  await Promise.all([t.editor.requestClose(), t.editor.requestClose()]);
  assert.equal(t.server.confirms.length, 1);
});

test('a kept draft that did reach the server is dropped without a question', async () => {
  const t = await openEditor({
    item: { title: 'Untitled', body: 'Sent while leaving', version: V2 },
    storedDraft: { title: '', body: 'Sent while leaving ', checklistRows: [], sourceVersion: V1 }
  });
  assert.equal(t.server.confirms.length, 0);
  assert.equal(t.draft(), null);
});

test('a kept checklist draft of a note that is plain text now comes back as lines of text', async () => {
  const t = await openEditor({
    item: { body: 'Old text', version: V2 },
    storedDraft: { title: 'Plan', type: 'Checklist', body: '', checklistRows: [{ text: 'Milk', isDone: true }, { text: 'Bread' }], sourceVersion: V1 }
  });
  assert.equal(t.find('[data-modal-body]').value, 'Milk\nBread');
});

test('a normal close saves and asks nothing', async () => {
  const t = await openEditor({ confirm: false });
  t.type('[data-modal-body]', 'Saved on close');
  await t.editor.requestClose();
  assert.equal(t.editor.isOpen(), false);
  assert.equal(t.server.note.body, 'Saved on close');
  assert.equal(t.server.confirms.length, 0);
  assert.equal(t.draft(), null);
});

const checklistServer = (rows) => {
  let nextId = 10;
  let version = 0;
  const versions = [V2, V3, '44444444-4444-4444-8444-444444444444', '55555555-5555-4555-8555-555555555555'];
  return (call, server) => {
    const known = new Set(server.note.checklistRows.map((row) => row.id));
    if (call.body.checklistRows.some((row) => row.id !== null && !known.has(row.id))) return { status: 400, json: { code: 'notebook_validation_failed', message: 'Checklist row ids must belong to the notebook item.' } };
    if (!call.body.title && !call.body.checklistRows.length) return { status: 400, json: { code: 'notebook_validation_failed', message: 'Enter a title, note or at least one checklist item.' } };
    server.note = { ...server.note, title: call.body.title, version: versions[version++], checklistRows: call.body.checklistRows.map((row) => ({ ...row, id: row.id ?? nextId++ })) };
    return { status: 200, json: { item: server.note, cardHtml: '<article></article>' } };
  };
};
const typeRow = (t, index, text) => {
  const box = t.window.document.querySelectorAll('[data-notebook-editor]:not(template *) [data-checklist-text]')[index];
  box.value = text;
  box.dispatchEvent(new t.window.Event('input', { bubbles: true }));
};
const three = () => [{ id: 1, text: 'one', isDone: false }, { id: 2, text: 'two', isDone: false }, { id: 3, text: 'three', isDone: false }];

test('a checklist line emptied and typed again is saved, also when it is typed during the save', async () => {
  for (const during of [false, true]) {
    let release;
    const t = await openEditor({ item: { type: 'Checklist', body: '', checklistRows: three() }, answer: checklistServer(), beforeAnswer: () => (during && !release ? new Promise((resolve) => { release = resolve; }) : null) });
    typeRow(t, 1, '');
    await wait(900);
    if (!during) await wait(50);
    typeRow(t, 1, 'new words');
    release?.();
    await wait(1000);
    assert.deepEqual(t.server.note.checklistRows.map((row) => row.text), ['one', 'new words', 'three'], during ? 'during the save' : 'after the save');
    t.window.close();
  }
});

test('after a refused checklist save, a corrected line is saved without more ado', async () => {
  const t = await openEditor({ item: { type: 'Checklist', title: 'Untitled', body: '', checklistRows: [{ id: 1, text: 'only', isDone: false }] }, answer: checklistServer() });
  typeRow(t, 0, '');
  await wait(900);
  assert.equal(t.server.note.checklistRows[0].text, 'only', 'refused');
  typeRow(t, 0, 'better');
  await wait(900);
  assert.equal(t.server.note.checklistRows[0].text, 'better');
});

test('a save whose answer was lost is not taken for somebody else\'s change', async () => {
  let lost = false;
  const t = await openEditor({
    answer: (call, server) => {
      if (!lost) { lost = true; server.note = { ...server.note, ...call.body, version: V2 }; throw new TypeError('Failed to fetch'); }
      if (call.body.version !== server.note.version) return { status: 409, json: { code: 'notebook_concurrency_conflict', message: 'Changed', currentVersion: V2, currentItem: server.note } };
      return null;
    }
  });
  t.type('[data-modal-body]', 'First words');
  await wait(900);
  t.type('[data-modal-body]', 'First words and more');
  await wait(900);

  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
  assert.equal(t.server.note.body, 'First words and more');
});

test('words typed while a colour is being saved wait for it and cause no conflict', async () => {
  const t = await openEditor({
    beforeAnswer: () => wait(t0.colour ? 0 : 1300),
    answer: (call, server) => {
      if (call.body.version !== server.note.version) return { status: 409, json: { code: 'notebook_concurrency_conflict', message: 'Changed', currentVersion: server.note.version, currentItem: server.note } };
      server.note = { ...server.note, ...call.body, version: call.url.endsWith('/colour') ? V2 : V3 };
      t0.colour = true;
      return { status: 200, json: { item: server.note, cardHtml: '<article></article>' } };
    }
  });
  t.find('[data-colour-choice="green"]').click();
  await wait(20);
  t.type('[data-modal-body]', 'Typed meanwhile');
  await wait(1700);

  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
  assert.equal(t.server.note.body, 'Typed meanwhile');
  assert.equal(t.server.note.version, V3);
});
const t0 = { colour: false };

const CONFLICT = { code: 'notebook_concurrency_conflict', message: 'Changed' };
const saved = (server, change, version) => {
  server.note = { ...server.note, ...change, version };
  return { status: 200, json: { item: server.note, cardHtml: '<article></article>' } };
};
const VERSIONS = [V1, V2, V3, '44444444-4444-4444-8444-444444444444', '55555555-5555-4555-8555-555555555555'];
// Refuses an old version, as the real server does, and gives every change a new one.
const strictServer = (before = () => null) => (call, server) => {
  const special = before(call, server);
  if (special) return special;
  if (call.body.version !== server.note.version) return { status: 409, json: CONFLICT };
  const { version, ...change } = call.body;
  return saved(server, change, VERSIONS[VERSIONS.indexOf(version) + 1]);
};

test('the late answer to a setting does not touch the note opened after it', async () => {
  let slow = true;
  const t = await openEditor({ beforeAnswer: () => wait(slow ? 150 : 0), answer: (call, server) => (call.url.includes('note-1') ? strictServer()(call, server) : null) });
  t.server.others = { 'note-2': { ...t.server.note, id: 'note-2', title: 'Second', body: 'Second text' } };
  t.find('[data-modal-pin]').click();
  await wait(20);
  await t.editor.requestClose();
  await t.editor.open('note-2');
  await wait(200);
  slow = false;

  assert.equal(t.editor.getCurrentItem().id, 'note-2');
  t.type('[data-modal-body]', 'Typed in the second note');
  await t.editor.requestClose();
  const last = t.server.calls.at(-1);
  assert.match(last.url, /note-2/);
  assert.equal(last.body.body, 'Typed in the second note');
});

test('pinning an out-of-date note keeps the newer text and pins it', async () => {
  const t = await openEditor({ answer: strictServer() });
  t.server.note = { ...t.server.note, body: 'Text improved by a colleague', version: V2 };
  t.find('[data-modal-pin]').click();
  await wait(30);
  assert.equal(t.find('[data-notebook-conflict]').hidden, false);
  assert.equal(t.draft(), null, 'nothing was typed, so there is no draft');
  assert.equal(t.find('[data-notebook-use-local]').textContent, 'Apply setting');

  t.find('[data-notebook-use-local]').click();
  await wait(40);
  assert.equal(t.server.note.body, 'Text improved by a colleague');
  assert.equal(t.server.note.isPinned, true);
  assert.equal(t.find('[data-modal-body]').value, 'Text improved by a colleague');
  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
});

test('a version that differs only in a setting is no conflict', async () => {
  const t = await openEditor({ answer: strictServer() });
  t.server.note = { ...t.server.note, colorKey: 'blue', version: V2 };
  t.type('[data-modal-body]', 'My words');
  await wait(900);
  assert.equal(t.server.note.body, 'My words');
  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
});

test('"Saved" is not shown for a pin while the text was refused', async () => {
  const t = await openEditor({ answer: strictServer((call) => (call.url.endsWith('/pin') ? null : { status: 400, json: { message: 'Checklist cannot exceed 200 rows.' } })) });
  t.type('[data-modal-body]', 'Refused text');
  await wait(900);
  t.find('[data-modal-pin]').click();
  await wait(50);
  assert.equal(t.server.note.isPinned, true);
  assert.doesNotMatch(t.find('[data-notebook-save-state]').textContent, /^Saved/);
});

test('two settings in quick succession are both saved, one after the other', async () => {
  const t = await openEditor({ beforeAnswer: () => wait(60), answer: strictServer() });
  t.find('[data-colour-choice="green"]').click();
  t.find('[data-modal-pin]').click();
  await wait(20);
  await t.editor.requestClose();
  await wait(80);
  assert.equal(t.server.note.colorKey ?? t.server.note.colourKey, 'green');
  assert.equal(t.server.note.isPinned, true);
  assert.equal(t.server.calls.filter((call) => call.method !== 'GET').length, 2);
});

test('lost answers, to a colour or to several saves, do not end in a conflict with oneself', async () => {
  let lost = 2;
  const t = await openEditor({ answer: strictServer((call, server) => {
    if (lost === 0) return null;
    lost -= 1;
    strictServer()(call, server);
    throw new TypeError('connection lost');
  }) });
  t.find('[data-colour-choice="green"]').click();
  await wait(40);
  t.type('[data-modal-body]', 'one');
  await wait(900);
  t.type('[data-modal-body]', 'one two');
  await wait(900);
  assert.equal(t.server.note.body, 'one two');
  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
});

test('leaving while words wait for a setting asks first', async () => {
  const t = await openEditor({ beforeAnswer: () => wait(1200), answer: strictServer() });
  t.find('[data-colour-choice="green"]').click();
  await wait(20);
  assert.equal(t.leaving(), false, 'nothing typed');
  t.type('[data-modal-body]', 'Waiting words');
  assert.equal(t.leaving(), true);
});

test('words typed while the text before them waits are not taken as sent', async () => {
  let saves = 0;
  const t = await openEditor({
    confirm: false,
    beforeAnswer: () => wait(saves === 0 ? 1300 : 0),
    answer: strictServer((call) => {
      if (call.url.endsWith('/colour')) return null;
      saves += 1;
      if (saves > 1) throw new TypeError('connection lost');
      return null;
    })
  });
  t.find('[data-colour-choice="green"]').click();
  await wait(20);
  t.type('[data-modal-body]', 'first');
  await wait(1000);
  t.type('[data-modal-body]', 'first second');
  await wait(3200);
  await t.editor.requestClose();
  assert.ok(t.server.note.body === 'first second' || t.server.confirms.length === 1, 'saved, or asked before closing');
});

test('a draft of another person who used this tab is not offered', async () => {
  const t = await openEditor({ storedDraft: { itemId: 'note-1', userId: 'someone-else', type: 'Note', title: 'Plan', body: 'Their words', sourceVersion: V1 } });
  assert.equal(t.server.confirms.length, 0);
  assert.equal(t.find('[data-modal-body]').value, 'Original text');
});

test('sharing the open note while words are typed is no conflict', async () => {
  const t = await openEditor({ answer: strictServer() });
  t.type('[data-modal-body]', 'My words');
  t.server.note = { ...t.server.note, isShared: true, version: V2 };
  t.editor.syncExternalUpdate(t.server.note);
  await wait(900);
  assert.equal(t.server.note.body, 'My words');
  assert.equal(t.find('[data-notebook-conflict]').hidden, true);
});
