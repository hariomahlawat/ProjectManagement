const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { webcrypto } = require('node:crypto');
const { JSDOM } = require('jsdom');

// The chat scripts, in the order the layout loads them (Pages/Shared/_ChatScripts.cshtml).
const chatScripts = Array.from(
  fs.readFileSync(path.join(__dirname, '..', '..', 'Pages', 'Shared', '_ChatScripts.cshtml'), 'utf8')
    .matchAll(/src="~\/js\/(chat\/[\w-]+\.js)"/g),
  (m) => m[1]);
const script = chatScripts.map((file) => fs.readFileSync(path.join(__dirname, file), 'utf8')).join(';\n');

function load(body = '') {
  const dom = new JSDOM(`<!doctype html><html><body>${body}</body></html>`, {
    runScripts: 'outside-only',
    url: 'https://prism.local/',
  });
  Object.defineProperty(dom.window, 'crypto', { value: webcrypto, configurable: true });
  dom.window.eval(script);
  return dom.window;
}

test('client ids are RFC 4122 v4 and unique without crypto.randomUUID', () => {
  const { PMChatInternals } = load();
  const a = PMChatInternals.newClientId(webcrypto);
  const b = PMChatInternals.newClientId(webcrypto);
  assert.match(a, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
  assert.notEqual(a, b);
});

test('contacts sort unread first, then active, then online, then by name', () => {
  const { PMChatInternals } = load();
  const c = (displayName, extra) => ({ displayName, unreadCount: 0, isActive: true, isOnline: false, ...extra });
  const sorted = PMChatInternals.sortContacts([
    c('Zed'),
    c('Amit', { isActive: false, isOnline: true }),
    c('Bela', { isOnline: true }),
    c('Chen', { unreadCount: 2 }),
    c('arun'),
  ]);
  assert.deepEqual(sorted.map((x) => x.displayName), ['Chen', 'Bela', 'arun', 'Zed', 'Amit']);
});

test('contact search matches name or rank, case-insensitively', () => {
  const { PMChatInternals } = load();
  const list = [{ displayName: 'Ravi Kumar', rank: 'Col' }, { displayName: 'Sita Rao', rank: 'Maj' }];
  assert.deepEqual(PMChatInternals.filterContacts(list, 'kum').map((x) => x.displayName), ['Ravi Kumar']);
  assert.deepEqual(PMChatInternals.filterContacts(list, 'MAJ').map((x) => x.displayName), ['Sita Rao']);
  assert.equal(PMChatInternals.filterContacts(list, '  ').length, 2);
});

test('window capacity leaves room for the buddy list and is one on phones', () => {
  const { PMChatInternals } = load();
  assert.equal(PMChatInternals.windowCapacity(390), 1);
  assert.equal(PMChatInternals.windowCapacity(800), 1);
  assert.equal(PMChatInternals.windowCapacity(1280), 3);
  assert.equal(PMChatInternals.windowCapacity(1920), 5);
});

test('merging replaces a pending message with its saved copy and de-duplicates pushes', () => {
  const { PMChatInternals } = load();
  const pending = { id: 0, clientMessageId: 'c-3', body: 'three' };
  const existing = [{ id: 2, clientMessageId: 'c-2' }, { id: 1, clientMessageId: 'c-1' }, pending];
  const merged = PMChatInternals.mergeMessages(existing, [{ id: 3, clientMessageId: 'c-3', body: 'three' }, { id: 2, clientMessageId: 'c-2' }]);
  assert.deepEqual(Array.from(merged, (m) => m.id), [1, 2, 3]);
});

test('day labels say Today and Yesterday in India time', () => {
  const { PMChatInternals } = load();
  const now = new Date('2026-10-22T10:00:00Z');
  assert.equal(PMChatInternals.dayLabel(new Date('2026-10-22T01:00:00Z'), now), 'Today');
  // 20:00 UTC on the 21st is already the 22nd in IST.
  assert.equal(PMChatInternals.dayLabel(new Date('2026-10-21T20:00:00Z'), now), 'Today');
  assert.equal(PMChatInternals.dayLabel(new Date('2026-10-21T10:00:00Z'), now), 'Yesterday');
  assert.match(PMChatInternals.dayLabel(new Date('2026-10-01T10:00:00Z'), now), /1 Oct 2026/);
});

test('does nothing on pages without the chat root', () => {
  const window = load('<p>Signed out</p>');
  assert.equal(window.PMChat, undefined);
});

// --- Catch-up and read-marker behaviour (Codex review on #2730) ------------------------------

function pageOf(ids, hasMore) {
  return { messages: ids.map((id) => ({ id, clientMessageId: `c-${id}`, senderUserId: 'peer' })), hasMore };
}

test('catch-up pages back until it reaches the newest message already shown', async () => {
  const { PMChatInternals } = load();
  const calls = [];
  // Server holds 1..101; the window already shows message 1.
  const fetchPage = async (before) => {
    calls.push(before);
    const top = before ? before - 1 : 101;
    const ids = [];
    for (let id = Math.max(1, top - 39); id <= top; id += 1) ids.push(id);
    return pageOf(ids, ids[0] > 1);
  };
  const result = await PMChatInternals.fetchSince(fetchPage, 1, 25);
  assert.equal(result.overlaps, true);
  assert.deepEqual(calls, [null, 62, 22]);
  const ids = Array.from(result.messages, (m) => m.id);
  for (let id = 2; id <= 101; id += 1) assert.ok(ids.includes(id), `missing ${id}`);
});

test('catch-up reports no overlap when the page cap runs out', async () => {
  const { PMChatInternals } = load();
  let next = 1000;
  const fetchPage = async () => {
    const ids = [next - 1, next];
    next -= 2;
    return pageOf(ids, true);
  };
  const result = await PMChatInternals.fetchSince(fetchPage, 1, 3);
  assert.equal(result.overlaps, false);
  assert.equal(result.messages.length, 6);
});

function bootApp(handler, extraBody = '', rootAttributes = '', prepare = null) {
  const dom = new JSDOM(`<!doctype html><html><head><meta name="csrf-token" content="t"></head><body>
    <button data-chat-launcher></button>
    ${extraBody}
    <div data-chat-root data-current-user-id="me" data-api-base="/api/chat" data-max-length="4000" ${rootAttributes}></div>
  </body></html>`, { runScripts: 'outside-only', url: 'https://prism.local/', pretendToBeVisual: true });
  const { window } = dom;
  Object.defineProperty(window, 'crypto', { value: webcrypto, configurable: true });
  window.fetch = async (url, init = {}) => {
    const result = await handler(String(url), init);
    const status = result && result.status ? result.status : 200;
    const body = result && 'body' in result ? result.body : result;
    return {
      ok: status >= 200 && status < 300,
      status,
      headers: { get: (name) => (result && result.headers ? result.headers[name] || null : null) },
      // A copy, as a real response is: the page changes what it receives, and tests share fixtures.
      json: async () => (body == null ? body : JSON.parse(JSON.stringify(body))),
    };
  };
  if (prepare) prepare(window);
  window.eval(bootApp.script || script);
  return window;
}

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));
const contact = { userId: 'peer', displayName: 'Peer Person', rank: null, initials: 'PP', isActive: true, isOnline: true, unreadCount: 0, lastMessageUtc: null };

test('a window popped open by a pushed message still offers earlier history', async () => {
  let releaseHistory;
  const historyGate = new Promise((resolve) => { releaseHistory = resolve; });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/messages')) {
      await historyGate;
      return pageOf(Array.from({ length: 40 }, (_, i) => i + 11), true);
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    window.PMChat.onMessage({ id: 60, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-60', body: 'hi', sentUtc: new Date().toISOString() });
    releaseHistory();
    await tick(); await tick();
    const win = window.PMChat.windows.get('peer');
    assert.equal(win.hasMore, true);
    assert.equal(win.earlier.hidden, false);
  } finally {
    window.close();
  }
});

test('a failed mark-read is retried on the next focus', async () => {
  const reads = [];
  let failNext = true;
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/messages')) return pageOf([5], false);
    if (url.endsWith('/read')) {
      reads.push(JSON.parse(init.body).upToMessageId);
      if (failNext) { failNext = false; return { status: 500, body: {} }; }
      return { status: 204, body: null };
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    const win = window.PMChat.openWindow('peer', { focus: true });
    await tick(); await tick(); await tick();
    assert.deepEqual(reads, [5]);
    assert.equal(win.lastReadId, 0);
    win.input.blur();
    win.input.focus();
    await tick(); await tick();
    assert.deepEqual(reads, [5, 5]);
    assert.equal(win.lastReadId, 5);
  } finally {
    window.close();
  }
});

test('a message from someone not yet in the contact list refreshes it so they can be answered', async () => {
  let contactCalls = 0;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      contactCalls += 1;
      return contactCalls === 1 ? [] : [{ ...contact, unreadCount: 1 }];
    }
    if (url.includes('/messages')) return pageOf([], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    window.PMChat.onMessage({ id: 9, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-9', body: 'hello', sentUtc: new Date().toISOString() });
    await tick(); await tick(); await tick();
    const win = window.PMChat.windows.get('peer');
    assert.equal(contactCalls, 2);
    assert.equal(win.name.textContent, 'Peer Person');
    assert.equal(win.form.hidden, false);
    assert.equal(window.PMChat.contacts.get('peer').unreadCount, 1);
  } finally {
    window.close();
  }
});

test('a reactivated contact coming online or writing is refreshed so the reply box returns', async () => {
  let active = false;
  let contactCalls = 0;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      contactCalls += 1;
      return [{ ...contact, isActive: active, isOnline: false }];
    }
    if (url.includes('/messages')) return pageOf([], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    const win = window.PMChat.openWindow('peer', { focus: false });
    await tick(); await tick();
    assert.equal(win.form.hidden, true);

    active = true;
    window.PMChat.onPresence({ userId: 'peer', isOnline: true });
    await tick(); await tick(); await tick();
    assert.equal(contactCalls, 2);
    assert.equal(win.form.hidden, false);

    // The same holds when the first sign is a message rather than a presence change.
    window.PMChat.contacts.get('peer').isActive = false;
    window.PMChat.onMessage({ id: 3, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-3', body: 'back', sentUtc: new Date().toISOString() });
    await tick(); await tick(); await tick();
    assert.equal(contactCalls, 3);
    assert.equal(win.form.hidden, false);
  } finally {
    window.close();
  }
});

// --- Phase 2: ticks, typing, away, alerts, Messages page -------------------------------------

function fakeHub(app) {
  const calls = [];
  app.connection = { state: 'Connected', invoke: (method, arg) => { calls.push([method, arg]); return Promise.resolve(); }, stop: () => Promise.resolve() };
  return calls;
}

test('highlightParts marks every case-insensitive match', () => {
  const { PMChatInternals } = load();
  const parts = Array.from(PMChatInternals.highlightParts('TEC minutes; tec again', 'tec'), (p) => `${p.match ? '[' : ''}${p.text}${p.match ? ']' : ''}`);
  assert.deepEqual(parts, ['[TEC]', ' minutes; ', '[tec]', ' again']);
  assert.equal(PMChatInternals.highlightParts('abc', '').length, 1);
});

test('conversation list keeps people with history, most recent first', () => {
  const { PMChatInternals } = load();
  const list = PMChatInternals.conversationList([
    { userId: 'a', lastMessageUtc: '2026-10-20T10:00:00Z' },
    { userId: 'b', lastMessageUtc: null },
    { userId: 'c', lastMessageUtc: '2026-10-22T10:00:00Z' },
  ]);
  assert.deepEqual(Array.from(list, (c) => c.userId), ['c', 'a']);
});

test('away sorts between online and offline', () => {
  const { PMChatInternals } = load();
  const c = (displayName, extra) => ({ displayName, unreadCount: 0, isActive: true, isOnline: false, isAway: false, ...extra });
  const sorted = PMChatInternals.sortContacts([c('Off'), c('Away', { isOnline: true, isAway: true }), c('On', { isOnline: true })]);
  assert.deepEqual(Array.from(sorted, (x) => x.displayName), ['On', 'Away', 'Off']);
});

test('title flasher alternates and restores the page title', () => {
  const { PMChatInternals } = load();
  const doc = { title: 'Dashboard | PRISM ERP' };
  let tickFn = null;
  const flasher = new PMChatInternals.TitleFlasher(doc, (fn) => { tickFn = fn; return 1; }, () => { tickFn = null; });
  flasher.start('Ravi says…');
  assert.equal(doc.title, 'Ravi says…');
  tickFn();
  assert.equal(doc.title, 'Dashboard | PRISM ERP');
  tickFn();
  assert.equal(doc.title, 'Ravi says…');
  flasher.start('Sita says…'); // a second sender keeps the original to restore
  flasher.stop();
  assert.equal(doc.title, 'Dashboard | PRISM ERP');
  assert.equal(flasher.active(), false);
});

test('my messages get one tick when sent and two once the other person has read them', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/messages')) {
      return {
        messages: [
          { id: 1, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-1', body: 'one', sentUtc: new Date().toISOString() },
          { id: 2, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-2', body: 'two', sentUtc: new Date().toISOString() },
        ],
        hasMore: false,
        peerLastReadMessageId: 1,
      };
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    const win = window.PMChat.openWindow('peer', { focus: false });
    await tick(); await tick();
    const labels = () => Array.from(win.log.querySelectorAll('.pm-chat__tick'), (t) => t.getAttribute('aria-label'));
    assert.deepEqual(labels(), ['Seen', 'Sent']);
    window.PMChat.onPeerRead({ peerUserId: 'peer', upToMessageId: 2 });
    assert.deepEqual(labels(), ['Seen', 'Seen']);
  } finally {
    window.close();
  }
});

test('typing shows in the window header, is throttled when sent, and clears on the message', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/messages')) return pageOf([], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    const calls = fakeHub(window.PMChat);
    const win = window.PMChat.openWindow('peer', { focus: false });
    await tick();

    window.PMChat.onTyping({ userId: 'peer' });
    assert.equal(win.status.textContent, 'typing…');

    window.PMChat.onMessage({ id: 7, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-7', body: 'done', sentUtc: new Date().toISOString() });
    assert.notEqual(win.status.textContent, 'typing…');

    win.input.value = 'h';
    win.input.dispatchEvent(new window.Event('input'));
    win.input.value = 'hi';
    win.input.dispatchEvent(new window.Event('input'));
    assert.deepEqual(calls.filter(([m]) => m === 'Typing'), [['Typing', 'peer']]);
  } finally {
    window.close();
  }
});

test('an idle tab reports away and activity brings it back', async () => {
  const window = bootApp(async (url) => (url.endsWith('/contacts') ? [contact] : { status: 204, body: null }));
  try {
    await tick();
    const app = window.PMChat;
    const calls = fakeHub(app);
    app.checkIdle(app.lastActivity + 4 * 60 * 1000);
    assert.equal(app.away, false);
    app.checkIdle(app.lastActivity + 5 * 60 * 1000);
    assert.equal(app.away, true);
    app.noteActivity();
    assert.equal(app.away, false);
    assert.deepEqual(calls, [['SetAway', true], ['SetAway', false]]);

    app.onPresence({ userId: 'peer', isOnline: true, isAway: true });
    assert.equal(app.contacts.get('peer').isAway, true);
  } finally {
    window.close();
  }
});

test('only one tab chimes for a given message', async () => {
  const window = bootApp(async (url) => (url.endsWith('/contacts') ? [contact] : pageOf([], false)));
  try {
    await tick();
    const app = window.PMChat;
    let plays = 0;
    app.chime.play = () => { plays += 1; };
    app.alert({ id: 41, senderUserId: 'peer' }, contact);
    app.alert({ id: 41, senderUserId: 'peer' }, contact); // the same push reaching a second tab
    app.alert({ id: 42, senderUserId: 'peer' }, contact);
    assert.equal(plays, 2);

    app.setSound(false);
    app.alert({ id: 43, senderUserId: 'peer' }, contact);
    assert.equal(plays, 2);
  } finally {
    window.close();
  }
});

test('the Messages page opens a search hit in the middle of a conversation', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('/search')) {
      return [{ messageId: 15, peerUserId: 'peer', peerDisplayName: 'Peer Person', senderUserId: 'peer', body: 'the TEC minutes', sentUtc: '2026-10-01T09:00:00Z' }];
    }
    if (url.includes('before=16')) return { ...pageOf([14, 15], true), hasNewer: true };
    if (url.includes('after=15')) return { ...pageOf([16, 17], false), hasNewer: false };
    return pageOf([], false);
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick();
    const page = window.PMChat.page;
    assert.equal(page.list.querySelectorAll('.pm-chat-page__item').length, 1);

    page.searchInput.value = 'tec';
    await page.runSearch();
    const hit = page.results.querySelector('.pm-chat-page__hit');
    assert.equal(hit.querySelector('mark').textContent, 'TEC');

    hit.click();
    await tick(); await tick();
    const win = page.current;
    assert.equal(win.embedded, true);
    assert.equal(win.highlightId, 15);
    assert.equal(win.newer.hidden, false);
    assert.ok(win.log.querySelector('.is-highlight'));

    // A live message must not be pasted below the gap while an old slice is shown.
    window.PMChat.onMessage({ id: 99, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-99', body: 'new', sentUtc: new Date().toISOString() });
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [14, 15]);

    win.newer.focus();
    await window.PMChat.loadNewer(win);
    // Caught up: the held live message joins after the fetched page.
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [14, 15, 16, 17, 99]);
    assert.equal(win.newer.hidden, true);
    // The button hid itself; focus stays in the conversation so it still counts as read.
    assert.equal(window.document.activeElement, win.input);
  } finally {
    window.close();
  }
});

test('reading an older slice asks the server for unread instead of zeroing it', async () => {
  let contactCalls = 0;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      contactCalls += 1;
      return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z', unreadCount: 3 }];
    }
    if (url.includes('before=16')) return { ...pageOf([14, 15], true), hasNewer: true };
    return pageOf([], false);
  }, '<section data-chat-page data-open-with="peer" data-open-at="15"></section>');
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    const before = contactCalls;
    app.onRead({ peerUserId: 'peer', upToMessageId: 15 });
    await tick(); await tick();
    assert.ok(contactCalls > before);
    assert.equal(app.contacts.get('peer').unreadCount, 3);
  } finally {
    window.close();
  }
});

test('choosing a person already open on the Messages page brings the conversation back on a phone', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    return pageOf([], false);
  }, '<section data-chat-page data-open-with="peer"></section>');
  try {
    Object.defineProperty(window, 'innerWidth', { value: 375, configurable: true });
    await tick(); await tick();
    const app = window.PMChat;
    const page = app.page;
    page.layout.classList.remove('has-thread'); // "All conversations"
    app.toggleBuddy(true); // "New chat"
    app.openWindow('peer', { focus: true });
    assert.equal(page.layout.classList.contains('has-thread'), true);
    assert.equal(app.buddyOpen, false);
    assert.equal(window.document.activeElement, page.current.input);
  } finally {
    window.close();
  }
});

test('a live message arriving while the last newer page loads is kept', async () => {
  let releaseNewer;
  const newerGate = new Promise((resolve) => { releaseNewer = resolve; });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=16')) return { ...pageOf([14, 15], true), hasNewer: true };
    if (url.includes('after=15')) {
      await newerGate; // the server read the page before message 17 was saved
      return { ...pageOf([16], false), hasNewer: false };
    }
    return pageOf([], false);
  }, '<section data-chat-page data-open-with="peer" data-open-at="15"></section>');
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    const win = app.page.current;
    const loading = app.loadNewer(win);
    app.onMessage({ id: 17, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-17', body: 'live', sentUtc: new Date().toISOString() });
    releaseNewer();
    await loading;
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [14, 15, 16, 17]);
    assert.equal(win.heldLive.length, 0);
  } finally {
    window.close();
  }
});

test('a live message arriving while a search hit loads is kept', async () => {
  let releaseHit;
  const hitGate = new Promise((resolve) => { releaseHit = resolve; });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=16')) {
      await hitGate; // the server read the slice before message 16 was saved
      return { ...pageOf([14, 15], true), hasNewer: false };
    }
    return pageOf([], false);
  }, '<section data-chat-page data-open-with="peer" data-open-at="15"></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.onMessage({ id: 16, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-16', body: 'live', sentUtc: new Date().toISOString() });
    releaseHit();
    await tick(); await tick(); await tick();
    const win = app.page.current;
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [14, 15, 16]);
    assert.equal(win.hasNewer, false);
    assert.equal(win.heldLive.length, 0);
  } finally {
    window.close();
  }
});

test('a reply sent while a search hit is still loading stays, and the latest page loads', async () => {
  let releaseHit;
  const hitGate = new Promise((resolve) => { releaseHit = resolve; });
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=16')) {
      await hitGate;
      return { ...pageOf([14, 15], true), hasNewer: true };
    }
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      // Wrapped: a chat message has its own "body" field, which the fake fetch would unwrap.
      return { status: 200, body: { id: 100, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: body.clientMessageId, body: body.body, sentUtc: new Date().toISOString() } };
    }
    if (url.includes('/messages?limit=')) return pageOf([98, 99], true);
    return { status: 204, body: null };
  }, '<section data-chat-page data-open-with="peer" data-open-at="15"></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.page.current;
    win.input.value = 'reply';
    app.send(win);
    await tick(); await tick(); await tick();
    releaseHit(); // the stale slice arrives after the reply was saved
    await tick(); await tick(); await tick();
    const ids = Array.from(win.messages, (m) => m.id);
    assert.ok(ids.includes(100), `reply missing from ${ids}`);
    assert.ok(ids.includes(99), `latest page missing from ${ids}`);
    assert.equal(ids.includes(14), false);
    assert.equal(win.hasNewer, false);
  } finally {
    window.close();
  }
});

test('switching conversations on the Messages page keeps drafts and unsent messages', async () => {
  const other = { ...contact, userId: 'other', displayName: 'Other Person', initials: 'OP', lastMessageUtc: '2026-10-21T09:00:00Z' };
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }, other];
    if (url.includes('/messages')) return pageOf([], false);
    return { status: 204, body: null };
  }, '<section data-chat-page data-open-with="peer"></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const page = app.page;
    const first = page.current;
    first.input.value = 'half-typed';
    first.messages.push({ id: 0, clientMessageId: 'c-x', senderUserId: 'me', recipientUserId: 'peer', body: 'failed one', failed: true });

    page.open('peer', 0); // clicking the open conversation again
    assert.equal(page.current, first);
    assert.equal(first.input.value, 'half-typed');

    page.open('other', 0);
    await tick();
    assert.notEqual(page.current, first);
    assert.equal(first.node.isConnected, false);

    page.open('peer', 0);
    await tick();
    assert.equal(page.current, first);
    assert.equal(first.input.value, 'half-typed');
    assert.ok(first.messages.some((m) => m.failed && m.body === 'failed one'));
  } finally {
    window.close();
  }
});

test('a docked draft moves into the Messages page with its conversation', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('/messages')) return pageOf([], false);
    return { status: 204, body: null };
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const docked = app.openWindow('peer', { focus: false, restore: true });
    docked.input.value = 'started in the dock';
    app.page.open('peer', 0);
    assert.equal(app.windows.get('peer').embedded, true);
    assert.equal(app.page.current.input.value, 'started in the dock');
    assert.equal(docked.node.isConnected, false);
  } finally {
    window.close();
  }
});

test('an earlier page still loading for one search hit is dropped when another hit opens', async () => {
  let releaseEarlier;
  const earlierGate = new Promise((resolve) => { releaseEarlier = resolve; });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=151')) return { ...pageOf([111, 150], true), hasNewer: true };
    if (url.includes('before=111')) {
      await earlierGate;
      return pageOf([71, 110], true);
    }
    if (url.includes('before=16')) return { ...pageOf([1, 15], false), hasNewer: true };
    return pageOf([], false);
  }, '<section data-chat-page data-open-with="peer" data-open-at="150"></section>');
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    const win = app.page.current;
    const earlier = app.loadEarlier(win); // pending for the hit at 150
    app.page.open('peer', 15);
    await tick(); await tick();
    releaseEarlier();
    await earlier;
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [1, 15]);
    assert.equal(win.loading, false);
  } finally {
    window.close();
  }
});

test('paging is blocked while a replacement search slice loads', async () => {
  let releaseHit;
  const hitGate = new Promise((resolve) => { releaseHit = resolve; });
  const requested = [];
  const window = bootApp(async (url) => {
    requested.push(url);
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=151')) return { ...pageOf([111, 150], true), hasNewer: true };
    if (url.includes('before=16')) {
      await hitGate;
      return { ...pageOf([1, 15], false), hasNewer: true };
    }
    if (url.includes('before=111')) return pageOf([71, 110], true);
    return pageOf([], false);
  }, '<section data-chat-page data-open-with="peer" data-open-at="150"></section>');
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    const win = app.page.current;
    app.page.open('peer', 15); // replacement slice in flight
    assert.equal(win.earlier.hidden, true);
    assert.equal(win.newer.hidden, true);
    await app.loadEarlier(win); // clicked from the old slice meanwhile
    releaseHit();
    await tick(); await tick(); await tick();
    assert.equal(requested.some((u) => u.includes('before=111')), false);
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [1, 15]);
    assert.equal(win.loading, false);
    assert.equal(win.newer.hidden, false);
  } finally {
    window.close();
  }
});

test('retrying a failed message from a search slice jumps to the latest first', async () => {
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=16')) return { ...pageOf([14, 15], true), hasNewer: true };
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      return { status: 200, body: { id: 101, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: body.clientMessageId, body: body.body, sentUtc: new Date().toISOString() } };
    }
    if (url.includes('/messages?limit=')) return pageOf([99, 100], true);
    return { status: 204, body: null };
  }, '<section data-chat-page data-open-with="peer"></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.page.current;
    const failed = { id: 0, clientMessageId: 'c-f', senderUserId: 'me', recipientUserId: 'peer', body: 'retry me', failed: true };
    win.messages.push(failed);
    app.page.open('peer', 15);
    await tick(); await tick();
    assert.equal(win.hasNewer, true);
    await app.deliver(win, failed); // the Retry link
    await tick(); await tick(); await tick();
    const ids = Array.from(win.messages, (m) => m.id);
    assert.equal(win.hasNewer, false);
    assert.equal(ids.includes(14), false);
    assert.deepEqual(ids.slice(-3), [99, 100, 101]);
  } finally {
    window.close();
  }
});

test('a send that completes after an older search slice opened does not land below the gap', async () => {
  let releaseSend;
  const sendGate = new Promise((resolve) => { releaseSend = resolve; });
  const requested = [];
  const window = bootApp(async (url, init) => {
    requested.push(url);
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('before=16')) return { ...pageOf([14, 15], true), hasNewer: true };
    if (url.endsWith('/messages') && init.method === 'POST') {
      await sendGate;
      const body = JSON.parse(init.body);
      return { status: 200, body: { id: 101, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: body.clientMessageId, body: body.body, sentUtc: new Date().toISOString() } };
    }
    if (url.includes('after=15')) return { ...pageOf([16, 100], false), hasNewer: false };
    if (url.includes('/messages?limit=')) return pageOf([99, 100], true);
    return { status: 204, body: null };
  }, '<section data-chat-page data-open-with="peer"></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.page.current;
    win.input.value = 'sent before searching';
    app.send(win);
    app.page.open('peer', 15); // opened while the send is still in flight
    await tick(); await tick();
    releaseSend();
    await tick(); await tick(); await tick();
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [14, 15]);
    assert.equal(win.hasNewer, true);

    await app.loadNewer(win);
    assert.ok(requested.some((u) => u.includes('after=15')));
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [14, 15, 16, 100, 101]);
  } finally {
    window.close();
  }
});

test('a send in flight when its conversation moves to the Messages page reports there', async () => {
  let releaseSend;
  const sendGate = new Promise((resolve) => { releaseSend = resolve; });
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.endsWith('/messages') && init.method === 'POST') {
      await sendGate;
      return { status: 500, body: { detail: 'Server error' } };
    }
    if (url.includes('/messages')) return pageOf([], false);
    return { status: 204, body: null };
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const docked = app.openWindow('peer', { focus: false });
    await tick();
    docked.input.value = 'from the dock';
    app.send(docked);
    app.page.open('peer', 0); // moves the conversation, unsent message included
    await tick();
    releaseSend();
    await tick(); await tick(); await tick();
    const view = app.page.current;
    const retry = view.log.querySelector('.pm-chat__retry');
    assert.ok(retry, 'the visible view should offer Retry');
    assert.equal(view.log.textContent.includes('Sending…'), false);
  } finally {
    window.close();
  }
});

// --- Status messages, unsend, chat buttons next to names ------------------------------------

test('status messages show for others and my own can be set from the contact list', async () => {
  const posted = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, statusMessage: 'In review meeting till 4' }];
    if (url.endsWith('/status') && init.method === 'POST') {
      posted.push(JSON.parse(init.body).message);
      return { userId: 'me', message: JSON.parse(init.body).message };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: 'At my desk' };
    return pageOf([], false);
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.statusInput.value, 'At my desk');
    assert.equal(app.buddy.querySelector('.pm-chat__contact-note').textContent, 'In review meeting till 4');

    const win = app.openWindow('peer', { focus: false });
    assert.match(win.status.textContent, /In review meeting till 4/);

    app.onStatus({ userId: 'peer', message: null });
    assert.equal(app.buddy.querySelector('.pm-chat__contact-note'), null);

    app.statusInput.value = '  Out   for lunch ';
    await app.saveMyStatus();
    assert.deepEqual(posted, ['Out for lunch']);
    await app.saveMyStatus(); // unchanged: no second request
    assert.equal(posted.length, 1);
  } finally {
    window.close();
  }
});

test('my recent messages offer Unsend until the window passes, and unsent ones show a placeholder', async () => {
  const now = Date.now();
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsend') && init.method === 'POST') {
      return { status: 200, body: { id: 2, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-2', body: '', sentUtc: new Date(now).toISOString(), isUnsent: true } };
    }
    if (url.includes('/messages')) {
      return {
        messages: [
          { id: 1, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-1', body: 'old', sentUtc: new Date(now - 10 * 60000).toISOString() },
          { id: 2, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-2', body: 'fresh', sentUtc: new Date(now).toISOString() },
          { id: 3, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-3', body: 'theirs', sentUtc: new Date(now).toISOString() },
        ],
        hasMore: false,
      };
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    app.unsendMs = 5 * 60000;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const links = win.log.querySelectorAll('.pm-chat__unsend');
    assert.equal(links.length, 1, 'only my message from the last five minutes');

    await app.unsend(win, win.messages.find((m) => m.id === 2));
    const unsent = win.log.querySelector('.is-unsent .pm-chat__bubble');
    assert.equal(unsent.textContent, 'You unsent a message');
    assert.equal(win.log.querySelectorAll('.pm-chat__unsend').length, 0);

    app.onUnsent({ id: 3, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-3', body: '', sentUtc: new Date(now).toISOString(), isUnsent: true });
    const texts = Array.from(win.log.querySelectorAll('.is-unsent .pm-chat__bubble'), (b) => b.textContent);
    assert.deepEqual(texts, ['You unsent a message', 'Message unsent']);
    assert.equal(win.log.textContent.includes('theirs'), false);
  } finally {
    window.close();
  }
});

test('a refused unsend explains why', async () => {
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsend') && init.method === 'POST') return { status: 409, body: { detail: 'A message can only be unsent within 5 minutes of sending it.' } };
    if (url.includes('/messages')) return { messages: [{ id: 2, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-2', body: 'fresh', sentUtc: new Date().toISOString() }], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    app.unsendMs = 5 * 60000;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    await app.unsend(win, win.messages[0]);
    assert.match(win.log.querySelector('.pm-chat__unsend-error').textContent, /within 5 minutes/);
  } finally {
    window.close();
  }
});

test('names marked data-chat-user get one chat button, never for myself', async () => {
  const window = bootApp(async (url) => (url.endsWith('/contacts') ? [contact] : pageOf([], false)),
    '<p><span id="po" data-chat-user="peer" data-chat-name="Peer Person">PO Peer Person</span>'
    + '<span id="me" data-chat-user="me">Me</span><span id="none" data-chat-user="">Unassigned</span></p>');
  try {
    await tick();
    const app = window.PMChat;
    const doc = window.document;
    app.attachPersonButtons(doc); // again: must not duplicate
    assert.equal(doc.querySelectorAll('#po .pm-chat-person').length, 1);
    assert.equal(doc.querySelector('#po .pm-chat-person').getAttribute('aria-label'), 'Chat with Peer Person');
    assert.equal(doc.querySelectorAll('#me .pm-chat-person, #none .pm-chat-person').length, 0);

    doc.querySelector('#po .pm-chat-person').click();
    assert.ok(app.windows.get('peer'));
    assert.equal(doc.activeElement, app.windows.get('peer').input);
  } finally {
    window.close();
  }
});

test('an unsend that arrives while history is loading is not undone by the response', async () => {
  let releaseHistory;
  const historyGate = new Promise((resolve) => { releaseHistory = resolve; });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/messages')) {
      await historyGate; // read on the server before the unsend
      return { messages: [{ id: 7, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-7', body: 'withdrawn text', sentUtc: new Date().toISOString() }], hasMore: false };
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    app.onUnsent({ id: 7, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-7', body: '', sentUtc: new Date().toISOString(), isUnsent: true });
    releaseHistory();
    await tick(); await tick(); await tick();
    assert.equal(win.log.textContent.includes('withdrawn text'), false);
    assert.equal(win.messages[0].isUnsent, true);

    // A stale copy merged later cannot restore it either.
    win.messages = window.PMChatInternals.mergeMessages(win.messages, [{ id: 7, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-7', body: 'withdrawn text' }]);
    assert.equal(win.messages[0].isUnsent, true);
  } finally {
    window.close();
  }
});

test('unsends missed while offline are applied on reconnect, also to older loaded messages', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsent?since=')) {
      asked.push(url);
      return { ids: [1], hasMore: false };
    }
    if (url.includes('/messages')) return pageOf([1, 2], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    app.resync();
    await tick(); await tick(); await tick();
    assert.equal(asked.length, 1);
    assert.equal(win.messages.find((m) => m.id === 1).isUnsent, true);
    assert.equal(app.offlineSince, null);
  } finally {
    window.close();
  }
});

test('an unsent message leaves the search results, also from a late response', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('/search')) {
      return [
        { messageId: 15, peerUserId: 'peer', peerDisplayName: 'Peer Person', senderUserId: 'peer', body: 'secret minutes', sentUtc: '2026-10-01T09:00:00Z' },
        { messageId: 16, peerUserId: 'peer', peerDisplayName: 'Peer Person', senderUserId: 'peer', body: 'other minutes', sentUtc: '2026-10-01T09:00:00Z' },
      ];
    }
    return pageOf([], false);
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const page = app.page;
    page.searchInput.value = 'minutes';
    await page.runSearch();
    assert.equal(page.results.querySelectorAll('.pm-chat-page__hit').length, 2);

    app.onUnsent({ id: 15, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-15', body: '', sentUtc: new Date().toISOString(), isUnsent: true });
    assert.equal(page.results.textContent.includes('secret minutes'), false);
    assert.equal(page.results.querySelectorAll('.pm-chat-page__hit').length, 1);

    await page.runSearch(); // the server copy still lists it (in flight before the unsend)
    assert.equal(page.results.textContent.includes('secret minutes'), false);
  } finally {
    window.close();
  }
});

test('a failed unsend catch-up after reconnecting is retried until it succeeds', async () => {
  let failures = 1;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsent?since=')) {
      if (failures > 0) { failures -= 1; return { status: 500, body: {} }; }
      return { ids: [1], hasMore: false };
    }
    if (url.includes('/messages')) return pageOf([1, 2], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    await app.syncUnsent(true); // fails
    assert.ok(app.unsentRetry, 'a retry is scheduled');
    assert.notEqual(app.offlineSince, null);
    window.clearTimeout(app.unsentRetry);
    await app.syncUnsent(true); // the retry
    assert.equal(app.unsentRetry, null);
    assert.equal(app.offlineSince, null);
    assert.equal(win.messages.find((m) => m.id === 1).isUnsent, true);
  } finally {
    window.close();
  }
});

test('unsends between the first history load and the first connection are caught up', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsent?since=')) {
      asked.push(url);
      return { ids: [1], hasMore: false };
    }
    if (url.includes('/messages')) return pageOf([1, 2], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    assert.ok(app.offlineSince, 'tracking starts with the page, before any connection');
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.resync(); // what the first successful connection does
    await tick(); await tick(); await tick();
    assert.equal(asked.length, 1);
    assert.equal(win.messages.find((m) => m.id === 1).isUnsent, true);
    assert.equal(app.offlineSince, null);
  } finally {
    window.close();
  }
});

test('unsend catch-up reads every page before counting itself done', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsent?since=')) {
      asked.push(url);
      return url.includes('before=') ? { ids: [3, 1], hasMore: false } : { ids: [9, 7], hasMore: true };
    }
    if (url.includes('/messages')) return pageOf([1, 2, 3], false);
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    await app.syncUnsent(true);
    assert.equal(asked.length, 2);
    assert.ok(asked[1].includes('before=7'));
    assert.deepEqual(Array.from(win.messages.filter((m) => m.isUnsent), (m) => m.id), [1, 3]);
    assert.equal(app.offlineSince, null);
  } finally {
    window.close();
  }
});

test('unsend catch-up looks back over the whole drop-detection window', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsent?since=')) { asked.push(url); return { ids: [], hasMore: false }; }
    return pageOf([], false);
  });
  try {
    await tick();
    const app = window.PMChat;
    const noticed = new Date('2026-10-22T10:00:00Z');
    app.offlineSince = noticed;
    await app.syncUnsent(true);
    const since = new Date(decodeURIComponent(asked[0].split('since=')[1]));
    assert.ok(noticed.getTime() - since.getTime() >= 150000, 'covers the 90 s timeout plus skew');
  } finally {
    window.close();
  }
});

test('a drop during catch-up keeps the watermark for the next catch-up', async () => {
  let release;
  const gate = new Promise((resolve) => { release = resolve; });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsent?since=')) { await gate; return { ids: [], hasMore: false }; }
    return pageOf([], false);
  });
  try {
    await tick();
    const app = window.PMChat;
    const running = app.syncUnsent(true);
    app.markOffline(); // dropped again while the request was in flight
    release();
    await running;
    assert.notEqual(app.offlineSince, null);
  } finally {
    window.close();
  }
});

// --- Group chats ------------------------------------------------------------------------------

const desk = { id: 5, title: 'TEC desk', managerUserId: 'me', memberCount: 3, unreadCount: 2, lastMessageUtc: '2026-10-22T09:00:00Z' };
const deskMembers = [
  { userId: 'me', displayName: 'Me Myself', initials: 'MM', isActive: true, lastReadMessageId: 12 },
  { userId: 'peer', displayName: 'Peer Person', initials: 'PP', isActive: true, lastReadMessageId: 11 },
  { userId: 'third', displayName: 'Third Officer', initials: 'TO', isActive: true, lastReadMessageId: 10 },
];

function groupMessage(id, sender, body, extra) {
  return { id, senderUserId: sender, recipientUserId: '', clientMessageId: `c-${id}`, body, sentUtc: new Date().toISOString(), groupId: 5, ...extra };
}

function groupApp(extra, extraBody) {
  return bootApp(async (url, init) => {
    if (extra) {
      const answer = await extra(url, init);
      if (answer !== undefined) return answer;
    }
    // Fresh copies: the app mutates what it is given (unread counts), and other tests share these.
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }, { ...contact, userId: 'third', displayName: 'Third Officer', initials: 'TO', unreadCount: 0 }];
    if (url.endsWith('/groups')) return [{ ...desk }];
    if (url.includes('/groups/5/messages')) {
      return {
        groupId: 5,
        messages: [
          groupMessage(10, 'me', '', { eventKind: 'Created', eventData: 'TEC desk' }),
          groupMessage(11, 'peer', 'Minutes attached'),
          groupMessage(12, 'me', 'Thanks'),
        ],
        hasMore: false,
        hasNewer: false,
        members: deskMembers.map((m) => ({ ...m })),
      };
    }
    return { status: 204, body: null };
  }, extraBody);
}

