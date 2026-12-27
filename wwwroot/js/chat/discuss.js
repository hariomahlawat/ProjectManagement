// "Discuss this record" (docs/chat.md): a button on a record's page opens a chat with that
// record attached. The attached record travels as its link, on a line of its own after the
// words; the reader's page shows it as the record's card (chat/conversation.js), and only to
// someone who may open the record (GET {api}/previews decides, as for any link). Nothing about
// the conversation is stored with the record.
//
// A page offers it with:  <button hidden data-chat-discuss data-chat-link="/Projects/Overview/12"
//   data-chat-title="…" data-chat-kind="project">. The button stays hidden unless chat runs for
// this person. People marked data-chat-user on the same page are the ones suggested.
(function (global) {
  'use strict';

  const document = global.document;
  const { ChatApp, PREVIEW_KINDS, recentConversations, groupKey, el, icon, avatar, groupAvatar, setPresence, statusText, peopleCount } = global.PMChatParts;

  const SUGGESTED_MAX = 4;
  const RECENT_OFFERED = 3;

  /** A record a page may offer: a path on this site (with its query), a title, a known kind. */
  function recordFrom(link, title, kind) {
    if (typeof link !== 'string' || !link.startsWith('/') || link.startsWith('//') || link.length > 400) return null;
    const name = typeof title === 'string' ? title.trim().slice(0, 200) : '';
    if (!name) return null;
    return { link, title: name, kind: Object.prototype.hasOwnProperty.call(PREVIEW_KINDS, kind) ? kind : '' };
  }

  /** Shows the Discuss buttons of a page and wires them. Safe to call repeatedly. */
  ChatApp.prototype.attachDiscussButtons = function (scope) {
    if (this.stopped) return;
    scope.querySelectorAll('[data-chat-discuss]').forEach((button) => {
      if (button.dataset.chatDiscussReady) return;
      const record = recordFrom(button.dataset.chatLink, button.dataset.chatTitle, button.dataset.chatKind);
      if (!record) return;
      button.dataset.chatDiscussReady = '1';
      button.hidden = false;
      button.setAttribute('aria-haspopup', 'dialog');
      button.setAttribute('aria-expanded', 'false');
      button.addEventListener('click', (event) => {
        event.preventDefault();
        if (this.discussMenu && this.discussMenu.button === button) this.closeDiscussMenu(true);
        else this.openDiscussMenu(button, record);
      });
    });
  };

  /** Chat has stopped on this page: the buttons would open nothing, so they go. */
  ChatApp.prototype.detachDiscussButtons = function () {
    this.closeDiscussMenu(false);
    this.recordForNext = null;
    document.querySelectorAll('[data-chat-discuss]').forEach((button) => { button.hidden = true; });
  };

  /** The people named on the record's page (data-chat-user), whom chat can reach, each once. */
  ChatApp.prototype.suggestedFor = function (button) {
    const scope = button.closest('[data-chat-record]') || document;
    const found = [];
    scope.querySelectorAll('[data-chat-user]').forEach((node) => {
      const contact = this.contacts.get(node.dataset.chatUser);
      if (!contact || !contact.isActive || contact.userId === this.me) return;
      if (found.length < SUGGESTED_MAX && !found.some((f) => f.contact === contact)) {
        found.push({ contact, role: (node.dataset.chatRole || '').trim() });
      }
    });
    return found;
  };

  ChatApp.prototype.openDiscussMenu = function (button, record) {
    this.closeDiscussMenu(false);
    if (this.stopped) return;
    const menu = el('div', 'pm-chat-discuss');
    menu.setAttribute('role', 'dialog');
    menu.setAttribute('aria-label', `Chat about ${record.title}`);
    menu.append(el('div', 'pm-chat-discuss__title', 'Chat with'));
    const list = el('div', 'pm-chat-discuss__list');
    const choose = (key) => {
      this.closeDiscussMenu(false);
      const win = this.openWindow(key, { focus: true });
      if (win) this.attachRecord(win, record);
    };
    const row = (face, name, about, key) => {
      const item = el('button', 'pm-chat-discuss__item');
      item.type = 'button';
      const text = el('span', 'pm-chat-discuss__text');
      text.append(el('strong', null, name), el('span', null, about));
      item.append(face, text);
      item.addEventListener('click', () => choose(key));
      list.append(item);
    };
    const suggested = this.suggestedFor(button);
    suggested.forEach(({ contact, role }) => {
      const face = avatar(contact);
      setPresence(face, contact);
      row(face, contact.displayName, role ? `${role} · ${statusText(contact)}` : statusText(contact), contact.userId);
    });
    // Then the conversations the person is in the middle of, which is where a record often goes.
    const taken = new Set(suggested.map((s) => s.contact.userId));
    recentConversations(Array.from(this.contacts.values()), Array.from(this.groups.values()), RECENT_OFFERED + taken.size)
      // Not someone already suggested, and not an account that can no longer be written to.
      .filter((entry) => !(entry.contact && (taken.has(entry.contact.userId) || !entry.contact.isActive)))
      .slice(0, RECENT_OFFERED)
      .forEach((entry) => {
        if (entry.group) {
          row(groupAvatar(entry.group.title), entry.group.title, `Group · ${peopleCount(entry.group.memberCount)}`, groupKey(entry.group.id));
        } else {
          const face = avatar(entry.contact);
          setPresence(face, entry.contact);
          row(face, entry.contact.displayName, statusText(entry.contact), entry.contact.userId);
        }
      });
    const other = el('button', 'pm-chat-discuss__item pm-chat-discuss__other');
    other.type = 'button';
    const plus = el('span', 'pm-chat-discuss__plus');
    plus.append(icon('search'));
    const otherText = el('span', 'pm-chat-discuss__text');
    otherText.append(el('strong', null, 'Someone else…'), el('span', null, 'Search people and groups'));
    other.append(plus, otherText);
    other.addEventListener('click', () => {
      this.closeDiscussMenu(false);
      // The next conversation opened from the chat list takes the record.
      this.toggleBuddy(true);
      this.recordForNext = record;
      this.renderRecordHint();
      if (this.search) this.search.focus();
    });
    list.append(other);
    menu.append(list);

    // Under the button, kept inside the window's width.
    document.body.append(menu);
    const at = button.getBoundingClientRect();
    const width = menu.offsetWidth || 280;
    const left = Math.max(8, Math.min(at.left, (global.innerWidth || 1280) - width - 8));
    menu.style.left = `${left + (global.scrollX || 0)}px`;
    menu.style.top = `${at.bottom + 6 + (global.scrollY || 0)}px`;

    const onKey = (event) => {
      if (event.key === 'Escape') {
        event.stopPropagation();
        this.closeDiscussMenu(true);
        return;
      }
      // The keyboard stays in the menu while it is open: Tab and the arrows go round its rows.
      const stops = Array.from(menu.querySelectorAll('button'));
      const at = stops.indexOf(document.activeElement);
      let next = -1;
      if (event.key === 'ArrowDown' || (event.key === 'Tab' && !event.shiftKey)) next = (at + 1) % stops.length;
      else if (event.key === 'ArrowUp' || (event.key === 'Tab' && event.shiftKey)) next = (at - 1 + stops.length) % stops.length;
      else if (event.key === 'Home') next = 0;
      else if (event.key === 'End') next = stops.length - 1;
      if (next < 0 || !stops.length) return;
      event.preventDefault();
      stops[next].focus();
    };
    const onOutside = (event) => {
      if (!menu.contains(event.target) && !button.contains(event.target)) this.closeDiscussMenu(false);
    };
    menu.addEventListener('keydown', onKey);
    document.addEventListener('mousedown', onOutside, true);
    button.setAttribute('aria-expanded', 'true');
    this.discussMenu = { menu, button, onOutside };
    const first = list.querySelector('button');
    if (first) first.focus();
  };

  ChatApp.prototype.closeDiscussMenu = function (returnFocus) {
    const open = this.discussMenu;
    if (!open) return;
    this.discussMenu = null;
    document.removeEventListener('mousedown', open.onOutside, true);
    open.menu.remove();
    open.button.setAttribute('aria-expanded', 'false');
    if (returnFocus) open.button.focus();
  };

  /** In the chat list, while a record waits for its conversation: what is being asked, and a way out. */
  ChatApp.prototype.renderRecordHint = function () {
    if (!this.search || !this.search.parentNode) return;
    if (!this.recordHint) {
      this.recordHint = el('div', 'pm-chat__record-hint');
      this.recordHint.setAttribute('role', 'status');
      this.search.parentNode.insertBefore(this.recordHint, this.search.nextSibling);
    }
    const hint = this.recordHint;
    hint.replaceChildren();
    hint.hidden = !this.recordForNext;
    if (!this.recordForNext) return;
    const cancel = el('button', 'btn btn-link btn-sm p-0', 'Cancel');
    cancel.type = 'button';
    cancel.addEventListener('click', () => {
      this.recordForNext = null;
      this.renderRecordHint();
    });
    hint.append(el('span', null, `Choose who to chat with about "${this.recordForNext.title}".`), cancel);
  };

  /** Puts a record on a conversation's message box: it goes with the next message sent there. */
  ChatApp.prototype.attachRecord = function (win, record) {
    const view = this.viewFor(win);
    view.record = record ? recordFrom(record.link, record.title, record.kind) : null;
    this.renderRecord(view);
    this.saveKeptSoon();
    if (view.record) {
      this.announce(`${view.record.title} is attached. Type your message and send.`);
      view.input.focus();
    }
  };

  /** The attached record, above the message box, with a way to take it off again. */
  ChatApp.prototype.renderRecord = function (win) {
    if (!win.recordBar) {
      win.recordBar = el('div', 'pm-chat__record');
      win.recordBar.hidden = true;
      win.node.insertBefore(win.recordBar, win.form);
    }
    const bar = win.recordBar;
    bar.replaceChildren();
    bar.hidden = !win.record;
    if (!win.record) return;
    const text = el('span', 'pm-chat__record-text');
    text.append(el('span', 'pm-chat__record-kind', PREVIEW_KINDS[win.record.kind] || 'PRISM'), el('strong', null, win.record.title));
    const remove = el('button', 'pm-chat__icon-btn');
    remove.type = 'button';
    remove.title = 'Do not attach';
    remove.setAttribute('aria-label', `Do not attach ${win.record.title}`);
    remove.append(icon('x-lg'));
    remove.addEventListener('click', () => {
      this.attachRecord(win, null);
      win.input.focus();
    });
    bar.append(icon('paperclip'), text, remove);
  };

  /**
   * The text that is sent: the words, then the record on a line of its own, as its path on
   * this site without the host. People may reach PRISM by different addresses (a name, an IP
   * address); a path opens, and gets its card, on whichever one the reader uses.
   */
  ChatApp.prototype.withRecord = function (win, text) {
    if (!win.record) return text;
    const address = win.record.link;
    return text ? `${text}\n${address}` : address;
  };

  global.PMChatParts.recordFrom = recordFrom;
})(window);
