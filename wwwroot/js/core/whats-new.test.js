const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const whatsNewScript = fs.readFileSync(path.join(__dirname, 'whats-new.js'), 'utf8');

// Local dates, as the script reads them.
function day(offset) {
  const date = new Date();
  date.setDate(date.getDate() + offset);
  return [date.getFullYear(), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-');
}

const card = (name, until) => `
  <section id="${name}Card" hidden
           data-whats-new="prism.whatsNew.${name}" ${until === null ? '' : `data-whats-new-until="${until}"`}
           data-whats-new-skip-if-stored="prism.${name}.used"
           data-whats-new-answered-by="[data-${name}-control]">
    <button id="${name}Close" data-whats-new-close></button>
  </section>`;

const pageControls = `
  <button id="secondControl" data-second-control></button>
  <input id="field" />`;

async function load({ first = undefined, until = day(30), stored = {}, storageThrows = false, focusField = false, modalOpen = false, topbar = null, waitPage = false, beforeShow } = {}) {
  const body = `${topbar ? '<header class="pm-topbar">PRISM</header>' : ''}${waitPage ? '<div data-whats-new-wait></div>' : ''}${first === undefined ? '' : card('first', first)}${card('second', until)}${pageControls}${modalOpen ? '<div class="modal show"></div>' : ''}`;
  const dom = new JSDOM(`<!doctype html><html><body>${body}</body></html>`, {
    runScripts: 'outside-only',
    url: 'https://prism.local/',
  });
  const { window } = dom;
  // jsdom lays nothing out: a shown top bar needs a box, a hidden one (display: none) has none.
  if (topbar === 'shown') {
    const bar = window.document.querySelector('.pm-topbar');
    bar.getClientRects = () => [{ top: 0, height: 56 }];
  }
  if (storageThrows) {
    Object.defineProperty(window, 'localStorage', {
      configurable: true,
      get() { throw new window.DOMException('blocked', 'SecurityError'); },
    });
  } else {
    Object.entries(stored).forEach(([key, value]) => window.localStorage.setItem(key, value));
  }
  if (focusField) window.document.getElementById('field').focus();
  window.eval(whatsNewScript);
  if (beforeShow) beforeShow(window);
  await new Promise((resolve) => setTimeout(resolve, 1300));
  const doc = window.document;
  return {
    window,
    doc,
    cardEl: doc.getElementById('secondCard'),
    firstEl: doc.getElementById('firstCard'),
    stored: (key) => window.localStorage.getItem(key),
  };
}

// ----- end dates -----------------------------------------------------------------

test('a card shows up to the end of its last day, and never after it', async () => {
  assert.equal((await load({ until: day(0) })).cardEl.hidden, false);
  const ended = await load({ until: day(-1) });
  assert.equal(ended.cardEl.hidden, true);
  assert.equal(ended.stored('prism.whatsNew.second'), null, 'nothing is stored for a card that has ended');
});

test('a card without a valid end date never shows', async () => {
  for (const until of [null, '', 'soon', '31-12-2099', '2099-02-30', '2099-13-01']) {
    assert.equal((await load({ until })).cardEl.hidden, true, String(until));
  }
});

test('a card that has ended does not hold up the next one', async () => {
  const page = await load({ first: day(-1) });
  assert.equal(page.firstEl.hidden, true);
  assert.equal(page.cardEl.hidden, false);
});

test('every card PRISM ships carries an end date', () => {
  const view = fs.readFileSync(path.join(__dirname, '../../../Pages/Shared/_WhatsNew.cshtml'), 'utf8').replace(/@\*[\s\S]*?\*@/g, '');
  const cards = view.match(/<section\b[^>]*data-whats-new="[^>]*>/g) || [];
  assert.equal(cards.length, (view.match(/data-whats-new="/g) || []).length);
  for (const tag of cards) assert.match(tag, /data-whats-new-until="\d{4}-\d{2}-\d{2}"/);
});

// ----- one card -------------------------------------------------------------------

test('a first visit shows the card once the page settles, and counts the showing', async () => {
  const { cardEl, stored } = await load();
  assert.equal(cardEl.hidden, false);
  assert.equal(stored('prism.whatsNew.second'), '1');
});

test('Closing it and Escape close it for good', async () => {
  let page = await load();
  page.doc.getElementById('secondClose').click();
  assert.equal(page.cardEl.hidden, true);
  assert.equal(page.stored('prism.whatsNew.second'), 'done');

  // Focus stays on the page when the card appears; Escape there closes it.
  page = await load();
  assert.equal(page.doc.activeElement, page.doc.body);
  page.doc.body.dispatchEvent(new page.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
  assert.equal(page.cardEl.hidden, true);
  assert.equal(page.stored('prism.whatsNew.second'), 'done');

  // From inside the card too.
  page = await load();
  page.doc.getElementById('secondClose').focus();
  page.doc.activeElement.dispatchEvent(new page.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
  assert.equal(page.cardEl.hidden, true);

  // Escape in a form field belongs to the field.
  page = await load();
  page.doc.getElementById('field').focus();
  page.doc.activeElement.dispatchEvent(new page.window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
  assert.equal(page.cardEl.hidden, false);
});

test('using the feature elsewhere on the page answers the card too', async () => {
  const { cardEl, stored, doc } = await load();
  doc.getElementById('secondControl').click();
  assert.equal(cardEl.hidden, true);
  assert.equal(stored('prism.whatsNew.second'), 'done');
});

test('never shown again once answered, after three showings, or to someone who has used the feature', async () => {
  assert.equal((await load({ stored: { 'prism.whatsNew.second': 'done' } })).cardEl.hidden, true);

  const third = await load({ stored: { 'prism.whatsNew.second': '2' } });
  assert.equal(third.cardEl.hidden, false, 'the third showing still happens');
  assert.equal(third.stored('prism.whatsNew.second'), '3');
  const fourth = await load({ stored: { 'prism.whatsNew.second': '3' } });
  assert.equal(fourth.cardEl.hidden, true);
  assert.equal(fourth.stored('prism.whatsNew.second'), 'done');

  const chose = await load({ stored: { 'prism.second.used': '1' } });
  assert.equal(chose.cardEl.hidden, true);
  assert.equal(chose.stored('prism.whatsNew.second'), 'done');
});

test('waits while the chat contact list is open, since it sits in the same corner', async () => {
  const page = await load({ beforeShow: (window) => {
    const root = window.document.createElement('div');
    root.setAttribute('data-chat-root', '');
    root.className = 'has-buddy';
    window.document.body.append(root);
  } });
  assert.equal(page.cardEl.hidden, true);
  assert.equal(page.stored('prism.whatsNew.second'), null);
});

test('waits for a later page while a field has focus or a dialog is open', async () => {
  const typing = await load({ focusField: true });
  assert.equal(typing.cardEl.hidden, true);
  assert.equal(typing.stored('prism.whatsNew.second'), null, 'not counted as shown');

  const dialog = await load({ modalOpen: true });
  assert.equal(dialog.cardEl.hidden, true);
});

test('waits while the page hides the top bar (Briefing Studio focus view), and shows under a visible one', async () => {
  let page = await load({ topbar: 'hidden' });
  assert.equal(page.cardEl.hidden, true);
  assert.equal(page.stored('prism.whatsNew.second'), null, 'a skipped page does not use up a showing');

  page = await load({ topbar: 'shown' });
  assert.equal(page.cardEl.hidden, false);
});

test('waits on a page marked data-whats-new-wait (the briefing decks), without using up a showing', async () => {
  const page = await load({ waitPage: true, first: day(30) });
  assert.equal(page.firstEl.hidden, true);
  assert.equal(page.cardEl.hidden, true);
  assert.equal(page.stored('prism.whatsNew.first'), null, 'a skipped page does not use up a showing');
});

test('the briefing decks page asks the card to wait', () => {
  const view = fs.readFileSync(path.join(__dirname, '../../../Pages/Workspace/BriefingDecks/Index.cshtml'), 'utf8');
  assert.match(view, /<div class="cw-workspace-content pbd-shell" data-pbd-root data-whats-new-wait/);
});

test('stays away when the browser cannot remember the answer', async () => {
  const { cardEl } = await load({ storageThrows: true });
  assert.equal(cardEl.hidden, true);
});

test('steps aside while a dropdown is open', async () => {
  const { cardEl, doc, window } = await load();
  doc.dispatchEvent(new window.Event('shown.bs.dropdown'));
  assert.ok(cardEl.classList.contains('is-stepped-aside'));
  doc.dispatchEvent(new window.Event('hidden.bs.dropdown'));
  assert.ok(!cardEl.classList.contains('is-stepped-aside'));
});

// ----- several cards --------------------------------------------------------------

test('cards take turns in page order: one at a time, one a day', async () => {
  const page = await load({ first: day(30) });
  assert.equal(page.firstEl.hidden, false);
  assert.equal(page.cardEl.hidden, true, 'one card at a time');
  assert.equal(page.stored('prism.whatsNew.second'), null, 'the second card is not counted while it waits');

  page.doc.getElementById('firstClose').click();
  assert.equal(page.stored('prism.whatsNew.first'), 'done');
  assert.ok(Number(page.stored('prism.whatsNew.lastAnswered')) > 0);

  // The next page, the same day: nothing new.
  const sameDay = await load({ first: day(30), stored: { 'prism.whatsNew.first': 'done', 'prism.whatsNew.lastAnswered': String(Date.now()) } });
  assert.equal(sameDay.firstEl.hidden, true);
  assert.equal(sameDay.cardEl.hidden, true, 'one introduction a day');

  // A day later the second card takes its turn.
  const dayLater = String(Date.now() - 21 * 60 * 60 * 1000);
  const next = await load({ first: day(30), stored: { 'prism.whatsNew.first': 'done', 'prism.whatsNew.lastAnswered': dayLater } });
  assert.equal(next.firstEl.hidden, true);
  assert.equal(next.cardEl.hidden, false);
});

test('someone who has already used the feature is not told about it, and the next card takes its turn', async () => {
  const page = await load({ first: day(30), stored: { 'prism.first.used': '1' } });
  assert.equal(page.firstEl.hidden, true);
  assert.equal(page.stored('prism.whatsNew.first'), 'done');
  assert.equal(page.cardEl.hidden, false);
});