test('groups are listed with their unread count, which joins the launcher total', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const row = app.buddy.querySelector('.pm-chat__contact');
    assert.match(row.textContent, /TEC desk/);
    assert.match(row.textContent, /3 people/);
    assert.equal(app.unreadTotal(), 2);
    assert.equal(window.document.querySelector('[data-chat-launcher]').getAttribute('aria-label'), 'Open chat, 2 unread');
  } finally {
    window.close();
  }
});

test('a group window shows notices, who said what, and "Seen by" ticks', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow(window.PMChatInternals.groupKey(5), { focus: false });
    await tick(); await tick();
    assert.equal(win.name.textContent, 'TEC desk');
    assert.equal(win.log.querySelector('.pm-chat__event').textContent, 'You created the group “TEC desk”');
    assert.equal(win.log.querySelector('.pm-chat__sender').textContent, 'Peer Person');
    const tick12 = win.log.querySelector('.is-mine .pm-chat__tick');
    assert.equal(tick12.getAttribute('aria-label'), 'Sent'); // nobody else has read message 12 yet

    app.onGroupRead({ groupId: 5, userId: 'peer', upToMessageId: 12 });
    assert.equal(win.log.querySelector('.is-mine .pm-chat__tick').getAttribute('aria-label'), 'Seen by Peer Person');
    assert.equal(win.log.querySelector('.is-mine .pm-chat__tick').classList.contains('is-seen'), false);

    app.onGroupRead({ groupId: 5, userId: 'third', upToMessageId: 12 });
    const both = win.log.querySelector('.is-mine .pm-chat__tick');
    assert.equal(both.getAttribute('aria-label'), 'Seen by Peer Person, Third Officer');
    assert.equal(both.classList.contains('is-seen'), true);
  } finally {
    window.close();
  }
});

test('a group message pops the group open and counts as unread; notices do not', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.onMessage(groupMessage(20, 'peer', '', { eventKind: 'Added', eventData: 'third' }));
    assert.equal(app.windows.has('g:5'), false, 'a notice does not pop a window');
    assert.equal(app.groups.get(5).unreadCount, 2);

    app.onMessage(groupMessage(21, 'peer', 'Agenda for Friday'));
    assert.ok(app.windows.has('g:5'));
    assert.equal(app.groups.get(5).unreadCount, 3);
  } finally {
    window.close();
  }
});

test('typing in a group names who is typing and signals TypingInGroup', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const calls = fakeHub(app);
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    app.onGroupTyping({ groupId: 5, userId: 'peer' });
    assert.equal(win.status.textContent, 'Peer Person is typing…');
    app.onGroupTyping({ groupId: 5, userId: 'third' });
    assert.equal(win.status.textContent, 'Peer Person and Third Officer are typing…');

    win.input.value = 'x';
    win.input.dispatchEvent(new window.Event('input'));
    assert.deepEqual(calls.filter(([m]) => m === 'TypingInGroup'), [['TypingInGroup', 5]]);
  } finally {
    window.close();
  }
});

test('sending in a group posts to the group and shows the saved message', async () => {
  const posts = [];
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/groups/5/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      posts.push(body);
      return { status: 200, body: groupMessage(30, 'me', body.body, { clientMessageId: body.clientMessageId }) };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    win.input.value = 'Noted';
    app.send(win);
    await tick(); await tick();
    assert.equal(posts.length, 1);
    assert.equal(posts[0].body, 'Noted');
    assert.equal(posts[0].recipientUserId, undefined);
    assert.ok(win.messages.some((m) => m.id === 30));
  } finally {
    window.close();
  }
});

test('being removed from a group closes its reply box and drops it from the list', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    app.onGroupRemoved(5);
    assert.equal(win.form.hidden, true);
    assert.match(win.notice.textContent, /no longer in this group/);
    assert.equal(app.groupList.children.length, 0);
    assert.equal(app.unreadTotal(), 0);
  } finally {
    window.close();
  }
});

test('a 410 from a group means the user was removed meanwhile', async () => {
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/groups/5/messages') && init.method === 'POST') return { status: 410, body: { detail: 'You are not in this group.' } };
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    win.input.value = 'Hello?';
    app.send(win);
    await tick(); await tick(); await tick();
    assert.equal(app.groups.has(5), false);
    assert.equal(win.form.hidden, true);
  } finally {
    window.close();
  }
});

test('the manager sees Remove and Rename; leaving needs a second click', async () => {
  const actions = [];
  const window = groupApp(async (url, init) => {
    if (url.includes('/groups/5/') && init.method === 'POST' && !url.endsWith('/read') && !url.endsWith('/messages')) {
      actions.push(url.replace(/^.*\/groups\/5/, ''));
      return { status: 200, body: { id: 5, title: 'TEC desk', managerUserId: 'peer', members: deskMembers.filter((m) => m.userId !== 'me') } };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    win.people.click();
    const panel = win.panel;
    assert.equal(panel.hidden, false);
    assert.equal(panel.querySelectorAll('[data-focus-key^="remove:"]').length, 2, 'remove buttons for the two others');
    assert.equal(panel.querySelectorAll('[data-focus-key^="chat:"]').length, 2, 'a chat button for each of the others');
    assert.ok(panel.querySelector('.pm-chat__members-rename'));

    panel.querySelector('.pm-chat__leave').click();
    assert.deepEqual(actions, []);
    panel.querySelector('.pm-chat__leave').click(); // the armed button is a fresh one after the redraw
    await tick(); await tick();
    assert.deepEqual(actions, ['/leave']);
    assert.equal(app.groups.has(5), false);

    // Someone who does not manage the group gets neither Remove nor Rename.
    app.onGroupChanged({ id: 5, title: 'TEC desk', managerUserId: 'peer', members: deskMembers });
    win.panelOpen = true;
    app.renderMembersPanel(win);
    assert.equal(panel.querySelectorAll('[data-focus-key^="remove:"]').length, 0);
    assert.equal(panel.querySelector('.pm-chat__members-rename'), null);
  } finally {
    window.close();
  }
});

test('New group posts the name and the chosen people, then opens the group', async () => {
  const created = [];
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/groups') && init.method === 'POST') {
      created.push(JSON.parse(init.body));
      return { status: 200, body: { id: 9, title: 'Night shift', managerUserId: 'me', members: deskMembers } };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.openGroupForm();
    const form = app.groupForm;
    form.querySelector('input[type="text"]').value = 'Night shift';
    form.querySelector('.pm-chat__picker-list input').click();
    form.dispatchEvent(new window.Event('submit', { cancelable: true }));
    await tick(); await tick();
    assert.equal(created.length, 1);
    assert.equal(created[0].title, 'Night shift');
    assert.equal(created[0].memberUserIds.length, 1);
    assert.ok(app.windows.has('g:9'));
    assert.equal(form.hidden, true);
  } finally {
    window.close();
  }
});

test('the Messages page lists groups and opens a group search hit', async () => {
  const window = groupApp(async (url) => {
    if (url.includes('/search')) {
      assert.ok(url.includes('groups=true'), 'the page asks for group hits (a bool the endpoint can bind)');
      return [{ messageId: 11, peerUserId: '', peerDisplayName: 'TEC desk', senderUserId: 'peer', body: 'Minutes attached', sentUtc: '2026-10-22T08:00:00Z', groupId: 5 }];
    }
    if (url.includes('/groups/5/messages') && url.includes('before=12')) {
      return { groupId: 5, messages: [groupMessage(11, 'peer', 'Minutes attached')], hasMore: true, hasNewer: true, members: deskMembers };
    }
    return undefined;
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick(); await tick();
    const page = window.PMChat.page;
    assert.match(page.list.textContent, /TEC desk/);
    page.searchInput.value = 'minutes';
    await page.runSearch();
    const hit = page.results.querySelector('.pm-chat-page__hit');
    assert.match(hit.textContent, /TEC desk \(group\)/);
    assert.match(hit.textContent, /Peer Person: /);
    hit.click();
    await tick(); await tick();
    assert.equal(page.current.groupId, 5);
    assert.equal(page.current.highlightId, 11);
  } finally {
    window.close();
  }
});

test('member counts read naturally', () => {
  const { PMChatInternals } = load();
  assert.equal(PMChatInternals.peopleCount(1), '1 person');
  assert.equal(PMChatInternals.peopleCount(3), '3 people');
});

test('group messages arrive on their own hub events, never on ReceiveMessage', async () => {
  const handlers = {};
  const window = groupApp();
  try {
    await tick();
    function Builder() {}
    Builder.prototype.withUrl = function () { return this; };
    Builder.prototype.withAutomaticReconnect = function () { return this; };
    Builder.prototype.build = function () {
      return {
        on: (name, fn) => { handlers[name] = fn; },
        onreconnecting() {}, onreconnected() {}, onclose() {},
        start: () => new Promise(() => {}),
        state: 'Disconnected',
      };
    };
    window.signalR = { HubConnectionBuilder: Builder };
    window.PMChat.hubUrl = '/hubs/chat';
    window.PMChat.connect();
    assert.ok(handlers.ReceiveGroupMessage, 'listens for ReceiveGroupMessage');
    assert.ok(handlers.GroupMessageUnsent, 'listens for GroupMessageUnsent');
    await tick();
    handlers.ReceiveGroupMessage(groupMessage(40, 'peer', 'On the group channel'));
    assert.ok(window.PMChat.windows.get('g:5').messages.some((m) => m.id === 40));
  } finally {
    window.close();
  }
});

// --- Review fixes: links, 404s, ticks, the people panel, drafts --------------------------------

test('group links are normalised and malformed ones are refused', () => {
  const { PMChatInternals } = load();
  assert.equal(PMChatInternals.conversationKey('g:05'), 'g:5');
  assert.equal(PMChatInternals.conversationKey('g:5.5'), '');
  assert.equal(PMChatInternals.conversationKey('g:-3'), '');
  assert.equal(PMChatInternals.conversationKey('g:abc'), '');
  assert.equal(PMChatInternals.conversationKey('g:'), '');
  assert.equal(PMChatInternals.conversationKey('peer'), 'peer');
  assert.equal(PMChatInternals.groupIdOf('g:5.5'), 0);
  assert.equal(PMChatInternals.groupIdOf('g:99999999999999999'), 0, 'beyond a safe integer');
});

test('an ordinary 404 is an error for that request; only "chat is off" stands chat down', async () => {
  let off = false;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/groups/77')) {
      return off ? { status: 404, headers: { 'X-Chat-Disabled': 'true' }, body: null } : { status: 404, body: null };
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    await assert.rejects(app.request('GET', '/groups/77/messages'));
    assert.notEqual(app.stopped, true);
    assert.equal(app.root.hidden, false);

    off = true;
    await assert.rejects(app.request('GET', '/groups/77/messages'));
    assert.equal(app.stopped, true);
    assert.equal(app.root.hidden, true);
  } finally {
    window.close();
  }
});

test('"Seen" in a group waits only for members who can read the message', () => {
  const { PMChatInternals } = load();
  const message = { id: 12, sentUtc: '2026-10-22T09:00:00Z' };
  const members = [
    { userId: 'me', isActive: true, lastReadMessageId: 12 },
    { userId: 'peer', isActive: true, lastReadMessageId: 12, joinedUtc: '2026-10-01T00:00:00Z' },
    { userId: 'gone', isActive: false, lastReadMessageId: 3 }, // inactive: never reads
    { userId: 'late', isActive: true, lastReadMessageId: null, joinedUtc: '2026-10-22T10:00:00Z' }, // joined after it
  ];
  assert.equal(PMChatInternals.seenByEveryone(members, 'me', message), true);
  // The label never names someone who joined after the message, however far they have read.
  members[3].lastReadMessageId = 40;
  assert.deepEqual(Array.from(PMChatInternals.seenBy(members, 'me', message), (m) => m.userId), ['peer']);
  members[1].lastReadMessageId = 11;
  assert.equal(PMChatInternals.seenByEveryone(members, 'me', message), false);
  assert.equal(PMChatInternals.seenByEveryone([{ userId: 'me', isActive: true }], 'me', message), false, 'nobody else');
});

test('the people panel covers the window, not the scrolled messages, and keeps work across changes', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    win.people.click();
    const panel = win.panel;
    assert.notEqual(panel.parentNode, win.body, 'not inside the scrolling body');
    assert.ok(panel.parentNode.classList.contains('pm-chat__window-stage'));

    // Start adding someone and renaming, arm Leave, then another member changes the group.
    const details = panel.querySelector('.pm-chat__members-add');
    details.open = true;
    details.dispatchEvent(new window.Event('toggle'));
    const rename = panel.querySelector('.pm-chat__members-rename input');
    rename.value = 'TEC desk (Nov)';
    rename.dispatchEvent(new window.Event('input'));
    panel.querySelector('.pm-chat__leave').click();
    panel.querySelector('.pm-chat__members-rename input').focus();

    app.onGroupChanged({ id: 5, title: 'TEC desk', managerUserId: 'me', members: deskMembers.map((m) => ({ ...m })) });

    const renameAgain = panel.querySelector('.pm-chat__members-rename input');
    assert.equal(panel.querySelector('.pm-chat__members-add').open, true);
    assert.equal(renameAgain.value, 'TEC desk (Nov)');
    assert.equal(window.document.activeElement, renameAgain, 'focus survives');
    assert.match(panel.querySelector('.pm-chat__leave').textContent, /Leave\?/);

    // Closing the panel forgets it and returns focus to the people button.
    panel.querySelector('.pm-chat__members-head button').click();
    assert.equal(panel.hidden, true);
    assert.equal(window.document.activeElement, win.people);
    win.people.click();
    assert.equal(panel.querySelector('.pm-chat__members-rename input').value, 'TEC desk');
  } finally {
    window.close();
  }
});

test('ticked people survive a group change, except anyone who joined meanwhile', async () => {
  const window = groupApp(async (url) => {
    if (url.endsWith('/contacts')) {
      return ['peer', 'third', 'fourth', 'fifth'].map((id) => ({ ...contact, userId: id, displayName: 'Person ' + id, unreadCount: 0 }));
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    win.people.click();
    const tickFor = (id) => win.panel.querySelector('[data-focus-key="pick:' + id + '"]');
    tickFor('fourth').click();
    tickFor('fifth').click();
    assert.deepEqual(Array.from(win.panelState.chosen).sort(), ['fifth', 'fourth']);

    // Someone else adds "fourth".
    app.onGroupChanged({
      id: 5,
      title: 'TEC desk',
      managerUserId: 'me',
      members: deskMembers.concat([{ userId: 'fourth', displayName: 'Person fourth', initials: 'PF', isActive: true, lastReadMessageId: null }]),
    });
    assert.deepEqual(Array.from(win.panelState.chosen), ['fifth']);
    assert.equal(tickFor('fifth').checked, true);
    assert.equal(tickFor('fourth'), null);
  } finally {
    window.close();
  }
});

test('the people panel waits for members, then fills in when they arrive', async () => {
  let release;
  const gate = new Promise((resolve) => { release = resolve; });
  const window = groupApp(async (url) => {
    if (url.includes('/groups/5/messages')) await gate;
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    win.people.click();
    assert.match(win.panel.textContent, /Loading/);
    assert.equal(win.panel.querySelector('.pm-chat__members-add'), null);

    // Codex review on #2734: the open panel must not stay on "Loading…".
    release();
    await tick(); await tick(); await tick();
    assert.doesNotMatch(win.panel.textContent, /Loading/);
    assert.equal(win.panel.querySelectorAll('.pm-chat__members-list li').length, 3);
    assert.ok(win.panel.querySelector('.pm-chat__members-add'));
  } finally {
    release();
    window.close();
  }
});

test('being added back to a group reloads it from the new membership', async () => {
  let loads = 0;
  const window = groupApp(async (url, init) => {
    if (url.includes('/groups/5/messages') && (!init.method || init.method === 'GET')) {
      loads += 1;
      if (loads > 1) {
        return {
          groupId: 5,
          messages: [groupMessage(50, 'peer', '', { eventKind: 'Added', eventData: 'me' })],
          hasMore: false,
          hasNewer: false,
          members: deskMembers.map((m) => ({ ...m })),
        };
      }
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    assert.equal(loads, 1);
    app.onGroupRemoved(5);
    app.onGroupChanged({ id: 5, title: 'TEC desk', managerUserId: 'peer', members: deskMembers.map((m) => ({ ...m })) });
    await tick(); await tick();
    assert.equal(loads, 2);
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [50]);
    assert.equal(win.form.hidden, false);
  } finally {
    window.close();
  }
});

test('being added back while an older search slice is open still loads the new membership', async () => {
  let latest = 0;
  const window = groupApp(async (url, init) => {
    if (url.includes('/groups/5/messages') && (!init.method || init.method === 'GET') && !url.includes('before=') && !url.includes('after=')) {
      latest += 1;
      if (latest > 1) {
        return {
          groupId: 5,
          messages: [groupMessage(50, 'peer', '', { eventKind: 'Added', eventData: 'me' })],
          hasMore: false,
          hasNewer: false,
          members: deskMembers.map((m) => ({ ...m })),
        };
      }
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    // As if a search hit had opened an older slice of the conversation.
    win.hasNewer = true;
    win.highlightId = 11;

    app.onGroupRemoved(5);
    app.onGroupChanged({ id: 5, title: 'TEC desk', managerUserId: 'peer', members: deskMembers.map((m) => ({ ...m })) });
    await tick(); await tick();

    assert.equal(latest, 2);
    assert.equal(win.hasNewer, false);
    assert.deepEqual(Array.from(win.messages, (m) => m.id), [50]);
  } finally {
    window.close();
  }
});

function narrow(window) {
  Object.defineProperty(window, 'innerWidth', { value: 390, configurable: true });
}

test('a message does not push aside a window someone is typing in; it waits as unread', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    narrow(window);
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.input.value = 'Half a thought';
    win.input.blur();

    app.onMessage({ id: 70, senderUserId: 'third', recipientUserId: 'me', clientMessageId: 'c-70', body: 'Ping', sentUtc: new Date().toISOString() });
    assert.equal(app.windows.has('third'), false);
    assert.equal(app.windows.get('peer'), win);
    assert.equal(app.contacts.get('third').unreadCount, 1);
  } finally {
    window.close();
  }
});

test('a draft and a failed message come back when a closed window is reopened', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    narrow(window);
    const app = window.PMChat;
    const first = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    first.input.value = 'Draft for peer';
    first.messages.push({ id: 0, clientMessageId: 'c-x', senderUserId: 'me', body: 'did not go', failed: true, sentUtc: new Date().toISOString() });

    app.openWindow('third', { focus: true }); // one window fits: peer's closes
    await tick(); await tick();
    assert.equal(app.windows.has('peer'), false);

    const again = app.openWindow('peer', { focus: true });
    assert.equal(again.input.value, 'Draft for peer');
    assert.ok(again.messages.some((m) => m.clientMessageId === 'c-x' && m.failed));
    assert.equal(app.kept.has('peer'), false);
  } finally {
    window.close();
  }
});

test('the Messages page opens a normalised group link', async () => {
  const window = groupApp(undefined, '<section data-chat-page data-open-with="g:05"></section>');
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    assert.ok(app.windows.has('g:5'));
    assert.equal(app.windows.has('g:05'), false);
  } finally {
    window.close();
  }
});

test('a group title, sender name or notice containing markup is shown as text', async () => {
  const evil = '<img src=x onerror="window.__pwned=1">';
  const window = groupApp(async (url) => {
    if (url.endsWith('/groups')) return [{ ...desk, title: evil }];
    if (url.endsWith('/contacts')) return [{ ...contact, displayName: evil, unreadCount: 0 }];
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    app.onMessage(groupMessage(60, 'peer', evil));
    app.onMessage(groupMessage(61, 'peer', '', { eventKind: 'Renamed', eventData: evil }));
    assert.equal(window.document.querySelector('img'), null);
    assert.equal(window.__pwned, undefined);
    assert.ok(win.name.textContent.includes('<img'));
  } finally {
    window.close();
  }
});

// --- Accessibility: focus that survives redraws, Esc and focus return, what screen readers hear --

const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function directMessage(id, sender, body, extra) {
  const recipient = sender === 'me' ? 'peer' : 'me';
  return { id, senderUserId: sender, recipientUserId: recipient, clientMessageId: 'c-' + id, body, sentUtc: new Date().toISOString(), ...extra };
}

function focusKeyOf(window) {
  const active = window.document.activeElement;
  return active && active.dataset ? active.dataset.focusKey || '' : '';
}

test('keyboard focus in the contact list survives presence and unread updates', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    await tick(); await tick();
    app.buddy.querySelector('[data-focus-key="contact:third"]').focus();

    app.onPresence({ userId: 'peer', isOnline: false, isAway: false });
    app.contacts.get('third').unreadCount = 4;
    app.renderContacts();

    assert.equal(focusKeyOf(window), 'contact:third');
    assert.match(window.document.activeElement.getAttribute('aria-label'), /4 unread/);

    app.buddy.querySelector('[data-focus-key="group:5"]').focus();
    app.groups.get(5).unreadCount = 7;
    app.renderContacts();
    assert.equal(focusKeyOf(window), 'group:5');
  } finally {
    window.close();
  }
});

test('focus on Unsend survives a redraw, and moves to the message box when the link goes', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.unsendMs = 5 * 60000;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.acceptSaved(win, [directMessage(30, 'me', 'Sent just now')]);
    win.log.querySelector('[data-focus-key="unsend:30"]').focus();

    app.onPeerRead({ peerUserId: 'peer', upToMessageId: 30 }); // read ticks redraw the log
    app.renderMessages(win, { stickToBottom: false });
    assert.equal(focusKeyOf(window), 'unsend:30');

    app.unsendMs = 0; // the window has passed: the link disappears on the next redraw
    app.renderMessages(win, { stickToBottom: false });
    assert.equal(win.log.querySelector('[data-focus-key="unsend:30"]'), null);
    assert.equal(window.document.activeElement, win.input);
  } finally {
    window.close();
  }
});

test('Esc minimises a window and leaves focus on its title bar; the minimise button does too', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.input.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(win.minimized, true);
    assert.equal(window.document.activeElement, win.toggle);

    win.toggle.click();
    assert.equal(win.minimized, false);
    win.minimize.click();
    assert.equal(window.document.activeElement, win.toggle);
  } finally {
    window.close();
  }
});

test('closing a window or the contact list hands focus back to the chat button', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const launcher = window.document.querySelector('[data-chat-launcher]');
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.node.querySelector('[aria-label="Close chat"]').click();
    assert.equal(app.windows.has('peer'), false);
    assert.equal(window.document.activeElement, launcher);

    app.toggleBuddy(true);
    app.buddy.querySelector('[aria-label="Close chat list"]').click();
    assert.equal(app.buddy.hidden, true);
    assert.equal(window.document.activeElement, launcher);
  } finally {
    window.close();
  }
});

test('Esc in the contact list clears the search first, then closes the list', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const launcher = window.document.querySelector('[data-chat-launcher]');
    app.toggleBuddy(true);
    const esc = (target) => target.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));

    // Esc while editing the status message cancels the edit only.
    app.statusInput.focus();
    app.statusInput.value = 'half typed';
    esc(app.statusInput);
    assert.equal(app.buddy.hidden, false);
    assert.equal(app.statusInput.value, '');

    app.search.value = 'thi';
    app.renderContacts();
    esc(app.search);
    assert.equal(app.search.value, '');
    assert.equal(app.buddy.hidden, false);

    esc(app.search);
    assert.equal(app.buddy.hidden, true);
    assert.equal(window.document.activeElement, launcher);
  } finally {
    window.close();
  }
});

test('the people panel is announced, takes focus, and Esc closes it before the window', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: true });
    await tick(); await tick();
    assert.equal(win.people.getAttribute('aria-expanded'), 'false');
    assert.equal(win.people.getAttribute('aria-controls'), win.panel.id);
    assert.equal(win.panel.getAttribute('role'), 'region');

    win.people.click();
    assert.equal(win.people.getAttribute('aria-expanded'), 'true');
    assert.equal(window.document.activeElement, win.panel);

    win.panel.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(win.panel.hidden, true);
    assert.equal(win.minimized, false, 'the first Esc only closes the panel');
    assert.equal(window.document.activeElement, win.people);
  } finally {
    window.close();
  }
});

test('a failed group change is announced', async () => {
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/groups/5/rename') && init.method === 'POST') return { status: 400, body: { detail: 'That is already the group’s name.' } };
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    win.people.click();
    await app.groupAction(win, '/rename', { title: 'TEC desk' });
    await wait(50);
    assert.match(app.announcer.textContent, /already the group/);
    assert.match(win.panel.querySelector('.pm-chat__form-error').textContent, /already the group/);
  } finally {
    window.close();
  }
});

test('screen readers hear who wrote each message, and new messages once, not the whole log', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    assert.equal(win.log.getAttribute('aria-live'), 'off');

    app.onMessage(directMessage(40, 'peer', 'Are you free at three?'));
    await wait(50);
    assert.equal(app.announcer.textContent, 'New message from Peer Person', 'not in the window: who, not what');

    win.input.focus(); // now in the conversation
    app.onMessage(directMessage(41, 'peer', 'Room 4'));
    await wait(50);
    assert.equal(app.announcer.textContent, 'Peer Person: Room 4');

    app.acceptSaved(win, [directMessage(42, 'me', 'Yes')]);
    const hidden = Array.from(win.log.querySelectorAll('.pm-chat__msg .visually-hidden'), (n) => n.textContent);
    assert.deepEqual(hidden, ['Peer Person: ', 'Peer Person: ', 'You: ']);
  } finally {
    window.close();
  }
});

test('in a group, every message names its sender for screen readers, not just the first of a run', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    app.onMessage(groupMessage(20, 'peer', 'One'));
    app.onMessage(groupMessage(21, 'peer', 'Two'));
    const lastTwo = Array.from(win.log.querySelectorAll('.pm-chat__msg')).slice(-2);
    assert.equal(lastTwo[0].querySelector('.pm-chat__sender').textContent, 'Peer Person');
    assert.equal(lastTwo[1].querySelector('.pm-chat__sender'), null);
    assert.equal(lastTwo[1].querySelector('.visually-hidden').textContent, 'Peer Person: ');
  } finally {
    window.close();
  }
});

test('the message box label follows a group rename', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: false });
    await tick(); await tick();
    assert.equal(win.input.getAttribute('aria-label'), 'Message TEC desk');
    app.onGroupChanged({ id: 5, title: 'TEC desk (Nov)', managerUserId: 'me', members: deskMembers.map((m) => ({ ...m })) });
    assert.equal(win.input.getAttribute('aria-label'), 'Message TEC desk (Nov)');
  } finally {
    window.close();
  }
});

test('a message search announces how many it found', async () => {
  const window = groupApp(async (url) => {
    if (url.includes('/search')) {
      return [{ messageId: 11, peerUserId: '', peerDisplayName: 'TEC desk', senderUserId: 'peer', body: 'Minutes attached', sentUtc: '2026-10-22T08:00:00Z', groupId: 5 }];
    }
    return undefined;
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick(); await tick();
    const page = window.PMChat.page;
    assert.equal(page.results.getAttribute('aria-live'), 'off');
    page.searchInput.value = 'minutes';
    await page.runSearch();
    await wait(50);
    assert.equal(window.PMChat.announcer.textContent, '1 message found');
  } finally {
    window.close();
  }
});

test('messages fetched while the live connection is down are announced, one or several', async () => {
  let page = [directMessage(1, 'peer', 'Hello')];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/with/peer/messages')) return { messages: page, hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    assert.equal(win.historyLoaded, true);

    page = [directMessage(1, 'peer', 'Hello'), directMessage(2, 'peer', 'Are you there?')];
    await app.loadLatest(win); // what polling does
    await wait(50);
    assert.equal(app.announcer.textContent, 'New message from Peer Person');

    page = page.concat([directMessage(3, 'peer', 'Ping'), directMessage(4, 'me', 'Yes'), directMessage(5, 'peer', 'Good')]);
    await app.loadLatest(win);
    await wait(50);
    assert.equal(app.announcer.textContent, '2 new messages from Peer Person');
  } finally {
    window.close();
  }
});

test('a message that could not be sent is announced', async () => {
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.endsWith('/messages') && init.method === 'POST') return { status: 500, body: { detail: 'The server is busy.' } };
    if (url.includes('/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    win.input.value = 'Hello';
    app.send(win);
    await tick(); await tick();
    await wait(50);
    assert.equal(app.announcer.textContent, 'Message not sent. The server is busy.');
    assert.ok(win.log.querySelector('.pm-chat__retry'));
  } finally {
    window.close();
  }
});

// --- Group management: confirmations, feedback, member list, mute -----------------------------

/** Runs the app's timers by hand: returns run(), which fires those scheduled so far. */
function manualTimers(window) {
  const pending = [];
  const real = window.setTimeout;
  window.setTimeout = (fn, ms) => {
    if (ms >= 1000) {
      pending.push(fn);
      return pending.length;
    }
    return real(fn, ms);
  };
  return () => pending.splice(0).forEach((fn) => fn());
}

async function openDeskPanel(window) {
  const app = window.PMChat;
  const win = app.openWindow('g:5', { focus: false });
  await tick(); await tick();
  win.people.click();
  return { app, win, panel: win.panel };
}

