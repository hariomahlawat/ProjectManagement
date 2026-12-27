// A pop-up on the computer when a message arrives and PRISM is not the window in front
// (docs/chat.md). It is the browser's own notification: nothing leaves the LAN and no service
// is involved. The pop-up names who wrote, never what they wrote, because it stays on screen
// for a few seconds where others may see it.
//
// It is a choice per browser, like the sound: the browser's permission is per browser anyway.
// The person is offered it once in the chat list and can switch it from the list's header.
// Where the browser has no notifications, or PRISM is not opened over https, none of this shows.
(function (global) {
  'use strict';

  const document = global.document;
  const { ChatApp, el, settingRow, setSettingRow } = global.PMChatParts;

  const CLAIM_WAIT_MS = 250; // a hidden tab waits, so the tab in front can say "the person is here"
  const NOTE_MS = 12000;
  const CLAIMS_KEPT = 60; // message ids remembered as answered for, across this browser's tabs

  /** True when this browser can show a notification for this page. */
  ChatApp.prototype.popupSupported = function () {
    return typeof global.Notification === 'function' && global.isSecureContext !== false;
  };

  /** 'on', 'off', or null when the person has not been asked on this browser. */
  ChatApp.prototype.popupChoice = function () {
    try {
      const value = global.localStorage.getItem(this.popupKey);
      return value === 'on' || value === 'off' ? value : null;
    } catch (_) {
      return this.popupChoiceInMemory || null;
    }
  };

  ChatApp.prototype.storePopupChoice = function (value) {
    this.popupChoiceInMemory = value;
    try { global.localStorage.setItem(this.popupKey, value); } catch (_) { /* this page only */ }
  };

  ChatApp.prototype.popupOn = function () {
    return this.popupSupported() && this.popupChoice() === 'on' && global.Notification.permission === 'granted';
  };

  /** The browser's question, as a promise in old and new browsers alike. */
  function askBrowser() {
    return new Promise((resolve) => {
      try {
        const answer = global.Notification.requestPermission(resolve);
        if (answer && typeof answer.then === 'function') answer.then(resolve, () => resolve('default'));
      } catch (_) {
        resolve('default');
      }
    });
  }

  /** Turns the pop-up on (asking the browser if it has not been asked) or off. */
  ChatApp.prototype.setPopup = async function (on) {
    if (!this.popupSupported()) return;
    if (!on) {
      this.storePopupChoice('off');
      this.closePopups();
      this.popupNoteText('');
      this.renderPopup();
      return;
    }
    let permission = global.Notification.permission;
    if (permission === 'default') permission = await askBrowser();
    if (this.stopped) return;
    if (permission === 'granted') {
      // What it will look like, and proof that this browser shows it. Some allow notifications
      // yet refuse to make one from a page (a phone's browser): then it is not on.
      if (this.showPopup('prism-chat-sample', 'PRISM chat', 'This is how a new message will show.', null)) {
        this.storePopupChoice('on');
        this.popupCannot = false;
        this.popupNoteText('');
      } else {
        this.storePopupChoice('off');
        this.popupCannot = true; // its row in Chat settings says so for as long as this page lasts
        this.popupNoteText('This browser cannot show pop-ups from PRISM. The sound and the count on the chat button still tell you.');
      }
    } else if (permission === 'denied') {
      // The browser will not ask again; only its own site settings can change that.
      this.storePopupChoice('off');
      this.popupNoteText('This browser is set to block pop-ups from PRISM. Allow notifications for this site in the browser (the padlock beside the address), then turn this on again.');
    }
    // 'default': the browser's question was closed without an answer. Nothing is decided.
    this.renderPopup();
  };

  /** Its row in Chat settings. Built with the chat list (chat/dock.js); absent where unsupported. */
  ChatApp.prototype.buildPopupToggle = function (settings) {
    if (!this.popupSupported()) return;
    this.popupToggle = settingRow('app', 'Pop-up on this computer', 'When PRISM is not in front');
    this.popupToggle.addEventListener('click', () => this.setPopup(!this.popupOn()));
    settings.append(this.popupToggle);
    this.popupNote = el('p', 'pm-chat__dnd-note pm-chat__popup-note');
    this.popupNote.setAttribute('role', 'status');
    this.popupNote.hidden = true;
  };

  /** The one-time offer at the top of the chat list. */
  ChatApp.prototype.buildPopupOffer = function () {
    if (!this.popupSupported()) return null;
    const card = el('section', 'pm-chat__offer');
    card.setAttribute('aria-label', 'Pop-up for new messages');
    card.append(
      el('h3', 'pm-chat__offer-title', 'Never miss a message'),
      el('p', 'pm-chat__offer-text', 'See a small pop-up on this computer when a message arrives and PRISM is not the window in front. It shows who wrote, not what.'),
    );
    const actions = el('div', 'pm-chat__offer-actions');
    const yes = el('button', 'btn btn-primary btn-sm', 'Turn on');
    yes.type = 'button';
    yes.addEventListener('click', async () => {
      yes.disabled = true;
      await this.setPopup(true);
      yes.disabled = false;
      // Closed without an answer: asked, and it can still be turned on from Chat settings.
      if (this.popupChoice() === null) this.storePopupChoice('off');
      this.renderPopup();
      if (this.search) this.search.focus();
    });
    const no = el('button', 'btn btn-outline-secondary btn-sm', 'Not now');
    no.type = 'button';
    no.addEventListener('click', () => {
      this.storePopupChoice('off');
      this.renderPopup();
      this.announce('You can turn the pop-up on later from Chat settings, the gear at the top of the chat list.');
      if (this.search) this.search.focus();
    });
    actions.append(yes, no);
    card.append(actions);
    this.popupOffer = card;
    return card;
  };

  ChatApp.prototype.renderPopup = function () {
    if (this.popupToggle) {
      const on = this.popupOn();
      // Why the switch will not go on is said in its own row: the note under the header is
      // behind the open settings.
      const hint = on ? 'When PRISM is not in front'
        : global.Notification.permission === 'denied'
          ? 'Blocked by this browser. Allow notifications for PRISM (the padlock beside the address), then turn this on.'
          : this.popupCannot ? 'This browser cannot show pop-ups from PRISM.' : 'When PRISM is not in front';
      this.popupToggle.classList.toggle('is-refused', !on && hint !== 'When PRISM is not in front');
      setSettingRow(this.popupToggle, { icon: on ? 'app-indicator' : 'app', on, hint });
    }
    if (this.popupOffer) {
      // Offered until answered on this browser; never when the browser already refuses.
      this.popupOffer.hidden = this.popupChoice() !== null || global.Notification.permission === 'denied';
    }
  };

  ChatApp.prototype.popupNoteText = function (text) {
    if (!this.popupNote) return;
    if (this.popupNoteTimer) global.clearTimeout(this.popupNoteTimer);
    this.popupNote.textContent = text;
    this.popupNote.hidden = !text;
    if (text) this.popupNoteTimer = global.setTimeout(() => { this.popupNote.hidden = true; }, NOTE_MS);
  };

  /**
   * Called for every new message from someone else. Several tabs get the same push: the tab in
   * front (the person is looking at PRISM) claims the message so no other tab pops up for it; a
   * tab in the background waits a moment, then the first to claim shows the one pop-up.
   * `quiet`: do not disturb, or a muted group without a mention.
   */
  ChatApp.prototype.popup = function (message, key, contact, group, quiet) {
    if (!this.popupSupported()) return;
    // By message id, not "the highest so far": two people's messages can be pushed out of
    // order, and the later push must not be taken for one already answered.
    const claim = () => {
      try {
        let ids = [];
        try { ids = JSON.parse(global.localStorage.getItem(this.poppedKey) || '[]'); } catch (_) { /* an older value */ }
        if (!Array.isArray(ids)) ids = [];
        if (ids.includes(message.id)) return false;
        ids.push(message.id);
        global.localStorage.setItem(this.poppedKey, JSON.stringify(ids.slice(-CLAIMS_KEPT)));
      } catch (_) { /* no storage: this tab decides alone */ }
      return true;
    };
    const inFront = () => document.visibilityState === 'visible' && document.hasFocus();
    if (inFront()) {
      claim();
      return;
    }
    if (quiet || !this.popupOn()) return;
    const mentioned = Array.isArray(message.mentionedUserIds) && message.mentionedUserIds.includes(this.me);
    const title = group
      ? `${this.nameOf(message.senderUserId)} in ${group.title}`
      : (contact ? contact.displayName : 'PRISM chat');
    global.setTimeout(() => {
      if (this.stopped) return;
      if (inFront()) {
        // The person came back while this waited: nothing to pop up, here or in another tab.
        claim();
        return;
      }
      if (!this.popupOn() || !claim()) return;
      this.showPopup(`prism-chat-${key}`, title, mentioned ? 'Mentioned you' : 'New message', key);
    }, CLAIM_WAIT_MS);
  };

  /**
   * One pop-up per conversation: the same tag replaces the earlier one instead of piling up.
   * Answers whether the browser made it.
   */
  ChatApp.prototype.showPopup = function (tag, title, body, key) {
    let note;
    try {
      const image = document.querySelector('link[rel="icon"][sizes="32x32"]');
      // silent: PRISM's own chime is the sound, and it follows the sound switch.
      note = new global.Notification(title, { body, tag, silent: true, icon: image ? image.href : undefined });
    } catch (_) {
      return false; // e.g. a browser that only allows notifications from a service worker
    }
    if (!this.popups) this.popups = new Map();
    this.popups.set(tag, note);
    note.onclick = () => {
      try { global.focus(); } catch (_) { /* the browser decides */ }
      if (key) this.openWindow(key, { focus: true });
      note.close();
    };
    note.onclose = () => { if (this.popups.get(tag) === note) this.popups.delete(tag); };
    return true;
  };

  /** Back in PRISM: what the pop-ups said is on screen now. */
  ChatApp.prototype.closePopups = function () {
    if (!this.popups) return;
    Array.from(this.popups.values()).forEach((note) => { try { note.close(); } catch (_) { /* already gone */ } });
    this.popups.clear();
  };
})(window);
