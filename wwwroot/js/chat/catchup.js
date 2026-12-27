// Catch up (docs/chat.md): one view of what waited for the person, most important first:
// unread messages that mention them, questions put to them directly that have no answer yet,
// then every unread conversation. Offered in the chat list when a lot has waited, and always
// on the Messages page.
//
// The unread conversations come from the lists this page already holds. Mentions and questions
// come from GET {api}/catch-up, which reads only the person's own conversations. "Waiting for
// your answer" is a guess (a message ending in a question mark with nothing from the person
// after it) and the view says so. Nothing is summarised or rewritten.
(function (global) {
  'use strict';

  const document = global.document;
  const { ChatApp, ARM_MS, groupKey, shortStamp, el, icon, iconButton, avatar, groupAvatar, setPresence, previewWords } = global.PMChatParts;

  const OFFER_CHATS = 3; // unread in this many conversations...
  const OFFER_MESSAGES = 10; // ...or this many unread messages, and the chat list offers Catch up

  ChatApp.prototype.hasCatchUp = true; // chat/page.js shows its button only with this file

  /** The conversations with something unread, newest first. */
  ChatApp.prototype.unreadConversations = function () {
    const rows = [];
    this.contacts.forEach((c) => {
      if (c.unreadCount > 0) rows.push({ key: c.userId, contact: c, entry: c });
    });
    this.groups.forEach((g) => {
      if ((g.unreadCount || 0) > 0) rows.push({ key: groupKey(g.id), group: g, entry: g });
    });
    return rows.sort((a, b) => String(b.entry.lastMessageUtc || '').localeCompare(String(a.entry.lastMessageUtc || '')));
  };

  function unreadLine(rows) {
    const messages = rows.reduce((sum, r) => sum + (r.entry.unreadCount || 0), 0);
    return `${messages} unread in ${rows.length} ${rows.length === 1 ? 'chat' : 'chats'}`;
  }

  /** The card at the top of the chat list. Built with the list (chat/dock.js). */
  ChatApp.prototype.buildCatchUpEntry = function () {
    const card = el('div', 'pm-chat__catchup-entry');
    card.hidden = true;
    const text = el('span', 'pm-chat__catchup-entry-text');
    this.catchUpEntryLine = el('span');
    text.append(el('strong', null, 'Catch up'), this.catchUpEntryLine);
    const open = el('button', 'btn btn-primary btn-sm', 'Open');
    open.type = 'button';
    open.addEventListener('click', () => this.openCatchUp(open));
    card.append(text, open);
    this.catchUpEntry = card;
    return card;
  };

  /** Shown when a lot has waited; not while the person is searching the list. */
  ChatApp.prototype.renderCatchUpEntry = function () {
    if (!this.catchUpEntry) return;
    const rows = this.unreadConversations();
    const messages = rows.reduce((sum, r) => sum + (r.entry.unreadCount || 0), 0);
    const searching = !!(this.search && this.search.value.trim());
    const offer = !searching && (rows.length >= OFFER_CHATS || messages >= OFFER_MESSAGES);
    // Not while focus is on its button: hiding that would drop the keyboard's place.
    if (!offer && this.catchUpEntry.contains(document.activeElement)) return;
    this.catchUpEntry.hidden = !offer;
    if (offer) this.catchUpEntryLine.textContent = unreadLine(rows);
  };

  ChatApp.prototype.openCatchUp = function (opener) {
    if (this.stopped) return;
    this.closeCatchUp(false);
    const shade = el('div', 'pm-chat-catchup');
    const panel = el('section', 'pm-chat-catchup__panel');
    panel.setAttribute('role', 'dialog');
    panel.setAttribute('aria-modal', 'true');
    panel.setAttribute('aria-labelledby', 'pm-chat-catchup-title');
    const head = el('header', 'pm-chat-catchup__head');
    const titles = el('div');
    const title = el('h2', 'pm-chat-catchup__title', 'Catch up');
    title.id = 'pm-chat-catchup-title';
    const sub = el('p', 'pm-chat-catchup__sub');
    titles.append(title, sub);
    const close = iconButton('x-lg', 'Close');
    close.addEventListener('click', () => this.closeCatchUp(true));
    head.append(titles, close);
    const body = el('div', 'pm-chat-catchup__body');
    const foot = el('footer', 'pm-chat-catchup__foot');
    panel.append(head, body, foot);
    shade.append(panel);

    shade.addEventListener('mousedown', (event) => { if (event.target === shade) this.closeCatchUp(true); });
    panel.addEventListener('keydown', (event) => {
      if (event.key === 'Escape') {
        event.stopPropagation();
        this.closeCatchUp(true);
        return;
      }
      if (event.key !== 'Tab') return;
      // Keep the keyboard inside the view while it is open.
      const stops = Array.from(panel.querySelectorAll('button:not([disabled])'));
      if (!stops.length) return;
      const first = stops[0];
      const last = stops[stops.length - 1];
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    });

    this.catchUp = { shade, panel, sub, body, foot, opener: opener || document.activeElement, extra: null, failed: false, seq: (this.catchUpSeq = (this.catchUpSeq || 0) + 1) };
    document.body.append(shade);
    this.renderCatchUp();
    close.focus();

    const view = this.catchUp;
    this.request('GET', '/catch-up').then((extra) => {
      if (this.catchUp !== view) return;
      view.extra = extra || { mentions: [], questions: [] };
      this.renderCatchUp();
    }, () => {
      // An older server has no such answer, or the request failed: the unread chats still show.
      if (this.catchUp !== view) return;
      view.failed = true;
      this.renderCatchUp();
    });
  };

  ChatApp.prototype.closeCatchUp = function (returnFocus) {
    const view = this.catchUp;
    if (!view) return;
    this.catchUp = null;
    if (view.armTimer) global.clearTimeout(view.armTimer);
    view.shade.remove();
    if (returnFocus && view.opener && view.opener.isConnected && typeof view.opener.focus === 'function') view.opener.focus();
  };

  /** Opens a conversation from the view: at a message when one is named, else at the latest. */
  ChatApp.prototype.openFromCatchUp = function (key, messageId) {
    this.closeCatchUp(false);
    if (this.page) {
      this.page.open(key, messageId || 0);
      return;
    }
    const win = this.openWindow(key, { focus: true });
    if (!win) return;
    if (messageId) this.loadAround(win, messageId);
    // A window left on an older slice (opened at a mention earlier) goes to the latest, where
    // the unread messages are, as the Messages page does.
    else if (win.hasNewer) this.jumpToLatest(win);
  };

  ChatApp.prototype.renderCatchUp = function () {
    const view = this.catchUp;
    if (!view) return;
    const now = new Date();
    const unread = this.unreadConversations();
    const keep = document.activeElement && view.panel.contains(document.activeElement) ? document.activeElement.dataset.catchupKey : null;

    const row = (face, name, meta, words, label, key, messageId, focusKey) => {
      const item = el('li', 'pm-chat-catchup__item');
      const text = el('div', 'pm-chat-catchup__text');
      const top = el('div', 'pm-chat-catchup__line');
      top.append(el('strong', null, name), el('span', 'pm-chat-catchup__meta', meta));
      text.append(top, el('p', 'pm-chat-catchup__words', words));
      const open = el('button', 'btn btn-outline-secondary btn-sm', label);
      open.type = 'button';
      open.dataset.catchupKey = focusKey;
      open.setAttribute('aria-label', `${label}: ${name}`);
      open.addEventListener('click', () => this.openFromCatchUp(key, messageId));
      item.append(face, text, open);
      return item;
    };
    const section = (title, count, note, items) => {
      const wrap = el('section', 'pm-chat-catchup__section');
      const heading = el('h3', 'pm-chat-catchup__heading', title);
      heading.append(el('span', 'pm-chat-catchup__count', String(count)));
      wrap.append(heading);
      if (note) wrap.append(el('p', 'pm-chat-catchup__note', note));
      const list = el('ul', 'pm-chat-catchup__list');
      list.setAttribute('role', 'list');
      list.append(...items);
      wrap.append(list);
      return wrap;
    };
    const personFace = (contact) => {
      const face = avatar(contact);
      setPresence(face, contact);
      return face;
    };

    const parts = [];
    const extra = view.extra;
    if (extra) {
      // Only what this page can name and open: a group or person it does not hold is left out.
      const mentions = (extra.mentions || []).filter((m) => this.groups.has(m.groupId) && !this.unsentIds.has(m.messageId));
      if (mentions.length) {
        parts.push(section('Mentions of you', mentions.length, '', mentions.map((m) => {
          const group = this.groups.get(m.groupId);
          return row(groupAvatar(group.title), group.title, `${this.nameOf(m.senderUserId)} · ${shortStamp(new Date(m.sentUtc), now)}`,
            m.body, 'Open', groupKey(group.id), m.messageId, `m${m.messageId}`);
        })));
      }
      const questions = (extra.questions || []).filter((q) => this.contacts.has(q.peerUserId) && !this.unsentIds.has(q.messageId));
      if (questions.length) {
        parts.push(section('Waiting for your answer', questions.length,
          'A guess: messages to you that end in a question mark and that you have not replied or reacted to.',
          questions.map((q) => {
            const contact = this.contacts.get(q.peerUserId);
            return row(personFace(contact), contact.displayName, shortStamp(new Date(q.sentUtc), now), q.body, 'Reply', contact.userId, 0, `q${q.messageId}`);
          })));
      }
    }
    if (unread.length) {
      parts.push(section('Unread chats', unread.length, '', unread.map((r) => {
        const name = r.group ? r.group.title : r.contact.displayName;
        const when = r.entry.lastMessageUtc ? ` · latest ${shortStamp(new Date(r.entry.lastMessageUtc), now)}` : '';
        const words = previewWords(r.entry.lastMessagePreview, global.location.origin) || '';
        return row(r.group ? groupAvatar(r.group.title) : personFace(r.contact), name, `${r.entry.unreadCount} unread${when}`, words, 'Open', r.key, 0, `u${r.key}`);
      })));
    }
    if (!extra && !view.failed) parts.push(el('p', 'pm-chat-catchup__empty', 'Looking for mentions and questions…'));
    // Never "all caught up" when the mentions and questions could not be asked for.
    if (view.failed) {
      parts.push(el('p', 'pm-chat-catchup__empty', unread.length
        ? 'Could not check for mentions and questions. Your unread chats are above.'
        : 'Could not check for mentions and questions. No chat has unread messages.'));
    } else if (!parts.length) parts.push(el('p', 'pm-chat-catchup__empty', 'You are all caught up.'));
    // What "Mark everything as read" covers: the chats listed here, up to the message shown.
    // Fixed while the button is armed, so nothing drawn after the first click slips in.
    if (!view.armed) view.listed = unread.filter((r) => r.entry.lastMessageId).map((r) => ({ key: r.key, upTo: r.entry.lastMessageId }));
    view.sub.textContent = unread.length ? unreadLine(unread) : 'Nothing unread';
    view.body.replaceChildren(...parts);

    // The footer: what opening does, and one way to clear the lot (armed first, like other
    // one-click actions in chat that cannot be taken back).
    const all = el('button', 'btn btn-outline-secondary btn-sm', view.armed ? 'Click again to mark all as read' : 'Mark everything as read');
    all.type = 'button';
    all.dataset.catchupKey = 'all';
    all.disabled = unread.length === 0 || !!view.marking;
    all.addEventListener('click', () => {
      if (!view.armed) {
        view.armed = true;
        view.armTimer = global.setTimeout(() => { view.armed = false; if (this.catchUp === view) this.renderCatchUp(); }, ARM_MS);
        this.renderCatchUp();
        return;
      }
      this.markEverythingRead(view);
    });
    view.foot.replaceChildren(el('span', 'pm-chat-catchup__meta', 'Opening a chat marks it read, as always.'), all);

    if (keep) {
      const again = Array.from(view.panel.querySelectorAll('[data-catchup-key]')).find((b) => b.dataset.catchupKey === keep);
      if (again && !again.disabled) again.focus(); else view.panel.querySelector('button').focus();
    }
  };

  /** Marks every unread conversation read up to its latest message. */
  ChatApp.prototype.markEverythingRead = async function (view) {
    if (view.armTimer) global.clearTimeout(view.armTimer);
    view.armed = false;
    view.marking = true;
    // Only what the view listed when the button was pressed: a chat that turned up since has
    // not been seen, and stays unread.
    const listed = new Map((view.listed || []).map((l) => [l.key, l.upTo]));
    this.renderCatchUp();
    const rows = this.unreadConversations().filter((r) => listed.has(r.key));
    const results = await Promise.all(rows.map((r) => {
      const path = r.group ? `/groups/${r.group.id}/read` : `/with/${encodeURIComponent(r.contact.userId)}/read`;
      // What is asked for now: a message arriving while this is on its way is not covered by
      // it and stays unread.
      const upTo = listed.get(r.key);
      return this.request('POST', path, { upToMessageId: upTo }).then(() => {
        const win = this.windows.get(r.key);
        if (win) win.lastReadId = Math.max(win.lastReadId || 0, upTo);
        if (r.entry.lastMessageId === upTo) {
          r.entry.unreadCount = 0;
          if (win) {
            win.unreadFromId = 0;
            win.attention = false;
            this.renderWindowState(win);
          }
        }
        // Otherwise something arrived meanwhile: the refresh below brings the server's count.
        return true;
      }, () => false);
    }));
    view.marking = false;
    if (this.stopped) return; // signed out meanwhile: nothing more to say or draw
    const failed = results.filter((ok) => !ok).length;
    this.renderContacts();
    const left = this.unreadTotal();
    if (left === 0) this.title.stop();
    this.announce(failed ? `${failed} ${failed === 1 ? 'chat' : 'chats'} could not be marked as read. Try again.`
      : left === 0 ? 'Everything is marked as read.' : 'The chats listed are marked as read.');
    if (this.catchUp === view) {
      // What was mentioned or asked has been seen now; questions stay, they still wait.
      if (view.extra && !failed) view.extra = { mentions: [], questions: view.extra.questions || [] };
      this.renderCatchUp();
    }
    // The lists' own numbers, in case a message arrived meanwhile.
    this.refreshContacts();
    this.refreshGroups();
  };
})(window);