test('Remove asks for confirmation, and both confirmations disarm themselves', async () => {
  const actions = [];
  const window = groupApp(async (url, init) => {
    if (url.includes('/remove') && init.method === 'POST') {
      actions.push(url.replace(/^.*\/groups\/5/, ''));
      return { status: 200, body: { id: 5, title: 'TEC desk', managerUserId: 'me', members: deskMembers.filter((m) => m.userId !== 'third') } };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const runTimers = manualTimers(window);
    const { panel } = await openDeskPanel(window);
    const removeThird = () => panel.querySelector('[data-focus-key="remove:third"]');

    removeThird().click();
    assert.deepEqual(actions, []);
    assert.equal(removeThird().textContent, 'Confirm remove');
    assert.equal(removeThird().getAttribute('aria-label'), 'Confirm removing Third Officer');

    runTimers(); // five seconds later
    assert.equal(removeThird().textContent, 'Remove');

    panel.querySelector('.pm-chat__leave').click();
    assert.match(panel.querySelector('.pm-chat__leave').textContent, /Leave\?/);
    runTimers();
    assert.equal(panel.querySelector('.pm-chat__leave').textContent, 'Leave group');

    removeThird().click();
    removeThird().click();
    await tick(); await tick();
    assert.deepEqual(actions, ['/members/third/remove']);
    assert.equal(panel.querySelector('.pm-chat__form-notice').textContent, 'Removed Third Officer.');
  } finally {
    window.close();
  }
});

test('adding people confirms who was added, and says so to screen readers', async () => {
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/contacts')) {
      return ['peer', 'third', 'fourth'].map((id) => ({ ...contact, userId: id, displayName: id === 'peer' ? 'Peer Person' : id === 'third' ? 'Third Officer' : 'Fourth Officer', unreadCount: 0 }));
    }
    if (url.endsWith('/groups/5/members') && init.method === 'POST') {
      return { status: 200, body: { id: 5, title: 'TEC desk', managerUserId: 'me', members: deskMembers.concat([{ userId: 'fourth', displayName: 'Fourth Officer', initials: 'FO', isActive: true, lastReadMessageId: null }]) } };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const { app, panel } = await openDeskPanel(window);

    panel.querySelector('.pm-chat__members-add .btn-primary').click(); // nothing ticked
    assert.equal(panel.querySelector('.pm-chat__form-notice').textContent, 'Tick the people to add first.');

    panel.querySelector('[data-focus-key="pick:fourth"]').click();
    panel.querySelector('.pm-chat__members-add .btn-primary').click();
    await tick(); await tick();
    await wait(50);
    assert.equal(panel.querySelector('.pm-chat__form-notice').textContent, 'Added Fourth Officer.');
    assert.equal(app.announcer.textContent, 'Added Fourth Officer.');
    assert.equal(panel.querySelector('.pm-chat__members-add').open, false);
  } finally {
    window.close();
  }
});

test('the member list shows who is online and offers a direct chat', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    // Set here: other tests change the shared contact fixture's presence.
    Object.assign(window.PMChat.contacts.get('peer'), { isOnline: true, isAway: false });
    const { app, panel } = await openDeskPanel(window);
    const rows = Array.from(panel.querySelectorAll('.pm-chat__members-list li'));
    const peerRow = rows.find((r) => r.textContent.includes('Peer Person'));
    assert.ok(peerRow.querySelector('.pm-chat__presence.is-online'));
    assert.match(peerRow.textContent, /Online/);
    assert.equal(rows.find((r) => r.textContent.includes('(you)')).querySelector('[data-focus-key^="chat:"]'), null, 'no chat with yourself');

    peerRow.querySelector('[data-focus-key="chat:peer"]').click();
    assert.ok(app.windows.has('peer'));
  } finally {
    window.close();
  }
});

test('a muted group counts unread but neither pops open nor alerts, and stays muted on the next page', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    let alerts = 0;
    app.alert = () => { alerts += 1; };
    app.setMuted(5, true);
    const row = app.buddy.querySelector('[data-focus-key="group:5"]');
    assert.match(row.getAttribute('aria-label'), /muted/);
    assert.ok(row.querySelector('.pm-chat__muted'));

    app.onMessage(groupMessage(60, 'peer', 'Quiet please'));
    assert.equal(app.windows.has('g:5'), false);
    assert.equal(alerts, 0);
    assert.equal(app.groups.get(5).unreadCount, 3);

    assert.deepEqual(JSON.parse(window.localStorage.getItem('prism.chat.muted.me')), [5]);
    assert.equal(app.readMuted().has(5), true);

    app.setMuted(5, false);
    app.onMessage(groupMessage(61, 'peer', 'Back to normal'));
    assert.ok(app.windows.has('g:5'));
    assert.equal(alerts, 1);
  } finally {
    window.close();
  }
});

test('the mute switch in the people panel mutes the group and says so in the window', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const { app, win, panel } = await openDeskPanel(window);
    const box = panel.querySelector('[data-focus-key="mute"]');
    assert.equal(box.checked, false);
    box.click();
    assert.equal(app.isMuted(5), true);
    assert.match(win.status.textContent, /Muted/);
  } finally {
    window.close();
  }
});

test('a member whose account is no longer active takes no place: one more can be added', async () => {
  const many = Array.from({ length: 50 }, (_, i) => ({ userId: i === 0 ? 'me' : 'u' + i, displayName: 'User ' + i, initials: 'U', isActive: i !== 7, lastReadMessageId: 0 }));
  const window = groupApp(async (url) => {
    if (url.includes('/groups/5/messages')) {
      return { groupId: 5, messages: [], hasMore: false, hasNewer: false, members: many };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const { panel } = await openDeskPanel(window);
    const add = panel.querySelector('.pm-chat__members-add');
    add.open = true;
    assert.doesNotMatch(add.textContent, /This group is full/);
    assert.equal(add.querySelectorAll('.pm-chat__picker-list').length, 1);
  } finally {
    window.close();
  }
});

test('a full group says it is full instead of offering people to add', async () => {
  const many = Array.from({ length: 50 }, (_, i) => ({ userId: i === 0 ? 'me' : 'u' + i, displayName: 'User ' + i, initials: 'U', isActive: true, lastReadMessageId: 0 }));
  const window = groupApp(async (url) => {
    if (url.includes('/groups/5/messages')) {
      return { groupId: 5, messages: [], hasMore: false, hasNewer: false, members: many };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const { panel } = await openDeskPanel(window);
    panel.querySelector('.pm-chat__members-add').open = true;
    assert.match(panel.querySelector('.pm-chat__members-add').textContent, /This group is full \(50 people\)/);
    assert.equal(panel.querySelectorAll('.pm-chat__picker-list').length, 0);
  } finally {
    window.close();
  }
});

test('New group checks the name and the people before sending, and points at the fix', async () => {
  let posted = 0;
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/groups') && init.method === 'POST') posted += 1;
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    app.openGroupForm();
    const form = app.groupForm;
    form.dispatchEvent(new window.Event('submit', { cancelable: true }));
    assert.equal(form.querySelector('.pm-chat__form-error').textContent, 'Give the group a name.');
    assert.equal(window.document.activeElement, form.querySelector('input[type="text"]'));

    form.querySelector('input[type="text"]').value = 'Desk';
    form.dispatchEvent(new window.Event('submit', { cancelable: true }));
    assert.equal(form.querySelector('.pm-chat__form-error').textContent, 'Tick at least one other person.');
    assert.equal(window.document.activeElement, form.querySelector('input[type="search"]'));
    assert.equal(posted, 0);
  } finally {
    window.close();
  }
});

test('muting in another tab applies here, and a change here keeps what the other tab stored', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    let alerts = 0;
    app.alert = () => { alerts += 1; };

    // Another tab of the same user mutes group 5 and also group 9.
    window.localStorage.setItem('prism.chat.muted.me', JSON.stringify([5, 9]));
    window.dispatchEvent(new window.StorageEvent('storage', { key: 'prism.chat.muted.me' }));
    assert.equal(app.isMuted(5), true);
    app.onMessage(groupMessage(70, 'peer', 'Hush'));
    assert.equal(alerts, 0);
    assert.equal(app.windows.has('g:5'), false);

    // Unmuting 5 here must not drop the 9 the other tab stored.
    app.setMuted(5, false);
    assert.deepEqual(JSON.parse(window.localStorage.getItem('prism.chat.muted.me')), [9]);
  } finally {
    window.close();
  }
});

test('the people panel follows presence changes while it is open', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    Object.assign(app.contacts.get('third'), { isOnline: false, isAway: false });
    const { panel } = await openDeskPanel(window);
    const thirdRow = () => Array.from(panel.querySelectorAll('.pm-chat__members-list li')).find((r) => r.textContent.includes('Third Officer'));
    assert.match(thirdRow().textContent, /Offline/);

    app.onPresence({ userId: 'third', isOnline: true, isAway: false });
    assert.match(thirdRow().textContent, /Online/);
    assert.ok(thirdRow().querySelector('.pm-chat__presence.is-online'));
  } finally {
    window.close();
  }
});

// --- Links in messages and preview cards for PRISM records ---------------------------------------

test('links are found in text, without the punctuation that ends a sentence, and only http(s)', () => {
  const { PMChatParts } = load();
  const parts = PMChatParts.linkParts('See https://prism.local/Projects/Overview/12. Also (http://x.example/a) and javascript:alert(1)');
  const links = Array.from(parts.filter((p) => p.url), (p) => p.text);
  assert.deepEqual(links, ['https://prism.local/Projects/Overview/12', 'http://x.example/a']);
  assert.equal(parts.map((p) => p.text).join(''), 'See https://prism.local/Projects/Overview/12. Also (http://x.example/a) and javascript:alert(1)');
  assert.deepEqual(Array.from(PMChatParts.previewLinks(
    'a https://prism.local/Projects/Overview/12 b https://prism.local/Projects/Overview/12 c https://other.example/Projects/Overview/1 d https://prism.local/ActionTasks/Details/3?x=1',
    'https://prism.local')), ['/Projects/Overview/12', '/ActionTasks/Details/3?x=1']);
});

test('a message shows its links as links; other sites open in a new tab; markup stays text', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage(directMessage(80, 'peer', 'Docs at https://other.example/guide and <b>bold</b>'));
    const bubble = win.log.querySelector('.pm-chat__msg:last-child .pm-chat__bubble');
    const link = bubble.querySelector('a.pm-chat__link');
    assert.equal(link.href, 'https://other.example/guide');
    assert.equal(link.target, '_blank');
    assert.equal(link.rel, 'noopener noreferrer');
    assert.equal(bubble.querySelector('b'), null);
    assert.match(bubble.textContent, /<b>bold<\/b>/);
  } finally {
    window.close();
  }
});

test('links to PRISM records get cards from one batched request, only for what the server returns', async () => {
  const asked = [];
  const window = groupApp(async (url) => {
    if (url.includes('/previews?')) {
      asked.push(new URL(url, 'https://prism.local').searchParams.getAll('link'));
      return [
        { link: '/Projects/Overview/12', kind: 'project', title: 'Simulator Upgrade', subtitle: 'Project officer: Bob Bhatia', imageUrl: '/Projects/12/Photos/3/View/xs?v=2' },
        { link: '/ActionTasks/Details/4', kind: 'task', title: 'Collect data', subtitle: 'Task · Assigned · due 5 Nov 2026', imageUrl: null },
      ];
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage(directMessage(81, 'peer', 'Look at https://prism.local/Projects/Overview/12 and https://prism.local/ActionTasks/Details/4'));
    app.onMessage(directMessage(82, 'peer', 'and https://prism.local/Projects/Overview/99 (hidden from me)'));
    await wait(80); await tick();

    assert.equal(asked.length, 1, 'one request for the links of both messages');
    assert.deepEqual(asked[0].sort(), ['/ActionTasks/Details/4', '/Projects/Overview/12', '/Projects/Overview/99']);

    const cards = Array.from(win.log.querySelectorAll('.pm-chat__card'));
    assert.equal(cards.length, 2);
    assert.equal(cards[0].getAttribute('href'), '/Projects/Overview/12');
    assert.equal(cards[0].getAttribute('aria-label'), 'Project: Simulator Upgrade, Project officer: Bob Bhatia');
    assert.equal(cards[0].querySelector('img').getAttribute('src'), '/Projects/12/Photos/3/View/xs?v=2');
    assert.equal(cards[1].querySelector('img'), null);
    assert.match(cards[1].textContent, /Action task/);

    // Known now, so redrawing asks again for nothing.
    app.renderMessages(win, { stickToBottom: false });
    await wait(80);
    assert.equal(asked.length, 1);
  } finally {
    window.close();
  }
});

test('a card never loads a picture from another site', () => {
  const { PMChatParts } = load();
  const card = PMChatParts.previewCard({ link: '/Projects/Overview/1', kind: 'project', title: 'X', subtitle: null, imageUrl: '//evil.example/x.png' });
  assert.equal(card.querySelector('img'), null);
});

test('a failed preview request leaves plain links and is not repeated', async () => {
  let asked = 0;
  const window = groupApp(async (url) => {
    if (url.includes('/previews?')) {
      asked += 1;
      return { status: 404, body: null }; // e.g. a server from before previews existed
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage(directMessage(83, 'peer', 'https://prism.local/Projects/Overview/12'));
    await wait(80);
    app.renderMessages(win, { stickToBottom: false });
    await wait(80);
    assert.equal(asked, 1);
    assert.equal(win.log.querySelectorAll('.pm-chat__card').length, 0);
    assert.ok(win.log.querySelector('a.pm-chat__link'));
    assert.notEqual(app.stopped, true, 'a plain 404 does not switch chat off');
  } finally {
    window.close();
  }
});

// --- File attachments (chat/files.js) --------------------------------------------------------------

/** A stand-in for XMLHttpRequest: each upload waits until the test answers it. */
function fakeUploads(window) {
  const uploads = [];
  function FakeXhr() {
    this.upload = {};
    this.headers = {};
    this.status = 0;
    this.responseText = '';
    uploads.push(this);
  }
  FakeXhr.prototype.open = function (method, url) { this.method = method; this.url = url; };
  FakeXhr.prototype.setRequestHeader = function (name, value) { this.headers[name] = value; };
  FakeXhr.prototype.getResponseHeader = function () { return null; };
  FakeXhr.prototype.send = function (data) { this.data = data; };
  FakeXhr.prototype.abort = function () { this.aborted = true; if (this.onabort) this.onabort(); };
  FakeXhr.prototype.progress = function (loaded, total) { this.upload.onprogress({ lengthComputable: true, loaded, total }); };
  FakeXhr.prototype.answer = function (status, body) {
    this.status = status;
    this.responseText = JSON.stringify(body);
    this.onload();
  };
  window.XMLHttpRequest = FakeXhr;
  return uploads;
}

const attachmentsOn = 'data-attachments="on" data-attach-max-mb="1" data-attach-max-files="2"';

function fileApp(extra) {
  return bootApp(async (url, init) => {
    if (extra) {
      const answer = await extra(url, init);
      if (answer !== undefined) return answer;
    }
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  }, '', attachmentsOn);
}

function pick(window, win, files) {
  const input = win.form.querySelector('input[type="file"]');
  Object.defineProperty(input, 'files', { value: files, configurable: true });
  input.dispatchEvent(new window.Event('change'));
}

test('with attachments off there is no attach button', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const win = window.PMChat.openWindow('peer', { focus: false });
    assert.equal(win.form.querySelector('.pm-chat__attach'), null);
  } finally {
    window.close();
  }
});

test('attached files upload with progress, then go with the message (text optional)', async () => {
  const posts = [];
  const window = fileApp(async (url, init) => {
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      posts.push(body);
      return { status: 200, body: { id: 90, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: body.clientMessageId, body: '', sentUtc: new Date().toISOString(), attachments: [{ id: 7, fileName: 'plan.pdf', contentType: 'application/pdf', sizeBytes: 2048, isImage: false }] } };
    }
    return undefined;
  });
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.ok(win.form.querySelector('.pm-chat__attach'));

    pick(window, win, [new window.File(['%PDF-'], 'plan.pdf', { type: 'application/pdf' })]);
    assert.equal(uploads.length, 1);
    assert.equal(uploads[0].url, '/api/chat/attachments');
    assert.equal(uploads[0].headers['X-CSRF-TOKEN'], 't');
    uploads[0].progress(50, 100);
    assert.match(win.pendingList.textContent, /Uploading… 50%/);

    // Sending while it uploads waits, and says why.
    win.input.value = '';
    app.send(win);
    assert.equal(posts.length, 0);
    assert.match(win.pendingNote.textContent, /finish uploading/);

    uploads[0].answer(200, { id: 7, fileName: 'plan.pdf', contentType: 'application/pdf', sizeBytes: 2048, isImage: false });
    app.send(win);
    await tick(); await tick();
    assert.equal(posts.length, 1);
    assert.deepEqual(posts[0].attachmentIds, [7]);
    assert.equal(posts[0].body, '');
    assert.equal(win.pendingList.hidden, true, 'the list empties once sent');

    const card = win.log.querySelector('.pm-chat__file-card');
    assert.equal(card.getAttribute('href'), '/api/chat/attachments/7');
    assert.equal(card.getAttribute('aria-label'), 'Download plan.pdf, 2 KB');
    assert.equal(win.log.querySelector('.pm-chat__msg:last-child .pm-chat__bubble').hidden, true, 'no empty text bubble');
  } finally {
    window.close();
  }
});

test('too many or too large files are refused before uploading; a failed upload offers Retry', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();

    const big = new window.File(['x'], 'huge.pdf');
    Object.defineProperty(big, 'size', { value: 2 * 1024 * 1024 });
    pick(window, win, [big, new window.File(['a'], 'a.txt'), new window.File(['b'], 'b.txt')]);
    assert.equal(uploads.length, 1, 'only a.txt uploads: huge.pdf is too large, b.txt is one too many');
    assert.match(win.pendingList.textContent, /Larger than 1\.0 MB/);
    assert.match(win.pendingNote.textContent, /at most 2 files/);

    uploads[0].answer(400, { detail: 'Only PDF, Word … files can be sent.' });
    await wait(50);
    assert.match(win.pendingList.textContent, /Only PDF/);
    assert.match(app.announcer.textContent, /a\.txt not sent/);
    const retry = win.pendingList.querySelector('[aria-label="Retry a.txt"]');
    retry.click();
    assert.equal(uploads.length, 2);
  } finally {
    window.close();
  }
});

test('removing a waiting file cancels it, or frees its space if it already uploaded', async () => {
  const removed = [];
  const window = fileApp(async (url, init) => {
    if (url.includes('/attachments/') && url.endsWith('/remove')) {
      removed.push(url);
      return { status: 200, body: {} };
    }
    return undefined;
  });
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    pick(window, win, [new window.File(['a'], 'a.txt'), new window.File(['b'], 'b.txt')]);
    uploads[1].answer(200, { id: 12, fileName: 'b.txt', contentType: 'text/plain', sizeBytes: 1, isImage: false });

    win.pendingList.querySelector('[aria-label="Cancel a.txt"]').click();
    assert.equal(uploads[0].aborted, true);
    win.pendingList.querySelector('[aria-label="Remove b.txt"]').click();
    await tick();
    assert.deepEqual(removed, ['/api/chat/attachments/12/remove']);
    assert.equal(win.pending.length, 0);
  } finally {
    window.close();
  }
});

