/*
 * PRISM chat, the controller: state, browser storage, HTTP, the live connection, polling, away.
 * One of the chat scripts loaded in order by _ChatScripts.cshtml (see chat/core.js for the list and
 * the server contract). Shared helpers come from PMChatParts, set up by chat/core.js.
 */
(function (global) {
  'use strict';

  const document = global.document;
  const {
    POLL_MS, IDLE_MS, IDLE_CHECK_MS, UNSENT_RETRY_MS, SERVER_TIMEOUT_MS, UNSENT_LOOKBACK_MS,
    TitleFlasher, groupIdOf, Chime, icon, mergeMessages, windowCapacity,
  } = global.PMChatParts;

  const KEPT_PREFIX = 'prism.chat.kept.'; // + user id, in sessionStorage (see saveKept)
  const KEPT_SAVE_MS = 300; // after the last keystroke
  const OFFLINE_NOTICE_MS = 4000; // a drop shorter than this shows no "Reconnecting…"
  const dndTimeFormat = new Intl.DateTimeFormat('en-IN', { hour: '2-digit', minute: '2-digit', hour12: false });

  // ---------------------------------------------------------------------------
  // Controller
  // ---------------------------------------------------------------------------

  function ChatApp(root) {
    this.root = root;
    this.me = root.dataset.currentUserId;
    this.api = root.dataset.apiBase.replace(/\/$/, '');
    this.hubUrl = root.dataset.hubUrl;
    this.messagesUrl = root.dataset.messagesUrl || '';
    this.guideUrl = root.dataset.guideUrl || '';
    this.maxLength = Number(root.dataset.maxLength) || 4000;
    this.unsendMs = (Number(root.dataset.unsendMinutes) || 0) * 60000;
    // Missing (a page from an older server): no Edit offered.
    this.editMs = (Number(root.dataset.editMinutes) || 0) * 60000;
    // PRISM's search suggestions, for #records in the message box (absent: not offered).
    this.recordSearchUrl = root.dataset.recordSearchUrl || '';
    // The person's own Notebook, for "Remind me" (absent: not offered).
    this.notebookApi = root.dataset.notebookApi || '';
    this.notebookUrl = root.dataset.notebookUrl || '';
    // File attachments (chat/files.js), when switched on for this server.
    this.attachments = {
      enabled: root.dataset.attachments === 'on',
      maxBytes: (Number(root.dataset.attachMaxMb) || 100) * 1024 * 1024,
      maxFiles: Number(root.dataset.attachMaxFiles) || 5,
    };
    this.unsentIds = new Set(); // every unsend seen by this page, applied to anything loaded later
    this.removedFiles = new Map(); // attachment id -> its removed card, the same for file removals
    this.restoredFiles = new Map(); // attachment id -> the file, for restores (undo) of removals
    // Live removals and restores in arrival order, so a catch-up answer read before one of them
    // never overrides it (attachment id -> the event's number).
    this.fileEventSeq = 0;
    this.fileEventAt = new Map();
    // Live edits and reaction changes, numbered, per message and part ({ text, reactions }) with
    // their content: any answer from the server asked for before one of them keeps that part
    // live and takes the rest (settleFetched in chat/actions.js).
    this.messageEventSeq = 0;
    this.messageEventAt = new Map();
    // When live events stopped arriving (or, until the first connection, when this page started
    // loading history), so unsends in between can be caught up on once connected.
    this.offlineSince = new Date();
    this.offlineGeneration = 0; // bumped on every drop, so a catch-up can tell it was overtaken
    this.myStatus = null;
    this.storageKey = `prism.chat.dock.${this.me}`;
    this.soundKey = `prism.chat.sound.${this.me}`;
    this.dingKey = `prism.chat.ding.${this.me}`;
    this.popupKey = `prism.chat.popup.${this.me}`; // the pop-up on this computer: 'on' / 'off' (chat/notify.js)
    this.poppedKey = `prism.chat.popped.${this.me}`; // the messages some tab has answered for
    this.muteKey = `prism.chat.muted.${this.me}`;
    this.dndKey = `prism.chat.dnd.${this.me}`;
    this.settingsSyncedKey = `prism.chat.settings.synced.${this.me}`;
    this.settingsOnServer = false; // until GET /settings has answered (an older server has none)
    this.settingsPendingKey = `prism.chat.settings.pending.${this.me}`; // choices still to go up (saveSetting)
    this.contacts = new Map();
    this.groups = new Map(); // groupId -> { id, title, managerUserId, memberCount, unreadCount, lastMessageUtc }
    // Live unread changes (a message pushed, a conversation read) by conversation key, numbered.
    // A contacts or groups list requested before such a change answers with an older count, so
    // the refresh keeps this tab's count for that conversation instead (touchUnread).
    this.unreadSeq = 0;
    this.lastSeq = 0; // counts live changes to a conversation's latest message (noteLast)
    this.unsending = new Set(); // message ids with an unsend request in flight
    this.unreadTouched = new Map();
    this.windows = new Map(); // conversation key -> window state (docked, or embedded in the Messages page)
    this.order = []; // docked peer ids, most recently opened first
    // Drafts and failed messages of closed windows, until the conversation is opened again.
    // Together with what the open windows hold they are also written to this tab's
    // sessionStorage (saveKept), so they survive opening another PRISM page; nothing goes to
    // localStorage, and the copy goes on sign-out and when the tab closes.
    this.kept = new Map();
    this.keptKey = `${KEPT_PREFIX}${this.me}`;
    this.keptTimer = null;
    // Preview cards for links to PRISM records, by link (path + query): the card, or null for
    // "no card" (not a record, or not one this user may open). Asked for in batches, once per page.
    this.previews = new Map();
    this.previewQueue = new Set();
    this.previewTimer = null;
    this.buddyOpen = false;
    this.connection = null;
    this.pollTimer = null;
    this.stopped = false;
    this.away = false;
    this.lastActivity = Date.now();
    this.chime = new Chime();
    this.soundOn = this.readSoundPreference();
    this.muted = this.readMuted();
    this.dnd = this.readDnd();
    this.title = new TitleFlasher(document, global.setInterval.bind(global), global.clearInterval.bind(global));
    this.page = null;
    this.launchers = Array.from(document.querySelectorAll('[data-chat-launcher]'));
  }

  ChatApp.prototype.start = function () {
    this.restoreKept();
    // After the windows left open have taken theirs back (they send their own again).
    Promise.resolve().then(() => this.resendKept());
    this.buildDock();
    this.applyDnd(this.dnd); // set on an earlier page: shown, and ended when its time comes
    this.launchers.forEach((button) => {
      button.addEventListener('click', () => this.toggleBuddy());
      button.setAttribute('aria-keyshortcuts', 'Alt+C');
    });
    // Alt+C from anywhere: the contact list, with the cursor in its search (a quick switcher:
    // type a name, Enter). Ctrl+K is PRISM's search palette, so chat does not take it.
    document.addEventListener('keydown', (event) => {
      if (!event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
      // The key must say "c": Option+C on a Mac types "ç", which must still type.
      if (String(event.key).toLowerCase() !== 'c') return;
      if (this.stopped) return;
      event.preventDefault();
      if (this.buddyOpen) this.search.focus();
      else this.toggleBuddy(true);
    });
    global.addEventListener('resize', () => this.enforceCapacity());
    // What is typed is noted shortly after each change and again as the page goes away.
    document.addEventListener('input', (event) => {
      const target = event.target;
      if (!target || !target.classList || !target.classList.contains('pm-chat__input')) return;
      this.saveKeptSoon();
    });
    global.addEventListener('pagehide', () => this.saveKept());
    // Signing out: the next person at this computer must not find this one's words.
    document.addEventListener('submit', (event) => {
      const action = String((event.target && event.target.getAttribute && event.target.getAttribute('action')) || '');
      if (/\/Account\/Logout(\?|$)/i.test(action)) this.forgetKept();
    }, true);
    // Muting a group in another tab of this user applies here too.
    global.addEventListener('storage', (event) => {
      if (event.key === this.muteKey) this.applyMutedChange(this.readMuted());
      if (event.key === this.dndKey) this.applyDnd(this.readDnd());
      if (event.key === this.popupKey) this.renderPopup(); // switched in another tab
      if (event.key === this.soundKey) {
        this.soundOn = this.readSoundPreference();
        this.renderSoundToggle();
      }
    });
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'visible') {
        this.noteActivity();
        this.windows.forEach((w) => this.maybeMarkRead(w));
      }
    });
    global.addEventListener('focus', () => {
      this.title.stop();
      this.closePopups(); // what they said is on screen now
    });
    this.watchActivity();

    this.attachPersonButtons(document);
    this.attachDiscussButtons(document);
    if (typeof global.MutationObserver === 'function' && document.body) {
      let pending = null;
      new global.MutationObserver((mutations) => {
        // Chat's own redraws (contacts, messages, presence) never add names to mark.
        if (pending || mutations.every((m) => this.root.contains(m.target))) return;
        pending = global.setTimeout(() => { pending = null; this.attachPersonButtons(document); this.attachDiscussButtons(document); }, 200);
      }).observe(document.body, { childList: true, subtree: true });
    }
    this.loadMyStatus();

    const pageNode = document.querySelector('[data-chat-page]');
    if (pageNode) {
      this.page = new global.PMChatParts.MessagesPage(this, pageNode);
      this.renderDnd(); // its gear shows do not disturb too
    }

    const saved = this.readState();
    // The Messages page is itself the chat: the contact list and docked windows left open on
    // another page do not come back on top of it, and the top-bar button has nothing to open
    // (the list is still there for New chat and for Chat settings).
    if (this.page) {
      saved.buddyOpen = false;
      saved.open = [];
      this.launchers.forEach((button) => { button.hidden = true; });
    }
    this.buddyOpen = !!saved.buddyOpen;
    this.renderBuddyVisibility();

    Promise.all([this.refreshContacts(), this.refreshGroups()]).then(() => {
      (saved.open || []).slice().reverse().forEach((entry) => {
        const gid = groupIdOf(entry.id);
        const known = gid ? this.groups.has(gid) : this.contacts.has(entry.id);
        if (known) this.openWindow(entry.id, { minimized: !!entry.minimized, focus: false, restore: true });
      });
      if (this.page) this.page.start();
    });

    this.connect();
  };

  // ----- persistence (per browser, per user; ids and preferences only) ----------

  ChatApp.prototype.readState = function () {
    try {
      const value = JSON.parse(global.localStorage.getItem(this.storageKey) || '{}');
      return value && typeof value === 'object' ? value : {};
    } catch (_) {
      return {};
    }
  };

  ChatApp.prototype.saveState = function () {
    // The Messages page shows no docked windows, and it is often open in a tab of its own
    // beside the page being worked on: it must not wipe what that page has open.
    if (this.page) return;
    try {
      global.localStorage.setItem(this.storageKey, JSON.stringify({
        buddyOpen: this.buddyOpen,
        open: this.order.map((id) => ({ id, minimized: this.windows.get(id).minimized })),
      }));
    } catch (_) {
      // Storage blocked: the dock simply starts closed on the next page.
    }
  };

  /**
   * Writes drafts and messages not yet stored on the server to this tab's sessionStorage, for
   * every conversation: open windows (docked or on the Messages page) and closed ones (kept).
   * Files still uploading or waiting in the box are not included; a message that failed keeps
   * the files it was sent with.
   */
  ChatApp.prototype.saveKept = function () {
    if (this.keptOff) return;
    const out = {};
    const add = (peerId, draft, unsent, record) => {
      const messages = unsent.filter((m) => !m.id).map((m) => ({
        clientMessageId: m.clientMessageId,
        body: m.body,
        sentUtc: m.sentUtc,
        attachments: m.attachments || [],
        replyToMessageId: m.replyToMessageId || null,
        mentionedUserIds: m.mentionedUserIds || [],
        failed: !!m.failed,
        error: m.failed ? m.error || null : null,
      }));
      if ((draft && draft.trim()) || messages.length || record) {
        out[peerId] = { draft: draft || '', unsent: messages };
        if (record) out[peerId].record = record;
      }
    };
    this.kept.forEach((entry, peerId) => add(peerId, entry.draft, entry.unsent || [], entry.record || null));
    this.windows.forEach((win, peerId) => add(peerId, this.draftOf(win), win.messages || [], win.record || null));
    this.keptHadUnsent = Object.keys(out).some((key) => out[key].unsent.length > 0);
    try {
      if (Object.keys(out).length) global.sessionStorage.setItem(this.keptKey, JSON.stringify(out));
      else global.sessionStorage.removeItem(this.keptKey);
    } catch (_) {
      // Storage blocked or full: as before, what is typed lasts for this page only.
    }
  };

  /** saveKept shortly, once, however often it is asked for meanwhile. */
  ChatApp.prototype.saveKeptSoon = function () {
    if (this.keptTimer || this.keptOff) return;
    this.keptTimer = global.setTimeout(() => { this.keptTimer = null; this.saveKept(); }, KEPT_SAVE_MS);
  };

  /** Brings back what saveKept wrote on the page before; windows pick it up as they open. */
  ChatApp.prototype.restoreKept = function () {
    let stored = null;
    try {
      const store = global.sessionStorage;
      // Someone else signed in on this tab since: their page never shows the other's words.
      for (let i = store.length - 1; i >= 0; i -= 1) {
        const key = store.key(i);
        if (key && key.startsWith(KEPT_PREFIX) && key !== this.keptKey) store.removeItem(key);
      }
      stored = JSON.parse(store.getItem(this.keptKey) || 'null');
    } catch (_) {
      return;
    }
    if (!stored || typeof stored !== 'object') return;
    this.keptHadUnsent = true; // the stored copy is checked again after the first redraw
    Object.keys(stored).forEach((peerId) => {
      const entry = stored[peerId];
      if (!entry || typeof entry !== 'object') return;
      const groupId = groupIdOf(peerId);
      const unsent = (Array.isArray(entry.unsent) ? entry.unsent : [])
        .filter((m) => m && typeof m.clientMessageId === 'string' && typeof m.body === 'string')
        .map((m) => {
          const attachments = Array.isArray(m.attachments) ? m.attachments : [];
          return {
            id: 0,
            clientMessageId: m.clientMessageId,
            senderUserId: this.me,
            recipientUserId: groupId ? '' : peerId,
            groupId: groupId || null,
            body: m.body,
            sentUtc: typeof m.sentUtc === 'string' ? m.sentUtc : new Date().toISOString(),
            attachments,
            attachmentIds: attachments.map((a) => a && a.id).filter(Boolean),
            replyToMessageId: m.replyToMessageId || null,
            mentionedUserIds: Array.isArray(m.mentionedUserIds) ? m.mentionedUserIds : [],
            failed: !!m.failed,
            error: m.failed ? m.error || null : null,
            // Still sending when the page went away: sent again as its window opens. The server
            // stores a message once per clientMessageId, so this can never make a duplicate.
            resend: !m.failed,
          };
        });
      const draft = typeof entry.draft === 'string' ? entry.draft.slice(0, this.maxLength) : '';
      // A record attached for "Discuss this record" stays attached across a page change.
      // (A page from the previous build has no discuss.js: the record then waits, unread.)
      const record = entry.record && typeof entry.record === 'object' && typeof global.PMChatParts.recordFrom === 'function'
        ? global.PMChatParts.recordFrom(entry.record.link, entry.record.title, entry.record.kind)
        : null;
      if (draft.trim() || unsent.length || record) this.kept.set(peerId, { draft, unsent, pending: [], record });
    });
  };

  /**
   * A message still on its way when the page changed, in a conversation that has no window on
   * this page (it was open on the Messages page, say): sent again now, not whenever that
   * conversation is next opened. The server stores a message once per clientMessageId.
   */
  ChatApp.prototype.resendKept = function () {
    this.kept.forEach((entry, peerId) => {
      (entry.unsent || []).filter((m) => m.resend).forEach((message) => {
        message.resend = false;
        this.deliverKept(peerId, message);
      });
    });
  };

  ChatApp.prototype.deliverKept = async function (peerId, message) {
    const groupId = groupIdOf(peerId);
    const eventsBefore = this.messageEventSeq;
    let saved = null;
    try {
      saved = groupId
        ? await this.request('POST', `/groups/${groupId}/messages`, {
          clientMessageId: message.clientMessageId,
          body: message.body,
          attachmentIds: message.attachmentIds || [],
          replyToMessageId: message.replyToMessageId || null,
          mentionedUserIds: message.mentionedUserIds || [],
        }, { keepalive: true })
        : await this.request('POST', '/messages', {
          recipientUserId: peerId,
          clientMessageId: message.clientMessageId,
          body: message.body,
          attachmentIds: message.attachmentIds || [],
          replyToMessageId: message.replyToMessageId || null,
        }, { keepalive: true });
    } catch (error) {
      message.failed = true;
      message.error = error.message;
    }
    // Its conversation may have been opened meanwhile: the window then holds the message.
    const win = this.windows.get(peerId);
    const view = win ? this.viewFor(win) : null;
    if (view && view.messages.includes(message)) {
      if (saved) this.acceptSaved(view, this.settleFetched([saved], eventsBefore));
      else this.renderMessages(view, { stickToBottom: true });
    } else if (saved) {
      const entry = this.kept.get(peerId);
      if (entry) {
        entry.unsent = entry.unsent.filter((m) => m !== message);
        if (!entry.unsent.length && !(entry.draft || '').trim()) this.kept.delete(peerId);
      }
    }
    this.saveKept();
    if (!saved) {
      this.announce(`Message not sent. ${message.error}`);
      this.renderContacts(); // the row says "Not sent"
    }
  };

  /** True when a conversation holds a message that failed to send (shown in the lists). */
  ChatApp.prototype.hasFailed = function (key) {
    const win = this.windows.get(key);
    const entry = this.kept.get(key);
    return !!((win && (win.messages || []).some((m) => m.failed)) || (entry && (entry.unsent || []).some((m) => m.failed)));
  };

  ChatApp.prototype.forgetKept = function () {
    if (this.keptTimer) global.clearTimeout(this.keptTimer);
    this.keptTimer = null;
    this.keptOff = true; // nothing typed from here on is written again
    try { global.sessionStorage.removeItem(this.keptKey); } catch (_) { /* nothing was stored */ }
  };

  ChatApp.prototype.readSoundPreference = function () {
    try {
      return global.localStorage.getItem(this.soundKey) !== 'off';
    } catch (_) {
      return true;
    }
  };

  ChatApp.prototype.setSound = function (on) {
    this.soundOn = on;
    try {
      global.localStorage.setItem(this.soundKey, on ? 'on' : 'off');
    } catch (_) { /* per-page only */ }
    if (on) {
      this.chime.unlock();
      this.chime.play();
    }
    this.renderSoundToggle();
  };

  /**
   * Muted groups, as this browser last knew them (the account keeps them: loadSettings): their
   * messages still count as unread,
   * but do not chime, flash the tab title or pop the group's window open. Group ids only.
   */
  ChatApp.prototype.readMuted = function () {
    try {
      const ids = JSON.parse(global.localStorage.getItem(this.muteKey) || '[]');
      return new Set(Array.isArray(ids) ? ids.filter((id) => Number.isSafeInteger(id) && id > 0) : []);
    } catch (_) {
      return new Set();
    }
  };

  ChatApp.prototype.isMuted = function (groupId) {
    return !!groupId && this.muted.has(groupId);
  };

  ChatApp.prototype.setMuted = function (groupId, muted) {
    // Start from what is stored, not this tab's copy: another tab may have changed it since.
    const next = this.readMuted();
    if (muted) next.add(groupId); else next.delete(groupId);
    this.storeMuted(next);
    this.applyMutedChange(next);
    // Kept with the person's account, so their other computers follow. Should this fail, the
    // choice still holds in this browser.
    this.saveSetting({ groupId, muted: !!muted });
  };

  ChatApp.prototype.storeMuted = function (muted) {
    try {
      global.localStorage.setItem(this.muteKey, JSON.stringify(Array.from(muted)));
    } catch (_) { /* this page only */ }
  };

  // ----- settings kept with the account ------------------------------------------------

  /**
   * Muted groups and do not disturb as the server has them (GET /settings), so they are the
   * same on every computer. The copy in this browser stays: it is there before the answer, and
   * it is all there is with a server from before this.
   */
  ChatApp.prototype.loadSettings = function () {
    // One at a time: the first load and a reconnect's catch-up can meet.
    if (!this.settingsLoading) {
      this.settingsLoading = this.fetchSettings().finally(() => { this.settingsLoading = null; });
    }
    return this.settingsLoading;
  };

  /**
   * Sends a mute or do-not-disturb choice to the account: { groupId, muted } or { dnd: null |
   * { until, status } }. The choice is first noted in this browser as "still to go up", and the
   * note is removed only when the server has taken it (or refused it for good). So a choice
   * made before the first settings answer, or one whose request failed for now, is sent again by
   * the next settings load and is not undone by the server's older answer.
   */
  ChatApp.prototype.saveSetting = function (change) {
    this.settingsSeq = (this.settingsSeq || 0) + 1;
    const pending = this.readPendingSettings();
    // Each choice has its own mark, so the answer to an earlier one cannot tick off a later
    // choice that happens to say the same (mute, unmute, mute).
    change.rev = `${Date.now()}-${Math.random().toString(36).slice(2)}`;
    if ('groupId' in change) {
      pending.mutes[change.groupId] = { muted: !!change.muted, rev: change.rev };
    } else {
      pending.dnd = change.dnd;
      pending.dndRev = change.rev;
    }
    this.storePendingSettings(pending);
    if (this.settingsOnServer) this.sendSetting(change);
  };

  /** One after another, in the order chosen: mute then unmute must not arrive the other way round. */
  ChatApp.prototype.sendSetting = function (change) {
    const send = async () => {
      let done = true;
      try {
        if ('groupId' in change) {
          await this.request('POST', `/groups/${change.groupId}/mute`, { muted: !!change.muted });
        } else {
          await this.request('POST', '/settings/do-not-disturb', {
            untilUtc: change.dnd ? new Date(change.dnd.until).toISOString() : null,
            status: change.dnd ? change.dnd.status || null : null,
          });
        }
      } catch (error) {
        done = !mayPassLater(error); // refused for good (no longer in that group): nothing to keep
      }
      if (!done) return;
      // Taken: no longer waiting, unless the person has chosen again since.
      const pending = this.readPendingSettings();
      if ('groupId' in change) {
        const waiting = pending.mutes[change.groupId];
        if (waiting && waiting.rev === change.rev) delete pending.mutes[change.groupId];
      } else if ('dnd' in pending && pending.dndRev === change.rev) {
        delete pending.dnd;
        delete pending.dndRev;
      }
      this.storePendingSettings(pending);
    };
    this.settingsWrites = (this.settingsWrites || Promise.resolve()).then(send).catch(() => {});
    return this.settingsWrites;
  };

  ChatApp.prototype.readPendingSettings = function () {
    // Storage blocked or full: this page's own copy, so the choice still goes up from this page.
    if (this.pendingInMemory) return { ...this.pendingInMemory, mutes: { ...this.pendingInMemory.mutes } };
    const pending = { mutes: {} };
    try {
      const stored = JSON.parse(global.localStorage.getItem(this.settingsPendingKey) || 'null');
      if (stored && typeof stored === 'object') {
        Object.keys(stored.mutes || {}).forEach((key) => {
          const id = Number(key);
          const entry = stored.mutes[key];
          if (Number.isSafeInteger(id) && id > 0 && entry && typeof entry === 'object') {
            pending.mutes[id] = { muted: !!entry.muted, rev: String(entry.rev || '') };
          }
        });
        if (stored.dnd === null) pending.dnd = null;
        else if (stored.dnd && Number(stored.dnd.until) > Date.now()) {
          pending.dnd = { until: Number(stored.dnd.until), status: typeof stored.dnd.status === 'string' ? stored.dnd.status : null };
        }
        if ('dnd' in pending) pending.dndRev = String(stored.dndRev || '');
      }
    } catch (_) { /* nothing waiting */ }
    return pending;
  };

  ChatApp.prototype.storePendingSettings = function (pending) {
    try {
      if (Object.keys(pending.mutes).length || 'dnd' in pending) {
        global.localStorage.setItem(this.settingsPendingKey, JSON.stringify(pending));
      } else {
        global.localStorage.removeItem(this.settingsPendingKey);
      }
      this.pendingInMemory = null;
    } catch (_) {
      this.pendingInMemory = pending; // this page only (readPendingSettings)
    }
  };

  /** The changes still waiting to go up, as a list for sendSetting. */
  function pendingChanges(pending) {
    const changes = Object.keys(pending.mutes).map((key) => ({ groupId: Number(key), muted: pending.mutes[key].muted, rev: pending.mutes[key].rev }));
    if ('dnd' in pending) changes.push({ dnd: pending.dnd, rev: pending.dndRev });
    return changes;
  }

  ChatApp.prototype.fetchSettings = async function () {
    // An answer is only as new as its request. If mute or do not disturb changed while it was on
    // its way (here, or pushed from another computer), it is asked for again, not applied.
    for (let attempt = 0; attempt < 3; attempt += 1) {
      const asked = this.settingsSeq || 0;
      let settings = null;
      try {
        settings = await this.request('GET', '/settings');
      } catch (error) {
        // An older server keeps no settings: nothing waits for it. No connection: this browser's
        // own copy stands, and what was chosen meanwhile still goes up when the answer comes.
        if (!mayPassLater(error)) this.storePendingSettings({ mutes: {} });
        return;
      }
      if (!settings || !Array.isArray(settings.mutedGroupIds)) return;
      this.settingsOnServer = true;
      // Choices still waiting (made before this answer, or whose request failed earlier) go up
      // now, once; the answer is then asked for again.
      const waiting = attempt === 0 ? pendingChanges(this.readPendingSettings()) : [];
      if (waiting.length) {
        waiting.forEach((change) => this.sendSetting(change));
        await this.settingsWrites;
        continue;
      }
      await this.offerLocalSettings(settings);
      if ((this.settingsSeq || 0) !== asked && attempt < 2) continue;
      // What still could not go up stays in force here, whatever the account says for now.
      const left = this.readPendingSettings();
      Object.keys(left.mutes).forEach((key) => {
        const id = Number(key);
        settings.mutedGroupIds = settings.mutedGroupIds.filter((x) => x !== id).concat(left.mutes[key].muted ? [id] : []);
      });
      if ('dnd' in left) {
        settings.doNotDisturbUntilUtc = left.dnd ? new Date(left.dnd.until).toISOString() : null;
        settings.doNotDisturbStatus = left.dnd ? left.dnd.status : null;
      }
      this.applySettings(settings, true);
      return;
    }
  };

  /** True for a failure worth another try later (no connection, too many requests, a server fault). */
  function mayPassLater(error) {
    const status = error && error.status;
    return !status || status === 408 || status === 429 || status >= 500;
  }

  /**
   * Once per browser: what was chosen here before settings were kept on the server goes up, so
   * nobody's muted groups come back to life with the upgrade. Changes `settings` to match.
   */
  ChatApp.prototype.offerLocalSettings = async function (settings) {
    try {
      if (global.localStorage.getItem(this.settingsSyncedKey)) return;
    } catch (_) {
      return;
    }
    // Both read before anything is sent: each request makes the server push the whole of the
    // settings back to this page, and a push taken halfway would wipe what is still to go up.
    // Pushes are held (applySettings) until this is done; loadSettings then applies the result.
    const localMuted = this.readMuted();
    const local = this.readDnd();
    let complete = false;
    this.settingsUploading = true;
    try {
      complete = await this.uploadLocalSettings(settings, localMuted, local);
    } finally {
      this.settingsUploading = false;
    }
    // Something could not go up just now: it stays in this browser and is offered again on the
    // next page, instead of being counted as done and lost.
    if (!complete) return;
    try {
      global.localStorage.setItem(this.settingsSyncedKey, '1');
    } catch (_) { /* asked again next time */ }
  };

  ChatApp.prototype.uploadLocalSettings = async function (settings, localMuted, local) {
    const onServer = new Set(settings.mutedGroupIds);
    let complete = true;
    for (const groupId of localMuted) {
      if (onServer.has(groupId)) continue;
      try {
        await this.request('POST', `/groups/${groupId}/mute`, { muted: true });
        settings.mutedGroupIds.push(groupId);
      } catch (error) {
        // Refused (no longer in that group): nothing to keep. Otherwise it stays muted here.
        if (!mayPassLater(error)) continue;
        complete = false;
        settings.mutedGroupIds.push(groupId);
      }
    }
    // The account's own do not disturb wins only while it is still running: one that has run
    // out is left there until a page tidies it, and must not push aside a running one from here.
    const serverUntil = Date.parse(settings.doNotDisturbUntilUtc || '') || 0;
    if (local && serverUntil <= Date.now()) {
      try {
        const kept = await this.request('POST', '/settings/do-not-disturb', { untilUtc: new Date(local.until).toISOString(), status: local.status });
        settings.doNotDisturbUntilUtc = kept.doNotDisturbUntilUtc;
        settings.doNotDisturbStatus = kept.doNotDisturbStatus;
      } catch (error) {
        if (mayPassLater(error)) {
          complete = false;
          settings.doNotDisturbUntilUtc = new Date(local.until).toISOString();
          settings.doNotDisturbStatus = local.status || null;
        }
      }
    }
    return complete;
  };

  /** Takes the server's settings: from the first load (`initial`), or pushed from another page. */
  ChatApp.prototype.applySettings = function (settings, initial) {
    if (!settings || !Array.isArray(settings.mutedGroupIds)) return;
    if (!initial) this.settingsSeq = (this.settingsSeq || 0) + 1; // newer than any answer on its way
    if (!initial && this.settingsUploading) return; // an echo of this page's own first upload
    const muted = new Set(settings.mutedGroupIds.filter((id) => Number.isSafeInteger(id) && id > 0));
    const before = this.readMuted();
    if (muted.size !== before.size || Array.from(muted).some((id) => !before.has(id))) {
      this.storeMuted(muted);
      this.applyMutedChange(muted);
    }

    const until = Date.parse(settings.doNotDisturbUntilUtc || '') || 0;
    const status = typeof settings.doNotDisturbStatus === 'string' ? settings.doNotDisturbStatus : null;
    const local = this.readDnd();
    if (until > Date.now()) {
      if (!local || local.until !== until || local.status !== status) {
        const next = { until, status };
        try {
          global.localStorage.setItem(this.dndKey, JSON.stringify(next));
        } catch (_) { /* this page only */ }
        this.applyDnd(next);
      }
      return;
    }
    // Off, or over. Over with nobody's page open to end it: its status message goes now, if it
    // is still the one shown, and the server's record is cleared so this happens once.
    if (local) {
      try {
        global.localStorage.removeItem(this.dndKey);
      } catch (_) { /* nothing stored */ }
      this.applyDnd(null);
    }
    // Only once this page knows the person's status message: the record is what says which
    // status to remove, so it is not cleared before that can be checked (a later load does it).
    if (initial && until && this.statusLoaded) {
      if (status && this.myStatus === status) this.setStatusText('');
      this.request('POST', '/settings/do-not-disturb', { untilUtc: null, status: null }).catch(() => {});
    }
  };

  /** Takes a new set of muted groups and shows it: contact list, group windows and panels. */
  ChatApp.prototype.applyMutedChange = function (muted) {
    this.muted = muted;
    this.windows.forEach((win) => {
      if (!win.groupId) return;
      this.renderWindowState(win);
      if (win.panelOpen) this.renderMembersPanel(win);
    });
    this.renderContacts();
  };

  // ----- do not disturb -------------------------------------------------------------

  /**
   * Do not disturb, as this browser last knew it (the account keeps it: loadSettings) and shared
   * by its tabs: until a time,
   * no chime, title flash, pop-up window or announcement for arriving messages; they still count
   * as unread. { until: ms, status: the status message it set, or null }.
   */
  ChatApp.prototype.readDnd = function () {
    try {
      const stored = JSON.parse(global.localStorage.getItem(this.dndKey) || 'null');
      if (stored && Number.isFinite(stored.until) && stored.until > Date.now()) {
        return { until: stored.until, status: typeof stored.status === 'string' ? stored.status : null };
      }
    } catch (_) { /* nothing stored */ }
    return null;
  };

  /**
   * Do not disturb that ended while no PRISM tab was open: nothing was there to clear the
   * status message it set. Once the person's status has loaded, that status goes if it is
   * still the one do not disturb set (one they changed meanwhile stays), and the record goes.
   */
  ChatApp.prototype.clearExpiredDndStatus = function () {
    let stored = null;
    try {
      stored = JSON.parse(global.localStorage.getItem(this.dndKey) || 'null');
    } catch (_) {
      return;
    }
    if (!stored || !Number.isFinite(stored.until) || stored.until > Date.now()) return;
    try {
      global.localStorage.removeItem(this.dndKey);
    } catch (_) { /* nothing more to do */ }
    if (typeof stored.status === 'string' && stored.status && this.myStatus === stored.status) {
      this.setStatusText('');
    }
  };

  ChatApp.prototype.isQuiet = function () {
    return !!this.dnd && this.dnd.until > Date.now();
  };

  /** Starts (until: a Date) or ends (null) do not disturb, on every page of this person. */
  ChatApp.prototype.setDnd = async function (until) {
    const previous = this.readDnd();
    let next = null;
    if (until) {
      // Others learn of it through the status message, unless the person has one of their own.
      const label = `Do not disturb until ${dndTimeFormat.format(until)}`;
      const ownStatus = this.myStatus && (!previous || this.myStatus !== previous.status);
      next = { until: until.getTime(), status: ownStatus ? null : label };
    }
    try {
      if (next) global.localStorage.setItem(this.dndKey, JSON.stringify(next));
      else global.localStorage.removeItem(this.dndKey);
    } catch (_) { /* this page only */ }
    this.applyDnd(next);
    // With the account, so the person's other computers go quiet (or loud again) too.
    this.saveSetting({ dnd: next ? { until: next.until, status: next.status || null } : null });
    if (next && next.status) {
      await this.setStatusText(next.status);
    } else if (previous && previous.status && this.myStatus === previous.status) {
      await this.setStatusText('');
    }
    this.announce(next ? `Do not disturb until ${dndTimeFormat.format(until)}. Messages still arrive, quietly.` : 'Do not disturb is off.');
  };

  /** Shows a do-not-disturb state, and ends it when its time comes (in each tab). */
  ChatApp.prototype.applyDnd = function (dnd) {
    this.dnd = dnd;
    if (this.dndTimer) global.clearTimeout(this.dndTimer);
    this.dndTimer = null;
    if (dnd) {
      // Long waits are re-armed: a browser timer cannot wait much beyond 24 days.
      const wait = Math.min(dnd.until - Date.now(), 6 * 3600000);
      this.dndTimer = global.setTimeout(() => {
        if (this.dnd && this.dnd.until <= Date.now()) this.endDnd();
        else this.applyDnd(this.readDnd());
      }, Math.max(0, wait) + 500);
    }
    this.renderDnd();
  };

  /** Its time came: off, and the status message it set goes too (if still the one shown). */
  ChatApp.prototype.endDnd = function () {
    const ended = this.dnd;
    try {
      const stored = JSON.parse(global.localStorage.getItem(this.dndKey) || 'null');
      if (stored && stored.until === (ended && ended.until)) global.localStorage.removeItem(this.dndKey);
    } catch (_) { /* nothing stored */ }
    this.applyDnd(null);
    if (ended && ended.status && this.myStatus === ended.status) this.setStatusText('');
  };

  // ----- HTTP ------------------------------------------------------------------

  ChatApp.prototype.request = async function (method, path, body, options) {
    const headers = { Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
      const token = document.querySelector('meta[name="csrf-token"]')?.getAttribute('content');
      if (token) headers['X-CSRF-TOKEN'] = token;
    }

    let response;
    try {
      response = await fetch(this.api + path, {
        method,
        headers,
        credentials: 'same-origin',
        body: body === undefined ? undefined : JSON.stringify(body),
        // A send must reach the server even when the person opens another page right after it.
        keepalive: !!(options && options.keepalive),
      });
    } catch (_) {
      // The browser's own text ("Failed to fetch") means nothing to people.
      throw new Error('PRISM could not be reached. Check the connection and try again.');
    }

    if (response.status === 401 || (response.status === 404 && response.headers && response.headers.get('X-Chat-Disabled'))) {
      // Signed out, or chat switched off on the server: stand down quietly. Any other 404 (a
      // conversation that no longer exists, a bad link) is an ordinary error for this request.
      // Signed out (the session ran out, or was ended): what was typed does not wait in this
      // tab for whoever signs in next.
      if (response.status === 401) this.forgetKept();
      this.shutdown();
      throw new Error('Chat is not available.');
    }

    if (!response.ok) {
      let detail = response.status === 429
        ? 'You are sending messages too quickly. Wait a moment and retry.'
        : (method === 'GET' ? 'This could not be loaded. Try again.' : 'The message could not be sent.');
      try {
        const problem = await response.json();
        if (problem && problem.detail) detail = problem.detail;
      } catch (_) { /* not JSON */ }
      const error = new Error(detail);
      error.status = response.status;
      throw error;
    }

    return response.status === 204 ? null : response.json();
  };

  ChatApp.prototype.shutdown = function () {
    this.stopped = true;
    if (this.pollTimer) global.clearInterval(this.pollTimer);
    if (this.idleTimer) global.clearInterval(this.idleTimer);
    if (this.unsentRetry) global.clearTimeout(this.unsentRetry);
    if (this.connection) this.connection.stop().catch(() => {});
    this.title.stop();
    this.closePopups();
    this.closeCatchUp(false);
    this.detachDiscussButtons();
    if (this.closeViewer) this.closeViewer();
    document.querySelectorAll('.pm-chat-person').forEach((button) => button.remove());
    this.root.hidden = true;
    this.launchers.forEach((b) => { b.hidden = true; });
  };

  // ----- realtime ----------------------------------------------------------------

  ChatApp.prototype.connect = function () {
    const signalR = global.signalR;
    if (!this.hubUrl || !signalR || !signalR.HubConnectionBuilder) {
      this.startPolling();
      return;
    }

    let builder = new signalR.HubConnectionBuilder()
      .withUrl(this.hubUrl)
      .withAutomaticReconnect({
        nextRetryDelayInMilliseconds: (context) => {
          if (this.stopped) return null;
          const delays = [0, 2000, 10000, 30000, 60000];
          return delays[Math.min(context.previousRetryCount, delays.length - 1)];
        },
      });
    if (typeof builder.configureLogging === 'function' && signalR.LogLevel) {
      builder = builder.configureLogging(signalR.LogLevel.None);
    }

    const connection = builder.build();
    connection.serverTimeoutInMilliseconds = SERVER_TIMEOUT_MS;
    connection.on('ReceiveMessage', (message) => this.onMessage(message));
    connection.on('ConversationRead', (read) => this.onRead(read));
    connection.on('PeerRead', (read) => this.onPeerRead(read));
    connection.on('PresenceChanged', (presence) => this.onPresence(presence));
    connection.on('Typing', (typing) => this.onTyping(typing));
    connection.on('MessageUnsent', (message) => this.onUnsent(message));
    connection.on('StatusChanged', (status) => this.onStatus(status));
    // Mute or do not disturb changed on another of this person's pages, on any computer.
    connection.on('SettingsChanged', (settings) => this.applySettings(settings, false));
    // Group messages come on their own events, so pages from before group chats never see them.
    connection.on('ReceiveGroupMessage', (message) => this.onMessage(message));
    connection.on('GroupMessageUnsent', (message) => this.onUnsent(message));
    connection.on('GroupChanged', (group) => this.onGroupChanged(group));
    connection.on('GroupRemoved', (groupId) => this.onGroupRemoved(groupId));
    connection.on('GroupRead', (read) => this.onGroupRead(read));
    connection.on('GroupTyping', (typing) => this.onGroupTyping(typing));
    connection.on('AttachmentRemoved', (removed) => this.onAttachmentRemoved(removed));
    connection.on('AttachmentRestored', (restored) => this.onAttachmentRestored(restored));
    // Phase 3 (chat/actions.js): edits and reactions.
    connection.on('MessageEdited', (message) => this.onEdited(message));
    connection.on('GroupMessageEdited', (message) => this.onEdited(message));
    connection.on('ReactionsChanged', (reactions) => this.onReactions(reactions));
    connection.onreconnecting(() => {
      this.markOffline();
      this.startPolling();
      this.setLive(false);
    });
    connection.onreconnected(() => this.resync());
    connection.onclose(() => {
      if (this.stopped) return;
      this.markOffline();
      this.startPolling();
      this.setLive(false);
      global.setTimeout(() => this.startConnection(), 30000);
    });
    this.connection = connection;
    this.startConnection();
  };

  ChatApp.prototype.startConnection = function () {
    if (this.stopped || !this.connection) return;
    const state = this.connection.state;
    if (state && state !== 'Disconnected') return;
    this.connection.start()
      .then(() => this.resync())
      .catch(() => {
        this.startPolling();
        this.setLive(false);
        global.setTimeout(() => this.startConnection(), 30000);
      });
  };

  ChatApp.prototype.isConnected = function () {
    return !!this.connection && this.connection.state === 'Connected';
  };

  /** Fire-and-forget hub call for ephemeral signals; losing one is harmless. */
  ChatApp.prototype.signal = function (method, arg) {
    if (!this.isConnected()) return;
    try {
      const pending = this.connection.invoke(method, arg);
      if (pending && typeof pending.catch === 'function') pending.catch(() => {});
    } catch (_) { /* ignore */ }
  };

  ChatApp.prototype.markOffline = function () {
    this.offlineGeneration += 1;
    if (!this.offlineSince) this.offlineSince = new Date();
  };

  /** While the live connection is down, keep badges and open windows roughly current. */
  ChatApp.prototype.startPolling = function () {
    if (this.pollTimer || this.stopped) return;
    this.markOffline();
    this.pollTimer = global.setInterval(() => {
      this.refreshContacts();
      this.refreshGroups();
      this.windows.forEach((w) => this.loadLatest(w));
      this.syncUnsent();
    }, POLL_MS);
  };

  /**
   * Unsends (and file removals) that happened while no live event could arrive: history catch-up
   * only fetches newer messages, so an already-loaded message that was unsent meanwhile would keep
   * its text, and a removed file its card.
   */
  /**
   * The answer of an optional catch-up request, or `fallback` when the server has no such
   * endpoint (404/405: an older server, or the feature switched off since this page loaded).
   * Without it, one missing list failed the whole catch-up, so it never finished and was
   * retried for as long as the page stayed open.
   */
  async function notThere(pending, fallback) {
    try {
      return await pending;
    } catch (error) {
      if (error && (error.status === 404 || error.status === 405)) return fallback;
      throw error;
    }
  }

  ChatApp.prototype.syncUnsent = async function (done) {
    if (!this.offlineSince || this.stopped) return;
    if (this.unsentRetry) {
      global.clearTimeout(this.unsentRetry);
      this.unsentRetry = null;
    }
    const generation = this.offlineGeneration;
    const fileEventsBefore = this.fileEventSeq;
    const changedSince = (id) => (this.fileEventAt.get(id) || 0) > fileEventsBefore;
    const since = new Date(this.offlineSince.getTime() - UNSENT_LOOKBACK_MS);
    const base = `/unsent?since=${encodeURIComponent(since.toISOString())}`;
    try {
      // Read every page: the watermark is only cleared once nothing was skipped.
      const ids = [];
      let before = null;
      for (let guard = 0; guard < 200; guard += 1) {
        // An older server (or one rolled back) has no such list: nothing to catch up from it.
        const page = await notThere(this.request('GET', before ? `${base}&before=${before}` : base), { ids: [], hasMore: false });
        ids.push(...page.ids);
        if (!page.hasMore || !page.ids.length) break;
        before = Math.min(...page.ids);
      }
      ids.forEach((id) => this.unsentIds.add(id));
      // A file removed or restored live while these answers were on their way keeps that state.
      // Attachments switched off since this page loaded answer 404: no files to catch up.
      const removed = (this.attachments.enabled ? await notThere(this.removedFilesSince(since), []) : [])
        .filter((file) => !changedSince(file.attachmentId));
      removed.forEach((file) => {
        this.restoredFiles.delete(file.attachmentId);
        this.removedFiles.set(file.attachmentId, { id: file.attachmentId, isRemoved: true, removalReason: file.removalReason || null });
      });
      // A file this page remembers as removed may have been restored meanwhile (undo window):
      // ask after the rest, and bring back any that are kept again.
      const fresh = new Set(removed.map((file) => file.attachmentId));
      const remembered = Array.from(this.removedFiles.keys()).filter((id) => !fresh.has(id));
      for (let start = 0; start < remembered.length; start += 500) {
        const states = await notThere(this.request('GET', `/attachments/current?ids=${remembered.slice(start, start + 500).join(',')}`), []);
        states
          .filter((state) => !state.attachment.isRemoved && !changedSince(state.attachment.id))
          .forEach((state) => this.onAttachmentRestored(state));
      }
      if (ids.length || removed.length) {
        this.windows.forEach((w) => this.renderMessages(w, { stickToBottom: false }));
        if (this.page) this.page.refreshResults();
      }
      // Edits and reactions missed on messages already on screen (history catch-up only fetches
      // newer messages): on every poll while the live connection is down, and once more when it
      // is back. A failure retries with the next poll, or with the rest of the final catch-up.
      await this.refreshLoaded();
      // Live again: events cover the rest, unless the connection dropped again while this ran
      // (that outage still needs its own catch-up).
      const stillLive = !this.connection || this.isConnected();
      if (done && generation === this.offlineGeneration && stillLive) this.offlineSince = null;
    } catch (_) {
      // While polling, the next poll tries again. Once live again nothing else would, so keep
      // retrying until the catch-up succeeds (one timer at a time).
      if (done && !this.stopped) {
        this.unsentRetry = global.setTimeout(() => this.syncUnsent(true), UNSENT_RETRY_MS);
      }
    }
  };

  /**
   * Asks the server for the current state of every message this page has loaded and shows any
   * that changed (edited, reactions, mentions, unsent). An older server without the endpoint
   * answers 404: nothing to do.
   */
  ChatApp.prototype.refreshLoaded = async function () {
    const ids = new Set();
    this.windows.forEach((win) => {
      win.messages.concat(win.heldLive || []).forEach((m) => {
        if (m.id && !m.eventKind && !m.isUnsent) ids.add(m.id);
      });
    });
    const all = Array.from(ids);
    for (let start = 0; start < all.length; start += 500) {
      let current;
      const eventsBefore = this.messageEventSeq;
      try {
        current = await this.request('GET', `/messages/current?ids=${all.slice(start, start + 500).join(',')}`);
      } catch (error) {
        if (error && (error.status === 404 || error.status === 405)) return;
        throw error;
      }
      const fresh = new Map();
      // A part that changed live while this answer was on its way keeps its live content.
      for (const message of this.settleFetched(Array.isArray(current) ? current : [], eventsBefore)) {
        if (message.isUnsent) this.unsentIds.add(message.id); // applied on the redraw below
        else if (!this.unsentIds.has(message.id)) fresh.set(message.id, message);
      }
      // One redraw per window that holds any of them.
      this.windows.forEach((win) => {
        const held = win.messages.filter((m) => fresh.has(m.id)).map((m) => fresh.get(m.id));
        const live = (win.heldLive || []).some((m) => fresh.has(m.id));
        const unsent = win.messages.some((m) => m.id && this.unsentIds.has(m.id) && !m.isUnsent);
        if (!held.length && !live && !unsent) return;
        if (held.length) win.messages = mergeMessages(win.messages, held);
        if (live) win.heldLive = win.heldLive.map((m) => fresh.get(m.id) || m);
        this.renderMessages(win, { stickToBottom: false });
      });
    }
  };

  /** Every page of files removed since a time (see syncUnsent). */
  ChatApp.prototype.removedFilesSince = async function (since) {
    const base = `/attachments/removed?since=${encodeURIComponent(since.toISOString())}`;
    const files = [];
    let before = null;
    for (let guard = 0; guard < 200; guard += 1) {
      const page = await this.request('GET', before ? `${base}&before=${before}` : base);
      files.push(...page.files);
      if (!page.hasMore || !page.files.length) break;
      before = Math.min(...page.files.map((f) => f.attachmentId));
    }
    return files;
  };

  /**
   * The live connection dropped (false) or is back (true). A drop shows "Reconnecting…" in the
   * contact list and every window once it has lasted a few seconds (a blip shows nothing);
   * messages keep coming every 30 seconds meanwhile.
   */
  ChatApp.prototype.setLive = function (live) {
    if (live) {
      if (this.offlineTimer) global.clearTimeout(this.offlineTimer);
      this.offlineTimer = null;
      const wasShown = this.offlineShown;
      this.offlineShown = false;
      this.renderConnection();
      if (wasShown) this.announce('Chat is connected again.');
      return;
    }
    if (this.offlineShown || this.offlineTimer) return;
    this.offlineTimer = global.setTimeout(() => {
      this.offlineTimer = null;
      if (this.stopped || this.isConnected()) return;
      this.offlineShown = true;
      this.renderConnection();
      this.announce('Chat lost its connection. Trying again; new messages will still arrive.');
    }, OFFLINE_NOTICE_MS);
  };

  /** `extra`: a window being built, not yet among this.windows. */
  ChatApp.prototype.renderConnection = function (extra) {
    const text = 'Reconnecting… New messages may take up to 30 seconds to appear.';
    const notes = [this.offlineNote].concat(Array.from(this.windows.values(), (w) => w.offline), extra ? [extra.offline] : []);
    notes.filter(Boolean).forEach((note) => {
      note.hidden = !this.offlineShown;
      if (this.offlineShown && note.textContent !== text) {
        note.replaceChildren(icon('wifi-off'), global.document.createTextNode(` ${text}`));
      }
    });
  };

  ChatApp.prototype.resync = function () {
    this.setLive(true);
    if (this.pollTimer) {
      global.clearInterval(this.pollTimer);
      this.pollTimer = null;
    }
    // A new connection starts as active on the server; repeat this tab's idle state.
    if (this.away) this.signal('SetAway', true);
    this.syncUnsent(true);
    this.refreshContacts();
    this.refreshGroups();
    // Mute or do not disturb may have changed on another computer while this one was cut off.
    this.loadSettings();
    this.windows.forEach((w) => this.loadLatest(w));
  };

  // ----- away ------------------------------------------------------------------------

  ChatApp.prototype.watchActivity = function () {
    let last = 0;
    const note = () => {
      const now = Date.now();
      if (now - last < 1000) return; // mousemove fires constantly
      last = now;
      this.noteActivity();
    };
    ['pointerdown', 'keydown', 'mousemove', 'wheel', 'touchstart'].forEach((type) =>
      document.addEventListener(type, note, { passive: true, capture: true }));
    // Audio may only start after a gesture; unlock on the first one.
    const unlock = () => this.chime.unlock();
    ['pointerdown', 'keydown'].forEach((type) => document.addEventListener(type, unlock, { capture: true }));
    this.idleTimer = global.setInterval(() => this.checkIdle(), IDLE_CHECK_MS);
  };

  ChatApp.prototype.noteActivity = function () {
    this.lastActivity = Date.now();
    if (this.away) this.setAway(false);
  };

  ChatApp.prototype.checkIdle = function (now) {
    const idle = (now || Date.now()) - this.lastActivity >= IDLE_MS;
    if (idle !== this.away) this.setAway(idle);
  };

  ChatApp.prototype.setAway = function (away) {
    this.away = away;
    this.signal('SetAway', away);
  };

  // Parts that live in their own files (chat/discuss.js, chat/notify.js, chat/catchup.js) and are called from
  // the others. A page rendered by the previous build lists only the scripts it knew, and the
  // browser may fetch this newer file for it; chat then runs without those parts instead of
  // failing. The files replace these when they load.
  ['attachDiscussButtons', 'detachDiscussButtons', 'renderRecord', 'renderRecordHint', 'closeDiscussMenu',
    'buildPopupToggle', 'buildPopupOffer', 'renderPopup', 'popup', 'closePopups',
    'buildCatchUpEntry', 'renderCatchUpEntry', 'openCatchUp', 'closeCatchUp',
  ].forEach((name) => { ChatApp.prototype[name] = function () { return null; }; });
  ChatApp.prototype.withRecord = function (win, text) { return text; };

  global.PMChatParts.ChatApp = ChatApp;
})(window);