test('images show as thumbnails, removed files say so, and unsent messages show no files', async () => {
  const window = fileApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage({
      id: 91, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-91', body: 'Site photos', sentUtc: new Date().toISOString(),
      attachments: [
        { id: 20, fileName: 'gate.jpg', contentType: 'image/jpeg', sizeBytes: 900000, isImage: true, width: 1600, height: 1200 },
        { id: 21, isRemoved: true },
      ],
    });
    const image = win.log.querySelector('.pm-chat__thumb img');
    assert.equal(image.getAttribute('src'), '/api/chat/attachments/20?thumbnail=true');
    assert.equal(image.alt, 'gate.jpg');
    assert.equal(image.getAttribute('width'), '220');
    assert.equal(image.getAttribute('height'), '165');
    assert.equal(win.log.querySelector('.pm-chat__thumb').getAttribute('href'), '/api/chat/attachments/20');
    assert.match(win.log.querySelector('.pm-chat__file-removed').textContent, /File removed/);
    assert.equal(win.log.querySelector('.pm-chat__file-remove'), null, 'not my message: no Remove');

    app.onUnsent({ id: 91, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-91', body: '', sentUtc: new Date().toISOString(), isUnsent: true });
    assert.equal(win.log.querySelector('.pm-chat__files'), null);
  } finally {
    window.close();
  }
});

test('I can remove a file from my own message with a second click, and others see it go', async () => {
  const removed = [];
  const window = fileApp(async (url, init) => {
    if (url.endsWith('/attachments/30/remove') && init.method === 'POST') {
      removed.push(url);
      return { status: 200, body: { attachmentId: 30, messageId: 92 } };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.acceptSaved(win, [{
      id: 92, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-92', body: 'Report', sentUtc: new Date().toISOString(),
      attachments: [{ id: 30, fileName: 'report.pdf', contentType: 'application/pdf', sizeBytes: 5000, isImage: false }],
    }]);
    const button = () => win.log.querySelector('.pm-chat__file-remove');
    button().click();
    assert.equal(button().textContent, 'Remove?');
    assert.deepEqual(removed, []);
    button().click();
    await tick(); await tick();
    assert.equal(removed.length, 1);
    assert.match(win.log.querySelector('.pm-chat__file-removed').textContent, /File removed/);
    assert.match(win.log.textContent, /Report/, 'the message itself stays');

    // A removal from elsewhere (pushed) shows too.
    app.acceptSaved(win, [{
      id: 93, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-93', body: '', sentUtc: new Date().toISOString(),
      attachments: [{ id: 31, fileName: 'x.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }],
    }]);
    app.onAttachmentRemoved({ attachmentId: 31, messageId: 93 });
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 2);
  } finally {
    window.close();
  }
});

test('a live restore that arrives during catch-up is not undone by its older answer', async () => {
  let release;
  const gate = new Promise((resolve) => { release = resolve; });
  const window = fileApp(async (url) => {
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/attachments/removed?since=')) {
      await gate; // read before the restore, answered after it
      return { files: [{ attachmentId: 46, messageId: 101, groupId: null, removalReason: 'Sender' }], hasMore: false };
    }
    if (url.includes('/attachments/current?ids=')) return [];
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const file = { id: 46, fileName: 'live.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false };
    app.acceptSaved(win, [{
      id: 101, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-101', body: 'File', sentUtc: new Date().toISOString(),
      attachments: [{ id: 46, fileName: '', contentType: '', sizeBytes: 0, isImage: false, isRemoved: true }],
    }]);

    app.offlineSince = new Date();
    const catchUp = app.syncUnsent(true);
    await tick();
    app.onAttachmentRestored({ messageId: 101, attachment: file });
    release();
    await catchUp;

    assert.ok(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/46"]'));
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 0);
    assert.equal(app.removedFiles.has(46), false);
  } finally {
    window.close();
  }
});

test('a file restored while the connection was down comes back on catch-up', async () => {
  const asked = [];
  const window = fileApp(async (url) => {
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/attachments/removed?since=')) return { files: [], hasMore: false };
    if (url.includes('/attachments/current?ids=')) {
      asked.push(url);
      return [{ messageId: 99, groupId: null, attachment: { id: 44, fileName: 'back.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false } }];
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.acceptSaved(win, [{
      id: 99, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-99', body: 'File', sentUtc: new Date().toISOString(),
      attachments: [{ id: 44, fileName: 'back.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }],
    }]);
    app.onAttachmentRemoved({ attachmentId: 44, messageId: 99 });
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 1);

    app.offlineSince = new Date();
    await app.syncUnsent(true);
    assert.match(asked[0], /ids=44$/);
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 0);
    assert.ok(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/44"]'));
    assert.equal(app.removedFiles.has(44), false);
  } finally {
    window.close();
  }
});

test('files removed while the connection was down are marked on catch-up', async () => {
  const asked = [];
  const window = fileApp(async (url) => {
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/attachments/removed?since=')) {
      asked.push(url);
      return url.includes('before=')
        ? { files: [{ attachmentId: 42, messageId: 97, groupId: null }], hasMore: false }
        : { files: [{ attachmentId: 43, messageId: 98, groupId: null }], hasMore: true };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.acceptSaved(win, [{
      id: 97, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-97', body: 'Old', sentUtc: new Date().toISOString(),
      attachments: [{ id: 42, fileName: 'old.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }],
    }]);
    app.offlineSince = new Date();
    await app.syncUnsent(true);
    assert.equal(asked.length, 2, 'reads every page');
    assert.match(asked[1], /before=43/);
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 1);
    assert.equal(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/42"]'), null);
  } finally {
    window.close();
  }
});

test('a removed file stays removed when a stale copy of its message arrives later', async () => {
  const window = fileApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const message = () => ({
      id: 94, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-94', body: 'Plan', sentUtc: new Date().toISOString(),
      attachments: [{ id: 40, fileName: 'plan.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }],
    });
    app.acceptSaved(win, [message()]);
    app.onAttachmentRemoved({ attachmentId: 40, messageId: 94 });

    // A history page or send response that was in flight when the removal arrived.
    app.acceptSaved(win, [message()]);
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 1);
    assert.equal(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/40"]'), null);

    // A message held back while history loads.
    win.heldLive.push({ ...message(), id: 95, clientMessageId: 'c-95', attachments: [{ id: 41, fileName: 'b.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }] });
    app.onAttachmentRemoved({ attachmentId: 41, messageId: 95 });
    assert.equal(win.heldLive[0].attachments[0].isRemoved, true);
  } finally {
    window.close();
  }
});

test('file sizes read naturally', () => {
  const { PMChatParts } = load();
  assert.equal(PMChatParts.formatSize(512), '512 B');
  assert.equal(PMChatParts.formatSize(2048), '2 KB');
  assert.equal(PMChatParts.formatSize(1.5 * 1024 * 1024), '1.5 MB');
  assert.equal(PMChatParts.formatSize(100 * 1024 * 1024), '100 MB');
  assert.equal(PMChatParts.formatSize(1024 * 1024 * 1024), '1 GB');
  assert.equal(PMChatParts.formatSize(2.5 * 1024 * 1024 * 1024), '2.5 GB');
});

test('files waiting to be sent keep a window from being closed to make room, and survive closing', async () => {
  const window = fileApp(async (url) => {
    if (url.endsWith('/contacts')) {
      return [{ ...contact, unreadCount: 0 }, { ...contact, userId: 'third', displayName: 'Third Officer', initials: 'TO', unreadCount: 0 }];
    }
    return undefined;
  });
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    Object.defineProperty(window, 'innerWidth', { value: 390, configurable: true }); // one window fits
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    pick(window, win, [new window.File(['%PDF-'], 'plan.pdf')]);
    uploads[0].answer(200, { id: 40, fileName: 'plan.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false });
    win.input.blur();

    // A message from someone else does not push this window aside.
    app.onMessage({ id: 95, senderUserId: 'third', recipientUserId: 'me', clientMessageId: 'c-95', body: 'Hi', sentUtc: new Date().toISOString() });
    assert.equal(app.windows.get('peer'), win);
    assert.equal(app.windows.has('third'), false);

    // Opening another chat on purpose closes it, but the uploaded file comes back with it.
    app.openWindow('third', { focus: true });
    await tick(); await tick();
    assert.equal(app.windows.has('peer'), false);
    const again = app.openWindow('peer', { focus: true });
    assert.deepEqual(Array.from(again.pending, (p) => p.attachment && p.attachment.id), [40]);
    assert.match(again.pendingList.textContent, /plan\.pdf/);
  } finally {
    window.close();
  }
});

// --- Storage management: removal reasons, restores, My files ---------------------------------------

test('a restored file stays restored when a stale copy of its message arrives later', async () => {
  const window = fileApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const removedCopy = () => ({
      id: 100, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-100', body: 'Plan', sentUtc: new Date().toISOString(),
      attachments: [{ id: 45, fileName: '', contentType: '', sizeBytes: 0, isImage: false, isRemoved: true, removalReason: 'Sender' }],
    });
    app.acceptSaved(win, [removedCopy()]);
    app.onAttachmentRestored({ messageId: 100, attachment: { id: 45, fileName: 'plan.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false } });
    assert.ok(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/45"]'));

    // A history page fetched before the restore arrives afterwards.
    app.acceptSaved(win, [removedCopy()]);
    assert.ok(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/45"]'));
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 0);

    // A later removal still wins.
    app.onAttachmentRemoved({ attachmentId: 45, messageId: 100 });
    app.acceptSaved(win, [{ ...removedCopy(), attachments: [{ id: 45, fileName: 'plan.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }] }]);
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 1);
  } finally {
    window.close();
  }
});

test('a removed file says who removed it, and a restored file comes back', async () => {
  const window = fileApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.acceptSaved(win, [{
      id: 96, senderUserId: 'peer', recipientUserId: 'me', clientMessageId: 'c-96', body: 'Docs', sentUtc: new Date().toISOString(),
      attachments: [
        { id: 50, fileName: 'a.pdf', contentType: 'application/pdf', sizeBytes: 10, isImage: false },
        { id: 51, fileName: 'b.pdf', contentType: 'application/pdf', sizeBytes: 10, isImage: false },
      ],
    }]);
    app.onAttachmentRemoved({ attachmentId: 50, messageId: 96, removalReason: 'Admin' });
    app.onAttachmentRemoved({ attachmentId: 51, messageId: 96, removalReason: 'Retention' });
    const notes = Array.from(win.log.querySelectorAll('.pm-chat__file-removed'), (n) => n.textContent);
    assert.deepEqual(notes, ['File removed by an administrator', 'File removed automatically (old)']);

    app.onAttachmentRestored({ messageId: 96, attachment: { id: 50, fileName: 'a.pdf', contentType: 'application/pdf', sizeBytes: 10, isImage: false } });
    assert.equal(win.log.querySelectorAll('.pm-chat__file-removed').length, 1);
    assert.ok(win.log.querySelector('.pm-chat__file-card[href="/api/chat/attachments/50"]'));
  } finally {
    window.close();
  }
});

function myFilesApp(handler) {
  return bootApp(async (url, init) => {
    const answer = await handler(url, init);
    if (answer !== undefined) return answer;
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.endsWith('/groups')) return [];
    return { status: 204, body: null };
  }, '<section data-chat-page data-open-view="files"></section>', attachmentsOn);
}

const myFiles = {
  usedBytes: 900 * 1024 * 1024,
  allowanceBytes: 1024 * 1024 * 1024,
  undoHours: 24,
  files: [
    { id: 1, fileName: 'old-report.pdf', contentType: 'application/pdf', sizeBytes: 5 * 1024 * 1024, isImage: false, sentUtc: '2026-01-10T09:00:00Z', conversationKey: 'peer', conversationName: 'Peer Person', messageId: 10, removedUtc: null, removalReason: null, restorableUntil: null },
    { id: 2, fileName: 'photo.png', contentType: 'image/png', sizeBytes: 50 * 1024 * 1024, isImage: true, sentUtc: '2026-10-20T09:00:00Z', conversationKey: 'g:5', conversationName: 'TEC desk', messageId: 11, removedUtc: null, removalReason: null, restorableUntil: null },
    { id: 3, fileName: 'draft.docx', contentType: 'x', sizeBytes: 1024, isImage: false, sentUtc: '2026-10-21T09:00:00Z', conversationKey: 'peer', conversationName: 'Peer Person', messageId: 12, removedUtc: '2026-10-22T09:00:00Z', removalReason: 'Sender', restorableUntil: '2026-10-23T09:00:00Z' },
    { id: 4, fileName: 'gone.pdf', contentType: 'x', sizeBytes: 1024, isImage: false, sentUtc: '2026-10-21T09:00:00Z', conversationKey: 'peer', conversationName: 'Peer Person', messageId: 13, removedUtc: '2026-10-22T09:00:00Z', removalReason: 'Admin', restorableUntil: null },
  ],
};

test('My files lists my files with my usage, and opens from ?view=files', async () => {
  const window = myFilesApp(async (url) => (url.endsWith('/attachments/mine') ? myFiles : undefined));
  try {
    await tick(); await tick(); await tick(); await tick();
    const panel = window.document.querySelector('.pm-chat-files');
    assert.ok(panel, 'My files is shown');
    assert.equal(panel.querySelector('.pm-chat-files__usage-text').textContent, '900 MB of 1 GB used');
    assert.ok(panel.querySelector('.pm-chat-files__meter').classList.contains('is-high') === false);
    const names = Array.from(panel.querySelectorAll('.pm-chat-files__name'), (n) => n.textContent);
    assert.deepEqual(names, ['draft.docx', 'gone.pdf', 'photo.png', 'old-report.pdf']);
    assert.match(panel.textContent, /File removed by an administrator/);
    assert.ok(panel.querySelector('[aria-label^="Restore draft.docx"]'));
    assert.equal(panel.querySelector('[aria-label^="Restore gone.pdf"]'), null);

    panel.querySelector('select[aria-label="Sort files"]').value = 'largest';
    panel.querySelector('select[aria-label="Sort files"]').dispatchEvent(new window.Event('change'));
    assert.equal(panel.querySelector('.pm-chat-files__name').textContent, 'photo.png');
  } finally {
    window.close();
  }
});

test('removing selected files takes a second click; restore puts one back', async () => {
  const posts = [];
  const window = myFilesApp(async (url, init) => {
    if (url.endsWith('/attachments/mine')) return myFiles;
    if (url.includes('/attachments/mine/') && init.method === 'POST') {
      posts.push([url.replace(/^.*\/mine\//, ''), JSON.parse(init.body)]);
      return { status: 200, body: { files: 1, bytes: 5 * 1024 * 1024, batchId: 'b', restorableUntil: '2026-10-24T09:00:00Z' } };
    }
    return undefined;
  });
  try {
    await tick(); await tick(); await tick(); await tick();
    const panel = window.document.querySelector('.pm-chat-files');
    panel.querySelector('[aria-label="Select old-report.pdf"]').click();
    const removeButton = () => Array.from(panel.querySelectorAll('.pm-chat-files__tools button')).find((b) => /selected/.test(b.textContent));
    assert.equal(removeButton().textContent, 'Remove selected (1)');
    removeButton().click();
    assert.equal(removeButton().textContent, 'Remove 1 selected?');
    assert.equal(posts.length, 0);
    removeButton().click();
    await tick(); await tick(); await wait(50);
    assert.deepEqual(posts[0], ['remove', { ids: [1] }]);
    assert.match(panel.querySelector('.pm-chat-files__note').textContent, /Removed 1 file \(5\.0 MB\)/);

    panel.querySelector('[aria-label^="Restore draft.docx"]').click();
    await tick(); await tick();
    assert.deepEqual(posts[1], ['restore', { ids: [3] }]);
  } finally {
    window.close();
  }
});

test('the Messages page starts when the scripts run after the page is parsed, as deferred scripts do', async () => {
  // A browser runs deferred scripts once parsing has finished (readyState "interactive"), so
  // start-up happens straight away rather than on DOMContentLoaded. MessagesPage must already be
  // registered by then, or /Chat stays empty and the chat panel never loads.
  const dom = new JSDOM(`<!doctype html><html><head><meta name="csrf-token" content="t"></head><body>
    <section data-chat-page data-open-with="peer"></section>
    <div data-chat-root data-current-user-id="me" data-api-base="/api/chat" data-max-length="4000"></div>
  </body></html>`, { runScripts: 'outside-only', url: 'https://prism.local/', pretendToBeVisual: true });
  const { window } = dom;
  Object.defineProperty(window, 'crypto', { value: webcrypto, configurable: true });
  window.fetch = async (url) => ({
    ok: true,
    status: 200,
    headers: { get: () => null },
    json: async () => (String(url).endsWith('/contacts') ? [contact] : String(url).includes('/messages') ? pageOf([], false) : []),
  });
  try {
    if (window.document.readyState === 'loading') {
      await new Promise((resolve) => window.document.addEventListener('DOMContentLoaded', resolve, { once: true }));
    }
    assert.notEqual(window.document.readyState, 'loading');

    window.eval(script);
    await tick(); await tick();

    assert.ok(window.PMChat, 'the chat app started');
    assert.ok(window.PMChat.page, 'the Messages page was built');
  } finally {
    window.close();
  }
});

test('first-open tips sit at the top of the contact list until Got it, then stay gone', async () => {
  const window = bootApp(async (url) => (url.endsWith('/contacts') ? [{ ...contact }] : { status: 204, body: null }),
    '', 'data-unsend-minutes="5" data-attachments="on" data-guide-url="/Chat/Guide"');
  try {
    await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    const tips = app.buddy.querySelector('.pm-chat__tips');
    assert.ok(tips, 'tips shown the first time');
    const text = tips.textContent;
    assert.match(text, /Click a name to say hello/);
    assert.match(text, /unsend for 5 minutes/);
    assert.match(text, /paperclip/);
    assert.match(text, /saved/);
    assert.equal(tips.querySelector('a').getAttribute('href'), '/Chat/Guide');

    Array.from(tips.querySelectorAll('button')).find((b) => b.textContent === 'Got it').click();
    assert.equal(app.buddy.querySelector('.pm-chat__tips'), null);
    assert.equal(window.localStorage.getItem('prism.chat.tips.me'), 'done');
    assert.equal(window.document.activeElement, app.search);
  } finally {
    window.close();
  }

  // Next page: answered, so no tips.
  const again = bootApp(async () => ({ status: 204, body: null }));
  try {
    again.localStorage.setItem('prism.chat.tips.me', 'done');
    const app = new again.PMChatParts.ChatApp(again.document.querySelector('[data-chat-root]'));
    app.buildDock();
    assert.equal(app.tips, null);
  } finally {
    again.close();
  }
});

test('tips leave out unsend and files when those are switched off', async () => {
  const window = bootApp(async () => ({ status: 204, body: null }));
  try {
    await tick();
    const text = window.PMChat.tips.textContent;
    assert.doesNotMatch(text, /unsend/i);
    assert.doesNotMatch(text, /paperclip/);
    assert.equal(window.PMChat.tips.querySelector('a'), null, 'no guide link without a guide URL');
  } finally {
    window.close();
  }
});

// ----- Unread counts, closed windows and catch-up (review fixes) -------------------------------

test('a contacts refresh that answers with an older unread count keeps the live one', async () => {
  const held = [];
  let calls = 0;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      calls += 1;
      if (calls === 1) return [{ ...contact, unreadCount: 0 }];
      await new Promise((resolve) => { held.push(resolve); });
      return [{ ...contact, unreadCount: 0 }]; // counted before the message below arrived
    }
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const refresh = app.refreshContacts();
    await tick();
    app.onMessage(directMessage(9, 'peer', 'are you there?'));
    assert.equal(app.contacts.get('peer').unreadCount, 1);
    held.splice(0).forEach((resolve) => resolve());
    await refresh;
    assert.equal(app.contacts.get('peer').unreadCount, 1, 'the stale list does not clear the badge');
  } finally {
    window.close();
  }
});

test('a message still sending when its window closes comes back failed, with Retry, on reopening', async () => {
  let answer;
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.endsWith('/messages') && init.method === 'POST') {
      await new Promise((resolve) => { answer = resolve; });
      return { status: 500, body: { detail: 'The server is restarting.' } };
    }
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    let win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.input.value = 'Minutes attached';
    app.send(win);
    await tick();
    app.closeWindow('peer');
    answer();
    await tick(); await tick(); await tick();

    win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.match(win.log.textContent, /Minutes attached/);
    assert.match(win.log.textContent, /The server is restarting\./);
    assert.ok(win.log.querySelector('.pm-chat__retry'), 'the text is not lost: it can be sent again');
  } finally {
    window.close();
  }
});

test('catch-up after a drop fetches the gap even when a newer message was pushed meanwhile', async () => {
  let loaded = false;
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/with/peer/messages')) {
      asked.push(url);
      if (!loaded) {
        loaded = true;
        return pageOf([1, 2, 3], false);
      }
      if (url.includes('before=11')) return pageOf([3, 4, 5, 6, 7, 8, 9, 10], true);
      return pageOf(Array.from({ length: 40 }, (_, i) => i + 11), true); // 11..50
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    // Messages 4..49 were missed while the connection was down; 50 arrives live as it returns.
    app.onMessage(directMessage(50, 'peer', 'back online'));
    await app.loadLatest(win);
    const ids = win.messages.map((m) => m.id);
    for (let id = 1; id <= 50; id += 1) assert.ok(ids.includes(id), `message ${id} is shown`);
    assert.ok(asked.some((url) => url.includes('before=11')), 'it paged back past the pushed message');
  } finally {
    window.close();
  }
});

test('Unsend sends one request however often it is clicked', async () => {
  let unsends = 0;
  let answer;
  const now = Date.now();
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/unsend') && init.method === 'POST') {
      unsends += 1;
      await new Promise((resolve) => { answer = resolve; });
      return { status: 200, body: { id: 2, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-2', body: '', sentUtc: new Date(now).toISOString(), isUnsent: true } };
    }
    if (url.includes('/messages')) {
      return { messages: [{ id: 2, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: 'c-2', body: 'oops', sentUtc: new Date(now).toISOString() }], hasMore: false };
    }
    return { status: 204, body: null };
  });
  try {
    await tick();
    const app = window.PMChat;
    app.unsendMs = 5 * 60000;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const message = win.messages.find((m) => m.id === 2);
    const first = app.unsend(win, message);
    app.unsend(win, message);
    await tick();
    assert.equal(unsends, 1);
    answer();
    await first;
    assert.equal(win.log.querySelector('.is-unsent .pm-chat__bubble').textContent, 'You unsent a message');
  } finally {
    window.close();
  }
});

test('Enter in the status box saves once, not again when the box loses focus', async () => {
  const posted = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.endsWith('/status') && init.method === 'POST') {
      posted.push(JSON.parse(init.body).message);
      await tick();
      return { userId: 'me', message: JSON.parse(init.body).message };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: null };
    return pageOf([], false);
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.statusInput.focus();
    app.statusInput.value = 'In conference till 1600';
    app.statusInput.form.dispatchEvent(new window.Event('submit', { cancelable: true }));
    await tick(); await tick(); await tick();
    assert.deepEqual(posted, ['In conference till 1600']);
  } finally {
    window.close();
  }
});

test('an upload that stops making progress offers Retry instead of hanging', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  const runTimers = manualTimers(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    pick(window, win, [new window.File(['%PDF-'], 'plan.pdf', { type: 'application/pdf' })]);
    uploads[0].progress(10, 100);
    runTimers(); // a minute with no progress
    assert.equal(uploads[0].aborted, true);
    assert.match(win.pendingList.textContent, /The upload stopped/);
    assert.ok(Array.from(win.pendingList.querySelectorAll('button')).some((b) => b.textContent === 'Retry'));
    assert.equal(app.readyFiles(win).busy, false, 'a stalled upload no longer holds up sending');
  } finally {
    window.close();
  }
});

// ----- Drag and drop, paste, early checks and the image viewer ---------------------------------

function fileDrag(window, type, files, extra) {
  const event = new window.Event(type, { bubbles: true, cancelable: true });
  Object.defineProperty(event, 'dataTransfer', {
    value: { types: ['Files'], files, dropEffect: 'none', ...extra },
  });
  return event;
}

test('files dropped on a chat window are attached; the overlay shows while dragging', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    const overlay = win.node.querySelector('.pm-chat__drop');
    assert.equal(overlay.hidden, true);

    const enter = fileDrag(window, 'dragenter', []);
    win.log.dispatchEvent(enter);
    assert.equal(enter.defaultPrevented, true);
    assert.equal(overlay.hidden, false);
    const over = fileDrag(window, 'dragover', []);
    win.log.dispatchEvent(over);
    assert.equal(over.defaultPrevented, true, 'or the browser would open the file instead');

    const drop = fileDrag(window, 'drop', [new window.File(['%PDF-'], 'brief.pdf', { type: 'application/pdf' })]);
    win.log.dispatchEvent(drop);
    assert.equal(drop.defaultPrevented, true);
    assert.equal(overlay.hidden, true);
    assert.equal(uploads.length, 1);
    assert.equal(uploads[0].data.get('file').name, 'brief.pdf');
    assert.match(win.pendingList.textContent, /brief\.pdf/);

    // Dragging text around the page is not a file drop.
    const text = new window.Event('dragenter', { bubbles: true, cancelable: true });
    Object.defineProperty(text, 'dataTransfer', { value: { types: ['text/plain'] } });
    win.log.dispatchEvent(text);
    assert.equal(text.defaultPrevented, false);
    assert.equal(overlay.hidden, true);
  } finally {
    window.close();
  }
});

test('a dropped folder is refused with a note; its files are not guessed at', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    const file = new window.File(['a'], 'a.txt', { type: 'text/plain' });
    const items = [
      { kind: 'file', webkitGetAsEntry: () => ({ isDirectory: true }), getAsFile: () => new window.File([''], 'Reports') },
      { kind: 'file', webkitGetAsEntry: () => ({ isDirectory: false }), getAsFile: () => file },
    ];
    win.log.dispatchEvent(fileDrag(window, 'drop', [], { items }));
    assert.equal(uploads.length, 1, 'only the file');
    assert.match(win.pendingNote.textContent, /Folders cannot be sent/);
  } finally {
    window.close();
  }
});

test('files of a type chat does not take are refused before uploading, without Retry', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    pick(window, win, [new window.File(['MZ'], 'setup.exe'), new window.File([], 'blank.txt')]);
    assert.equal(uploads.length, 0);
    assert.match(win.pendingList.textContent, /Only PDF, Word, Excel, PowerPoint, images/);
    assert.match(win.pendingList.textContent, /The file is empty\./);
    assert.equal(Array.from(win.pendingList.querySelectorAll('button')).some((b) => b.textContent === 'Retry'), false);
  } finally {
    window.close();
  }
});

test('a pasted screenshot is attached with a name that says when it was taken; pasted text stays text', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();

    const paste = (files, text) => {
      const event = new window.Event('paste', { bubbles: true, cancelable: true });
      Object.defineProperty(event, 'clipboardData', { value: { files, getData: () => text || '' } });
      win.input.dispatchEvent(event);
      return event;
    };

    const shot = paste([new window.File(['png'], 'image.png', { type: 'image/png' })]);
    assert.equal(shot.defaultPrevented, true);
    assert.equal(uploads.length, 1);
    assert.match(uploads[0].data.get('file').name, /^Screenshot \d{1,2} \w{3} \d{4} \d{2}\.\d{2}\.png$/);

    const fromWord = paste([new window.File(['png'], 'image.png', { type: 'image/png' })], 'Para 4 of the minutes');
    assert.equal(fromWord.defaultPrevented, false, 'the text is pasted, not a picture of it');
    assert.equal(uploads.length, 1);

    const named = paste([new window.File(['%PDF-'], 'Agenda.pdf', { type: 'application/pdf' })]);
    assert.equal(named.defaultPrevented, true);
    assert.equal(uploads[1].data.get('file').name, 'Agenda.pdf');
  } finally {
    window.close();
  }
});

test('files dropped on a person in the contact list open their chat with the files attached', async () => {
  const window = fileApp();
  const uploads = fakeUploads(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const button = app.buddy.querySelector('[data-focus-key="contact:peer"]');
    const over = fileDrag(window, 'dragover', []);
    button.dispatchEvent(over);
    assert.equal(over.defaultPrevented, true);
    assert.ok(button.classList.contains('is-drop-target'));

    button.dispatchEvent(fileDrag(window, 'drop', [new window.File(['a'], 'notes.txt', { type: 'text/plain' })]));
    assert.equal(button.classList.contains('is-drop-target'), false);
    const win = app.windows.get('peer');
    assert.ok(win, 'the conversation opened');
    assert.equal(uploads.length, 1);
    assert.match(win.pendingList.textContent, /notes\.txt/);
  } finally {
    window.close();
  }
});

test('an image opens in the viewer, which steps through the conversation and gives focus back', async () => {
  const image = (id, name) => ({ id, fileName: name, contentType: 'image/png', sizeBytes: 10, isImage: true, width: 100, height: 80 });
  const window = fileApp(async (url) => {
    if (url.includes('/with/peer/messages')) {
      return {
        messages: [
          directMessage(1, 'peer', '', { attachments: [image(11, 'site.png')] }),
          directMessage(2, 'me', 'and the plan', { attachments: [image(12, 'plan.png'), { id: 13, fileName: 'a.pdf', contentType: 'application/pdf', sizeBytes: 5, isImage: false }] }),
        ],
        hasMore: false,
      };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    const thumb = win.log.querySelector('[data-focus-key="thumb:11"]');
    const click = new window.MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });
    thumb.dispatchEvent(click);
    assert.equal(click.defaultPrevented, true);

    const dialog = window.document.querySelector('.pm-chat-viewer');
    assert.ok(dialog);
    assert.equal(dialog.getAttribute('aria-modal'), 'true');
    const img = dialog.querySelector('.pm-chat-viewer__image');
    assert.equal(img.getAttribute('src'), '/api/chat/attachments/11');
    assert.match(dialog.textContent, /site\.png · Peer Person · 1 of 2/);
    assert.equal(dialog.querySelector('.is-previous').hidden, true);

    dialog.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    assert.equal(img.getAttribute('src'), '/api/chat/attachments/12');
    assert.match(dialog.textContent, /plan\.png · .* · 2 of 2/);
    assert.equal(dialog.querySelector('.is-next').hidden, true);
    assert.equal(dialog.querySelector('a[download]').getAttribute('download'), 'plan.png');

    dialog.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(window.document.querySelector('.pm-chat-viewer'), null);
    assert.equal(window.document.activeElement.dataset.focusKey, 'thumb:12', 'back on the image last shown');

    // Ctrl+click keeps the browser's own behaviour (a new tab).
    const ctrl = new window.MouseEvent('click', { bubbles: true, cancelable: true, button: 0, ctrlKey: true });
    win.log.querySelector('[data-focus-key="thumb:11"]').dispatchEvent(ctrl);
    assert.equal(ctrl.defaultPrevented, false);
    assert.equal(window.document.querySelector('.pm-chat-viewer'), null);
  } finally {
    window.close();
  }
});

// ----- Phase 2: reading the conversation ------------------------------------------------------

function said(app) {
  const heard = [];
  app.announce = (text) => heard.push(text);
  return heard;
}

function scrolledUp(win) {
  Object.defineProperty(win.body, 'scrollHeight', { value: 1000, configurable: true });
  Object.defineProperty(win.body, 'clientHeight', { value: 200, configurable: true });
  win.body.scrollTop = 0;
}

test('opening a conversation with unread messages marks where they start, until the person replies', async () => {
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 2 }];
    if (url.includes('/with/peer/messages')) {
      return {
        messages: [directMessage(1, 'me', 'Can you send the draft?'), directMessage(2, 'peer', 'Sending now'), directMessage(3, 'peer', 'Here it is')],
        hasMore: false,
      };
    }
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      return { status: 200, body: directMessage(4, 'me', body.body, { clientMessageId: body.clientMessageId }) };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const items = Array.from(win.log.children);
    const divider = win.log.querySelector('.pm-chat__unread-divider');
    assert.ok(divider, 'New messages is shown');
    assert.equal(divider.textContent, 'New messages');
    assert.match(items[items.indexOf(divider) + 1].textContent, /Sending now/);

    win.input.value = 'Thanks';
    app.send(win);
    await tick(); await tick();
    assert.equal(win.log.querySelector('.pm-chat__unread-divider'), null, 'gone once they reply');
  } finally {
    window.close();
  }
});

test('a message arriving while the person reads back shows "↓ 1 new message", which goes to the latest', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Morning')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(win.jump.hidden, true);

    scrolledUp(win);
    app.onMessage(directMessage(2, 'peer', 'Have a look at para 4'));
    assert.equal(win.jump.hidden, false);
    assert.match(win.jump.textContent, /1 new message$/);
    app.onMessage(directMessage(3, 'peer', 'and para 5'));
    assert.match(win.jump.textContent, /2 new messages$/);
    app.onMessage(directMessage(30, 'me', 'from my other tab'));
    assert.match(win.jump.textContent, /2 new messages$/, 'my own messages are not news');

    win.jump.click();
    assert.equal(win.jump.hidden, true);
    assert.equal(win.body.scrollTop, 1000);

    // At the bottom already: nothing to point at.
    Object.defineProperty(win.body, 'scrollTop', { value: 800, configurable: true, writable: true });
    app.onMessage(directMessage(4, 'peer', 'ok'));
    assert.equal(win.jump.hidden, true);
  } finally {
    window.close();
  }
});

test('a run of messages from one person sits together, and each time shows the full date on hover', async () => {
  const t0 = Date.parse('2026-11-18T05:00:00Z');
  const at = (minutes) => new Date(t0 + minutes * 60000).toISOString();
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) {
      return {
        messages: [
          directMessage(1, 'peer', 'one', { sentUtc: at(0) }),
          directMessage(2, 'peer', 'two', { sentUtc: at(2) }),
          directMessage(3, 'peer', 'three, much later', { sentUtc: at(30) }),
          directMessage(4, 'me', 'mine', { sentUtc: at(31) }),
        ],
        hasMore: false,
      };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const win = window.PMChat.openWindow('peer', { focus: false });
    await tick(); await tick();
    const runs = Array.from(win.log.querySelectorAll('.pm-chat__msg'), (m) => m.classList.contains('is-continued'));
    assert.deepEqual(runs, [false, true, false, false]);
    const nexts = Array.from(win.log.querySelectorAll('.pm-chat__msg'), (m) => m.classList.contains('has-next'));
    assert.deepEqual(nexts, [true, false, false, false], 'their time shows once per run');
    assert.equal(win.log.querySelector('.pm-chat__time').title, 'Wed, 18 Nov 2026, 10:30');
  } finally {
    window.close();
  }
});

test('Copy puts a message on the clipboard, also on plain http where the Clipboard API is missing', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'File no. 12/4/2026')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const heard = said(app);
    const copied = [];
    window.document.execCommand = (command) => {
      copied.push([command, window.document.activeElement.value]);
      return true;
    };
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const copy = win.log.querySelector('[data-focus-key="copy:1"]');
    assert.equal(copy.getAttribute('aria-label'), 'Copy message from Peer Person');
    copy.click();
    await tick();
    assert.deepEqual(copied, [['copy', 'File no. 12/4/2026']]);
    assert.deepEqual(heard, ['Message copied.']);
    assert.ok(copy.classList.contains('is-done'), 'the button shows it worked');
    assert.equal(window.document.querySelectorAll('textarea[readonly]').length, 0, 'the helper box is gone');
  } finally {
    window.close();
  }
});

test('the character counter appears near the limit and says when the limit is reached', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const heard = said(app);
    const win = app.openWindow('peer', { focus: true });
    const type = (length) => {
      win.input.value = 'x'.repeat(length);
      win.input.dispatchEvent(new window.Event('input'));
    };
    type(3000);
    assert.equal(win.counter.hidden, true);
    type(3800);
    assert.equal(win.counter.hidden, false);
    assert.equal(win.counter.textContent, '200');
    assert.equal(win.counter.classList.contains('is-low'), false);
    type(3980);
    assert.equal(win.counter.classList.contains('is-low'), true);
    type(4000);
    type(4000);
    assert.deepEqual(heard, ['The message is at the 4000-character limit.'], 'said once');
  } finally {
    window.close();
  }
});

test('a docked window links to the same conversation on the Messages page, and its title says if it is open', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  }, '', 'data-messages-url="/Chat"');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    assert.equal(win.node.querySelector('.pm-chat__full').getAttribute('href'), '/Chat?with=peer');
    assert.equal(win.toggle.getAttribute('aria-expanded'), 'true');
    win.minimize.click();
    assert.equal(win.toggle.getAttribute('aria-expanded'), 'false');
  } finally {
    window.close();
  }
});

test('Alt+C opens the contact list in its search; Enter opens the first match and ↓ ↑ move through the list', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      return [contact, { ...contact, userId: 'sita', displayName: 'Sita Sharma', initials: 'SS' }];
    }
    if (url.includes('/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.buddy.hidden, true);
    const press = (target, key, init) => {
      const event = new window.KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init });
      target.dispatchEvent(event);
      return event;
    };
    const alt = press(window.document.body, 'c', { altKey: true, code: 'KeyC' });
    assert.equal(alt.defaultPrevented, true);
    assert.equal(app.buddy.hidden, false);
    assert.equal(window.document.activeElement, app.search);
    assert.equal(press(window.document.body, 'c', { ctrlKey: true, code: 'KeyC' }).defaultPrevented, false, 'Ctrl+C is copy');
    assert.equal(press(app.search, 'ç', { altKey: true, code: 'KeyC' }).defaultPrevented, false, 'Option+C on a Mac types ç');

    app.search.value = 'sit';
    app.search.dispatchEvent(new window.Event('input'));
    press(app.search, 'ArrowDown');
    assert.equal(window.document.activeElement.dataset.focusKey, 'contact:sita');
    press(window.document.activeElement, 'ArrowUp');
    assert.equal(window.document.activeElement, app.search);
    press(app.search, 'Enter');
    assert.ok(app.windows.get('sita'), 'the first match opened');
  } finally {
    window.close();
  }
});

test('a dropped connection shows "Reconnecting…" after a few seconds, and it clears when chat is live again', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  const runTimers = manualTimers(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const heard = said(app);
    const win = app.openWindow('peer', { focus: false });
    app.setLive(false);
    assert.equal(app.offlineNote.hidden, true, 'a blip shows nothing');
    runTimers();
    assert.equal(app.offlineNote.hidden, false);
    assert.equal(win.offline.hidden, false);
    assert.match(win.offline.textContent, /Reconnecting…/);
    const later = app.openWindow('peer2', { focus: false }) || app.createWindow('peer2');
    assert.equal(later.offline.hidden, false, 'a window opened meanwhile says so too');

    app.setLive(true);
    assert.equal(app.offlineNote.hidden, true);
    assert.equal(win.offline.hidden, true);
    assert.deepEqual(heard, [
      'Chat lost its connection. Trying again; new messages will still arrive.',
      'Chat is connected again.',
    ]);
  } finally {
    window.close();
  }
});

// ----- Phase 3: reply, react, edit, @mention ------------------------------------------------

function threeMessages(now) {
  return {
    messages: [
      directMessage(1, 'peer', 'Can you share the trial report? It is needed for the review on Friday, with the annexes and the cost sheet', { sentUtc: new Date(now - 60000).toISOString() }),
      directMessage(2, 'me', 'Sending it now', { sentUtc: new Date(now - 30000).toISOString() }),
      directMessage(3, 'peer', 'Thanks', { sentUtc: new Date(now).toISOString(), replyToMessageId: 2 }),
    ],
    hasMore: false,
  };
}

test('Reply quotes the message above the box, goes with the send, and the reply shows the quote', async () => {
  const now = Date.now();
  const posts = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return threeMessages(now);
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      posts.push(body);
      return { status: 200, body: directMessage(4, 'me', body.body, { clientMessageId: body.clientMessageId, replyToMessageId: body.replyToMessageId }) };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();

    // A loaded reply quotes its original by name and opening words.
    const quote = win.log.querySelector('[data-message-id="3"] .pm-chat__quote');
    assert.equal(quote.textContent, 'Me MyselfSending it now'.replace('Me Myself', app.nameOf('me', win)));

    win.log.querySelector('[data-focus-key="reply:1"]').click();
    assert.equal(win.composing.hidden, false);
    assert.match(win.composing.textContent, /Replying to Peer Person: Can you share the trial report\? It is needed/);
    assert.match(win.composing.textContent, /…$/, 'a long message is shortened');

    // Esc cancels the reply without minimising the window.
    win.input.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(win.composing.hidden, true);
    assert.equal(win.minimized, false);

    win.log.querySelector('[data-focus-key="reply:1"]').click();
    win.input.value = 'Attached';
    app.send(win);
    await tick(); await tick();
    assert.equal(posts[0].replyToMessageId, 1);
    assert.equal(win.composing.hidden, true);
    assert.match(win.log.querySelector('[data-message-id="4"] .pm-chat__quote').textContent, /Peer PersonCan you share/);
  } finally {
    window.close();
  }
});

test('a reply to a message not loaded says "An earlier message" and opens the conversation there', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) {
      asked.push(url);
      return { messages: [directMessage(50, 'peer', 'As I said', { replyToMessageId: 7 })], hasMore: true };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const win = window.PMChat.openWindow('peer', { focus: false });
    await tick(); await tick();
    const quote = win.log.querySelector('.pm-chat__quote');
    assert.equal(quote.textContent, 'An earlier message');
    quote.click();
    await tick();
    assert.ok(asked.some((url) => url.includes('before=8')), 'opened around message 7');
  } finally {
    window.close();
  }
});

test('reactions: the toolbar adds one at once, chips show who, and live changes from others arrive', async () => {
  const reacts = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Submit the DPR by Friday')], hasMore: false };
    if (url.endsWith('/react')) {
      const body = JSON.parse(init.body);
      reacts.push(body);
      return { status: 200, body: { messageId: 1, groupId: null, reactions: body.on ? [{ kind: body.kind, userIds: ['me'] }] : [] } };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const noted = win.log.querySelector('[data-focus-key="react-noted:1"]');
    assert.equal(noted.textContent.trim(), 'Noted');
    assert.equal(noted.getAttribute('aria-pressed'), 'false');
    noted.click();
    // Shown before the server answers.
    let chip = win.log.querySelector('.pm-chat__reaction');
    assert.ok(chip);
    assert.equal(chip.getAttribute('aria-pressed'), 'true');
    await tick(); await tick();
    assert.deepEqual(reacts, [{ kind: 'noted', on: true }]);

    app.onReactions({ messageId: 1, groupId: null, reactions: [{ kind: 'noted', userIds: ['me', 'peer'] }, { kind: 'like', userIds: ['peer'] }] });
    const chips = Array.from(win.log.querySelectorAll('.pm-chat__reaction'));
    assert.deepEqual(chips.map((c) => c.textContent), [' Noted2', '1']);
    assert.equal(chips[0].title, 'Noted: you and Peer Person');
    assert.equal(chips[1].getAttribute('aria-pressed'), 'false');

    // The chip takes it back.
    chips[0].click();
    await tick(); await tick();
    assert.deepEqual(reacts[1], { kind: 'noted', on: false });
  } finally {
    window.close();
  }
});

test('a refused reaction is taken back off the screen and the reason shown', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'hello')], hasMore: false };
    if (url.endsWith('/react')) return { status: 400, body: { detail: 'This message cannot be reacted to.' } };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const heard = said(app);
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    win.log.querySelector('[data-focus-key="react-like:1"]').click();
    await tick(); await tick(); await tick();
    assert.equal(win.log.querySelector('.pm-chat__reaction'), null);
    assert.ok(heard.includes('This message cannot be reacted to.'));
  } finally {
    window.close();
  }
});

test('Edit puts my message in the box, Send saves it as edited, and Esc gives back what I was typing', async () => {
  const now = Date.now();
  const edits = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return threeMessages(now);
    if (url.endsWith('/edit')) {
      const body = JSON.parse(init.body);
      edits.push(body);
      return { status: 200, body: directMessage(2, 'me', body.body, { clientMessageId: 'c-2', sentUtc: new Date(now - 30000).toISOString(), editedUtc: new Date().toISOString() }) };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.editMs = 15 * 60000;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(win.log.querySelector('[data-focus-key="edit:1"]'), null, 'not on their messages');

    win.input.value = 'half-typed reply';
    win.log.querySelector('[data-focus-key="edit:2"]').click();
    assert.equal(win.input.value, 'Sending it now');
    assert.match(win.composing.textContent, /Editing your message/);
    win.input.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(win.input.value, 'half-typed reply', 'the draft comes back');

    // ↑ in an empty box edits my last message.
    win.input.value = '';
    win.input.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'ArrowUp', bubbles: true, cancelable: true }));
    assert.equal(win.input.value, 'Sending it now');
    win.input.value = 'Sent it, see the attachment';
    app.send(win);
    await tick(); await tick(); await tick();
    assert.deepEqual(edits, [{ body: 'Sent it, see the attachment', mentionedUserIds: [] }]);
    const mine = win.log.querySelector('[data-message-id="2"]');
    assert.match(mine.querySelector('.pm-chat__bubble').textContent, /Sent it, see the attachment/);
    assert.ok(mine.querySelector('.pm-chat__edited'));
    assert.equal(win.input.value, '', 'the box is free again');

    // Someone else's edit arrives live; one this window never loaded is ignored.
    app.onEdited(directMessage(1, 'peer', 'Can you share the report?', { editedUtc: new Date().toISOString() }));
    assert.match(win.log.querySelector('[data-message-id="1"] .pm-chat__bubble').textContent, /^Can you share the report\?$/);
    app.onEdited(directMessage(99, 'peer', 'never loaded', { editedUtc: new Date().toISOString() }));
    assert.equal(win.log.querySelector('[data-message-id="99"]'), null);
  } finally {
    window.close();
  }
});

test('the message toolbar is one tab stop; ← → move inside it', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'hello')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const win = window.PMChat.openWindow('peer', { focus: false });
    await tick(); await tick();
    const bar = win.log.querySelector('.pm-chat__actions');
    assert.equal(bar.getAttribute('role'), 'toolbar');
    const buttons = Array.from(bar.querySelectorAll('button'));
    assert.deepEqual(buttons.map((b) => b.tabIndex), [0, -1, -1, -1, -1]);
    assert.deepEqual(buttons.map((b) => b.textContent || b.getAttribute('aria-label')), [' Noted', 'React: Like', 'React: Looking into it', 'Reply to the message from Peer Person', 'Copy message from Peer Person']);
    buttons[0].focus();
    bar.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    assert.equal(window.document.activeElement, buttons[1]);
    bar.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));
    bar.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));
    assert.equal(window.document.activeElement, buttons[4], 'wraps around');
  } finally {
    window.close();
  }
});

test('@ in a group suggests members; choosing one mentions them, and the mention is marked', async () => {
  const posts = [];
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/groups/5/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      posts.push(body);
      return { status: 200, body: groupMessage(70, 'me', body.body, { clientMessageId: body.clientMessageId, mentionedUserIds: body.mentionedUserIds }) };
    }
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('g:5', { focus: true });
    await tick(); await tick();
    const type = (text) => {
      win.input.value = text;
      win.input.setSelectionRange(text.length, text.length);
      win.input.dispatchEvent(new window.Event('input'));
    };
    const key = (k) => {
      const event = new window.KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true });
      win.input.dispatchEvent(event);
      return event;
    };

    type('Please check @');
    assert.equal(win.mentionList.hidden, false);
    assert.equal(win.input.getAttribute('aria-expanded'), 'true');
    assert.deepEqual(Array.from(win.mentionList.children, (o) => o.textContent), ['Peer Person', 'Third Officer'], 'never myself');
    key('ArrowDown');
    assert.equal(win.input.getAttribute('aria-activedescendant'), win.mentionList.children[1].id);
    type('Please check @th');
    assert.deepEqual(Array.from(win.mentionList.children, (o) => o.textContent), ['Third Officer']);
    const enter = key('Enter');
    assert.equal(enter.defaultPrevented, true);
    assert.equal(posts.length, 0, 'Enter chose the person; it did not send');
    assert.equal(win.input.value, 'Please check @Third Officer ');
    assert.equal(win.mentionList.hidden, true);

    win.input.value += 'and @Nobody';
    app.send(win);
    await tick(); await tick();
    assert.deepEqual(posts[0].mentionedUserIds, ['third']);
    const mention = win.log.querySelector('[data-message-id="70"] .pm-chat__mention');
    assert.equal(mention.textContent, '@Third Officer');
  } finally {
    window.close();
  }
});

test('a mention of me gets through a muted group, and stands out', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    let alerts = 0;
    app.alert = () => { alerts += 1; };
    app.setMuted(5, true);
    app.onMessage(groupMessage(80, 'peer', 'Nothing for you'));
    assert.equal(alerts, 0);
    app.onMessage(groupMessage(81, 'peer', '@Me Myself your view?', { mentionedUserIds: ['me'] }));
    assert.equal(alerts, 1);
    const win = app.windows.get('g:5');
    assert.ok(win, 'it popped open');
    await tick(); await tick();
    const item = win.log.querySelector('[data-message-id="81"]');
    assert.ok(item.classList.contains('is-mentioned'));
    assert.ok(item.querySelector('.pm-chat__mention.is-me'));
  } finally {
    window.close();
  }
});

// ----- Phase 5: #records ---------------------------------------------------------------------

test('# offers PRISM records from the search suggestions; choosing one inserts its link', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.startsWith('/Common/Search')) {
      asked.push(url);
      return [
        { title: 'Simulator Upgrade', url: '/Projects/Overview/12', category: 'Project', identifier: 'PRJ-12' },
        { title: 'Somewhere else', url: 'https://other.example/x', category: 'Link' },
      ];
    }
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  }, '', 'data-record-search-url="/Common/Search?handler=Suggestions"');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    const type = (text) => {
      win.input.value = text;
      win.input.setSelectionRange(text.length, text.length);
      win.input.dispatchEvent(new window.Event('input'));
    };
    type('See #s');
    await wait(300);
    assert.equal(asked.length, 0, 'one character after # asks nothing');

    type('See #simu');
    type('See #simul');
    await wait(300);
    assert.deepEqual(asked, ['/Common/Search?handler=Suggestions&q=simul'], 'one request after typing pauses');
    const options = Array.from(win.mentionList.children);
    assert.equal(options.length, 1, 'a link off this server is left out');
    assert.equal(options[0].textContent, 'Simulator UpgradeProject · PRJ-12');
    assert.equal(win.mentionList.getAttribute('aria-label'), 'PRISM records to link');

    win.input.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    assert.equal(win.input.value, 'See https://prism.local/Projects/Overview/12 ');
    assert.equal(win.mentionList.hidden, true);

    // The same words again come from what the page remembers.
    type('Also #simul');
    await tick();
    assert.equal(asked.length, 1);
    assert.equal(win.mentionList.hidden, false);
  } finally {
    window.close();
  }
});

// ----- Phase 5: Remind me (a reminder in the person's own Notebook) ---------------------------

test('Remind me saves a Notebook reminder with the message and a link back to it', async () => {
  const saved = [];
  let refuse = false;
  const window = bootApp(async (url, init) => {
    if (url === '/api/notebook/items' && init.method === 'POST') {
      saved.push({ body: JSON.parse(init.body), token: init.headers['X-CSRF-TOKEN'] });
      if (refuse) return { status: 400, body: { code: 'notebook_validation_failed', message: 'The reminder time is invalid.', errors: { reminderAtUtc: ['Choose a future reminder date and time.'] } } };
      return { status: 201, body: { id: 'x' } };
    }
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Board meeting moved to 1500, Room 3')], hasMore: false };
    return { status: 204, body: null };
  }, '', 'data-notebook-api="/api/notebook/items" data-notebook-url="/Notebook" data-messages-url="/Chat"');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const heard = said(app);
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();

    const remind = win.log.querySelector('[data-focus-key="remind:1"]');
    assert.equal(remind.getAttribute('aria-label'), 'Remind me about this message (saved in your Notebook)');
    remind.click();
    const panel = win.node.querySelector('.pm-chat__reminder');
    assert.ok(panel);
    assert.equal(window.document.activeElement.dataset.reminderPreset, 'hour', 'focus on the first choice');

    const before = Date.now();
    panel.querySelector('[data-reminder-preset="tomorrow"]').click();
    await tick(); await tick();
    const sent = saved[0].body;
    assert.equal(saved[0].token, 't');
    assert.equal(sent.type, 'Reminder');
    assert.equal(sent.title, 'Chat: Peer Person: Board meeting moved to 1500, Room 3');
    assert.match(sent.body, /^Board meeting moved to 1500, Room 3\n\nOpen the message in chat: https:\/\/prism\.local\/Chat\?with=peer&at=1$/);
    const when = new Date(sent.reminderAtUtc);
    assert.ok(when.getTime() > before);
    assert.equal(when.getHours(), 9);
    assert.match(sent.clientRequestId, /^[0-9a-f-]{36}$/);
    assert.match(panel.textContent, /Reminder saved in your Notebook for/);
    assert.equal(panel.querySelector('a').getAttribute('href'), '/Notebook');
    assert.ok(heard.some((t) => t.startsWith('Reminder saved in your Notebook')));

    // A refusal from the Notebook is shown as it gives it; Esc closes and goes back to the message.
    refuse = true;
    win.log.querySelector('[data-focus-key="remind:1"]').click();
    const again = win.node.querySelector('.pm-chat__reminder');
    again.querySelector('[data-reminder-preset="hour"]').click();
    await tick(); await tick();
    assert.match(again.querySelector('.pm-chat__reminder-note').textContent, /Choose a future reminder date and time\./);
    again.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
    assert.equal(win.node.querySelector('.pm-chat__reminder'), null);
    assert.equal(win.minimized, false);
    assert.equal(window.document.activeElement.dataset.focusKey, 'remind:1');
  } finally {
    window.close();
  }
});

test('reminder presets fit the time of day', () => {
  const { PMChatParts } = load();
  const morning = PMChatParts.reminderPresets(new Date(2026, 10, 18, 10, 0)); // a Wednesday
  assert.deepEqual(Array.from(morning, (p) => p.key), ['hour', 'evening', 'tomorrow', 'monday']);
  assert.equal(morning[3].when.getDay(), 1);
  const late = PMChatParts.reminderPresets(new Date(2026, 10, 22, 18, 0)); // a Sunday evening
  assert.deepEqual(Array.from(late, (p) => p.key), ['hour', 'tomorrow'], 'no "this evening" late in the day; tomorrow is Monday');
});

// ----- Phase 5: do not disturb ------------------------------------------------------------------

test('do not disturb quiets arriving messages (mentions too), tells others, and ends on time', async () => {
  const statuses = [];
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      const message = JSON.parse(init.body).message;
      statuses.push(message);
      return { userId: 'me', message: message || null };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: null };
    return undefined;
  });
  const runTimers = manualTimers(window);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const heard = said(app);
    let alerts = 0;
    app.alert = () => { alerts += 1; };

    app.dndToggle.click();
    assert.equal(app.dndMenu.hidden, false);
    assert.equal(app.dndToggle.getAttribute('aria-expanded'), 'true');
    app.dndMenu.querySelector('[data-dnd="hour"]').click();
    await tick(); await tick();
    assert.equal(app.isQuiet(), true);
    assert.equal(app.dndNote.hidden, false);
    // "until 14:30", or "until Thu, 00:30" when the hour ends tomorrow (picked after 23:00).
    assert.match(app.dndNote.textContent, /Do not disturb until (\w{3},? )?\d\d:\d\d/);
    assert.match(statuses[0], /^Do not disturb until (\w{3},? )?\d\d:\d\d$/, 'others see it as the status');
    assert.match(app.launchers[0].getAttribute('aria-label'), /do not disturb is on/);
    assert.ok(JSON.parse(window.localStorage.getItem('prism.chat.dnd.me')).until > Date.now());

    app.onMessage(directMessage(90, 'peer', 'quick question'));
    app.onMessage(groupMessage(91, 'peer', '@Me Myself urgent', { mentionedUserIds: ['me'] }));
    assert.equal(alerts, 0);
    assert.equal(app.windows.size, 0, 'nothing pops open');
    assert.equal(app.contacts.get('peer').unreadCount, 1, 'still counted');
    assert.ok(heard.some((t) => t.startsWith('Do not disturb until')));

    // Its time comes: off again, and the status it set is cleared.
    const stored = JSON.parse(window.localStorage.getItem('prism.chat.dnd.me'));
    stored.until = Date.now() - 1;
    window.localStorage.setItem('prism.chat.dnd.me', JSON.stringify(stored));
    app.dnd.until = stored.until;
    runTimers();
    await tick(); await tick();
    assert.equal(app.isQuiet(), false);
    assert.equal(app.dndNote.hidden, true);
    assert.equal(statuses[1], '');
    assert.equal(window.localStorage.getItem('prism.chat.dnd.me'), null);
    app.onMessage(directMessage(92, 'peer', 'back?'));
    assert.equal(alerts, 1);
  } finally {
    window.close();
  }
});

test('do not disturb keeps a status message the person set themselves, and follows other tabs', async () => {
  const statuses = [];
  const window = groupApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      statuses.push(JSON.parse(init.body).message);
      return { userId: 'me', message: JSON.parse(init.body).message || null };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: 'On tour till Friday' };
    return undefined;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    await app.setDnd(new Date(Date.now() + 3600000));
    await app.setDnd(null);
    assert.deepEqual(statuses, [], 'their own status is left alone');

    // Another tab turns it on.
    window.localStorage.setItem('prism.chat.dnd.me', JSON.stringify({ until: Date.now() + 600000, status: null }));
    window.dispatchEvent(new window.StorageEvent('storage', { key: 'prism.chat.dnd.me' }));
    assert.equal(app.isQuiet(), true);
    assert.equal(app.dndNote.hidden, false);
  } finally {
    window.close();
  }
});

test('closing a window in the middle of an edit cancels the edit and keeps the earlier draft', async () => {
  const now = Date.now();
  const posts = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return threeMessages(now);
    if (init.method === 'POST' && (url.endsWith('/messages') || url.endsWith('/edit'))) {
      posts.push(url);
      const body = JSON.parse(init.body);
      return { status: 200, body: directMessage(5, 'me', body.body, { clientMessageId: body.clientMessageId }) };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.editMs = 15 * 60000;
    let win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.input.value = 'half-typed reply';
    win.log.querySelector('[data-focus-key="edit:2"]').click();
    win.input.value = 'Sending it now (corrected)';
    app.closeWindow('peer');

    win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(win.input.value, 'half-typed reply', 'the draft from before the edit, not the edited text');
    assert.equal(win.editing, null);
    app.send(win);
    await tick(); await tick();
    assert.deepEqual(posts, ['/api/chat/messages'], 'a new message, never a duplicate of the edited one');
  } finally {
    window.close();
  }
});

test('after a reconnect, edits and reactions missed on older loaded messages are brought in', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/messages/current')) {
      asked.push(url);
      return [
        directMessage(1, 'peer', 'Corrected while you were away', { editedUtc: new Date().toISOString(), reactions: [{ kind: 'noted', userIds: ['peer'] }] }),
        directMessage(2, 'me', 'unchanged'),
      ];
    }
    if (url.includes('/with/peer/messages')) {
      return { messages: [directMessage(1, 'peer', 'Original text'), directMessage(2, 'me', 'unchanged')], hasMore: false };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    await app.syncUnsent(true);
    assert.equal(asked.length, 1);
    assert.match(asked[0], /\/messages\/current\?ids=1,2$/);
    const first = win.log.querySelector('[data-message-id="1"]');
    assert.match(first.querySelector('.pm-chat__bubble').textContent, /Corrected while you were away/);
    assert.ok(first.querySelector('.pm-chat__edited'));
    assert.ok(first.querySelector('.pm-chat__reaction'));
    assert.equal(app.offlineSince, null, 'the catch-up is done');
  } finally {
    window.close();
  }
});

test('an older server without the state check is fine: the reconnect catch-up still completes', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/messages/current')) return { status: 404, body: null };
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'hi')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    await app.syncUnsent(true);
    assert.ok(!app.unsentRetry, 'no retry is scheduled');
    assert.equal(app.offlineSince, null);
    assert.equal(app.stopped, false, 'a plain 404 does not switch chat off');
  } finally {
    window.close();
  }
});

test('do not disturb that ended while PRISM was closed clears its status on the next visit', async () => {
  for (const [serverStatus, expectCleared] of [['Do not disturb until 17:00', true], ['Back at 18:00', false]]) {
    const posted = [];
    const window = bootApp(async (url, init) => {
      if (url.endsWith('/status') && init.method === 'POST') {
        posted.push(JSON.parse(init.body).message);
        return { userId: 'me', message: null };
      }
      if (url.endsWith('/status')) return { userId: 'me', message: serverStatus };
      if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
      return { status: 204, body: null };
    });
    // Set on an earlier visit, ended an hour ago.
    window.localStorage.setItem('prism.chat.dnd.me', JSON.stringify({ until: Date.now() - 3600000, status: 'Do not disturb until 17:00' }));
    try {
      await tick(); await tick(); await tick();
      const app = window.PMChat;
      assert.equal(app.isQuiet(), false);
      assert.deepEqual(posted, expectCleared ? [''] : [], expectCleared ? 'its own status is cleared' : 'a status changed since is kept');
      assert.equal(window.localStorage.getItem('prism.chat.dnd.me'), null);
    } finally {
      window.close();
    }
  }
});

test('moving a conversation to the Messages page mid-edit hands over the earlier draft, not the edit', async () => {
  const now = Date.now();
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0, lastMessageUtc: '2026-10-22T09:00:00Z' }];
    if (url.includes('/with/peer/messages')) return threeMessages(now);
    return { status: 204, body: null };
  }, '<section data-chat-page></section>');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.editMs = 15 * 60000;
    const docked = app.openWindow('peer', { focus: true, restore: true });
    await tick(); await tick();
    docked.input.value = 'started in the dock';
    docked.log.querySelector('[data-focus-key="edit:2"]').click();
    docked.input.value = 'Sending it now (corrected)';
    app.page.open('peer', 0);
    const view = app.page.current;
    assert.equal(view.embedded, true);
    assert.equal(view.input.value, 'started in the dock');
    assert.equal(view.editing, null);
  } finally {
    window.close();
  }
});

test('a live edit that arrives while the reconnect refresh is on its way is not undone by it', async () => {
  let answer;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/messages/current')) {
      await new Promise((resolve) => { answer = resolve; });
      // Read before the live edit below: older than what the page then shows.
      return [directMessage(1, 'peer', 'Draft one', { reactions: [] }), directMessage(2, 'me', 'unchanged', { reactions: [{ kind: 'like', userIds: ['peer'] }] })];
    }
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Draft one'), directMessage(2, 'me', 'unchanged')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    const catchUp = app.syncUnsent(true);
    await tick(); await tick();
    app.onEdited(directMessage(1, 'peer', 'Draft two', { editedUtc: new Date().toISOString() }));
    answer();
    await catchUp;
    assert.match(win.log.querySelector('[data-message-id="1"] .pm-chat__bubble').textContent, /Draft two/, 'the live edit stays');
    assert.ok(win.log.querySelector('[data-message-id="2"] .pm-chat__reaction'), 'messages not changed live are still brought up to date');
  } finally {
    window.close();
  }
});

test('a live reaction during the reconnect refresh keeps the reaction and still brings in a missed edit', async () => {
  let answer;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/messages/current')) {
      await new Promise((resolve) => { answer = resolve; });
      // Edited while the page was offline; read before the reaction below.
      return [directMessage(1, 'peer', 'Corrected while offline', { editedUtc: new Date().toISOString(), reactions: [] })];
    }
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Original')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    const catchUp = app.syncUnsent(true);
    await tick(); await tick();
    app.onReactions({ messageId: 1, groupId: null, reactions: [{ kind: 'like', userIds: ['peer'] }] });
    answer();
    await catchUp;
    const item = win.log.querySelector('[data-message-id="1"]');
    assert.match(item.querySelector('.pm-chat__bubble').textContent, /Corrected while offline/, 'the missed edit is brought in');
    assert.ok(item.querySelector('.pm-chat__edited'));
    assert.equal(item.querySelector('.pm-chat__reaction').textContent, '1', 'the live reaction stays');
  } finally {
    window.close();
  }
});

test('a live edit during a history load is not undone by its older answer, even for a message not yet shown', async () => {
  let releaseLatest;
  let releaseEarlier;
  let loads = 0;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) {
      loads += 1;
      if (url.includes('before=5')) {
        await new Promise((resolve) => { releaseEarlier = resolve; });
        return { messages: [directMessage(4, 'peer', 'Older, before the edit')], hasMore: false };
      }
      if (loads === 1) return { messages: [directMessage(5, 'peer', 'Five'), directMessage(6, 'peer', 'Six')], hasMore: true };
      await new Promise((resolve) => { releaseLatest = resolve; });
      return { messages: [directMessage(5, 'peer', 'Five'), directMessage(6, 'peer', 'Six, before the edit')], hasMore: true };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();

    // A refresh of the latest page is on its way when message 6 is edited live.
    const refresh = app.loadLatest(win);
    await tick();
    app.onEdited(directMessage(6, 'peer', 'Six, edited', { editedUtc: new Date().toISOString() }));
    releaseLatest();
    await refresh;
    assert.match(win.log.querySelector('[data-message-id="6"] .pm-chat__bubble').textContent, /Six, edited/);

    // An earlier page is on its way when message 4, not yet shown, is edited live.
    const earlier = app.loadEarlier(win);
    await tick();
    app.onEdited(directMessage(4, 'peer', 'Four, edited', { editedUtc: new Date().toISOString() }));
    releaseEarlier();
    await earlier;
    assert.match(win.log.querySelector('[data-message-id="4"] .pm-chat__bubble').textContent, /Four, edited/);
  } finally {
    window.close();
  }
});

test('a reaction from someone else arriving before my own reaction is answered is not undone by that answer', async () => {
  let answer;
  let mode = 'ok';
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Submit the DPR by Friday')], hasMore: false };
    if (url.endsWith('/react')) {
      await new Promise((resolve) => { answer = resolve; });
      if (mode === 'fail') return { status: 500, body: { detail: 'Try again.' } };
      // Read when only my reaction was stored.
      return { status: 200, body: { messageId: 1, groupId: null, reactions: [{ kind: 'noted', userIds: ['me'] }] } };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const chips = () => Array.from(win.log.querySelectorAll('.pm-chat__reaction'), (c) => c.textContent);

    win.log.querySelector('[data-focus-key="react-noted:1"]').click();
    await tick();
    // The server pushes the list after the peer's reaction too, before my answer arrives.
    app.onReactions({ messageId: 1, groupId: null, reactions: [{ kind: 'noted', userIds: ['me'] }, { kind: 'like', userIds: ['peer'] }] });
    answer();
    await tick(); await tick(); await tick();
    assert.deepEqual(chips(), [' Noted1', '1'], "the peer's reaction stays");

    // A failed request does not wipe a list the server has sent since.
    mode = 'fail';
    win.log.querySelector('[data-focus-key="react-looking:1"]').click();
    await tick();
    app.onReactions({ messageId: 1, groupId: null, reactions: [{ kind: 'noted', userIds: ['me', 'peer'] }, { kind: 'like', userIds: ['peer'] }] });
    answer();
    await tick(); await tick(); await tick();
    assert.deepEqual(chips(), [' Noted2', '1']);
  } finally {
    window.close();
  }
});

test("someone's reaction arriving while my edit is saved is kept, and the saved text is shown", async () => {
  const now = Date.now();
  let answer;
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return threeMessages(now);
    if (url.endsWith('/edit')) {
      const body = JSON.parse(init.body);
      await new Promise((resolve) => { answer = resolve; });
      // Read before the peer reacted: no reactions yet.
      return { status: 200, body: directMessage(2, 'me', body.body, { clientMessageId: 'c-2', sentUtc: new Date(now - 30000).toISOString(), editedUtc: new Date().toISOString(), reactions: [] }) };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.editMs = 15 * 60000;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.log.querySelector('[data-focus-key="edit:2"]').click();
    win.input.value = 'Sending it now, with the annex';
    app.send(win);
    await tick();
    app.onReactions({ messageId: 2, groupId: null, reactions: [{ kind: 'noted', userIds: ['peer'] }] });
    answer();
    await tick(); await tick(); await tick();
    const item = win.log.querySelector('[data-message-id="2"]');
    assert.match(item.querySelector('.pm-chat__bubble').textContent, /with the annex/, 'the saved text');
    assert.equal(item.querySelector('.pm-chat__reaction').textContent, ' Noted1', "the peer's reaction stays");
    assert.equal(app.messageEventAt.get(2).reactions.list.length, 1, 'the stale empty list is not recorded as newest');
  } finally {
    window.close();
  }
});

test('a reaction to my new message arriving before my own send is answered is not undone by that answer', async () => {
  let answer;
  let sent;
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      sent = directMessage(7, 'me', body.body, { clientMessageId: body.clientMessageId });
      await new Promise((resolve) => { answer = resolve; });
      return { status: 200, body: sent };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.input.value = 'Board meeting moved to 1500';
    app.send(win);
    await tick();
    // The push arrives first, then the peer's reaction, then my answer.
    app.onMessage(sent);
    app.onReactions({ messageId: 7, groupId: null, reactions: [{ kind: 'noted', userIds: ['peer'] }] });
    answer();
    await tick(); await tick(); await tick();
    const item = win.log.querySelector('[data-message-id="7"]');
    assert.equal(item.querySelector('.pm-chat__reaction').textContent, ' Noted1');
    assert.equal(win.log.querySelectorAll('.pm-chat__msg').length, 1, 'one message, no duplicate');
  } finally {
    window.close();
  }
});

test('a repeated push of a message (a retried send) does not undo reactions already shown', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    const pushed = directMessage(8, 'peer', 'Sending the annex');
    app.onMessage(pushed);
    app.onReactions({ messageId: 8, groupId: null, reactions: [{ kind: 'like', userIds: ['me'] }] });
    app.onMessage({ ...pushed }); // the same message again, read before the reaction
    assert.equal(win.log.querySelector('[data-message-id="8"] .pm-chat__reaction').textContent, '1');
  } finally {
    window.close();
  }
});

test('an edit missed offline and brought in by the refresh is not reverted by a later repeated push', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/messages/current')) {
      return [directMessage(1, 'peer', 'Second edit, missed offline', { editedUtc: new Date().toISOString(), reactions: [{ kind: 'like', userIds: ['peer'] }] })];
    }
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Original')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    // A first edit and a reaction arrive live, then the connection drops and more happens.
    app.onEdited(directMessage(1, 'peer', 'First edit', { editedUtc: new Date().toISOString(), reactions: [] }));
    app.markOffline();
    await app.syncUnsent(true);
    const bubble = () => win.log.querySelector('[data-message-id="1"] .pm-chat__bubble').textContent;
    assert.match(bubble(), /Second edit, missed offline/);

    // The same message pushed again (a retried send) with the current server text.
    app.onMessage(directMessage(1, 'peer', 'Second edit, missed offline', { reactions: [{ kind: 'like', userIds: ['peer'] }] }));
    assert.match(bubble(), /Second edit, missed offline/, 'not the earlier live edit');
    assert.equal(win.log.querySelector('[data-message-id="1"] .pm-chat__reaction').textContent, '1');
  } finally {
    window.close();
  }
});

test('a pushed edit changes the text only: a reaction pushed just before it stays', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Meeting at 1500')], hasMore: false };
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onReactions({ messageId: 1, groupId: null, reactions: [{ kind: 'noted', userIds: ['me'] }] });
    // The edit was saved, and its reactions read, before that reaction.
    app.onEdited(directMessage(1, 'peer', 'Meeting at 1600', { editedUtc: new Date().toISOString(), reactions: [] }));
    const item = win.log.querySelector('[data-message-id="1"]');
    assert.match(item.querySelector('.pm-chat__bubble').textContent, /Meeting at 1600/);
    assert.ok(item.querySelector('.pm-chat__edited'));
    assert.equal(item.querySelector('.pm-chat__reaction').textContent, ' Noted1');
    assert.equal(app.messageEventAt.get(1).reactions.list.length, 1, 'the stale list is not remembered');
  } finally {
    window.close();
  }
});

test('while polling without a live connection, edits to older loaded messages are brought in', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { ids: [], hasMore: false };
    if (url.includes('/messages/current')) {
      asked.push(url);
      return [directMessage(1, 'peer', 'Corrected during the outage', { editedUtc: new Date().toISOString() })];
    }
    if (url.includes('/with/peer/messages')) {
      return { messages: [directMessage(1, 'peer', 'Original text'), directMessage(2, 'me', 'unchanged')], hasMore: false };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    await app.syncUnsent(); // what each poll does
    assert.equal(asked.length, 1);
    assert.match(win.log.querySelector('[data-message-id="1"] .pm-chat__bubble').textContent, /Corrected during the outage/);
    assert.ok(app.offlineSince, 'still offline: the final catch-up runs on reconnect');
  } finally {
    window.close();
  }
});

test('a message pushed twice with no window open is counted as unread once', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.isQuiet = () => true; // do not disturb: nothing pops open
    const message = directMessage(7, 'peer', 'Are you free?');
    app.onMessage(message);
    app.onMessage({ ...message }); // pushed again after a retried send
    assert.equal(app.windows.size, 0);
    assert.equal(app.contacts.get('peer').unreadCount, 1);
    app.onMessage(directMessage(8, 'peer', 'Never mind'));
    assert.equal(app.contacts.get('peer').unreadCount, 2);
  } finally {
    window.close();
  }
});

test('the reconnect catch-up completes when the server has no unsent or removed-files list', async () => {
  const asked = [];
  const window = bootApp(async (url) => {
    asked.push(url);
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/unsent?since=')) return { status: 404, body: null };
    if (url.includes('/attachments/removed')) return { status: 404, body: null };
    if (url.includes('/messages/current')) {
      return [directMessage(1, 'peer', 'Corrected while you were away', { editedUtc: new Date().toISOString() })];
    }
    if (url.includes('/with/peer/messages')) return { messages: [directMessage(1, 'peer', 'Original text')], hasMore: false };
    return { status: 204, body: null };
  }, '', attachmentsOn);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.markOffline();
    await app.syncUnsent(true);
    assert.ok(asked.some((url) => url.includes('/attachments/removed')), 'attachments were on, so it asked');
    assert.match(win.log.querySelector('[data-message-id="1"] .pm-chat__bubble').textContent, /Corrected while you were away/);
    assert.equal(app.offlineSince, null, 'the catch-up is done');
    assert.ok(!app.unsentRetry, 'and nothing is retried');
  } finally {
    window.close();
  }
});

test('reactions are drawn with the shipped icons, never emoji a PC may lack', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) {
      return { messages: [directMessage(1, 'peer', 'right sir', { reactions: [{ kind: 'like', userIds: ['me'] }, { kind: 'looking', userIds: ['peer'] }] })], hasMore: false };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const item = win.log.querySelector('[data-message-id="1"]');
    const bar = item.querySelector('.pm-chat__actions');
    assert.ok(bar.querySelector('.bi-check2'));
    assert.ok(bar.querySelector('.bi-hand-thumbs-up-fill'));
    assert.ok(bar.querySelector('.bi-eye-fill'));
    const chips = item.querySelectorAll('.pm-chat__reaction');
    assert.ok(chips[0].querySelector('.bi-hand-thumbs-up-fill'));
    assert.ok(chips[1].querySelector('.bi-eye-fill'));
    assert.doesNotMatch(item.textContent, /\p{Extended_Pictographic}/u);
  } finally {
    window.close();
  }
});

test('the message toolbar goes below a message with no room above it in the window', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
    if (url.includes('/with/peer/messages')) {
      return { messages: [directMessage(1, 'me', 'Hi Rohit, update your project stages.'), directMessage(2, 'peer', 'right sir')], hasMore: false };
    }
    return { status: 204, body: null };
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    const rect = (top) => ({ top, bottom: top + 30, left: 0, right: 300, width: 300, height: 30 });
    win.body.getBoundingClientRect = () => ({ top: 100, bottom: 400, left: 0, right: 300, width: 300, height: 300 });
    const first = win.log.querySelector('[data-message-id="1"]');
    const second = win.log.querySelector('[data-message-id="2"]');
    first.getBoundingClientRect = () => rect(102); // at the top of the visible area
    second.getBoundingClientRect = () => rect(160);
    for (const item of [first, second]) {
      Object.defineProperty(item.querySelector('.pm-chat__actions'), 'offsetHeight', { value: 26 });
    }
    first.querySelector('.pm-chat__bubble').dispatchEvent(new window.MouseEvent('mouseover', { bubbles: true }));
    second.querySelector('.pm-chat__bubble').dispatchEvent(new window.MouseEvent('mouseover', { bubbles: true }));
    assert.ok(first.querySelector('.pm-chat__actions').classList.contains('is-below'));
    assert.ok(!second.querySelector('.pm-chat__actions').classList.contains('is-below'));
    // Keyboard focus places it too.
    first.getBoundingClientRect = () => rect(200);
    first.querySelector('.pm-chat__action').dispatchEvent(new window.FocusEvent('focusin', { bubbles: true }));
    assert.ok(!first.querySelector('.pm-chat__actions').classList.contains('is-below'));

    // A tall message filling the visible area (room on neither side): pinned to the top of what
    // can be seen of it, never placed out of sight.
    const firstBar = first.querySelector('.pm-chat__actions');
    win.body.getBoundingClientRect = () => ({ top: 100, bottom: 400, left: 0, right: 300, width: 300, height: 300 });
    first.getBoundingClientRect = () => ({ top: 60, bottom: 520, left: 0, right: 300, width: 300, height: 460 });
    first.querySelector('.pm-chat__bubble').dispatchEvent(new window.MouseEvent('mouseover', { bubbles: true }));
    assert.ok(firstBar.classList.contains('is-pinned'));
    assert.ok(!firstBar.classList.contains('is-below'));
    assert.equal(firstBar.style.top, '44px');
    // Scrolling within the message (pointer still over it, no new event) moves the pinned toolbar.
    first.getBoundingClientRect = () => ({ top: -40, bottom: 420, left: 0, right: 300, width: 300, height: 460 });
    win.body.dispatchEvent(new window.Event('scroll'));
    assert.equal(firstBar.style.top, '144px');
    // Room above again: back to the usual place.
    first.getBoundingClientRect = () => rect(200);
    first.querySelector('.pm-chat__bubble').dispatchEvent(new window.MouseEvent('mouseover', { bubbles: true }));
    assert.ok(!firstBar.classList.contains('is-pinned'));
    assert.equal(firstBar.style.top, '');
  } finally {
    window.close();
  }
});

// --- Typed text and unsent messages across a page change (sessionStorage) -------------------------

const keptHandler = (posts, fail) => async (url, init) => {
  if (url.endsWith('/contacts')) return [contact];
  if (url.endsWith('/messages') && init.method === 'POST') {
    const sent = JSON.parse(init.body);
    posts.push({ ...sent, keepalive: init.keepalive });
    if (fail && fail()) return { status: 500, body: {} };
    return { status: 200, body: { id: 900 + posts.length, senderUserId: 'me', recipientUserId: 'peer', clientMessageId: sent.clientMessageId, body: sent.body, sentUtc: new Date().toISOString() } };
  }
  if (url.includes('/messages')) return pageOf([5], false);
  return { status: 204, body: null };
};
const type = (window, win, text) => {
  win.input.value = text;
  win.input.dispatchEvent(new window.Event('input', { bubbles: true }));
};
const carryTo = (from) => (next) => {
  for (let i = 0; i < from.sessionStorage.length; i += 1) {
    const key = from.sessionStorage.key(i);
    next.sessionStorage.setItem(key, from.sessionStorage.getItem(key));
  }
  next.localStorage.setItem('prism.chat.dock.me', from.localStorage.getItem('prism.chat.dock.me'));
};

test('what is typed in a chat window is still there on the next PRISM page', async () => {
  const first = bootApp(keptHandler([]));
  let next;
  try {
    await tick();
    const win = first.PMChat.openWindow('peer', { focus: true });
    await tick();
    type(first, win, 'Half typed, not sent');
    first.dispatchEvent(new first.Event('pagehide'));
    assert.match(first.sessionStorage.getItem('prism.chat.kept.me'), /Half typed, not sent/);
    assert.doesNotMatch(JSON.stringify(Object.assign({}, first.localStorage)), /Half typed/, 'never in localStorage');

    next = bootApp(keptHandler([]), '', '', carryTo(first));
    await tick(); await tick();
    assert.equal(next.PMChat.windows.get('peer').input.value, 'Half typed, not sent');
  } finally {
    first.close();
    if (next) next.close();
  }
});

test('a sent message leaves nothing behind; a failed one comes back with Retry on the next page', async () => {
  let failing = false;
  const posts = [];
  const first = bootApp(keptHandler(posts, () => failing));
  let next;
  try {
    await tick();
    const win = first.PMChat.openWindow('peer', { focus: true });
    await tick();
    type(first, win, 'Goes through');
    first.PMChat.send(win);
    await tick(); await tick();
    assert.equal(posts[0].keepalive, true, 'a send survives leaving the page');
    assert.equal(first.sessionStorage.getItem('prism.chat.kept.me'), null);

    failing = true;
    type(first, win, 'Does not go through');
    first.PMChat.send(win);
    await tick(); await tick();
    first.dispatchEvent(new first.Event('pagehide'));

    const later = [];
    next = bootApp(keptHandler(later), '', '', carryTo(first));
    await tick(); await tick(); await tick();
    const again = next.PMChat.windows.get('peer');
    assert.equal(later.length, 0, 'a failed message waits for Retry');
    const retry = again.log.querySelector(`[data-focus-key="retry:${posts[1].clientMessageId}"]`);
    assert.ok(retry, 'Retry is offered');
    retry.click();
    await tick(); await tick();
    assert.equal(later[0].clientMessageId, posts[1].clientMessageId, 'the same message, so never a duplicate');
    assert.equal(next.sessionStorage.getItem('prism.chat.kept.me'), null);
  } finally {
    first.close();
    if (next) next.close();
  }
});

test('a message still sending when the page changes is sent again under the same id', async () => {
  const posts = [];
  let release;
  const gate = new Promise((resolve) => { release = resolve; });
  const first = bootApp(async (url, init) => {
    if (url.endsWith('/messages') && init.method === 'POST') { posts.push(JSON.parse(init.body)); await gate; return { status: 500, body: {} }; }
    return keptHandler([])(url, init);
  });
  let next;
  try {
    await tick();
    const win = first.PMChat.openWindow('peer', { focus: true });
    await tick();
    type(first, win, 'On its way');
    first.PMChat.send(win);
    await tick();
    first.dispatchEvent(new first.Event('pagehide'));

    const later = [];
    next = bootApp(keptHandler(later), '', '', carryTo(first));
    await tick(); await tick(); await tick();
    assert.equal(later.length, 1);
    assert.equal(later[0].clientMessageId, posts[0].clientMessageId);
    assert.equal(later[0].body, 'On its way');
    assert.equal(next.PMChat.windows.get('peer').input.value, '');
  } finally {
    release();
    await tick();
    first.close();
    if (next) next.close();
  }
});

test('signing out, or another person on the same tab, never shows kept text', async () => {
  const first = bootApp(keptHandler([]), '<form method="post" action="/Identity/Account/Logout"></form>');
  let next;
  try {
    await tick();
    const win = first.PMChat.openWindow('peer', { focus: true });
    await tick();
    type(first, win, 'Private words');
    first.dispatchEvent(new first.Event('pagehide'));
    assert.ok(first.sessionStorage.getItem('prism.chat.kept.me'));

    next = bootApp(keptHandler([]), '', '', (w) => {
      w.sessionStorage.setItem('prism.chat.kept.someone-else', first.sessionStorage.getItem('prism.chat.kept.me'));
    });
    await tick();
    assert.equal(next.sessionStorage.getItem('prism.chat.kept.someone-else'), null);

    first.document.querySelector('form[action$="Logout"]').dispatchEvent(new first.Event('submit', { bubbles: true, cancelable: true }));
    assert.equal(first.sessionStorage.getItem('prism.chat.kept.me'), null);
    first.dispatchEvent(new first.Event('pagehide'));
    assert.equal(first.sessionStorage.getItem('prism.chat.kept.me'), null, 'not written again after signing out');
  } finally {
    first.close();
    if (next) next.close();
  }
});

test('a kept failed message that turns out to be stored is forgotten', async () => {
  const stored = { id: 77, clientMessageId: 'c-kept', senderUserId: 'me', recipientUserId: 'peer', body: 'Stored after all', sentUtc: new Date().toISOString() };
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [contact];
    if (url.includes('/messages')) return { status: 200, body: { messages: [stored], hasMore: false } };
    return { status: 204, body: null };
  }, '', '', (w) => {
    w.sessionStorage.setItem('prism.chat.kept.me', JSON.stringify({ peer: { draft: '', unsent: [{ clientMessageId: 'c-kept', body: 'Stored after all', failed: true, error: 'x' }] } }));
  });
  try {
    await tick();
    const win = window.PMChat.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(win.messages.filter((m) => !m.id).length, 0);
    await new Promise((resolve) => setTimeout(resolve, 350));
    assert.equal(window.sessionStorage.getItem('prism.chat.kept.me'), null);
  } finally {
    window.close();
  }
});

// --- Recent conversations and tips in the contact list ---------------------------------------------

const person = (userId, displayName, extra = {}) => ({ ...contact, userId, displayName, initials: displayName.slice(0, 2), isOnline: false, ...extra });
const recentHandler = (contacts, groups) => async (url) => {
  if (url.endsWith('/contacts')) return contacts;
  if (url.endsWith('/groups')) return groups || [];
  if (url.includes('/messages')) return pageOf([], false);
  return { status: 204, body: null };
};
const rowsOf = (list) => Array.from(list.querySelectorAll('.pm-chat__contact'), (b) => b.dataset.focusKey);

test('the contact list starts with recent conversations and their latest message; everyone else follows once', async () => {
  const window = bootApp(recentHandler([
    person('a', 'Asha Rao'),
    person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: 'Draft is ready' }),
    person('c', 'Chetan Kumar', { lastMessageUtc: '2026-12-27T06:00:00Z', lastMessageId: 9, lastMessageSenderUserId: 'me', lastMessagePreview: 'Noted', statusMessage: 'On leave' }),
    person('d', 'Deepa Nair', { lastMessageUtc: '2026-12-20T06:00:00Z', lastMessageId: 2, lastMessageSenderUserId: 'd', lastMessagePreview: 'Old one', unreadCount: 2 }),
  ], [
    { id: 7, title: 'TEC team', managerUserId: 'me', memberCount: 3, unreadCount: 0, lastMessageUtc: '2026-12-27T05:30:00Z', lastMessageId: 8, lastMessageSenderUserId: 'b', lastMessagePreview: 'Minutes attached' },
  ]));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    assert.deepEqual(rowsOf(app.recentList), ['contact:d', 'contact:c', 'group:7', 'contact:b'], 'unread first, then newest');
    assert.deepEqual(rowsOf(app.list), ['contact:a']);
    assert.deepEqual(rowsOf(app.groupList), []);
    assert.equal(app.recentHeading.hidden, false);
    assert.equal(app.peopleHeading.hidden, false);
    assert.equal(app.groupHeading.hidden, true);

    const line = (key) => app.recentList.querySelector(`[data-focus-key="${key}"] .pm-chat__contact-last`).textContent;
    assert.equal(line('contact:b'), 'Draft is ready');
    assert.equal(line('contact:c'), 'You: Noted');
    assert.equal(line('group:7'), 'Bharat: Minutes attached');
    assert.match(app.recentList.querySelector('[data-focus-key="contact:c"]').title, /On leave/, 'the status stays within reach');
    assert.match(app.recentList.querySelector('[data-focus-key="contact:d"]').getAttribute('aria-label'), /2 unread, last message: Old one/);

    // A search looks through everyone in the plain lists.
    app.search.value = 'bha';
    app.renderContacts();
    assert.deepEqual(rowsOf(app.recentList), []);
    assert.equal(app.recentHeading.hidden, true);
    assert.deepEqual(rowsOf(app.list), ['contact:b']);
  } finally {
    window.close();
  }
});

test('a message, an edit and an unsend change the latest message shown in the list', async () => {
  let unsent = false;
  const peerRow = () => person('b', 'Bharat Singh', unsent
    ? { lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: 'Earlier one' }
    : {});
  const window = bootApp(async (url) => (url.endsWith('/contacts') ? [peerRow()] : recentHandler([], [])(url)),
    '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const line = () => (app.recentList.querySelector('[data-focus-key="contact:b"] .pm-chat__contact-last') || {}).textContent;
    assert.deepEqual(rowsOf(app.recentList), []);

    app.onMessage({ id: 6, senderUserId: 'b', recipientUserId: 'me', clientMessageId: 'c-6', body: 'Report  attached\nbelow', sentUtc: '2026-12-27T07:00:00Z' });
    assert.equal(line(), 'Report attached below');
    app.onMessage({ id: 7, senderUserId: 'me', recipientUserId: 'b', clientMessageId: 'c-7', body: '', attachments: [{ id: 1 }, { id: 2 }], sentUtc: '2026-12-27T07:01:00Z' });
    assert.equal(line(), 'You: Sent 2 files');

    app.onEdited({ id: 7, senderUserId: 'me', recipientUserId: 'b', body: 'Two files, as asked', editedUtc: '2026-12-27T07:02:00Z' });
    assert.equal(line(), 'You: Two files, as asked');

    unsent = true;
    app.onUnsent({ id: 7, senderUserId: 'me', recipientUserId: 'b', isUnsent: true, body: '' });
    await tick(); await tick();
    assert.equal(line(), 'Earlier one', 'the list is asked for the message before it');
  } finally {
    window.close();
  }
});

test('a latest message unsent while the connection was down gives way to the list; times are the message\'s own', async () => {
  let lists = [[], []];
  const window = bootApp(async (url) => recentHandler(lists[0], lists[1])(url), '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const serve = (contacts, groups) => { lists = [contacts, groups]; };
    const line = () => (app.recentList.querySelector('[data-focus-key="contact:b"] .pm-chat__contact-last') || {}).textContent;
    const earlier = { lastMessageUtc: '2026-12-27T07:00:00Z', lastMessageSentUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: 'Earlier one' };
    serve([person('b', 'Bharat Singh', earlier)], []);
    await app.refreshContacts();
    app.onMessage({ id: 6, senderUserId: 'b', recipientUserId: 'me', clientMessageId: 'c-6', body: 'Withdrawn soon', sentUtc: '2026-12-27T07:00:00Z' });
    assert.equal(line(), 'Withdrawn soon');
    // A list answer that is merely older than the pushed message does not undo it...
    await app.refreshContacts();
    assert.equal(line(), 'Withdrawn soon');
    // ...but once the unsend is known (here from catching up, with no push), the list wins.
    app.unsentIds.add(6);
    await app.refreshContacts();
    assert.equal(line(), 'Earlier one');

    // A group renamed after its last message: activity is later, the message's time is shown and sorts.
    serve([person('b', 'Bharat Singh', { ...earlier, lastMessageUtc: '2026-12-27T05:00:00Z' })], [
      { id: 7, title: 'TEC team', managerUserId: 'me', memberCount: 3, unreadCount: 0, lastMessageUtc: '2026-12-27T09:00:00Z', lastMessageSentUtc: '2026-12-20T04:00:00Z', lastMessageId: 2, lastMessageSenderUserId: 'b', lastMessagePreview: 'Old minutes' },
    ]);
    await Promise.all([app.refreshContacts(), app.refreshGroups()]);
    assert.deepEqual(rowsOf(app.recentList), ['contact:b', 'group:7']);
    const when = app.recentList.querySelector('[data-focus-key="group:7"] .pm-chat__contact-when').textContent;
    assert.doesNotMatch(when, /^\d\d:\d\d$/, 'a date a week back, not a time today');
  } finally {
    window.close();
  }
});

test('an edit that arrives while the list is on its way is not undone by that older answer', async () => {
  const before = { lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageSentUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: 'Meeting at 1400 h' };
  const after = { ...before, lastMessagePreview: 'Meeting at 1500 h' };
  let answer = [person('b', 'Bharat Singh', before)];
  let hold = null;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      const now = answer; // read before any wait, as the server reads before it answers
      if (hold) await hold;
      return now;
    }
    return recentHandler([], [])(url);
  }, '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const line = () => (app.recentList.querySelector('[data-focus-key="contact:b"] .pm-chat__contact-last') || {}).textContent;
    assert.equal(line(), 'Meeting at 1400 h');

    let release;
    hold = new Promise((resolve) => { release = resolve; });
    const slow = app.refreshContacts(); // reads the message as it was
    await tick();
    app.onEdited({ id: 5, senderUserId: 'b', recipientUserId: 'me', body: 'Meeting at 1500 h', editedUtc: '2026-12-27T05:02:00Z' });
    assert.equal(line(), 'Meeting at 1500 h');
    release();
    await slow; await tick();
    assert.equal(line(), 'Meeting at 1500 h', 'the older answer does not bring the old words back');

    // A list asked for after the edit is the truth again (here: edited once more elsewhere).
    hold = null;
    answer = [person('b', 'Bharat Singh', { ...after, lastMessagePreview: 'Meeting at 1600 h' })];
    await app.refreshContacts();
    assert.equal(line(), 'Meeting at 1600 h');
  } finally {
    window.close();
  }
});

test('a late repeat of the original push does not undo an edit in the list; removed files are not counted', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh')], []), '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const line = () => (app.recentList.querySelector('[data-focus-key="contact:b"] .pm-chat__contact-last') || {}).textContent;
    const original = { id: 6, senderUserId: 'b', recipientUserId: 'me', clientMessageId: 'c-6', body: 'Meeting at 1400 h', sentUtc: '2026-12-27T07:00:00Z' };
    app.onMessage({ ...original });
    app.onEdited({ id: 6, senderUserId: 'b', recipientUserId: 'me', body: 'Meeting at 1500 h', editedUtc: '2026-12-27T07:02:00Z' });
    assert.equal(line(), 'Meeting at 1500 h');
    app.onMessage({ ...original }); // sent again after a reconnect, as it first was
    assert.equal(line(), 'Meeting at 1500 h');

    app.onMessage({ id: 7, senderUserId: 'b', recipientUserId: 'me', clientMessageId: 'c-7', body: '', sentUtc: '2026-12-27T07:05:00Z',
      attachments: [{ id: 1, isRemoved: false }, { id: 2, isRemoved: true }] });
    assert.equal(line(), 'Sent a file');

    // Unsent, and only then does its first push arrive: the withdrawn words stay out of the list.
    app.onUnsent({ id: 8, senderUserId: 'b', recipientUserId: 'me', isUnsent: true, body: '' });
    app.onMessage({ id: 8, senderUserId: 'b', recipientUserId: 'me', clientMessageId: 'c-8', body: 'Sent in error', sentUtc: '2026-12-27T07:06:00Z' });
    assert.equal(line(), 'Sent a file');
  } finally {
    window.close();
  }
});

test('the keyboard stays on a row that moves into Recent or out of it', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh'), person('c', 'Chetan Kumar')], []), '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    const row = app.list.querySelector('[data-focus-key="contact:b"]');
    row.focus();
    assert.equal(window.document.activeElement, row);

    // Bharat's first message: his row leaves People for Recent, and focus goes with it.
    app.windows.clear(); // keep the test on the list: no window pops open to take focus
    app.isQuiet = () => true;
    app.onMessage({ id: 6, senderUserId: 'b', recipientUserId: 'me', clientMessageId: 'c-6', body: 'Hello', sentUtc: '2026-12-27T07:00:00Z' });
    const moved = app.recentList.querySelector('[data-focus-key="contact:b"]');
    assert.ok(moved, 'now under Recent');
    assert.equal(window.document.activeElement, moved);

    // A search shows the plain lists: the same person, back under People, still focused.
    app.search.value = 'bha';
    app.renderContacts();
    const back = app.list.querySelector('[data-focus-key="contact:b"]');
    assert.ok(back);
    assert.equal(window.document.activeElement, back);
  } finally {
    window.close();
  }
});

test('a file removed or restored updates the "Sent 2 files" line, also with the conversation closed', async () => {
  let files = 2;
  const window = bootApp(async (url) => (url.endsWith('/contacts')
    ? [person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: files === 1 ? 'Sent a file' : `Sent ${files} files` })]
    : recentHandler([], [])(url)), '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const line = () => (app.recentList.querySelector('[data-focus-key="contact:b"] .pm-chat__contact-last') || {}).textContent;
    assert.equal(line(), 'Sent 2 files');

    files = 1;
    app.onAttachmentRemoved({ attachmentId: 11, removalReason: 'ByUploader' });
    await tick(); await tick();
    assert.equal(line(), 'Sent a file');

    files = 2;
    app.onAttachmentRestored({ messageId: 5, attachment: { id: 11, fileName: 'minutes.pdf', isRemoved: false } });
    await tick(); await tick();
    assert.equal(line(), 'Sent 2 files');
  } finally {
    window.close();
  }
});

test('tips are for people who have not chatted yet: with a conversation they go, in any browser', async () => {
  const fresh = (w) => w.localStorage.removeItem('prism.chat.tips.me');
  const none = bootApp(recentHandler([person('a', 'Asha Rao')]), '', '', fresh);
  try {
    await tick(); await tick();
    assert.equal(none.PMChat.buddy.querySelector('.pm-chat__tips').hidden, false, 'nobody written to yet: tips');
  } finally {
    none.close();
  }
  const some = bootApp(recentHandler([person('a', 'Asha Rao', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), '', '', fresh);
  try {
    await tick(); await tick();
    assert.equal(some.PMChat.buddy.querySelector('.pm-chat__tips'), null);
    assert.equal(some.localStorage.getItem('prism.chat.tips.me'), 'done');
  } finally {
    some.close();
  }
});

// --- Messages page: latest message in the list; phones ---------------------------------------------

const pageBody = '<section data-chat-page data-open-with="" data-open-at="" data-open-view=""></section>';

test('the Messages page lists each conversation with its latest message', async () => {
  const window = bootApp(recentHandler([
    person('b', 'Bharat Singh', { rank: 'Lt Col', lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'me', lastMessagePreview: 'Draft is ready' }),
    person('c', 'Chetan Kumar', { rank: 'Maj', lastMessageUtc: '2026-12-26T05:00:00Z' }),
  ], [
    { id: 7, title: 'TEC team', managerUserId: 'me', memberCount: 3, unreadCount: 0, lastMessageUtc: '2026-12-27T06:00:00Z', lastMessageId: 8, lastMessageSenderUserId: 'b', lastMessagePreview: 'Minutes attached' },
  ]), pageBody);
  try {
    await tick(); await tick();
    const list = window.PMChat.page.list;
    const row = (key) => list.querySelector(`[data-focus-key="conv:${key}"]`);
    assert.equal(row('g:7').querySelector('.pm-chat__contact-last').textContent, 'Bharat: Minutes attached');
    assert.equal(row('g:7').title, 'Group · 3 people');
    assert.equal(row('b').querySelector('.pm-chat__contact-last').textContent, 'You: Draft is ready');
    assert.equal(row('b').title, 'Lt Col · Offline');
    // Nothing to show yet (an older server, or files since removed): rank and status as before.
    assert.equal(row('c').querySelector('.pm-chat__contact-last'), null);
    assert.equal(row('c').querySelector('.pm-chat__contact-meta').textContent, 'Maj · Offline');
  } finally {
    window.close();
  }
});

test('the Messages page opens without the contact list or docked windows on top, at any width', async () => {
  const kept = JSON.stringify({ buddyOpen: true, open: [{ id: 'b', minimized: false }] });
  for (const width of [390, 1366]) {
    const window = bootApp(recentHandler([person('b', 'Bharat Singh')]), pageBody, '', (w) => {
      w.innerWidth = width;
      w.localStorage.setItem('prism.chat.dock.me', kept);
    });
    try {
      await tick(); await tick();
      const app = window.PMChat;
      assert.equal(app.buddyOpen, false, String(width));
      assert.equal(app.order.length, 0, String(width));
      assert.equal(window.document.querySelector('[data-chat-launcher]').hidden, true, 'no top-bar chat button here');
      assert.equal(app.buddy.querySelector('.pm-chat__buddy-head a'), null, 'no link to the page it is on');

      // New chat opens the list; the person picked opens in the page, and the list steps aside.
      app.page.newButton.click();
      assert.equal(app.buddyOpen, true);
      app.buddy.querySelector('.pm-chat__contact').click();
      await tick();
      assert.equal(app.windows.get('b').embedded, true);
      assert.equal(app.page.current, app.windows.get('b'));
      assert.equal(app.order.length, 0, 'nothing docked');
      assert.equal(app.buddyOpen, false);

      // Picking the same person again (already in the page) puts the list away too.
      app.page.newButton.click();
      app.buddy.querySelector('.pm-chat__contact').click();
      await tick();
      assert.equal(app.buddyOpen, false, 'the list does not stay over a conversation already open');

      // Chat settings are reached from the page.
      app.page.node.querySelector('.pm-chat-page__settings').click();
      assert.equal(app.buddyOpen, true);
      assert.equal(app.settingsMenu.hidden, false);

      // What the page being worked on has open, in another tab, is left as it was.
      assert.equal(window.localStorage.getItem('prism.chat.dock.me'), kept);
    } finally {
      window.close();
    }
  }
});

test('on the Messages page a new message does not open a window on top of the page', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh')]), pageBody);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.onMessage({ id: 9001, senderUserId: 'b', recipientUserId: 'me', body: 'hello', sentUtc: new Date().toISOString(), clientMessageId: 'x1' });
    await tick();
    assert.equal(app.order.length, 0);
    assert.equal(app.windows.has('b'), false);
    assert.equal(window.document.querySelector('.pm-chat__window:not(.is-embedded)'), null);
    // It is not lost: it counts as unread, and the page's own list shows it.
    assert.equal(app.contacts.get('b').unreadCount, 1);
    const row = Array.from(app.page.node.querySelectorAll('.pm-chat-page__item')).find((b) => /Bharat Singh/.test(b.textContent));
    assert.ok(row, 'the conversation is listed');
    assert.equal(row.querySelector('.pm-chat__unread').textContent, '1');
    assert.match(row.textContent, /hello/);
  } finally {
    window.close();
  }
});

test('a record card whose cover cannot be loaded shows the kind\'s picture instead', () => {
  const window = bootApp(async () => []);
  try {
    const card = window.PMChatParts.previewCard({ kind: 'project', link: '/Projects/Overview/1', title: 'Demo', imageUrl: '/covers/1.jpg' });
    const image = card.querySelector('img');
    assert.ok(image);
    image.dispatchEvent(new window.Event('error'));
    assert.equal(card.querySelector('img'), null);
    assert.ok(card.querySelector('.bi-kanban'));
  } finally {
    window.close();
  }
});

// --- A record link shows once; long names ---------------------------------------------------------

test('a record link reads as the record; a message of record links alone shows only their cards', async () => {
  const window = groupApp(async (url) => (url.includes('/previews?')
    ? [{ link: '/Projects/Overview/12', kind: 'project', title: 'Simulator Upgrade', subtitle: null, imageUrl: null }]
    : undefined));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage(directMessage(91, 'peer', 'https://prism.local/Projects/Overview/12'));
    app.onMessage(directMessage(92, 'peer', 'See https://prism.local/Projects/Overview/12 before the meeting'));
    app.onMessage(directMessage(93, 'peer', 'https://prism.local/Projects/Overview/12 https://prism.local/Projects/Overview/99'));
    app.onMessage(directMessage(94, 'peer', 'https://example.org/Projects/Overview/12'));
    app.onMessage(directMessage(95, 'peer', 'https://prism.local/Projects/Overview/12#timeline-stage-DEV'));
    const item = (id) => win.log.querySelector(`[data-message-id="${id}"]`);
    // Until the server has answered nothing is hidden or renamed.
    assert.equal(item(91).querySelector('.pm-chat__bubble').hidden, false);
    await wait(80); await tick();

    assert.equal(item(91).querySelector('.pm-chat__bubble').hidden, true, 'the card alone');
    assert.ok(item(91).classList.contains('is-cards-only'));
    assert.equal(item(91).querySelectorAll('.pm-chat__card').length, 1);

    const inSentence = item(92).querySelector('.pm-chat__bubble');
    assert.equal(inSentence.hidden, false);
    assert.equal(inSentence.textContent, 'See Simulator Upgrade before the meeting');
    const link = inSentence.querySelector('a.is-record');
    assert.equal(link.getAttribute('href'), 'https://prism.local/Projects/Overview/12');
    assert.equal(link.title, 'https://prism.local/Projects/Overview/12', 'the address stays within reach');

    // One of its links has no card (not a record this person may open): the text stays.
    assert.equal(item(93).querySelector('.pm-chat__bubble').hidden, false);
    assert.match(item(93).querySelector('.pm-chat__bubble').textContent, /Overview\/99/);
    // The same path on another site is just a link.
    assert.equal(item(94).querySelector('.pm-chat__bubble').textContent, 'https://example.org/Projects/Overview/12');
    assert.equal(item(94).querySelector('.pm-chat__card'), null);
    // A link to a place inside the record keeps its link: the card opens the record's top.
    const deep = item(95).querySelector('.pm-chat__bubble');
    assert.equal(deep.hidden, false);
    assert.equal(deep.querySelector('a').getAttribute('href'), 'https://prism.local/Projects/Overview/12#timeline-stage-DEV');
    assert.equal(item(95).querySelectorAll('.pm-chat__card').length, 1);
  } finally {
    window.close();
  }
});

test('a docked window gives a long name in full as its tooltip', async () => {
  const long = 'Colonel A Very Long Name (Officer Commanding Trials)';
  const window = bootApp(recentHandler([person('b', long)]));
  try {
    await tick(); await tick();
    const win = window.PMChat.openWindow('b', { focus: false });
    assert.equal(win.name.textContent, long);
    assert.equal(win.name.title, long);
  } finally {
    window.close();
  }
});

// --- Mute and do not disturb kept with the account -------------------------------------------------

/** A server that keeps settings: answers GET /settings from `state`, records every POST. */
function settingsServer(state, groups) {
  const posts = [];
  const handler = async (url, init = {}) => {
    if (url.endsWith('/settings')) return state.missing ? { status: 404, body: null } : { mutedGroupIds: state.muted.slice(), doNotDisturbUntilUtc: state.until, doNotDisturbStatus: state.status };
    if (url.endsWith('/status') && (init.method || 'GET') === 'GET') return { userId: 'me', message: state.myStatus || null };
    if ((init.method || 'GET') === 'POST') {
      const body = init.body ? JSON.parse(init.body) : null;
      posts.push([url.replace('/api/chat', ''), body]);
      if (url.endsWith('/status')) { state.myStatus = body.message || null; return { userId: 'me', message: state.myStatus }; }
      const mute = /\/groups\/(\d+)\/mute$/.exec(url);
      if (mute) {
        const id = Number(mute[1]);
        if (!groups.some((g) => g.id === id)) return { status: 404, body: null };
        state.muted = state.muted.filter((x) => x !== id).concat(body.muted ? [id] : []);
      }
      if (url.endsWith('/settings/do-not-disturb')) { state.until = body.untilUtc; state.status = body.untilUtc ? body.status : null; }
      return { mutedGroupIds: state.muted.slice(), doNotDisturbUntilUtc: state.until, doNotDisturbStatus: state.status };
    }
    return recentHandler([], groups)(url);
  };
  return { handler, posts };
}
const teamGroups = [
  { id: 7, title: 'TEC team', managerUserId: 'me', memberCount: 3, unreadCount: 0, lastMessageUtc: null },
  { id: 8, title: 'Trials', managerUserId: 'me', memberCount: 3, unreadCount: 0, lastMessageUtc: null },
];
const settle = async () => { for (let i = 0; i < 8; i += 1) await tick(); };

test('muted groups and do not disturb come from the account, whatever this browser had', async () => {
  const until = new Date(Date.now() + 3600000).toISOString();
  const state = { muted: [8], until, status: 'Do not disturb until 15:00', myStatus: 'Do not disturb until 15:00' };
  const { handler, posts } = settingsServer(state, teamGroups);
  const window = bootApp(handler, '', '', (w) => {
    w.localStorage.setItem('prism.chat.settings.synced.me', '1');
    w.localStorage.setItem('prism.chat.muted.me', '[7]'); // as left in this browser long ago
  });
  try {
    await settle();
    const app = window.PMChat;
    assert.equal(app.isMuted(8), true);
    assert.equal(app.isMuted(7), false);
    assert.equal(window.localStorage.getItem('prism.chat.muted.me'), '[8]');
    assert.equal(app.isQuiet(), true);
    assert.equal(app.dnd.until, Date.parse(until));
    assert.equal(app.dnd.status, 'Do not disturb until 15:00');
    assert.deepEqual(posts, [], 'reading settings changes nothing on the server');

    // Changes here go to the account.
    app.setMuted(7, true);
    await app.setDnd(null);
    await settle();
    // The two settings go up one after the other, in the order chosen (the status is its own request).
    const settingsPosts = posts.filter((p) => p[0] !== '/status');
    assert.deepEqual(settingsPosts.map((p) => p[0]), ['/groups/7/mute', '/settings/do-not-disturb']);
    assert.deepEqual(settingsPosts[0][1], { muted: true });
    assert.deepEqual(settingsPosts[1][1], { untilUtc: null, status: null });
    assert.equal(posts.length, 3);
    assert.equal(state.myStatus, null, 'the status message do not disturb had set is gone');

    // And a change made on another computer arrives as a push.
    app.applySettings({ mutedGroupIds: [], doNotDisturbUntilUtc: until, doNotDisturbStatus: null }, false);
    assert.equal(app.isMuted(7), false);
    assert.equal(app.isQuiet(), true);
  } finally {
    window.close();
  }
});

test('what this browser had chosen before goes to the account once', async () => {
  const state = { muted: [], until: null, status: null };
  const { handler, posts } = settingsServer(state, teamGroups);
  const local = (w) => {
    w.localStorage.setItem('prism.chat.muted.me', '[7,99]'); // 99: a group since left
    w.localStorage.setItem('prism.chat.dnd.me', JSON.stringify({ until: Date.now() + 3600000, status: null }));
  };
  const first = bootApp(handler, '', '', local);
  try {
    await settle();
    assert.deepEqual(posts.map((p) => p[0]), ['/groups/7/mute', '/groups/99/mute', '/settings/do-not-disturb']);
    assert.deepEqual(state.muted, [7]);
    assert.equal(first.PMChat.isMuted(7), true);
    assert.equal(first.PMChat.isMuted(99), false);
    assert.equal(first.PMChat.isQuiet(), true);
    assert.equal(first.localStorage.getItem('prism.chat.settings.synced.me'), '1');
  } finally {
    first.close();
  }

  // Unmuted on another computer since: this browser's old copy does not mute it again.
  state.muted = [];
  posts.length = 0;
  const later = bootApp(handler, '', '', (w) => {
    w.localStorage.setItem('prism.chat.settings.synced.me', '1');
    w.localStorage.setItem('prism.chat.muted.me', '[7]');
  });
  try {
    await settle();
    assert.deepEqual(posts, []);
    assert.equal(later.PMChat.isMuted(7), false);
  } finally {
    later.close();
  }
});

test('the first upload is not undone by the server echoing a half-done state; a reconnect asks again', async () => {
  const state = { muted: [], until: null, status: null };
  const { handler, posts } = settingsServer(state, teamGroups);
  let page = null;
  const echoing = async (url, init) => {
    const answer = await handler(url, init);
    // As the hub does: after the mute is saved, the whole of the settings comes back to this
    // page, before the do-not-disturb time has gone up.
    if (url.endsWith('/groups/7/mute')) page.PMChat.applySettings({ mutedGroupIds: [7], doNotDisturbUntilUtc: null, doNotDisturbStatus: null }, false);
    return answer;
  };
  const window = bootApp(echoing, '', '', (w) => {
    page = w;
    w.localStorage.setItem('prism.chat.muted.me', '[7]');
    w.localStorage.setItem('prism.chat.dnd.me', JSON.stringify({ until: Date.now() + 3600000, status: null }));
  });
  try {
    await settle();
    const app = window.PMChat;
    assert.deepEqual(posts.map((p) => p[0]), ['/groups/7/mute', '/settings/do-not-disturb']);
    assert.ok(state.until, 'do not disturb reached the account');
    assert.equal(app.isQuiet(), true);
    assert.equal(app.isMuted(7), true);

    // Turned off on another computer while this one was cut off: the reconnect finds out.
    state.until = null;
    state.muted = [];
    app.resync();
    await settle();
    assert.equal(app.isQuiet(), false);
    assert.equal(app.isMuted(7), false);
  } finally {
    window.close();
  }
});

test('an upload that fails for now is kept here and offered again; a stale answer gives way to a push', async () => {
  const state = { muted: [], until: null, status: null };
  const { handler, posts } = settingsServer(state, teamGroups);
  let busy = true;
  const flaky = async (url, init = {}) => ((init.method === 'POST' && busy && /mute$|do-not-disturb$/.test(url))
    ? { status: 429, body: null }
    : handler(url, init));
  const local = (w) => {
    w.localStorage.setItem('prism.chat.muted.me', '[7]');
    w.localStorage.setItem('prism.chat.dnd.me', JSON.stringify({ until: Date.now() + 3600000, status: null }));
  };
  const first = bootApp(flaky, '', '', local);
  let kept;
  try {
    await settle();
    // Too many requests just now: both stay in force in this browser, and it is not marked done.
    assert.equal(first.PMChat.isMuted(7), true);
    assert.equal(first.PMChat.isQuiet(), true);
    assert.equal(first.localStorage.getItem('prism.chat.settings.synced.me'), null);
    assert.deepEqual(state.muted, []);
    kept = { muted: first.localStorage.getItem('prism.chat.muted.me'), dnd: first.localStorage.getItem('prism.chat.dnd.me') };
  } finally {
    first.close();
  }

  // The next page offers them again, and this time they go up.
  busy = false;
  posts.length = 0;
  let release;
  let held = false;
  const slow = async (url, init = {}) => {
    const answer = await handler(url, init);
    if (held && url.endsWith('/settings') && (init.method || 'GET') === 'GET') {
      held = false;
      await new Promise((resolve) => { release = resolve; });
    }
    return answer;
  };
  const next = bootApp(slow, '', '', (w) => {
    w.localStorage.setItem('prism.chat.muted.me', kept.muted);
    w.localStorage.setItem('prism.chat.dnd.me', kept.dnd);
  });
  try {
    await settle();
    const app = next.PMChat;
    assert.deepEqual(state.muted, [7]);
    assert.ok(state.until);
    assert.equal(next.localStorage.getItem('prism.chat.settings.synced.me'), '1');

    // A reconnect asks for the settings; before its answer (read with group 8 not muted) is in,
    // another computer mutes group 8 and the push arrives. The older answer must not undo it.
    held = true;
    app.resync();
    await settle();
    state.muted = [7, 8];
    app.applySettings({ mutedGroupIds: [7, 8], doNotDisturbUntilUtc: state.until, doNotDisturbStatus: null }, false);
    assert.equal(app.isMuted(8), true);
    release();
    await settle();
    assert.equal(app.isMuted(8), true, 'the stale answer was not applied');
  } finally {
    next.close();
  }
});

test('a choice made before the first settings answer goes up; a run-out account record does not beat a running one here', async () => {
  // The account still holds a do not disturb that ran out; this browser has one running.
  const state = { muted: [], until: new Date(Date.now() - 3600000).toISOString(), status: null };
  const { handler, posts } = settingsServer(state, teamGroups);
  let release;
  let hold = true;
  const slow = async (url, init = {}) => {
    const answer = await handler(url, init);
    if (hold && url.endsWith('/settings') && (init.method || 'GET') === 'GET') {
      hold = false;
      await new Promise((resolve) => { release = resolve; });
    }
    return answer;
  };
  const window = bootApp(slow, '', '', (w) => {
    w.localStorage.setItem('prism.chat.dnd.me', JSON.stringify({ until: Date.now() + 3600000, status: null }));
  });
  try {
    await settle();
    const app = window.PMChat;
    // The first answer is still on its way; the person mutes a group.
    app.setMuted(8, true);
    assert.deepEqual(posts, [], 'nothing sent before the server is known to keep settings');
    release();
    await settle(); await settle();
    assert.deepEqual(state.muted, [8], 'the choice went up');
    assert.equal(app.isMuted(8), true, 'and was not undone by the answer');
    assert.ok(Date.parse(state.until) > Date.now(), 'the running do not disturb replaced the run-out record');
    assert.equal(app.isQuiet(), true);
  } finally {
    window.close();
  }
});

test('settings changes reach the server in the order chosen; a run-out record waits for the status', async () => {
  const past = new Date(Date.now() - 60000).toISOString();
  const state = { muted: [], until: past, status: 'Do not disturb until 10:00', myStatus: 'Do not disturb until 10:00' };
  const { handler, posts } = settingsServer(state, teamGroups);
  let releaseStatus;
  let releaseMute;
  const sent = [];
  const slow = async (url, init = {}) => {
    const method = init.method || 'GET';
    if (url.endsWith('/status') && method === 'GET') await new Promise((resolve) => { releaseStatus = resolve; });
    if (/mute$/.test(url)) sent.push(JSON.parse(init.body).muted);
    if (/groups\/8\/mute$/.test(url) && JSON.parse(init.body).muted) await new Promise((resolve) => { releaseMute = resolve; });
    return handler(url, init);
  };
  const window = bootApp(slow);
  try {
    await settle();
    const app = window.PMChat;
    // The connection is up before the status has loaded: the settings are read, but the record
    // of the run-out do not disturb is left until its status message can be checked.
    app.resync();
    await settle();
    assert.deepEqual(posts, []);
    assert.equal(state.until, past);
    releaseStatus();
    await settle(); await settle();
    assert.equal(state.myStatus, null, 'its status message is removed');
    assert.equal(state.until, null, 'and then the record');

    // Mute, then unmute at once, while the first is still on its way.
    posts.length = 0;
    app.setMuted(8, true);
    app.setMuted(8, false);
    await settle();
    assert.deepEqual(sent, [true], 'the second waits for the first');
    releaseMute();
    await settle();
    assert.deepEqual(posts.map((p) => p[1].muted), [true, false]);
    assert.deepEqual(state.muted, []);
    assert.equal(app.isMuted(8), false);
  } finally {
    window.close();
  }
});

test('with a server from before account settings, mute and do not disturb stay in this browser', async () => {
  const state = { missing: true, muted: [], until: null, status: null };
  const { handler, posts } = settingsServer(state, teamGroups);
  const window = bootApp(handler, '', '', (w) => w.localStorage.setItem('prism.chat.muted.me', '[7]'));
  try {
    await settle();
    const app = window.PMChat;
    assert.equal(app.isMuted(7), true);
    app.setMuted(8, true);
    await app.setDnd(new Date(Date.now() + 3600000));
    await settle();
    assert.equal(app.isMuted(8), true);
    assert.equal(app.isQuiet(), true);
    assert.deepEqual(posts.map((p) => p[0]), ['/status'], 'only the status message, as before');
    assert.equal(window.localStorage.getItem('prism.chat.settings.synced.me'), null, 'still to go up, once the server can take it');
  } finally {
    window.close();
  }
});

test('do not disturb that ran out with no page open is tidied by the next page, on any computer', async () => {
  const state = { muted: [], until: new Date(Date.now() - 60000).toISOString(), status: 'Do not disturb until 09:00', myStatus: 'Do not disturb until 09:00' };
  const { handler, posts } = settingsServer(state, teamGroups);
  const window = bootApp(handler, '', '', (w) => w.localStorage.setItem('prism.chat.settings.synced.me', '1'));
  try {
    await settle();
    assert.equal(window.PMChat.isQuiet(), false);
    assert.deepEqual(posts.map((p) => p[0]).sort(), ['/settings/do-not-disturb', '/status']);
    assert.equal(state.myStatus, null);
    assert.equal(state.until, null);
  } finally {
    window.close();
  }
});

// --- A read in another tab, with no window open here ------------------------------------------------

test('a read in another tab does not clear the count when something newer has arrived since', async () => {
  let unread = 2;
  let asked = 0;
  const contactNow = () => person('b', 'Bharat Singh', { unreadCount: unread, lastMessageUtc: '2026-12-27T07:00:00Z', lastMessageId: 9, lastMessageSenderUserId: 'b', lastMessagePreview: 'And one more' });
  const groupNow = () => ({ id: 7, title: 'TEC team', managerUserId: 'me', memberCount: 3, unreadCount: unread, lastMessageUtc: '2026-12-27T07:00:00Z', lastMessageId: 19, lastMessageSenderUserId: 'b', lastMessagePreview: 'Minutes' });
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) { asked += 1; return [contactNow()]; }
    if (url.endsWith('/groups')) { asked += 1; return [groupNow()]; }
    return recentHandler([], [])(url);
  }, '', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const badge = (key) => (app.recentList.querySelector(`[data-focus-key="${key}"] .pm-chat__unread`) || {}).textContent || '';
    assert.equal(badge('contact:b'), '2');

    // The other tab read up to message 8; message 9 came after it. One is still unread.
    asked = 0;
    unread = 1;
    app.onRead({ peerUserId: 'b', upToMessageId: 8 });
    assert.equal(badge('contact:b'), '2', 'not cleared on a guess');
    await tick(); await tick();
    assert.equal(asked, 1, 'the server is asked for the number');
    assert.equal(badge('contact:b'), '1');

    // Read up to the newest: nothing to ask, the count goes.
    asked = 0;
    app.onRead({ peerUserId: 'b', upToMessageId: 9 });
    assert.equal(badge('contact:b'), '');
    assert.equal(asked, 0);

    // The same for a group.
    app.onGroupRead({ groupId: 7, userId: 'me', upToMessageId: 18 });
    await tick(); await tick();
    assert.equal(asked, 1);
    assert.equal(badge('group:7'), '1');
    app.onGroupRead({ groupId: 7, userId: 'me', upToMessageId: 19 });
    assert.equal(badge('group:7'), '');
  } finally {
    window.close();
  }
});

// --- Cold review fixes: settings that failed to save, status under Recent, messages left sending ----

test('a mute or do not disturb whose save failed is kept, sent again by the next page, and not undone', async () => {
  const state = { muted: [], until: null, status: null };
  const { handler, posts } = settingsServer(state, teamGroups);
  let down = false;
  const flaky = async (url, init = {}) => ((init.method === 'POST' && down && /mute$|do-not-disturb$/.test(url))
    ? { status: 503, body: null }
    : handler(url, init));
  const synced = (w) => w.localStorage.setItem('prism.chat.settings.synced.me', '1');
  const first = bootApp(flaky, '', '', synced);
  let stored;
  try {
    await settle();
    down = true;
    first.PMChat.setMuted(7, true);
    await first.PMChat.setDnd(new first.Date(Date.now() + 3600000));
    await settle();
    assert.deepEqual(state.muted, [], 'the server did not take it');
    assert.equal(first.PMChat.isMuted(7), true);
    stored = ['muted', 'dnd', 'settings.pending'].map((k) => [`prism.chat.${k}.me`, first.localStorage.getItem(`prism.chat.${k}.me`)]);
    assert.ok(stored[2][1], 'noted as still to go up');
  } finally {
    first.close();
  }

  // The next page: the server is back. Its answer (nothing muted) does not undo the choice.
  down = false;
  posts.length = 0;
  const next = bootApp(flaky, '', '', (w) => { synced(w); stored.forEach(([k, v]) => v && w.localStorage.setItem(k, v)); });
  try {
    await settle(); await settle();
    assert.deepEqual(state.muted, [7]);
    assert.ok(state.until);
    assert.equal(next.PMChat.isMuted(7), true);
    assert.equal(next.PMChat.isQuiet(), true);
    assert.equal(next.localStorage.getItem('prism.chat.settings.pending.me'), null, 'nothing left waiting');
  } finally {
    next.close();
  }
});

test('with storage blocked, a choice made before the first settings answer still goes up from that page', async () => {
  const state = { muted: [], until: null, status: null };
  const { handler } = settingsServer(state, teamGroups);
  let release;
  let hold = true;
  const slow = async (url, init = {}) => {
    const answer = await handler(url, init);
    if (hold && url.endsWith('/settings') && (init.method || 'GET') === 'GET') {
      hold = false;
      await new Promise((resolve) => { release = resolve; });
    }
    return answer;
  };
  const window = bootApp(slow, '', '', (w) => {
    w.localStorage.setItem('prism.chat.settings.synced.me', '1');
    const blocked = () => { throw new Error('blocked'); };
    Object.defineProperty(w.Storage.prototype, 'setItem', { value: blocked });
    Object.defineProperty(w.Storage.prototype, 'removeItem', { value: blocked });
  });
  try {
    await settle();
    window.PMChat.setMuted(8, true);
    release();
    await settle(); await settle();
    assert.deepEqual(state.muted, [8]);
    assert.equal(window.PMChat.isMuted(8), true);
  } finally {
    window.close();
  }
});

test('mute, unmute, mute: the answer to the first does not tick off the last, which failed', async () => {
  const state = { muted: [], until: null, status: null };
  const { handler } = settingsServer(state, teamGroups);
  let calls = 0;
  const third = async (url, init = {}) => {
    if (init.method === 'POST' && /groups\/8\/mute$/.test(url)) {
      calls += 1;
      if (calls === 3) return { status: 503, body: null };
    }
    return handler(url, init);
  };
  const window = bootApp(third, '', '', (w) => w.localStorage.setItem('prism.chat.settings.synced.me', '1'));
  try {
    await settle();
    const app = window.PMChat;
    app.setMuted(8, true);
    app.setMuted(8, false);
    app.setMuted(8, true);
    await settle(); await settle();
    assert.equal(calls, 3);
    assert.deepEqual(state.muted, [], 'the account is on the second choice');
    const waiting = JSON.parse(window.localStorage.getItem('prism.chat.settings.pending.me'));
    assert.equal(waiting.mutes['8'].muted, true, 'the last choice still waits to go up');
    // The next settings load sends it.
    await app.loadSettings();
    await settle();
    assert.deepEqual(state.muted, [8]);
    assert.equal(app.isMuted(8), true);
    assert.equal(window.localStorage.getItem('prism.chat.settings.pending.me'), null);
  } finally {
    window.close();
  }
});

test('a status message stays in view under Recent, beside the latest message', async () => {
  const window = bootApp(recentHandler([
    person('b', 'Bharat Singh', { statusMessage: 'Do not disturb until 15:00', lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: 'Draft is ready' }),
  ]), '<section data-chat-page data-open-with="" data-open-at="" data-open-view=""></section>', '', (w) => w.localStorage.setItem('prism.chat.tips.me', 'done'));
  try {
    await tick(); await tick();
    const row = window.PMChat.recentList.querySelector('[data-focus-key="contact:b"]');
    assert.equal(row.querySelector('.pm-chat__contact-last').textContent, 'Draft is ready');
    assert.equal(row.querySelector('.pm-chat__contact-note').textContent, 'Do not disturb until 15:00');
    const pageRow = window.PMChat.page.list.querySelector('[data-focus-key="conv:b"]');
    assert.equal(pageRow.querySelector('.pm-chat__contact-note').textContent, 'Do not disturb until 15:00');
  } finally {
    window.close();
  }
});

test('a message left sending goes again at once without its window; one that fails marks its row', async () => {
  const sent = [];
  let refuse = false;
  const handler = async (url, init = {}) => {
    if (url.endsWith('/messages') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      sent.push(body);
      if (refuse) return { status: 500, body: null };
      return { id: 40 + sent.length, clientMessageId: body.clientMessageId, senderUserId: 'me', recipientUserId: body.recipientUserId, body: body.body, sentUtc: '2026-12-27T08:00:00Z' };
    }
    return recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z', lastMessageId: 5, lastMessageSenderUserId: 'b', lastMessagePreview: 'Earlier' })])(url);
  };
  const kept = (w) => {
    w.localStorage.setItem('prism.chat.tips.me', 'done');
    w.sessionStorage.setItem('prism.chat.kept.me', JSON.stringify({ b: { draft: '', unsent: [{ clientMessageId: 'c-left', body: 'Was on its way', sentUtc: '2026-12-27T07:59:00Z', failed: false }] } }));
  };
  const first = bootApp(handler, '', '', kept);
  try {
    await tick(); await tick(); await tick();
    assert.deepEqual(sent.map((m) => [m.recipientUserId, m.clientMessageId, m.body]), [['b', 'c-left', 'Was on its way']]);
    assert.equal(first.PMChat.windows.size, 0, 'no window was needed');
    assert.equal(first.sessionStorage.getItem('prism.chat.kept.me'), null, 'nothing left to keep');
  } finally {
    first.close();
  }

  refuse = true;
  sent.length = 0;
  const second = bootApp(handler, '', '', kept);
  try {
    await tick(); await tick(); await tick();
    assert.equal(sent.length, 1);
    const row = second.PMChat.recentList.querySelector('[data-focus-key="contact:b"]');
    assert.match(row.querySelector('.pm-chat__contact-failed').textContent, /Not sent/);
    assert.match(row.getAttribute('aria-label'), /a message was not sent/);
    // Opening it shows the message with its retry, as a failed send always did.
    const win = second.PMChat.openWindow('b', { focus: false });
    await tick();
    assert.equal(win.messages.filter((m) => m.failed).length, 1);
    assert.equal(sent.length, 1, 'not sent a second time by opening');
  } finally {
    second.close();
  }
});

test('when the session has ended, typed text is not left in the tab', async () => {
  let ended = false;
  const window = bootApp(async (url) => (ended && url.endsWith('/contacts') ? { status: 401, body: null } : recentHandler([person('b', 'Bharat Singh')])(url)));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('b', { focus: false });
    win.input.value = 'Half a sentence';
    app.saveKept();
    assert.ok(window.sessionStorage.getItem('prism.chat.kept.me'));
    ended = true;
    await app.refreshContacts();
    await tick();
    assert.equal(window.sessionStorage.getItem('prism.chat.kept.me'), null);
  } finally {
    window.close();
  }
});

// ----- Discuss this record (chat/discuss.js) -------------------------------------------

const discussPage = `
  <section data-chat-record>
    <span data-chat-user="peer" data-chat-role="Project officer" data-chat-name="Peer Person">PO Peer Person</span>
    <span data-chat-user="me" data-chat-role="Head of department" data-chat-name="Me">HoD Me</span>
    <span data-chat-user="gone" data-chat-name="Not in chat">Someone chat cannot reach</span>
    <button type="button" hidden id="discuss" data-chat-discuss data-chat-kind="project"
            data-chat-link="/Projects/Overview/12" data-chat-title="Simulator Upgrade">Discuss</button>
    <button type="button" hidden id="elsewhere" data-chat-discuss data-chat-kind="project"
            data-chat-link="//evil.example/Projects/Overview/12" data-chat-title="Elsewhere">Discuss</button>
  </section>
  <span data-chat-user="third" data-chat-name="Third Officer">Third Officer, outside the record</span>`;

test('Discuss on a record suggests its people and attaches the record to the message', async () => {
  const window = groupApp(null, discussPage);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const button = window.document.getElementById('discuss');
    assert.equal(button.hidden, false, 'shown once chat runs');
    assert.equal(window.document.getElementById('elsewhere').hidden, true, 'a link off this site is never offered');

    button.click();
    const menu = window.document.querySelector('.pm-chat-discuss');
    const rows = Array.from(menu.querySelectorAll('.pm-chat-discuss__item'));
    assert.match(rows[0].textContent, /Peer Person/);
    assert.match(rows[0].textContent, /Project officer/);
    assert.ok(!rows.some((row) => /Third Officer|Not in chat/.test(row.textContent)), 'only people named on the record, whom chat can reach');
    assert.match(rows[rows.length - 1].textContent, /Someone else/);
    assert.equal(button.getAttribute('aria-expanded'), 'true');

    rows[0].click();
    await tick();
    assert.equal(window.document.querySelector('.pm-chat-discuss'), null);
    const win = app.windows.get('peer');
    assert.equal(win.recordBar.hidden, false);
    assert.match(win.recordBar.textContent, /Project/);
    assert.match(win.recordBar.textContent, /Simulator Upgrade/);

    win.input.value = 'The PDR date needs a relook.';
    app.send(win);
    const sent = win.messages[win.messages.length - 1];
    assert.equal(sent.body, 'The PDR date needs a relook.\n/Projects/Overview/12', 'the path alone: no host, so any address the reader uses will do');
    assert.equal(win.record, null, 'the record goes with one message');
    assert.equal(win.recordBar.hidden, true);
    await wait(80); // the card request for the sent link
  } finally {
    window.close();
  }
});

test('an attached record can be taken off, and goes alone when nothing is typed', async () => {
  const window = groupApp(null, discussPage);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    const record = { link: '/ActionTasks/Details/4', title: 'Collect data', kind: 'task' };

    app.attachRecord(win, record);
    win.recordBar.querySelector('button').click();
    assert.equal(win.record, null);
    win.input.value = 'plain';
    app.send(win);
    assert.equal(win.messages[win.messages.length - 1].body, 'plain');

    app.attachRecord(win, record);
    app.send(win);
    assert.equal(win.messages[win.messages.length - 1].body, '/ActionTasks/Details/4');
    await wait(80); // the card request for the sent link
  } finally {
    window.close();
  }
});

test('Someone else: the next conversation opened from the chat list takes the record', async () => {
  const window = groupApp(null, discussPage);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.document.getElementById('discuss').click();
    window.document.querySelector('.pm-chat-discuss__other').click();
    await tick();
    assert.equal(app.buddyOpen, true);
    assert.match(app.recordHint.textContent, /Choose who to chat with about "Simulator Upgrade"/);

    // A chat opened some other way meanwhile (a pop-up, a person's button) does not take it.
    const elsewhere = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(elsewhere.record || null, null);
    assert.equal(app.recordForNext.link, '/Projects/Overview/12');

    const win = app.openWindow('third', { focus: true, pick: true });
    await tick(); await tick();
    assert.equal(win.record.link, '/Projects/Overview/12');
    assert.equal(app.recordForNext, null);
    assert.equal(app.recordHint.hidden, true);

    // Asked again, then the list is closed without choosing: nothing waits for a later chat.
    window.document.getElementById('discuss').click();
    window.document.querySelector('.pm-chat-discuss__other').click();
    await tick();
    app.toggleBuddy(false);
    assert.equal(app.recordForNext, null);
    const other = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(other.record || null, null);
  } finally {
    window.close();
  }
});

test('an attached record stays with its conversation across a page change', async () => {
  const storage = {};
  const prepare = (window) => {
    Object.keys(storage).forEach((key) => window.sessionStorage.setItem(key, storage[key]));
  };
  let window = bootApp(async (url) => (url.endsWith('/contacts') ? [contact] : { status: 204, body: null }), discussPage, '', prepare);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    app.attachRecord(win, { link: '/Projects/Overview/12', title: 'Simulator Upgrade', kind: 'project' });
    app.saveKept();
    storage['prism.chat.kept.me'] = window.sessionStorage.getItem('prism.chat.kept.me');
    assert.match(storage['prism.chat.kept.me'], /Simulator Upgrade/);
  } finally {
    window.close();
  }
  // A stored record is checked again on the way back in: only a path on this site is taken.
  const tampered = JSON.parse(storage['prism.chat.kept.me']);
  tampered.third = { draft: '', unsent: [], record: { link: 'https://evil.example/x', title: 'X', kind: 'project' } };
  storage['prism.chat.kept.me'] = JSON.stringify(tampered);
  window = bootApp(async (url) => (url.endsWith('/contacts') ? [contact] : { status: 204, body: null }), '', '', prepare);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(win.record.title, 'Simulator Upgrade');
    assert.equal(win.recordBar.hidden, false);
    assert.equal(app.kept.has('third'), false);
  } finally {
    window.close();
  }
});

test('a record line reads as its card for someone who may open it, and as a link for anyone else', async () => {
  const window = groupApp(async (url) => (url.includes('/previews?')
    ? [{ link: '/Projects/Overview/12', kind: 'project', title: 'Simulator Upgrade', subtitle: 'Project officer: Bob Bhatia', imageUrl: null }]
    : undefined));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage(directMessage(91, 'peer', 'The PDR date needs a relook.\nhttps://prism.local/Projects/Overview/12'));
    app.onMessage(directMessage(92, 'peer', 'And this one.\nhttps://prism.local/Projects/Overview/99'));
    app.onMessage(directMessage(93, 'peer', 'See https://prism.local/Projects/Overview/12 before the meeting'));
    await wait(80); await tick();
    const bodies = Array.from(win.log.querySelectorAll('.pm-chat__bubble')).map((b) => b.textContent);
    const first = bodies.find((text) => text.includes('PDR date'));
    assert.ok(!first.includes('https://') && !first.includes('Simulator Upgrade'), 'the card says it: no address, no repeated name');
    assert.ok(bodies.find((text) => text.includes('And this one.')).includes('https://prism.local/Projects/Overview/99'), 'no card, so the link stays');
    assert.ok(bodies.find((text) => text.includes('before the meeting')).includes('Simulator Upgrade'), 'a link inside a sentence still reads as the record name');
    assert.equal(win.log.querySelectorAll('.pm-chat__card').length, 2);
  } finally {
    window.close();
  }
});

test('a list preview leaves out the PRISM address an attached record adds', () => {
  const { PMChatParts } = load();
  const words = (text) => PMChatParts.previewWords(text, 'https://prism.local');
  assert.equal(words('The PDR date needs a relook. https://prism.local/Projects/Overview/12'), 'The PDR date needs a relook.');
  assert.equal(words('The PDR date needs a relook before the conference. https://prism.local/Projec…'), 'The PDR date needs a relook before the conference.');
  assert.equal(words('A long sentence that runs right up to the limit of the preview https://pri…'), 'A long sentence that runs right up to the limit of the preview');
  assert.equal(words('https://prism.local/Projects/Overview/12'), 'https://prism.local/Projects/Overview/12', 'only a link: it stays');
  assert.equal(words('See https://example.org/page'), 'See https://example.org/page', 'another site: it stays');
  assert.equal(words('https://prism.local/Projects/Overview/12 please see'), 'https://prism.local/Projects/Overview/12 please see');
  assert.equal(words(null), '');
});

// ----- The pop-up on the computer (chat/notify.js) --------------------------------------

/** A browser with notifications: records what is shown and answers the permission question. */
function withNotifications(permission, answer) {
  return (window) => {
    const shown = [];
    class Notification {
      constructor(title, options) {
        Object.assign(this, { title, ...options, closed: false });
        shown.push(this);
      }
      close() { this.closed = true; if (this.onclose) this.onclose(); }
      static requestPermission() {
        Notification.asked += 1;
        Notification.permission = answer || Notification.permission;
        return Promise.resolve(Notification.permission);
      }
    }
    Notification.permission = permission;
    Notification.asked = 0;
    window.Notification = Notification;
    window.shown = shown;
    window.inFront = false; // tests say whether PRISM is the window in front
    window.document.hasFocus = () => window.inFront;
  };
}

const popupApp = (prepare, extra) => bootApp(async (url, init) => {
  if (extra) {
    const answer = await extra(url, init);
    if (answer !== undefined) return answer;
  }
  if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }];
  if (url.endsWith('/groups')) return [{ ...desk }];
  return { status: 204, body: null };
}, '', '', prepare);

test('without browser notifications there is no pop-up switch and no offer', async () => {
  const window = groupApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.popupToggle, undefined);
    assert.equal(window.document.querySelector('.pm-chat__offer'), null);
    app.onMessage(directMessage(70, 'peer', 'hello'));
    await wait(300);
  } finally {
    window.close();
  }
});

test('the pop-up is offered once; Turn on asks the browser and shows a sample', async () => {
  const window = popupApp(withNotifications('default', 'granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const offer = window.document.querySelector('.pm-chat__offer');
    assert.equal(offer.hidden, false);
    assert.equal(app.popupToggle.getAttribute('aria-checked'), 'false');

    offer.querySelector('.btn-primary').click();
    await settle();
    assert.equal(window.Notification.asked, 1);
    assert.equal(window.localStorage.getItem('prism.chat.popup.me'), 'on');
    assert.equal(offer.hidden, true);
    assert.equal(app.popupToggle.getAttribute('aria-checked'), 'true');
    assert.equal(window.shown.length, 1);
    assert.equal(window.shown[0].title, 'PRISM chat');

    // Off and on again from the header: the browser is not asked a second time.
    app.popupToggle.click();
    await settle();
    assert.equal(window.localStorage.getItem('prism.chat.popup.me'), 'off');
    assert.equal(window.shown[0].closed, true);
    app.popupToggle.click();
    await settle();
    assert.equal(window.Notification.asked, 1);
    assert.equal(app.popupOn(), true);
  } finally {
    window.close();
  }
});

test('Not now is remembered without asking the browser; a browser that blocks is explained', async () => {
  let window = popupApp(withNotifications('default', 'granted'));
  try {
    await tick(); await tick();
    const offer = window.document.querySelector('.pm-chat__offer');
    offer.querySelector('.btn-outline-secondary').click();
    assert.equal(window.Notification.asked, 0);
    assert.equal(window.localStorage.getItem('prism.chat.popup.me'), 'off');
    assert.equal(offer.hidden, true);
  } finally {
    window.close();
  }
  window = popupApp(withNotifications('default', 'denied'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.document.querySelector('.pm-chat__offer .btn-primary').click();
    await settle();
    assert.equal(app.popupOn(), false);
    assert.equal(window.document.querySelector('.pm-chat__offer').hidden, true);
    assert.equal(app.popupNote.hidden, false);
    assert.match(app.popupNote.textContent, /set to block pop-ups from PRISM/);
    assert.equal(window.shown.length, 0);
  } finally {
    window.close();
  }
});

test('a message in the background pops up with the name only, once per conversation', async () => {
  const window = popupApp(withNotifications('granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.localStorage.setItem('prism.chat.popup.me', 'on');
    app.renderPopup();

    app.onMessage(directMessage(71, 'peer', 'The secret words'));
    await wait(320);
    assert.equal(window.shown.length, 1);
    const first = window.shown[0];
    assert.equal(first.title, 'Peer Person');
    assert.equal(first.body, 'New message');
    assert.equal(first.silent, true);
    assert.ok(!JSON.stringify([first.title, first.body, first.tag]).includes('secret'), 'never the words');

    app.onMessage(directMessage(72, 'peer', 'More'));
    await wait(320);
    assert.equal(window.shown.length, 2);
    assert.equal(window.shown[1].tag, first.tag, 'the same tag replaces the earlier pop-up');

    // The same push again (another tab had it first, or a retried send): nothing more.
    app.onMessage(directMessage(72, 'peer', 'More'));
    await wait(320);
    assert.equal(window.shown.length, 2);

    // Clicking it opens the conversation; coming back to PRISM clears what is left.
    app.closeWindow('peer');
    window.shown[1].onclick();
    assert.ok(app.windows.has('peer'));
    assert.equal(window.shown[1].closed, true);
  } finally {
    window.close();
  }
});

test('no pop-up while PRISM is in front, and that tab answers for the others', async () => {
  const window = popupApp(withNotifications('granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.localStorage.setItem('prism.chat.popup.me', 'on');
    window.inFront = true;
    app.onMessage(directMessage(73, 'peer', 'hello'));
    await wait(320);
    assert.equal(window.shown.length, 0);
    assert.deepEqual(JSON.parse(window.localStorage.getItem('prism.chat.popped.me')), [73]);

    // A background tab receiving the same message finds it answered for.
    window.inFront = false;
    app.closeWindow('peer');
    app.onMessage(directMessage(73, 'peer', 'hello'));
    await wait(320);
    assert.equal(window.shown.length, 0);
  } finally {
    window.close();
  }
});

test('messages pushed out of order each get their pop-up', async () => {
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }, { ...contact, userId: 'third', displayName: 'Third Officer', initials: 'TO', unreadCount: 0 }];
    return { status: 204, body: null };
  }, '', '', withNotifications('granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.localStorage.setItem('prism.chat.popup.me', 'on');
    // Two people send at the same moment; the higher id is pushed first.
    app.onMessage(directMessage(102, 'peer', 'from one'));
    app.onMessage({ ...directMessage(101, 'third', 'from the other'), senderUserId: 'third' });
    await wait(320);
    assert.deepEqual(window.shown.map((n) => n.title).sort(), ['Peer Person', 'Third Officer']);
  } finally {
    window.close();
  }
});

test('the cursor left in a conversation does not hold the pop-up back; coming back in time does', async () => {
  const window = popupApp(withNotifications('granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.localStorage.setItem('prism.chat.popup.me', 'on');
    // The conversation is open with the cursor in its box, and the person is in another program.
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    assert.equal(window.document.activeElement, win.input);
    app.onMessage(directMessage(80, 'peer', 'are you there'));
    await wait(320);
    assert.equal(window.shown.length, 1);

    // Back in PRISM before the short wait is over: no pop-up, and the message is answered for.
    app.onMessage(directMessage(81, 'peer', 'and now'));
    window.inFront = true;
    await wait(320);
    assert.equal(window.shown.length, 1);
    assert.ok(JSON.parse(window.localStorage.getItem('prism.chat.popped.me')).includes(81));
  } finally {
    window.close();
  }
});

test('do not disturb and a muted group stay quiet; a mention in a muted group pops up', async () => {
  const window = popupApp(withNotifications('granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.localStorage.setItem('prism.chat.popup.me', 'on');

    app.muted.add(5);
    app.onMessage(groupMessage(74, 'peer', 'for all'));
    await wait(320);
    assert.equal(window.shown.length, 0);

    app.onMessage(groupMessage(75, 'peer', '@Me please', { mentionedUserIds: ['me'] }));
    await wait(320);
    assert.equal(window.shown.length, 1);
    assert.equal(window.shown[0].title, 'Peer Person in TEC desk');
    assert.equal(window.shown[0].body, 'Mentioned you');

    app.dnd = { until: Date.now() + 60000 };
    app.onMessage(directMessage(76, 'peer', 'quiet please'));
    app.onMessage(groupMessage(77, 'peer', '@Me again', { mentionedUserIds: ['me'] }));
    await wait(320);
    assert.equal(window.shown.length, 1);

    // The switch off: nothing, though the browser would allow it.
    app.dnd = null;
    window.localStorage.setItem('prism.chat.popup.me', 'off');
    app.onMessage(directMessage(78, 'peer', 'again'));
    await wait(320);
    assert.equal(window.shown.length, 1);
  } finally {
    window.close();
  }
});

test('chat runs when a page from the previous build lists none of the newer scripts', async () => {
  // The older page names the scripts it knew; the browser can still be given the newer files.
  bootApp.script = chatScripts
    .filter((file) => !/discuss|notify|catchup/.test(file))
    .map((file) => fs.readFileSync(path.join(__dirname, file), 'utf8')).join(';\n');
  let window;
  try {
    window = bootApp(async (url) => (url.endsWith('/contacts') ? [contact] : { status: 204, body: null }), discussPage, '', withNotifications('granted'));
    await tick(); await tick();
    const app = window.PMChat;
    assert.equal(window.document.getElementById('discuss').hidden, true, 'no Discuss without its script');
    const win = app.openWindow('peer', { focus: true });
    await tick(); await tick();
    win.input.value = 'still works';
    app.send(win);
    assert.equal(win.messages[win.messages.length - 1].body, 'still works');
    app.onMessage(directMessage(79, 'peer', 'and receives'));
    await wait(320);
    assert.equal(window.shown.length, 0);
    app.toggleBuddy(false);
    app.shutdown();
  } finally {
    delete bootApp.script;
    if (window) window.close();
  }
});

test('a record line is hidden only when this message shows its card', async () => {
  const cardFor = (id) => ({ link: `/Projects/Overview/${id}`, kind: 'project', title: `Project ${id}`, subtitle: null, imageUrl: null });
  const window = groupApp(async (url) => (url.includes('/previews?') ? [1, 2, 3, 4].map(cardFor) : undefined));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    // The fourth record is known from another message, but a message draws three cards only.
    app.onMessage(directMessage(94, 'peer', 'https://prism.local/Projects/Overview/4'));
    app.onMessage(directMessage(95, 'peer', ['Four of them', 1, 2, 3, 4].map((x) => (typeof x === 'number' ? `https://prism.local/Projects/Overview/${x}` : x)).join('\n')));
    await wait(80); await tick();
    const item = Array.from(win.log.querySelectorAll('.pm-chat__bubble')).find((b) => b.textContent.includes('Four of them')).closest('li');
    assert.equal(item.querySelectorAll('.pm-chat__card').length, 3);
    const bubble = item.querySelector('.pm-chat__bubble');
    assert.ok(!bubble.textContent.includes('Overview/1'), 'said by its card');
    assert.equal(bubble.querySelectorAll('a').length, 1, 'the fourth record keeps its line');
    assert.match(bubble.querySelector('a').href, /Overview\/4$/);
  } finally {
    window.close();
  }
});

// ----- Catch up (chat/catchup.js) --------------------------------------------------------

function catchUpApp(answer, people) {
  const posts = [];
  const list = people || [
    { ...contact, unreadCount: 2, lastMessageUtc: '2026-12-25T09:35:00Z', lastMessagePreview: 'Sir, can the PDR move to 12 Jan?', lastMessageId: 40, lastMessageSenderUserId: 'peer' },
    { ...contact, userId: 'third', displayName: 'Third Officer', initials: 'TO', unreadCount: 1, lastMessageUtc: '2026-12-25T06:45:00Z', lastMessagePreview: 'Please see the draft brief', lastMessageId: 38, lastMessageSenderUserId: 'third' },
    { ...contact, userId: 'quiet', displayName: 'Quiet Officer', initials: 'QO', unreadCount: 0, lastMessageUtc: null },
  ];
  const window = bootApp(async (url, init) => {
    if (init && init.method === 'POST') {
      posts.push([url, JSON.parse(init.body || 'null')]);
      return { status: 204, body: null };
    }
    if (url.endsWith('/catch-up')) return typeof answer === 'function' ? answer() : answer;
    if (url.endsWith('/contacts')) return list.map((c) => ({ ...c }));
    if (url.endsWith('/groups')) return [{ ...desk, unreadCount: 6, lastMessagePreview: 'Minutes attached for comments', lastMessageId: 44, lastMessageSenderUserId: 'peer', lastMessageUtc: '2026-12-27T13:10:00Z' }];
    if (url.includes('/groups/5/messages')) return { groupId: 5, messages: [groupMessage(41, 'peer', '@Me please confirm', { mentionedUserIds: ['me'] })], hasMore: false, hasNewer: false, members: deskMembers.map((m) => ({ ...m })) };
    return { status: 204, body: null };
  });
  window.posts = posts;
  return window;
}

const waited = {
  mentions: [
    { messageId: 41, peerUserId: '', groupId: 5, senderUserId: 'peer', body: '@Me please confirm the board composition by Monday.', sentUtc: '2026-12-25T03:42:00Z' },
    { messageId: 30, peerUserId: '', groupId: 99, senderUserId: 'peer', body: 'in a group this page does not hold', sentUtc: '2026-12-25T03:00:00Z' },
  ],
  questions: [
    { messageId: 40, peerUserId: 'peer', groupId: null, senderUserId: 'peer', body: 'Sir, can the PDR move to 12 Jan?', sentUtc: '2026-12-25T09:35:00Z' },
    { messageId: 12, peerUserId: 'stranger', groupId: null, senderUserId: 'stranger', body: 'Who is this?', sentUtc: '2026-12-25T09:00:00Z' },
  ],
};

test('the chat list offers Catch up only when a lot has waited', async () => {
  const one = catchUpApp(waited, [{ ...contact, unreadCount: 2, lastMessageId: 40 }]);
  try {
    await settle();
    one.PMChat.groups.forEach((g) => { g.unreadCount = 0; });
    one.PMChat.renderContacts();
    assert.equal(one.PMChat.catchUpEntry.hidden, true, 'two unread in one chat: the list itself is enough');
  } finally {
    one.close();
  }
  const many = catchUpApp(waited);
  try {
    await settle();
    const entry = many.PMChat.catchUpEntry;
    assert.equal(entry.hidden, false);
    assert.match(entry.textContent, /Catch up/);
    assert.match(entry.textContent, /9 unread in 3 chats/);
    // Searching the list is another job: the card steps aside.
    many.PMChat.search.value = 'peer';
    many.PMChat.renderContacts();
    assert.equal(entry.hidden, true);
  } finally {
    many.close();
  }
});

test('Catch up lists mentions, then questions, then unread chats, and opens each', async () => {
  const window = catchUpApp(waited);
  try {
    await settle();
    const app = window.PMChat;
    const opener = app.catchUpEntry.querySelector('button');
    opener.click();
    await settle();
    const panel = window.document.querySelector('.pm-chat-catchup__panel');
    assert.equal(panel.getAttribute('role'), 'dialog');
    assert.match(panel.querySelector('.pm-chat-catchup__sub').textContent, /9 unread in 3 chats/);
    const headings = Array.from(panel.querySelectorAll('.pm-chat-catchup__heading')).map((h) => h.textContent);
    assert.deepEqual(headings, ['Mentions of you1', 'Waiting for your answer1', 'Unread chats3']);
    assert.match(panel.querySelector('.pm-chat-catchup__note').textContent, /A guess/);
    const text = panel.textContent;
    assert.ok(!text.includes('does not hold') && !text.includes('Who is this?'), 'nothing this page cannot name or open');
    const rows = Array.from(panel.querySelectorAll('.pm-chat-catchup__item'));
    assert.match(rows[0].textContent, /TEC desk.*Peer Person.*please confirm the board composition/);
    assert.match(rows[1].textContent, /Peer Person.*can the PDR move/);
    assert.match(rows[2].textContent, /TEC desk.*6 unread.*Minutes attached/);

    // A mention opens its group at that message.
    const asked = [];
    const request = app.request.bind(app);
    app.request = (method, path, body) => { asked.push(path); return request(method, path, body); };
    rows[0].querySelector('button').click();
    await settle();
    assert.equal(window.document.querySelector('.pm-chat-catchup'), null);
    assert.ok(app.windows.has('g:5'));
    assert.ok(asked.some((path) => /groups\/5\/messages\?.*before=42/.test(path)), `asked: ${asked.join(', ')}`); // the page that ends at message 41

    // A question opens the conversation for the reply.
    app.openCatchUp(opener);
    await settle();
    Array.from(window.document.querySelectorAll('.pm-chat-catchup__item')).find((r) => /can the PDR move/.test(r.textContent) && /Reply/.test(r.textContent)).querySelector('button').click();
    await settle();
    assert.ok(app.windows.has('peer'));

    // Esc closes and gives the keyboard back to where it was.
    app.toggleBuddy(true);
    app.openCatchUp(opener);
    await settle();
    window.document.querySelector('.pm-chat-catchup__panel').dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(window.document.querySelector('.pm-chat-catchup'), null);
    assert.equal(window.document.activeElement, opener);
  } finally {
    window.close();
  }
});

test('Catch up still shows the unread chats when the server has no answer for it', async () => {
  const window = catchUpApp(() => ({ status: 404, body: null }));
  try {
    await settle();
    window.PMChat.openCatchUp(null);
    await settle();
    const panel = window.document.querySelector('.pm-chat-catchup__panel');
    assert.deepEqual(Array.from(panel.querySelectorAll('.pm-chat-catchup__heading')).map((h) => h.textContent), ['Unread chats3']);
    assert.ok(!panel.textContent.includes('Looking for'));
    assert.match(panel.textContent, /Could not check for mentions and questions/);
  } finally {
    window.close();
  }
});

test('Mark everything as read asks for a second click, then clears every unread chat', async () => {
  const window = catchUpApp(waited);
  try {
    await settle();
    const app = window.PMChat;
    app.openCatchUp(null);
    await settle();
    const button = () => Array.from(window.document.querySelectorAll('.pm-chat-catchup__foot button')).pop();
    button().click();
    assert.equal(window.posts.length, 0, 'the first click only arms it');
    assert.match(button().textContent, /Click again/);
    button().click();
    await settle();
    const reads = window.posts.filter(([url]) => url.endsWith('/read')).map(([url, body]) => `${url.replace('/api/chat', '')} ${body.upToMessageId}`).sort();
    assert.deepEqual(reads, ['/groups/5/read 44', '/with/peer/read 40', '/with/third/read 38']);
    const panel = window.document.querySelector('.pm-chat-catchup__panel');
    assert.match(panel.querySelector('.pm-chat-catchup__sub').textContent, /Nothing unread/);
    assert.deepEqual(Array.from(panel.querySelectorAll('.pm-chat-catchup__heading')).map((h) => h.textContent), ['Waiting for your answer1'],
      'a question still waits for its answer');
    assert.equal(button().disabled, true);
  } finally {
    window.close();
  }
});

test('a message that arrives while everything is being marked read stays unread', async () => {
  let release;
  const held = new Promise((resolve) => { release = resolve; });
  const people = [{ ...contact, unreadCount: 12, lastMessageUtc: '2026-12-25T09:35:00Z', lastMessagePreview: 'hello', lastMessageId: 40, lastMessageSenderUserId: 'peer' }];
  const sent = [];
  const window = bootApp(async (url, init) => {
    if (init && init.method === 'POST' && url.endsWith('/read')) {
      sent.push(JSON.parse(init.body).upToMessageId);
      await held;
      return { status: 204, body: null };
    }
    if (url.endsWith('/contacts')) return people.map((c) => ({ ...c, unreadCount: sent.length ? 1 : c.unreadCount }));
    if (url.includes('/with/peer/messages')) return pageOf([39, 40], false);
    return { status: 204, body: null };
  });
  try {
    await settle();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    win.minimized = true; // open, but not being read
    await settle();
    app.openCatchUp(null);
    await settle();
    const button = () => Array.from(window.document.querySelectorAll('.pm-chat-catchup__foot button')).pop();
    button().click();
    button().click();
    await tick();
    app.onMessage(directMessage(41, 'peer', 'one more'));
    release();
    await settle(); await settle();
    assert.deepEqual(sent.filter((id) => id === 40).length, 1, 'asked to mark up to the message known then');
    assert.equal(win.lastReadId, 40, 'not past what the server was asked to mark');
    assert.ok(app.contacts.get('peer').unreadCount >= 1, 'the newcomer still counts as unread');
  } finally {
    window.close();
  }
});

test('an unread chat opened from Catch up goes to the latest, also after a mention was opened', async () => {
  const window = catchUpApp(waited);
  try {
    await settle();
    const app = window.PMChat;
    app.openCatchUp(null);
    await settle();
    window.document.querySelector('.pm-chat-catchup__item button').click(); // the mention, at its message
    await settle();
    const win = app.windows.get('g:5');
    win.hasNewer = true; // the slice around the mention ends short of the latest
    app.groups.get(5).unreadCount = 3; // what came after the mention is still unread
    let jumped = 0;
    const jump = app.jumpToLatest.bind(app);
    app.jumpToLatest = (w) => { jumped += 1; return jump(w); };

    app.openCatchUp(null);
    await settle();
    Array.from(window.document.querySelectorAll('.pm-chat-catchup__item'))
      .find((row) => /TEC desk/.test(row.textContent) && /unread/.test(row.textContent)).querySelector('button').click();
    await settle();
    assert.equal(jumped, 1);
    assert.equal(win.hasNewer, false);
  } finally {
    window.close();
  }
});

test('Discuss suggests a person the page marks without showing, such as the MCO on a project', async () => {
  const page = `<section data-chat-record>
    <span data-chat-user="peer" data-chat-role="Project officer">PO Peer Person</span>
    <data hidden value="third" data-chat-user="third" data-chat-role="MCO"></data>
    <button type="button" id="discuss" hidden data-chat-discuss data-chat-kind="project" data-chat-link="/Projects/Overview/7" data-chat-title="Simulator Upgrade">Discuss</button>
  </section>`;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) return [{ ...contact, unreadCount: 0 }, { ...contact, userId: 'third', displayName: 'Third Officer', initials: 'TO', unreadCount: 0 }];
    return { status: 204, body: null };
  }, page);
  try {
    await tick(); await tick();
    window.document.getElementById('discuss').click();
    const rows = Array.from(window.document.querySelectorAll('.pm-chat-discuss__item')).map((row) => row.textContent);
    assert.match(rows[0], /Peer Person.*Project officer/);
    assert.match(rows[1], /Third Officer.*MCO/);
  } finally {
    window.close();
  }
});

test('Catch up never says all caught up when it could not ask about mentions and questions', async () => {
  const window = catchUpApp(() => ({ status: 429, body: null }), [{ ...contact, unreadCount: 0, lastMessageUtc: null }]);
  try {
    await settle();
    const app = window.PMChat;
    app.groups.forEach((g) => { g.unreadCount = 0; });
    app.openCatchUp(null);
    await settle();
    const text = window.document.querySelector('.pm-chat-catchup__panel').textContent;
    assert.match(text, /Could not check for mentions and questions/);
    assert.ok(!/all caught up/.test(text));
  } finally {
    window.close();
  }
});

test('Mark everything as read leaves a chat that turned up after the list was drawn', async () => {
  const window = catchUpApp(waited);
  try {
    await settle();
    const app = window.PMChat;
    app.openCatchUp(null);
    await settle();
    const button = () => Array.from(window.document.querySelectorAll('.pm-chat-catchup__foot button')).pop();
    button().click(); // armed: the list is as drawn now
    app.contacts.get('quiet').unreadCount = 1; // then someone else writes
    app.contacts.get('quiet').lastMessageId = 50;
    app.contacts.get('peer').lastMessageId = 45; // and one more in a listed chat
    button().click();
    await settle();
    const urls = window.posts.filter(([url]) => url.endsWith('/read')).map(([url, body]) => [url.split('/api/chat')[1], body.upToMessageId]);
    assert.ok(!urls.some(([url]) => url.includes('quiet')), 'not listed, so not marked');
    assert.deepEqual(urls.find(([url]) => url.includes('/with/peer/')), ['/with/peer/read', 40], 'up to the message that was shown');
  } finally {
    window.close();
  }
});

test('when chat stops on a page, Chat about this goes with it; a hidden mark gets no person button', async () => {
  const page = `<section data-chat-record>
    <span data-chat-user="peer" data-chat-role="Project officer">PO Peer Person</span>
    <data hidden value="third" data-chat-user="third" data-chat-role="MCO"></data>
    <button type="button" id="discuss" hidden data-chat-discuss data-chat-kind="project" data-chat-link="/Projects/Overview/7" data-chat-title="Simulator Upgrade">Chat about this</button>
  </section>`;
  const window = groupApp(null, page);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const button = window.document.getElementById('discuss');
    assert.equal(button.getAttribute('aria-haspopup'), 'dialog');
    assert.equal(window.document.querySelector('data .pm-chat-person'), null);
    assert.ok(window.document.querySelector('span[data-chat-user] .pm-chat-person'));

    button.click();
    assert.ok(window.document.querySelector('.pm-chat-discuss'));
    app.shutdown();
    assert.equal(window.document.querySelector('.pm-chat-discuss'), null);
    assert.equal(button.hidden, true);
    app.openDiscussMenu(button, { link: '/Projects/Overview/7', title: 'Simulator Upgrade', kind: 'project' });
    assert.equal(window.document.querySelector('.pm-chat-discuss'), null);
  } finally {
    window.close();
  }
});

test('the Chat with menu keeps the keyboard inside and leaves out people who can no longer be written to', async () => {
  const page = `<section data-chat-record>
    <span data-chat-user="peer" data-chat-role="Project officer">PO Peer Person</span>
    <button type="button" id="discuss" hidden data-chat-discuss data-chat-kind="project" data-chat-link="/Projects/Overview/7" data-chat-title="Simulator Upgrade">Chat about this</button>
  </section>`;
  const window = bootApp(async (url) => {
    if (url.endsWith('/contacts')) {
      return [
        { ...contact, unreadCount: 0 },
        { ...contact, userId: 'third', displayName: 'Third Officer', initials: 'TO', unreadCount: 0, lastMessageUtc: '2026-12-26T09:00:00Z', lastMessageId: 9 },
        { ...contact, userId: 'gone', displayName: 'Gone Officer', initials: 'GO', unreadCount: 0, isActive: false, lastMessageUtc: '2026-12-27T09:00:00Z', lastMessageId: 12 },
      ];
    }
    return { status: 204, body: null };
  }, page);
  try {
    await tick(); await tick();
    const document = window.document;
    document.getElementById('discuss').click();
    const menu = document.querySelector('.pm-chat-discuss');
    const rows = Array.from(menu.querySelectorAll('button'));
    assert.ok(rows.some((row) => /Third Officer/.test(row.textContent)));
    assert.ok(!rows.some((row) => /Gone Officer/.test(row.textContent)), 'an inactive account is not offered');

    const press = (key, shiftKey) => menu.dispatchEvent(new window.KeyboardEvent('keydown', { key, shiftKey: !!shiftKey, bubbles: true, cancelable: true }));
    assert.equal(document.activeElement, rows[0]);
    press('ArrowDown');
    assert.equal(document.activeElement, rows[1]);
    press('Tab', true); press('Tab', true);
    assert.equal(document.activeElement, rows[rows.length - 1], 'Shift+Tab from the first row goes to the last, not out to the page');
    press('Tab');
    assert.equal(document.activeElement, rows[0], 'Tab from the last row comes round');
    press('Escape');
    assert.equal(document.querySelector('.pm-chat-discuss'), null);
    assert.equal(document.activeElement, document.getElementById('discuss'));
  } finally {
    window.close();
  }
});

test('a group made from the chat list takes the record waiting for Someone else', async () => {
  const window = groupApp(null, discussPage);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    window.document.getElementById('discuss').click();
    window.document.querySelector('.pm-chat-discuss__other').click();
    await tick();
    assert.ok(app.recordForNext);
    const source = require('node:fs').readFileSync(require('node:path').join(__dirname, 'chat', 'dock.js'), 'utf8');
    assert.match(source, /this\.onGroupChanged\(group\);[\s\S]{0,200}this\.openWindow\(groupKey\(group\.id\), \{ focus: true, pick: true \}\)/);
    const win = app.openWindow('g:5', { focus: true, pick: true });
    await tick(); await tick();
    assert.equal(win.record.link, '/Projects/Overview/12');
    assert.equal(app.recordHint.hidden, true);
  } finally {
    window.close();
  }
});

test('a record sent as a path reads as a link and a card on whichever address the reader uses', async () => {
  const { PMChatParts } = load();
  const origin = 'https://prism.local';
  const links = (text) => Array.from(PMChatParts.linkParts(text, origin)).filter((p) => p.url).map((p) => p.url.href);
  assert.deepEqual(links('Please see.\n/Projects/Overview/12'), ['https://prism.local/Projects/Overview/12']);
  assert.deepEqual(links('  /ActionTasks/Details/4?tab=notes  \r'), ['https://prism.local/ActionTasks/Details/4?tab=notes']);
  assert.deepEqual(links('/prism/DocumentRepository/Documents/Reader/0f8fad5b-d9cb-469f-a165-70867728950e'), ['https://prism.local/prism/DocumentRepository/Documents/Reader/0f8fad5b-d9cb-469f-a165-70867728950e'], 'the site may sit under a folder');
  assert.deepEqual(links('/Projects/Overview/12#stage'), ['https://prism.local/Projects/Overview/12#stage'], 'a place inside the record');
  assert.equal(PMChatParts.linkParts('a\n/Projects/Overview/12\nb', origin).map((p) => p.text).join(''), 'a\n/Projects/Overview/12\nb', 'nothing of the text is lost');
  // Only a whole line, and only a path on this site.
  assert.deepEqual(links('see /Projects/Overview/12 please'), []);
  assert.deepEqual(links('/shrug'), []);
  assert.deepEqual(links('//evil.example/Projects/Overview/12'), []);
  // Only record pages: what someone types about files and folders stays as they typed it.
  for (const typed of ['/etc/hosts', '/usr/local/bin', '/home/hari/report.docx', '/shared/reports/2026', '/Projects/Overview', '/Projects/Overview/abc']) {
    assert.deepEqual(links(typed), [], typed);
  }
  // Nor a path that would open somewhere other than it reads.
  assert.deepEqual(links('/Projects/Overview/12/../../Identity/Account/Logout'), []);
  assert.deepEqual(links('/Projects/Overview/12/%2e%2e/%2e%2e/Identity/Account/Logout'), []);
  assert.deepEqual(links('/x\\..\\Projects/Overview/12'), []);
  assert.equal(PMChatParts.linkParts('/Projects/Overview/12').filter((p) => p.url).length, 0, 'without an address to resolve against, it is text');
  assert.deepEqual(Array.from(PMChatParts.previewLinks('Words\n/Projects/Overview/12\nhttps://prism.local/ActionTasks/Details/3', origin)), ['/Projects/Overview/12', '/ActionTasks/Details/3']);
  assert.equal(PMChatParts.previewWords('The PDR date needs a relook. /Projects/Overview/12', origin), 'The PDR date needs a relook.');
  assert.equal(PMChatParts.previewWords('The PDR date needs a relook. /Projects/Over…', origin), 'The PDR date needs a relook.');
  assert.equal(PMChatParts.previewWords('/Projects/Overview/12', origin), '/Projects/Overview/12', 'only the record: it stays');
  assert.equal(PMChatParts.previewWords('save it to /shared/reports/2026', origin), 'save it to /shared/reports/2026', 'a path someone typed is part of what they said');
  assert.equal(PMChatParts.previewWords('save it to /shared/rep…', origin), 'save it to /shared/rep…');
  assert.equal(PMChatParts.previewWords('See this. /prism/ActionTasks/Det…', origin), 'See this.');
  // A quote or an announcement says the words; Copy carries a usable address.
  assert.equal(PMChatParts.wordsOnly('Please see.\n/Projects/Overview/12'), 'Please see.');
  assert.equal(PMChatParts.wordsOnly('/Projects/Overview/12'), '/Projects/Overview/12');
  assert.equal(PMChatParts.wordsOnly('put it in /shared/reports'), 'put it in /shared/reports');
  assert.equal(PMChatParts.withAddress('Please see.\n/Projects/Overview/12', origin), 'Please see.\nhttps://prism.local/Projects/Overview/12');
  assert.equal(PMChatParts.withAddress('see /etc/hosts\n/etc/hosts', origin), 'see /etc/hosts\n/etc/hosts');

  const window = groupApp(async (url) => (url.includes('/previews?')
    ? [{ link: '/Projects/Overview/12', kind: 'project', title: 'Simulator Upgrade', subtitle: 'Project officer: Bob Bhatia', imageUrl: null }]
    : undefined));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('peer', { focus: false });
    await tick(); await tick();
    app.onMessage(directMessage(91, 'peer', 'The PDR date needs a relook.\n/Projects/Overview/12'));
    app.onMessage(directMessage(92, 'peer', 'No card for this one.\n/Projects/Overview/99'));
    await wait(80); await tick();
    const bubbles = Array.from(win.log.querySelectorAll('.pm-chat__bubble'));
    const first = bubbles.find((b) => b.textContent.includes('PDR date'));
    assert.ok(!first.textContent.includes('/Projects/'), 'the card says it');
    assert.equal(win.log.querySelectorAll('.pm-chat__card').length, 1);
    const plain = bubbles.find((b) => b.textContent.includes('No card')).querySelector('a.pm-chat__link');
    assert.equal(plain.href, 'https://prism.local/Projects/Overview/99', 'no card: a link on this address all the same');
  } finally {
    window.close();
  }
});

test('the pop-up switch stays off, and says why, where the browser will not make a pop-up', async () => {
  const window = popupApp((w) => {
    withNotifications('granted')(w);
    const refused = function () { throw new TypeError('Illegal constructor'); };
    refused.permission = 'granted';
    refused.requestPermission = async () => 'granted';
    w.Notification = refused;
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    await app.setPopup(true);
    assert.equal(window.localStorage.getItem('prism.chat.popup.me'), 'off');
    assert.equal(app.popupOn(), false);
    assert.match(app.popupNote.textContent, /cannot show pop-ups/);
  } finally {
    window.close();
  }
});

// ----- the look of the chat list: settings, status line, search -----------------------------

function lookApp(extra = '', attributes = 'data-messages-url="/Chat"') {
  let saved = null;
  const posts = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      const body = JSON.parse(init.body);
      posts.push(body.message);
      saved = body.message || null;
      return { userId: 'me', message: saved };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: saved };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  }, extra, attributes);
  window.posts = posts;
  return window;
}

test('one settings button holds sound, the pop-up and do not disturb, each named in words', async () => {
  const window = lookApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    const header = app.buddy.querySelector('.pm-chat__buddy-head');
    // Only Messages, Settings and Close are left in the header.
    assert.deepEqual(Array.from(header.querySelectorAll('button, a'), (b) => b.getAttribute('aria-label')),
      ['Open Messages in a new tab', 'Chat settings', 'Close chat list']);
    assert.equal(app.settingsMenu.hidden, true);

    app.settingsToggle.click();
    assert.equal(app.settingsMenu.hidden, false);
    assert.equal(app.settingsToggle.getAttribute('aria-expanded'), 'true');
    assert.equal(window.document.activeElement, app.soundToggle);
    assert.deepEqual(Array.from(app.settingsMenu.querySelectorAll('.pm-chat__setting-title'), (n) => n.textContent),
      ['Message sound', 'Do not disturb']); // no pop-up row where the browser has no notifications
    assert.equal(app.soundToggle.getAttribute('role'), 'switch');
    assert.equal(app.soundToggle.getAttribute('aria-checked'), String(app.soundOn));
    const was = app.soundOn;
    app.soundToggle.click();
    assert.equal(app.soundToggle.getAttribute('aria-checked'), String(!was));

    // Do not disturb opens its choices under its own row, inside the settings.
    app.dndToggle.click();
    assert.equal(app.dndMenu.hidden, false);
    assert.ok(app.settingsMenu.contains(app.dndMenu));
    app.dndMenu.querySelector('[data-dnd="hour"]').click();
    assert.match(app.dndToggle.textContent, /On until/);
    assert.ok(app.settingsToggle.classList.contains('is-on'), 'the gear shows that do not disturb is on');

    // Esc puts the settings away and goes back to the gear, without closing the list.
    app.soundToggle.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(app.settingsMenu.hidden, true);
    assert.equal(window.document.activeElement, app.settingsToggle);
    assert.equal(app.buddyOpen, true);

    // So does a click anywhere else, and closing the list.
    app.settingsToggle.click();
    app.search.dispatchEvent(new window.Event('pointerdown', { bubbles: true }));
    assert.equal(app.settingsMenu.hidden, true);
    app.settingsToggle.click();
    app.toggleBuddy(false);
    assert.equal(app.settingsMenu.hidden, true);
  } finally {
    window.close();
  }
});

test('the status is a line of words with a pencil; the box shows only while it is changed', async () => {
  const window = lookApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    assert.equal(app.statusShow.textContent, 'Set a status message');
    assert.equal(app.statusInput.hidden, true);

    app.statusShow.click();
    assert.equal(app.statusShow.hidden, true);
    assert.equal(app.statusInput.hidden, false);
    assert.equal(window.document.activeElement, app.statusInput);
    app.statusInput.value = 'Busy';
    app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    await tick(); await tick();
    assert.deepEqual(Array.from(window.posts), ['Busy']);
    assert.equal(app.statusInput.hidden, true);
    assert.equal(app.statusShow.hidden, false);
    assert.equal(app.statusShow.textContent, 'Your status: Busy');
    assert.match(app.statusShow.getAttribute('aria-label'), /Busy\. Change it$/);

    // Esc leaves the status as it was.
    app.statusShow.click();
    app.statusInput.value = 'half typed';
    app.statusInput.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await tick();
    assert.equal(app.statusShow.textContent, 'Your status: Busy');
    assert.deepEqual(Array.from(window.posts), ['Busy']);
  } finally {
    window.close();
  }
});

test('Messages opens in a new tab, and New group is a button beside the search', async () => {
  const window = lookApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const link = app.buddy.querySelector('.pm-chat__buddy-head a');
    assert.equal(link.getAttribute('href'), '/Chat');
    assert.equal(link.target, '_blank');
    assert.equal(link.rel, 'noopener');
    const row = app.search.closest('.pm-chat__search');
    assert.ok(row.querySelector('.pm-chat__search-field .bi-search'));
    assert.ok(app.newGroupButton.classList.contains('btn-outline-secondary'));
    assert.equal(app.newGroupButton.parentElement, row);
  } finally {
    window.close();
  }
});

// ----- fixes from the cold review of the chat look ------------------------------------------

test('a status that could not be saved brings the box back with what was typed, and says so', async () => {
  let fail = true;
  const posts = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      posts.push(JSON.parse(init.body).message);
      if (fail) return { status: 500, body: null };
      return { userId: 'me', message: JSON.parse(init.body).message };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: 'At my desk' };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    app.statusShow.click();
    app.statusInput.value = 'In a meeting';
    app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    await tick(); await tick(); await tick();
    assert.equal(app.statusInput.hidden, false, 'the box is back');
    assert.equal(app.statusInput.value, 'In a meeting', 'with what was typed');
    assert.equal(app.statusShow.hidden, true);
    assert.equal(app.statusError.hidden, false);
    assert.match(app.statusError.textContent, /could not be saved/);

    // Enter tries again; when it works the line comes back with the new status.
    fail = false;
    app.statusInput.focus();
    app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    await tick(); await tick(); await tick();
    assert.deepEqual(posts, ['In a meeting', 'In a meeting']);
    assert.equal(app.statusError.hidden, true);
    assert.equal(app.statusShow.hidden, false);
    assert.equal(app.statusShow.textContent, 'Your status: In a meeting');
  } finally {
    window.close();
  }
});

test('Esc while changing the status goes back to the search, so the next Esc closes the list', async () => {
  const window = lookApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    app.statusShow.click();
    app.statusInput.value = 'half typed';
    app.statusInput.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    assert.equal(window.document.activeElement, app.search);
    assert.equal(app.statusInput.hidden, true);
    assert.deepEqual(Array.from(window.posts), []);
  } finally {
    window.close();
  }
});

test('Tab out of Chat settings puts them away; the window losing the focus does not', async () => {
  const window = lookApp();
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    app.settingsToggle.click();
    // Between its own rows: still open.
    app.soundToggle.dispatchEvent(new window.FocusEvent('focusout', { bubbles: true, relatedTarget: app.dndToggle }));
    assert.equal(app.settingsMenu.hidden, false);
    // The whole window lost the focus (another program): still open.
    app.soundToggle.dispatchEvent(new window.FocusEvent('focusout', { bubbles: true, relatedTarget: null }));
    assert.equal(app.settingsMenu.hidden, false);
    // On to the search: put away, so they do not cover it.
    app.dndToggle.dispatchEvent(new window.FocusEvent('focusout', { bubbles: true, relatedTarget: app.search }));
    assert.equal(app.settingsMenu.hidden, true);
    assert.equal(app.settingsToggle.getAttribute('aria-expanded'), 'false');
  } finally {
    window.close();
  }
});

test('a pop-up the browser blocks says why in its own row of Chat settings', async () => {
  const window = popupApp(withNotifications('denied'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    await app.setPopup(true);
    assert.equal(app.popupToggle.getAttribute('aria-checked'), 'false');
    assert.match(app.popupToggle.textContent, /Blocked by this browser/);
    assert.ok(app.popupToggle.classList.contains('is-refused'));
  } finally {
    window.close();
  }
});

test('on the Messages page the message box takes the height of a draft, and the gear opens and closes Chat settings', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), pageBody);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.page.open('b', 0);
    const win = app.page.current;
    // jsdom lays nothing out: the box reports the height its words would need.
    Object.defineProperty(win.input, 'scrollHeight', { configurable: true, get: () => (win.input.value ? 88 : 0) });
    win.input.value = 'one\ntwo\nthree';
    app.page.open('c-missing', 0); // away to another view …
    app.page.open('b', 0); // … and back: nothing was typed in between
    assert.equal(win.input.style.height, '90px');
    win.input.value = '';
    app.renderCounter(win);
    assert.equal(win.input.style.height, 'auto');

    const gear = app.page.settingsButton;
    gear.click();
    assert.equal(app.buddyOpen, true);
    assert.equal(app.settingsMenu.hidden, false);
    assert.equal(gear.getAttribute('aria-expanded'), 'true');
    gear.dispatchEvent(new window.Event('pointerdown', { bubbles: true })); // its own press does not close them first
    assert.equal(app.settingsMenu.hidden, false);
    gear.click();
    assert.equal(app.buddyOpen, false);
    assert.equal(app.settingsMenu.hidden, true);
    assert.equal(gear.getAttribute('aria-expanded'), 'false');
    assert.equal(window.document.activeElement, gear);
  } finally {
    window.close();
  }
});

test('an earlier status save that fails does not replace what is being typed in the box now', async () => {
  let release;
  const gate = new Promise((resolve) => { release = resolve; });
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      await gate;
      return { status: 500, body: null };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: null };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    app.statusShow.click();
    app.statusInput.value = 'first try';
    app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    // The save is still on its way; the box is opened again and something newer typed.
    app.statusShow.click();
    app.statusInput.value = 'second, newer';
    release();
    await tick(); await tick(); await tick();
    assert.equal(app.statusInput.value, 'second, newer');
    assert.equal(app.statusInput.hidden, false);
    assert.equal(app.statusError.hidden, true);
  } finally {
    window.close();
  }
});

test('on a phone a draft is measured after its pane is showing again', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), pageBody);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.page.open('b', 0);
    const win = app.page.current;
    // As a browser would: nothing can be measured while the pane is hidden (no has-thread).
    Object.defineProperty(win.input, 'scrollHeight', { configurable: true, get: () => (app.page.layout.classList.contains('has-thread') ? 88 : 0) });
    win.input.value = 'one\ntwo\nthree';
    app.page.layout.classList.remove('has-thread'); // back to "All conversations"
    app.page.open('b', 0);
    assert.equal(win.input.style.height, '90px');
  } finally {
    window.close();
  }
});

test('a failed status save: the cursor follows the box, a pushed status leaves the typed words, and giving up clears the error', async () => {
  let answer = 'fail';
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      if (answer === 'fail') return { status: 500, body: null };
      return { userId: 'me', message: JSON.parse(init.body).message };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: 'At my desk' };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    app.statusShow.click();
    app.statusInput.value = 'In a meeting';
    app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    assert.equal(window.document.activeElement, app.statusShow, 'Enter leaves the cursor on the line');
    await tick(); await tick(); await tick();
    // The line has gone; the cursor is in the box, where Enter tries again.
    assert.equal(window.document.activeElement, app.statusInput);
    assert.equal(app.statusError.hidden, false);

    // Clicking away tries again (the box saves as it is left). A second failure is said
    // afresh: the error goes while the retry runs, then returns, and the cursor stays put.
    app.search.focus();
    assert.equal(app.statusError.hidden, true);
    await tick(); await tick(); await tick();
    assert.equal(app.statusError.hidden, false);
    assert.equal(app.statusInput.hidden, false);
    assert.equal(app.statusInput.value, 'In a meeting');
    assert.equal(window.document.activeElement, app.search);

    // A status arriving from elsewhere does not replace what could not be saved.
    app.myStatus = 'Do not disturb until 17:00';
    app.renderMyStatus();
    assert.equal(app.statusInput.value, 'In a meeting');

    // Giving up (the status as it is typed back, then Enter): no error is left beside the line.
    app.statusInput.focus();
    app.statusInput.value = 'Do not disturb until 17:00';
    app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    await tick(); await tick();
    assert.equal(app.statusError.hidden, true);
    assert.equal(app.statusShow.hidden, false);
    assert.equal(app.statusInput.hidden, true);
  } finally {
    window.close();
  }
});

test('a save that fails after a newer one has gone through does not bring its words back', async () => {
  const waiting = [];
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      const message = JSON.parse(init.body).message;
      if (message === 'A') {
        await new Promise((resolve) => { waiting.push(resolve); });
        return { status: 500, body: null };
      }
      return { userId: 'me', message };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: null };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    const submit = () => app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    app.statusShow.click(); app.statusInput.value = 'A'; submit();
    app.statusShow.click(); app.statusInput.value = 'B'; submit();
    await tick(); await tick(); await tick();
    assert.equal(app.statusShow.textContent, 'Your status: B');
    waiting.forEach((go) => go());
    await tick(); await tick(); await tick();
    assert.equal(app.statusShow.textContent, 'Your status: B');
    assert.equal(app.statusShow.hidden, false);
    assert.equal(app.statusInput.hidden, true);
    assert.equal(app.statusError.hidden, true);
  } finally {
    window.close();
  }
});

test('the pop-up row never says it cannot be shown while it is on', async () => {
  const window = popupApp(withNotifications('granted'));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.popupCannot = true; // an earlier try on this page was refused
    await app.setPopup(true);
    assert.equal(app.popupToggle.getAttribute('aria-checked'), 'true');
    assert.match(app.popupToggle.textContent, /When PRISM is not in front/);
    assert.equal(app.popupToggle.classList.contains('is-refused'), false);
    // The browser's own setting changed meanwhile: opening the settings reads it again.
    await app.setPopup(false);
    window.Notification.permission = 'denied';
    app.toggleBuddy(true);
    app.toggleSettings(true);
    assert.match(app.popupToggle.textContent, /Blocked by this browser/);
  } finally {
    window.close();
  }
});

test('an older status save that goes through does not clear a newer one that failed', async () => {
  let releaseA;
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      const message = JSON.parse(init.body).message;
      if (message === 'A') {
        await new Promise((resolve) => { releaseA = resolve; });
        return { userId: 'me', message };
      }
      return { status: 500, body: null };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: null };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    const submit = () => app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
    app.statusShow.click(); app.statusInput.value = 'A'; submit();
    app.statusShow.click(); app.statusInput.value = 'B'; submit();
    app.search.focus();
    await tick(); await tick(); await tick();
    assert.equal(app.statusInput.value, 'B');
    assert.equal(app.statusError.hidden, false);

    releaseA();
    await tick(); await tick(); await tick();
    assert.equal(app.myStatus, 'A');
    assert.equal(app.statusInput.value, 'B', 'the newer words stay in the box');
    assert.equal(app.statusInput.hidden, false);
    assert.equal(app.statusError.hidden, false, 'with their explanation');
  } finally {
    window.close();
  }
});

test('the first of two saves of the same words failing late does not report the later one as failed', async () => {
  let failFirst;
  let seen = 0;
  const window = bootApp(async (url, init) => {
    if (url.endsWith('/status') && init.method === 'POST') {
      const message = JSON.parse(init.body).message;
      seen += 1;
      if (seen === 1) {
        await new Promise((resolve) => { failFirst = resolve; });
        return { status: 500, body: null };
      }
      return { userId: 'me', message };
    }
    if (url.endsWith('/status')) return { userId: 'me', message: null };
    if (url.endsWith('/contacts')) return [contact];
    return [];
  });
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.toggleBuddy(true);
    const save = async (words) => {
      app.statusShow.click();
      app.statusInput.value = words;
      app.statusInput.form.dispatchEvent(new window.Event('submit', { bubbles: true, cancelable: true }));
      await tick(); await tick(); await tick();
    };
    await save('A'); // slow, and will fail
    await save('B');
    await save('A'); // the same words again: saved
    assert.equal(seen, 3);
    assert.equal(app.statusShow.textContent, 'Your status: A');

    failFirst();
    await tick(); await tick(); await tick();
    assert.equal(app.statusError.hidden, true, 'no false "could not be saved"');
    assert.equal(app.statusInput.hidden, true);
    assert.equal(app.statusShow.textContent, 'Your status: A');
  } finally {
    window.close();
  }
});

test('a message being read in the tab in front takes the chime, so a tab behind stays silent', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), pageBody);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.page.open('b', 0);
    await tick(); await tick();
    let played = 0;
    app.chime.play = () => { played += 1; };
    window.document.hasFocus = () => true;
    app.page.current.input.focus();
    app.onMessage({ id: 901, senderUserId: 'b', recipientUserId: 'me', body: 'hello', sentUtc: '2026-12-27T06:00:00Z' });
    assert.equal(played, 0);
    // The tab behind asks for the chime a moment later and is told it is taken.
    assert.equal(app.claimDing(901), false);
    assert.equal(app.claimDing(902), true);
  } finally {
    window.close();
  }
});

test('message sound switched in another tab is followed here', async () => {
  const window = bootApp(recentHandler([]));
  try {
    await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.soundToggle.getAttribute('aria-checked'), 'true');
    window.localStorage.setItem(app.soundKey, 'off');
    window.dispatchEvent(new window.StorageEvent('storage', { key: app.soundKey, newValue: 'off' }));
    assert.equal(app.soundOn, false);
    assert.equal(app.soundToggle.getAttribute('aria-checked'), 'false');
  } finally {
    window.close();
  }
});

test('the Messages page gear shows do not disturb, and open choices go when it ends by itself', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), pageBody);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const gear = app.page.settingsButton;
    assert.equal(gear.classList.contains('is-on'), false);
    app.setDnd(new Date(Date.now() + 3600000));
    assert.equal(gear.classList.contains('is-on'), true);
    assert.equal(gear.getAttribute('aria-label'), 'Chat settings (do not disturb is on)');

    gear.click();
    app.toggleDndMenu(true);
    assert.ok(app.dndMenu.querySelector('[data-dnd="off"]'));
    app.endDnd(); // the time is up while the choices are open
    assert.equal(app.dndMenu.hidden, true);
    assert.equal(window.document.activeElement, app.dndToggle);
    assert.equal(gear.classList.contains('is-on'), false);
    assert.equal(gear.getAttribute('aria-label'), 'Chat settings');
  } finally {
    window.close();
  }
});

test('an address for a conversation that is not there says so instead of opening it', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]),
    pageBody.replace('data-chat-page', 'data-chat-page data-open-with="gone-person"'));
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.page.current, null);
    assert.equal(app.windows.size, 0);
    assert.equal(app.page.placeholder.hidden, false);
    assert.match(app.page.placeholder.textContent, /That conversation is not available/);
    // On a phone the pane is hidden unless it has something to show: this is shown.
    assert.equal(app.page.layout.classList.contains('has-thread'), true);
    // Choosing a real one puts the page right.
    app.page.open('b', 0);
    assert.equal(app.page.placeholder.hidden, true);
    assert.equal(app.page.unavailable, false);
  } finally {
    window.close();
  }
});

test('an empty Messages page says one thing: start with New chat', async () => {
  const window = bootApp(recentHandler([]), pageBody);
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.page.listEmpty.textContent, 'No conversations yet. Start one with New chat.');
    assert.equal(app.page.placeholder.textContent, 'Your conversations will show here.');
  } finally {
    window.close();
  }
});

test('Open in Messages on a docked window opens a new tab, like the list\'s Messages link', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), '', 'data-messages-url="/Chat"');
  try {
    await tick(); await tick();
    const app = window.PMChat;
    const win = app.openWindow('b');
    const full = win.node.querySelector('.pm-chat__full');
    assert.equal(full.target, '_blank');
    assert.equal(full.rel, 'noopener');
    assert.match(full.getAttribute('aria-label'), /in a new tab/);
  } finally {
    window.close();
  }
});

test('on a phone, back to All conversations puts the cursor on the row, and reopening shows the latest', async () => {
  const window = bootApp(recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]), pageBody);
  try {
    await tick(); await tick();
    const app = window.PMChat;
    app.page.open('b', 0);
    await tick(); await tick();
    const win = app.page.current;
    app.page.node.querySelector('.pm-chat-page__back').click();
    assert.equal(app.page.layout.classList.contains('has-thread'), false);
    assert.equal(window.document.activeElement.getAttribute('aria-current'), 'true');

    const drawn = [];
    const render = app.renderMessages;
    app.renderMessages = function (w, opts) { drawn.push(opts || {}); return render.call(this, w, opts); };
    app.page.open('b', 0);
    assert.ok(drawn.some((o) => o.stickToBottom && o.force), 'drawn again at the latest');
    assert.equal(app.page.current, win);
  } finally {
    window.close();
  }
});

test('an address waits for its list when the first load fails, and opens once it arrives', async () => {
  let fail = true;
  const good = recentHandler([person('b', 'Bharat Singh', { lastMessageUtc: '2026-12-27T05:00:00Z' })]);
  const window = bootApp(async (url, init) => {
    if (fail && url.endsWith('/contacts')) return { status: 500, body: null };
    return good(url, init);
  }, pageBody.replace('data-open-with=""', 'data-open-with="b"').replace('data-open-at=""', 'data-open-at="7"'));
  try {
    await tick(); await tick(); await tick();
    const app = window.PMChat;
    assert.equal(app.page.current, null);
    assert.equal(app.page.unavailable, undefined, 'not called unavailable on a failed load');
    assert.equal(JSON.stringify(app.page.requested), JSON.stringify({ key: 'b', at: 7 }));

    fail = false;
    await app.refreshContacts();
    await tick(); await tick();
    assert.equal(app.page.current.peerId, 'b');
    assert.equal(app.page.requested, null);
  } finally {
    window.close();
  }
});
