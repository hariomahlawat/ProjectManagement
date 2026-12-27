/*
 * PRISM chat, the contact list: people, groups, status message, New group, chat buttons next to names.
 * One of the chat scripts loaded in order by _ChatScripts.cshtml (see chat/core.js for the list and
 * the server contract). Shared helpers come from PMChatParts, set up by chat/core.js.
 */
(function (global) {
  'use strict';

  const document = global.document;
  const {
    ChatApp, GROUP_LIMIT, PICKER_MAX, RECENT_MAX, sortContacts, filterContacts, recentConversations, lastWhen, shortStamp, groupKey,
    peopleCount, el, focusKeyIn, refocus, icon, iconButton,
    avatar, groupAvatar, setPresence, statusText,
    countLabel, unreadBadge, previewWords, settingRow, setSettingRow,
  } = global.PMChatParts;

  // ----- buddy list ----------------------------------------------------------------

  ChatApp.prototype.buildDock = function () {
    const dock = el('div', 'pm-chat__dock');
    this.dock = dock;

    const buddy = el('section', 'pm-chat__buddy');
    buddy.setAttribute('aria-label', 'Chat list');
    const header = el('header', 'pm-chat__buddy-head');
    const title = el('div', 'pm-chat__buddy-title');
    title.append(el('span', null, 'Chat'));
    this.onlineCount = el('span', 'pm-chat__buddy-count');
    title.append(this.onlineCount);
    header.append(title);

    // Chat settings: sound, the pop-up and do not disturb, each with its name in words. One
    // button in the header opens them; three bare icons there were hard to tell apart.
    this.settingsMenu = el('div', 'pm-chat__settings');
    this.settingsMenu.hidden = true;
    this.settingsMenu.id = 'pm-chat-settings';
    this.settingsMenu.setAttribute('role', 'group');
    this.settingsMenu.setAttribute('aria-label', 'Chat settings');
    this.settingsToggle = iconButton('gear', 'Chat settings');
    this.settingsToggle.setAttribute('aria-expanded', 'false');
    this.settingsToggle.setAttribute('aria-controls', this.settingsMenu.id);
    this.settingsToggle.addEventListener('click', () => this.toggleSettings());
    this.settingsMenu.addEventListener('keydown', (event) => {
      if (event.key !== 'Escape') return;
      event.stopPropagation(); // not also the contact list's Esc
      this.toggleSettings(false);
      this.settingsToggle.focus();
    });
    // A click anywhere else puts the settings away. So does Tab out of them: left open, they
    // would cover whatever has the focus next. (The Messages page has a gear of its own.)
    const ofSettings = (node) => !!node && (this.settingsMenu.contains(node) || this.settingsToggle.contains(node)
      || !!(node.closest && node.closest('.pm-chat-page__settings')));
    document.addEventListener('pointerdown', (event) => {
      if (this.settingsMenu.hidden || ofSettings(event.target)) return;
      this.toggleSettings(false);
    });
    this.settingsMenu.addEventListener('focusout', (event) => {
      // No next element: the window itself lost the focus, and the settings stay as they are.
      if (!event.relatedTarget || ofSettings(event.relatedTarget)) return;
      this.toggleSettings(false);
    });

    this.soundToggle = settingRow('volume-up', 'Message sound', 'A chime for a new message');
    this.soundToggle.addEventListener('click', () => this.setSound(!this.soundOn));
    this.settingsMenu.append(this.soundToggle);
    this.renderSoundToggle();
    this.buildPopupToggle(this.settingsMenu); // chat/notify.js

    // Do not disturb: a choice of how long, or off.
    this.dndToggle = settingRow('bell', 'Do not disturb', 'Off', 'more');
    this.dndToggle.setAttribute('aria-expanded', 'false');
    this.dndMenu = el('div', 'pm-chat__dnd');
    this.dndMenu.hidden = true;
    this.dndMenu.id = 'pm-chat-dnd-menu';
    this.dndMenu.setAttribute('role', 'group');
    this.dndMenu.setAttribute('aria-label', 'Do not disturb');
    this.dndToggle.setAttribute('aria-controls', this.dndMenu.id);
    this.dndToggle.addEventListener('click', () => this.toggleDndMenu());
    this.dndMenu.addEventListener('keydown', (event) => {
      if (event.key !== 'Escape') return;
      event.stopPropagation(); // not also the contact list's Esc
      this.toggleDndMenu(false);
      this.dndToggle.focus();
    });
    this.dndNote = el('p', 'pm-chat__dnd-note');
    this.dndNote.hidden = true;
    this.settingsMenu.append(this.dndToggle, this.dndMenu);

    // Not on the Messages page itself. A new tab, as the picture says: the page being worked on
    // stays where it is.
    if (this.messagesUrl && !document.querySelector('[data-chat-page]')) {
      const all = el('a', 'pm-chat__icon-btn');
      all.href = this.messagesUrl;
      all.target = '_blank';
      all.rel = 'noopener';
      all.title = 'Open Messages in a new tab';
      all.setAttribute('aria-label', 'Open Messages in a new tab');
      all.append(icon('box-arrow-up-right'));
      header.append(all);
    }
    header.append(this.settingsToggle);

    const close = iconButton('x-lg', 'Close chat list');
    close.addEventListener('click', () => {
      this.toggleBuddy(false);
      this.focusLauncher();
    });
    header.append(close);

    // The status reads as a line of words with a pencil; the box shows only while it is being
    // changed. As two boxes, it and the search below looked the same.
    const statusWrap = el('form', 'pm-chat__mystatus');
    const statusShow = el('button', 'pm-chat__mystatus-show');
    statusShow.type = 'button';
    this.statusWords = el('span', 'pm-chat__mystatus-words');
    statusShow.append(this.statusWords, icon('pencil'));
    statusShow.addEventListener('click', () => this.editMyStatus());
    this.statusShow = statusShow;
    const statusInput = el('input', 'form-control form-control-sm');
    statusInput.type = 'text';
    statusInput.maxLength = 140;
    statusInput.placeholder = 'Set a status message';
    statusInput.setAttribute('aria-label', 'Your status message, shown to everyone');
    statusInput.hidden = true;
    // Shown when a save fails: the box comes back with what was typed.
    this.statusError = el('p', 'pm-chat__mystatus-error');
    this.statusError.setAttribute('role', 'alert');
    this.statusError.hidden = true;
    statusWrap.append(statusShow, statusInput, this.statusError);
    statusWrap.addEventListener('submit', (event) => {
      event.preventDefault();
      statusInput.blur(); // saves, and the line comes back
      statusShow.focus();
    });
    statusInput.addEventListener('blur', () => {
      statusInput.hidden = true;
      statusShow.hidden = false;
      this.saveMyStatus(); // a save that fails brings the box back
    });
    statusInput.addEventListener('keydown', (event) => {
      if (event.key === 'Escape') {
        event.stopPropagation(); // cancels the edit; a second Esc closes the contact list
        statusInput.value = this.myStatus || '';
        this.statusError.hidden = true;
        statusInput.blur();
        search.focus();
      }
    });
    this.statusInput = statusInput;

    const searchWrap = el('div', 'pm-chat__search');
    const searchField = el('div', 'pm-chat__search-field');
    const search = el('input', 'form-control form-control-sm');
    search.type = 'search';
    search.placeholder = 'Search people';
    search.setAttribute('aria-label', 'Search people');
    search.addEventListener('input', () => this.renderContacts());
    searchField.append(icon('search'), search);
    searchWrap.append(searchField);
    this.search = search;

    const newGroup = el('button', 'btn btn-outline-secondary btn-sm pm-chat__new-group');
    newGroup.type = 'button';
    newGroup.append(icon('people'), ' New group');
    newGroup.addEventListener('click', () => this.openGroupForm());
    searchWrap.append(newGroup);

    this.groupForm = el('form', 'pm-chat__group-form');
    this.groupForm.hidden = true;

    const scroller = el('div', 'pm-chat__scroller');
    // Conversations by latest message, with its opening words; everyone else follows below.
    this.recentHeading = el('h3', 'pm-chat__section', 'Recent');
    this.recentList = el('ul', 'pm-chat__contacts pm-chat__recent');
    this.recentList.setAttribute('role', 'list');
    this.groupHeading = el('h3', 'pm-chat__section', 'Groups');
    this.groupList = el('ul', 'pm-chat__contacts pm-chat__groups');
    this.groupList.setAttribute('role', 'list');
    this.peopleHeading = el('h3', 'pm-chat__section', 'People');
    this.list = el('ul', 'pm-chat__contacts');
    this.list.setAttribute('role', 'list');
    this.emptyNote = el('p', 'pm-chat__empty', 'Loading…');
    const catchUp = this.buildCatchUpEntry(); // chat/catchup.js: shown when a lot has waited
    if (catchUp) scroller.append(catchUp);
    const offer = this.buildPopupOffer(); // chat/notify.js: asked once per browser
    if (offer) scroller.append(offer);
    this.renderPopup();
    this.tips = this.buildTips();
    if (this.tips) {
      // Not shown before the list has arrived: only then is it known whether they are needed.
      this.tips.hidden = true;
      scroller.append(this.tips);
    }
    scroller.append(this.recentHeading, this.recentList, this.groupHeading, this.groupList, this.peopleHeading, this.list, this.emptyNote);

    this.offlineNote = el('p', 'pm-chat__offline');
    this.offlineNote.hidden = true;
    buddy.append(header, this.settingsMenu, this.dndNote, ...(this.popupNote ? [this.popupNote] : []), this.offlineNote, statusWrap, searchWrap, this.groupForm, scroller);
    this.renderDnd();
    search.setAttribute('aria-keyshortcuts', 'Alt+C');
    search.title = 'Search people (Alt+C from anywhere in PRISM)';
    // From the search: Enter opens the first match, ↓ moves into the list.
    search.addEventListener('keydown', (event) => {
      if (event.key !== 'Enter' && event.key !== 'ArrowDown') return;
      const first = scroller.querySelector('.pm-chat__contact');
      if (!first) return;
      event.preventDefault();
      if (event.key === 'Enter') first.click();
      else first.focus();
    });
    // In the list: ↑ ↓ move between people and groups; ↑ from the first goes back to the search.
    scroller.addEventListener('keydown', (event) => {
      if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
      const buttons = Array.from(scroller.querySelectorAll('.pm-chat__contact'));
      const at = buttons.indexOf(event.target);
      if (at < 0) return;
      event.preventDefault();
      const to = at + (event.key === 'ArrowDown' ? 1 : -1);
      if (to < 0) search.focus();
      else if (to < buttons.length) buttons[to].focus();
    });
    this.buddy = buddy;
    this.newGroupButton = newGroup;
    this.bindContactDrop(scroller); // chat/files.js: files dropped on a person or group (when attachments are on)

    // Esc steps back one level: clears the search, closes the New group form, then the list.
    buddy.addEventListener('keydown', (event) => {
      if (event.key !== 'Escape') return;
      if (event.target === search && search.value) {
        event.preventDefault();
        search.value = '';
        this.renderContacts();
        return;
      }
      if (!this.groupForm.hidden && this.groupForm.contains(event.target)) {
        this.groupForm.hidden = true;
        newGroup.focus();
        return;
      }
      this.toggleBuddy(false);
      this.focusLauncher();
    });

    // One polite live region for things a screen reader user would otherwise miss: a message
    // arriving, or an error in a form. The conversation logs themselves are not live regions,
    // because they are redrawn whole and would be read out again each time.
    this.announcer = el('div', 'visually-hidden');
    this.announcer.setAttribute('aria-live', 'polite');
    this.announcer.setAttribute('aria-atomic', 'true');

    this.windowRow = el('div', 'pm-chat__windows');
    dock.append(this.windowRow, buddy);
    this.root.append(dock, this.announcer);
  };

  /**
   * First-open tips at the top of the contact list: what people would not find on their own.
   * Shown until "Got it", remembered per browser and user (prism.chat.tips.{userId}); never shown
   * when the browser cannot remember that, so it does not come back on every page. They are for
   * people who have not chatted yet: once the lists show a conversation the card goes for good
   * (renderContacts), so it does not return on a new browser or another computer.
   */
  ChatApp.prototype.buildTips = function () {
    const key = `prism.chat.tips.${this.me}`;
    try {
      if (global.localStorage.getItem(key)) return null;
    } catch (_) {
      return null;
    }

    const card = el('section', 'pm-chat__tips');
    card.setAttribute('aria-labelledby', 'pmChatTipsTitle');
    const title = el('h3', 'pm-chat__tips-title', 'Chat away! A few things worth knowing');
    title.id = 'pmChatTipsTitle';
    const list = el('ul', 'pm-chat__tips-list');
    const tip = (glyph, text) => {
      const item = el('li');
      item.append(icon(glyph), el('span', null, text));
      list.append(item);
    };
    tip('person', 'Click a name to say hello.');
    tip('chat-dots', 'See the chat icon next to a name anywhere in PRISM? It starts a chat with that person.');
    if (this.unsendMs > 0) {
      const minutes = Math.round(this.unsendMs / 60000);
      tip('arrow-counterclockwise', `Sent too soon? You can unsend for ${minutes} ${minutes === 1 ? 'minute' : 'minutes'}.`);
    }
    tip('pencil', 'Set a status above so people know where you are.');
    if (this.attachments.enabled) tip('paperclip', 'Share files with the paperclip in any chat.');
    tip('search', 'Your conversations are saved, so you can always scroll back or search them.');

    const actions = el('div', 'pm-chat__tips-actions');
    const gotIt = el('button', 'btn btn-primary btn-sm', 'Got it');
    gotIt.type = 'button';
    gotIt.addEventListener('click', () => {
      try { global.localStorage.setItem(key, 'done'); } catch (_) { /* gone for this page anyway */ }
      card.remove();
      this.tips = null;
      if (this.search) this.search.focus();
    });
    actions.append(gotIt);
    if (this.guideUrl) {
      const guide = el('a', 'btn btn-link btn-sm', 'Quick guide');
      guide.href = this.guideUrl;
      actions.append(guide);
    }
    card.append(title, list, actions);
    return card;
  };

  /** Says text through the live region (cleared first, so the same words are read again). */
  ChatApp.prototype.announce = function (text) {
    if (!this.announcer || !text) return;
    this.announcer.textContent = '';
    global.setTimeout(() => { this.announcer.textContent = text; }, 30);
  };

  /** Back to the chat button in the top bar, when focus would otherwise fall to the page. */
  ChatApp.prototype.focusLauncher = function () {
    const launcher = this.launchers.find((b) => !b.hidden && b.offsetParent !== null)
      || (this.page && this.page.newButton) // the Messages page has no top-bar button
      || this.launchers[0];
    if (launcher) launcher.focus();
  };

  ChatApp.prototype.loadMyStatus = async function () {
    try {
      const status = await this.request('GET', '/status');
      this.myStatus = (status && status.message) || null;
      this.statusLoaded = true;
      this.renderMyStatus();
    } catch (_) {
      // The box just stays empty. Mute and do not disturb are still the account's.
      this.loadSettings();
      return;
    }
    this.clearExpiredDndStatus();
    // After the status: do not disturb that ended elsewhere may have a status message to remove.
    this.loadSettings();
  };

  ChatApp.prototype.renderMyStatus = function () {
    // Not while the box holds words that could not be saved: a status arriving from another
    // tab, or set by do not disturb, must not replace them.
    const failed = !!this.statusError && !this.statusError.hidden;
    if (this.statusInput && document.activeElement !== this.statusInput && !failed) {
      this.statusInput.value = this.myStatus || '';
    }
    if (!this.statusShow) return;
    const status = this.myStatus || '';
    if (status) {
      this.statusWords.replaceChildren(document.createTextNode('Your status: '), el('strong', null, status));
    } else {
      this.statusWords.replaceChildren(document.createTextNode('Set a status message'));
    }
    this.statusShow.classList.toggle('is-empty', !status);
    const label = status ? `Your status message, shown to everyone: ${status}. Change it` : 'Set a status message, shown to everyone';
    this.statusShow.setAttribute('aria-label', label);
    this.statusShow.title = status ? `${status} (click to change)` : 'Set a status message, shown to everyone';
  };

  /** The line gives way to the box, with the words in it selected. */
  ChatApp.prototype.editMyStatus = function () {
    this.statusShow.hidden = true;
    this.statusInput.hidden = false;
    this.statusError.hidden = true;
    this.statusInput.value = this.myStatus || '';
    this.statusInput.focus();
    this.statusInput.select();
  };

  /** Chat settings: opened and closed by the gear in the header. */
  ChatApp.prototype.toggleSettings = function (force) {
    if (!this.settingsMenu) return;
    const open = typeof force === 'boolean' ? force : this.settingsMenu.hidden;
    this.settingsMenu.hidden = !open;
    this.settingsToggle.setAttribute('aria-expanded', String(open));
    this.settingsToggle.classList.toggle('is-open', open);
    if (this.page && this.page.settingsButton) this.page.settingsButton.setAttribute('aria-expanded', String(open));
    if (open) {
      this.renderPopup(); // the browser's own setting may have changed since the list was built
      this.soundToggle.focus();
    }
    else if (!this.dndMenu.hidden) this.toggleDndMenu(false);
  };

  /** Sets (or, with '', clears) the person's status message from code (do not disturb). */
  ChatApp.prototype.setStatusText = async function (text) {
    try {
      const status = await this.request('POST', '/status', { message: text });
      this.myStatus = (status && status.message) || null;
    } catch (_) {
      return; // the status stays as it was; do not disturb works without it
    }
    this.renderMyStatus();
  };

  /** The choices: for an hour, until 17:00 (earlier in the day), until tomorrow 09:00; or off. */
  ChatApp.prototype.toggleDndMenu = function (force) {
    const open = typeof force === 'boolean' ? force : this.dndMenu.hidden;
    this.dndMenu.hidden = !open;
    this.dndToggle.setAttribute('aria-expanded', String(open));
    if (!open) return;
    const now = new Date();
    const at = (days, hours) => {
      const d = new Date(now);
      d.setDate(d.getDate() + days);
      d.setHours(hours, 0, 0, 0);
      return d;
    };
    const choices = [{ key: 'hour', label: 'For 1 hour', until: new Date(now.getTime() + 3600000) }];
    if (now.getHours() < 16) choices.push({ key: 'evening', label: 'Until 17:00', until: at(0, 17) });
    choices.push({ key: 'tomorrow', label: 'Until tomorrow, 09:00', until: at(1, 9) });
    const buttons = choices.map((choice) => {
      const button = el('button', 'btn btn-sm btn-outline-secondary', choice.label);
      button.type = 'button';
      button.dataset.dnd = choice.key;
      button.addEventListener('click', () => {
        this.toggleDndMenu(false);
        this.setDnd(choice.until);
        this.dndToggle.focus();
      });
      return button;
    });
    if (this.isQuiet()) {
      const off = el('button', 'btn btn-sm btn-outline-primary', 'Turn off');
      off.type = 'button';
      off.dataset.dnd = 'off';
      off.addEventListener('click', () => {
        this.toggleDndMenu(false);
        this.setDnd(null);
        this.dndToggle.focus();
      });
      buttons.unshift(off);
    }
    const intro = el('p', 'pm-chat__dnd-intro', 'Quiet chat: no sound, pop-ups or tab flashing. Messages still arrive and count as unread.');
    this.dndMenu.replaceChildren(intro, ...buttons);
    buttons[0].focus();
  };

  /** The bell, the "Do not disturb until …" line and the chat button show the state. */
  ChatApp.prototype.renderDnd = function () {
    if (!this.dndToggle) return;
    const quiet = this.isQuiet();
    let hint = 'Off';
    this.dndNote.hidden = !quiet;
    // The gear shows it too: the settings are closed most of the time.
    if (this.settingsToggle) this.settingsToggle.classList.toggle('is-on', quiet);
    // On the Messages page the list is closed and its gear out of sight: the page's own gear.
    const pageGear = this.page && this.page.settingsButton;
    if (pageGear) {
      const label = quiet ? 'Chat settings (do not disturb is on)' : 'Chat settings';
      pageGear.classList.toggle('is-on', quiet);
      pageGear.title = label;
      pageGear.setAttribute('aria-label', label);
    }
    // The choices were drawn for the other state (it ended by itself, or changed in another
    // tab, while they were open): put them away rather than offer "Turn off" for what is off.
    if (!this.dndMenu.hidden && !!this.dndMenu.querySelector('[data-dnd="off"]') !== quiet) {
      const inside = this.dndMenu.contains(document.activeElement);
      this.toggleDndMenu(false);
      if (inside) this.dndToggle.focus();
    }
    if (quiet) {
      const until = new Date(this.dnd.until);
      const sameDay = until.toDateString() === new Date().toDateString();
      const when = new Intl.DateTimeFormat('en-IN', sameDay
        ? { hour: '2-digit', minute: '2-digit', hour12: false }
        : { weekday: 'short', hour: '2-digit', minute: '2-digit', hour12: false }).format(until);
      hint = `On until ${when}`;
      this.dndNote.replaceChildren(icon('bell-slash'), document.createTextNode(` Do not disturb until ${when}`));
    }
    setSettingRow(this.dndToggle, { icon: quiet ? 'bell-slash' : 'bell', on: quiet, hint });
    this.renderLauncherBadge();
  };

  ChatApp.prototype.saveMyStatus = async function () {
    const text = this.statusInput.value.replace(/\s+/g, ' ').trim();
    // Enter saves and then leaves the box, whose blur saves too: one request for the same text.
    if (text === this.statusSaving) return;
    if (text === (this.myStatus || '')) {
      this.statusError.hidden = true; // nothing to save: an earlier failure no longer matters
      return;
    }
    this.statusSaving = text;
    // Each try has its number (the same words may be saved twice): one that answers after a
    // later try was made is out of date.
    this.statusAttempt = (this.statusAttempt || 0) + 1;
    const attempt = this.statusAttempt;
    this.statusError.hidden = true; // a new try: a second failure is then said afresh
    try {
      const status = await this.request('POST', '/status', { message: text });
      this.myStatus = (status && status.message) || null;
    } catch (_) {
      // The box comes back with what was typed, and says why: nothing is lost, and Enter
      // tries again. It does not take the cursor from wherever the person has gone.
      // Not when a newer save has been made since, nor when the box is open again: what is
      // being typed there now is newer, and its own save follows.
      if (attempt !== this.statusAttempt || !this.statusInput.hidden) return;
      // Enter left the cursor on the line, which now goes: it moves into the box with it.
      const onLine = document.activeElement === this.statusShow;
      this.statusShow.hidden = true;
      this.statusInput.hidden = false;
      this.statusInput.value = text;
      this.statusError.textContent = 'Your status could not be saved. Press Enter in the box to try again.';
      this.statusError.hidden = false;
      if (onLine) this.statusInput.focus();
      else this.announce('Your status could not be saved.'); // the list may be closed
      return;
    } finally {
      if (this.statusSaving === text) this.statusSaving = null;
    }
    // An older save that goes through after a newer one failed: the status is now what it
    // saved, but the newer words stay in the box with their error (renderMyStatus leaves them).
    if (attempt === this.statusAttempt) this.statusError.hidden = true;
    this.renderMyStatus();
  };

  ChatApp.prototype.renderSoundToggle = function () {
    const button = this.soundToggle;
    if (!button) return;
    setSettingRow(button, { icon: this.soundOn ? 'volume-up' : 'volume-mute', on: this.soundOn });
  };

  ChatApp.prototype.toggleBuddy = function (force) {
    this.buddyOpen = typeof force === 'boolean' ? force : !this.buddyOpen;
    if (!this.buddyOpen && this.recordForNext) {
      // The list was closed without choosing anyone for "Discuss this record": nothing waits.
      this.recordForNext = null;
      this.renderRecordHint();
    }
    if (!this.buddyOpen) this.toggleSettings(false);
    this.renderBuddyVisibility();
    this.saveState();
    if (this.buddyOpen) {
      this.refreshContacts();
      this.search.focus();
    }
  };

  ChatApp.prototype.renderBuddyVisibility = function () {
    this.buddy.hidden = !this.buddyOpen;
    this.root.classList.toggle('has-buddy', this.buddyOpen);
    this.launchers.forEach((b) => b.setAttribute('aria-expanded', String(this.buddyOpen)));
    this.enforceCapacity();
  };

  /** Overlapping calls share one request, plus at most one follow-up for calls made meanwhile. */
  ChatApp.prototype.refreshContacts = function () {
    if (this.contactsRequest) {
      this.contactsAgain = true;
      return this.contactsRequest;
    }
    this.contactsRequest = this.loadContacts().finally(() => {
      this.contactsRequest = null;
      if (this.contactsAgain) {
        this.contactsAgain = false;
        this.refreshContacts();
      }
    });
    return this.contactsRequest;
  };

  ChatApp.prototype.loadContacts = async function () {
    if (this.stopped) return;
    try {
      const since = this.unreadSeq;
      const lastSince = this.lastSeq;
      const contacts = await this.request('GET', '/contacts');
      const previous = this.contacts;
      const fresh = new Map(contacts.map((c) => [c.userId, this.keepLiveLast(this.keepLiveUnread(c, c.userId, previous.get(c.userId), since), previous.get(c.userId), lastSince)]));
      this.contacts = fresh;
      this.contactsLoaded = true;
      this.renderContacts();
      this.refreshMemberPanels();
      this.windows.forEach((w) => {
        // A window restored on a new page still flags messages that arrived before it.
        const contact = fresh.get(w.peerId);
        if (contact && contact.unreadCount > 0 && !this.isAttended(w)) w.attention = true;
        this.renderWindowState(w);
      });
    } catch (_) {
      if (!this.contacts.size) this.emptyNote.textContent = 'Chat is unavailable right now.';
    }
  };

  /**
   * What a list shows under a name for its latest message: "You: …" for one's own, the sender's
   * first name in a group, otherwise the words alone. Empty when there is none to show.
   */
  ChatApp.prototype.previewLine = function (entry, isGroup) {
    const words = previewWords(entry.lastMessagePreview, global.location.origin);
    if (!words) return '';
    if (entry.lastMessageSenderUserId === this.me) return `You: ${words}`;
    if (!isGroup) return words;
    const sender = this.contacts.get(entry.lastMessageSenderUserId);
    return sender ? `${sender.displayName.split(' ')[0]}: ${words}` : words;
  };

  /** One row of the contact list. Under "Recent" it carries the latest message and its time. */
  ChatApp.prototype.contactRow = function (contact, recent) {
    const item = el('li');
    const button = el('button', 'pm-chat__contact');
    button.type = 'button';
    button.dataset.focusKey = `contact:${contact.userId}`;
    if (!contact.isActive) button.classList.add('is-inactive');
    const face = avatar(contact);
    setPresence(face, contact);
    const text = el('span', 'pm-chat__contact-text');
    text.append(el('span', 'pm-chat__contact-name', contact.displayName));
    const preview = recent ? this.previewLine(contact, false) : '';
    const failed = this.hasFailed(contact.userId);
    if (failed) {
      text.append(el('span', 'pm-chat__contact-meta pm-chat__contact-failed', 'Not sent. Open to try again.'));
    } else if (preview) {
      text.append(el('span', 'pm-chat__contact-meta pm-chat__contact-last', preview));
    } else {
      text.append(el('span', 'pm-chat__contact-meta', contact.rank ? `${contact.rank} · ${statusText(contact)}` : statusText(contact)));
    }
    // The status message stays in view under Recent too: it is how "Do not disturb until 15:00"
    // reaches the people who write most.
    if (contact.statusMessage) text.append(el('span', 'pm-chat__contact-note', contact.statusMessage));
    button.append(face, text);
    this.appendRowSide(button, contact, recent);
    button.title = preview ? `${contact.rank ? `${contact.rank} · ` : ''}${statusText(contact)}${contact.statusMessage ? ` · ${contact.statusMessage}` : ''}` : '';
    button.setAttribute('aria-label', `${contact.displayName}, ${statusText(contact)}${contact.statusMessage ? `, ${contact.statusMessage}` : ''}${contact.unreadCount ? `, ${contact.unreadCount} unread` : ''}${failed ? ', a message was not sent' : ''}${preview ? `, last message: ${preview}` : ''}`);
    button.addEventListener('click', () => this.openWindow(contact.userId, { focus: true, pick: true }));
    item.append(button);
    return item;
  };

  /** The right-hand side of a row: when the latest message was sent (Recent), and the unread count. */
  ChatApp.prototype.appendRowSide = function (button, entry, recent) {
    const unread = entry.unreadCount > 0 ? unreadBadge(entry.unreadCount) : null;
    if (!recent || !entry.lastMessageUtc) {
      if (unread) button.append(unread);
      return;
    }
    const side = el('span', 'pm-chat__contact-side');
    side.append(el('span', 'pm-chat__contact-when', shortStamp(new Date(lastWhen(entry)), new Date())));
    if (unread) side.append(unread);
    button.append(side);
  };

  ChatApp.prototype.renderContacts = function () {
    const all = sortContacts(Array.from(this.contacts.values()));
    const online = all.filter((c) => c.isOnline && c.isActive && !c.isAway).length;
    this.onlineCount.textContent = `${online} online`;

    // The tips are for someone who has not chatted yet (see buildTips).
    if (this.tips && (this.groups.size > 0 || all.some((c) => c.lastMessageUtc))) {
      this.tips.remove();
      this.tips = null;
      try { global.localStorage.setItem(`prism.chat.tips.${this.me}`, 'done'); } catch (_) { /* gone for this page anyway */ }
    } else if (this.tips && this.contactsLoaded) {
      this.tips.hidden = false;
    }

    this.renderCatchUpEntry();

    // Recent conversations first; a search looks through everyone, so it shows the plain lists.
    const searching = !!(this.search.value || '').trim();
    const recent = searching ? [] : recentConversations(all, Array.from(this.groups.values()), RECENT_MAX);
    this.recentKeys = new Set(recent.map((r) => r.key));
    // A row can move between Recent, Groups and People (a first message, a ninth conversation):
    // the focused row is looked for in all three once they are rebuilt, so the keyboard stays on it.
    const sections = [this.recentList, this.groupList, this.list];
    const focused = sections.map((section) => focusKeyIn(section)).find(Boolean) || '';
    this.recentList.replaceChildren(...recent.map((r) => (r.group ? this.groupRow(r.group, true) : this.contactRow(r.contact, true))));
    this.recentHeading.hidden = recent.length === 0;

    const shown = filterContacts(all, this.search.value).filter((c) => !this.recentKeys.has(c.userId));
    this.list.replaceChildren(...shown.map((contact) => this.contactRow(contact, false)));

    this.emptyNote.hidden = shown.length > 0 || recent.length > 0;
    this.emptyNote.textContent = all.length ? 'No one matches that search.' : 'No other users yet.';
    const groupsShown = this.renderGroupList();
    if (focused) sections.some((section) => refocus(section, focused));
    this.peopleHeading.hidden = shown.length === 0 || (recent.length === 0 && groupsShown === 0);
    this.renderLauncherBadge();
    if (this.page) this.page.renderConversations();
  };

  ChatApp.prototype.sortedGroups = function () {
    return Array.from(this.groups.values()).sort((a, b) =>
      (Number((b.unreadCount || 0) > 0) - Number((a.unreadCount || 0) > 0))
      || ((Date.parse(b.lastMessageUtc) || 0) - (Date.parse(a.lastMessageUtc) || 0))
      || a.title.localeCompare(b.title, undefined, { sensitivity: 'base' }));
  };

  ChatApp.prototype.groupRow = function (group, recent) {
    const item = el('li');
    const button = el('button', 'pm-chat__contact');
    button.type = 'button';
    button.dataset.focusKey = `group:${group.id}`;
    const text = el('span', 'pm-chat__contact-text');
    text.append(el('span', 'pm-chat__contact-name', group.title));
    const preview = recent ? this.previewLine(group, true) : '';
    const failed = this.hasFailed(groupKey(group.id));
    text.append(failed
      ? el('span', 'pm-chat__contact-meta pm-chat__contact-failed', 'Not sent. Open to try again.')
      : preview
        ? el('span', 'pm-chat__contact-meta pm-chat__contact-last', preview)
        : el('span', 'pm-chat__contact-meta', peopleCount(group.memberCount)));
    button.append(groupAvatar(group.title), text);
    const muted = this.isMuted(group.id);
    if (muted) {
      const bell = icon('bell-slash');
      bell.classList.add('pm-chat__muted');
      bell.title = 'Muted';
      button.append(bell);
    }
    this.appendRowSide(button, group, recent);
    button.title = preview ? peopleCount(group.memberCount) : '';
    button.setAttribute('aria-label', `Group ${group.title}, ${peopleCount(group.memberCount)}${muted ? ', muted' : ''}${group.unreadCount ? `, ${group.unreadCount} unread` : ''}${failed ? ', a message was not sent' : ''}${preview ? `, last message: ${preview}` : ''}`);
    button.addEventListener('click', () => this.openWindow(groupKey(group.id), { focus: true, pick: true }));
    item.append(button);
    return item;
  };

  /** The groups not already under "Recent". Returns how many it shows. */
  ChatApp.prototype.renderGroupList = function () {
    const needle = (this.search.value || '').trim().toLowerCase();
    const listed = this.recentKeys || new Set();
    const groups = this.sortedGroups()
      .filter((g) => !needle || g.title.toLowerCase().includes(needle))
      .filter((g) => !listed.has(groupKey(g.id)));
    const focused = focusKeyIn(this.groupList);
    this.groupList.replaceChildren(...groups.map((group) => this.groupRow(group, false)));
    refocus(this.groupList, focused);
    this.groupHeading.hidden = groups.length === 0;
    return groups.length;
  };

  /**
   * People picker shared by "New group" and "Add people": active contacts, filtered by a search
   * box, as checkboxes. Returns { node, selected(), focus() }. state ({ chosen: Set, filter:
   * string }), when given, holds the ticks and the search text, so a redraw of the surrounding
   * panel does not lose them.
   */
  ChatApp.prototype.peoplePicker = function (exclude, limit, state, onChange) {
    const node = el('div', 'pm-chat__picker');
    const filter = el('input', 'form-control form-control-sm');
    filter.type = 'search';
    filter.placeholder = 'Find people';
    filter.setAttribute('aria-label', 'Find people to add');
    filter.dataset.focusKey = 'filter';
    const list = el('ul', 'pm-chat__picker-list');
    list.setAttribute('role', 'group');
    list.setAttribute('aria-label', 'People');
    const chosen = state ? state.chosen : new Set();
    // People who joined meanwhile (someone else added them) are no longer choices.
    exclude.forEach((id) => chosen.delete(id));
    if (state) filter.value = state.filter || '';
    const note = el('p', 'pm-chat__picker-note');
    note.setAttribute('aria-live', 'polite'); // "3 selected", and the 50-people limit
    const more = el('p', 'pm-chat__picker-note');
    if (limit <= 0) {
      // Full: nothing to tick. Say so instead of offering boxes that each refuse.
      note.textContent = `This group is full (${GROUP_LIMIT} people).`;
      node.append(note);
      return { node, selected: () => [], focus: () => {} };
    }
    const draw = () => {
      const needle = filter.value.trim().toLowerCase();
      const matches = sortContacts(Array.from(this.contacts.values()))
        .filter((c) => c.isActive && !exclude.has(c.userId))
        .filter((c) => !needle || c.displayName.toLowerCase().includes(needle) || (c.rank || '').toLowerCase().includes(needle));
      const people = matches.slice(0, PICKER_MAX);
      more.textContent = matches.length > PICKER_MAX ? `Showing the first ${PICKER_MAX} of ${matches.length}. Search to find others.` : '';
      more.hidden = !more.textContent;
      list.replaceChildren(...people.map((c) => {
        const item = el('li');
        const label = el('label', 'pm-chat__picker-item');
        const box = el('input', 'form-check-input');
        box.type = 'checkbox';
        box.dataset.focusKey = `pick:${c.userId}`;
        box.checked = chosen.has(c.userId);
        box.addEventListener('change', () => {
          if (box.checked && chosen.size >= limit) {
            box.checked = false;
            note.textContent = `A group can have at most ${GROUP_LIMIT} people.`;
            return;
          }
          if (box.checked) chosen.add(c.userId); else chosen.delete(c.userId);
          note.textContent = chosen.size ? `${chosen.size} selected` : '';
          if (onChange) onChange();
        });
        label.append(box, el('span', null, c.rank ? `${c.displayName} · ${c.rank}` : c.displayName));
        item.append(label);
        return item;
      }));
    };
    filter.addEventListener('input', () => {
      if (state) state.filter = filter.value;
      draw();
    });
    draw();
    if (chosen.size) note.textContent = `${chosen.size} selected`;
    node.append(filter, list, more, note);
    return { node, selected: () => Array.from(chosen), focus: () => filter.focus() };
  };

  ChatApp.prototype.openGroupForm = function () {
    const form = this.groupForm;
    if (!form.hidden) {
      form.hidden = true;
      return;
    }
    const title = el('input', 'form-control form-control-sm');
    title.type = 'text';
    title.maxLength = 100;
    title.placeholder = 'Group name';
    title.setAttribute('aria-label', 'Group name');
    const picker = this.peoplePicker(new Set([this.me]), GROUP_LIMIT - 1);
    const error = el('p', 'pm-chat__form-error');
    error.setAttribute('aria-live', 'polite');
    const actions = el('div', 'pm-chat__form-actions');
    const create = el('button', 'btn btn-primary btn-sm', 'Create group');
    create.type = 'submit';
    const cancel = el('button', 'btn btn-link btn-sm', 'Cancel');
    cancel.type = 'button';
    cancel.addEventListener('click', () => {
      form.hidden = true;
      this.newGroupButton.focus();
    });
    actions.append(create, cancel);
    form.replaceChildren(el('h3', 'pm-chat__section', 'New group'), title, picker.node, error, actions);
    form.onsubmit = async (event) => {
      event.preventDefault();
      // The server checks these too; checking here first puts focus where the fix is.
      if (!title.value.trim()) {
        error.textContent = 'Give the group a name.';
        title.focus();
        return;
      }
      if (!picker.selected().length) {
        error.textContent = 'Tick at least one other person.';
        picker.focus();
        return;
      }
      create.disabled = true;
      error.textContent = '';
      try {
        const group = await this.request('POST', '/groups', { title: title.value, memberUserIds: picker.selected() });
        form.hidden = true;
        this.onGroupChanged(group);
        // Made from the chat list, so it is a pick: a record waiting for "Someone else…" goes to it.
        this.openWindow(groupKey(group.id), { focus: true, pick: true });
      } catch (failure) {
        error.textContent = failure.message;
      } finally {
        create.disabled = false;
      }
    };
    form.hidden = false;
    title.focus();
  };

  /**
   * Adds a small chat button to every element marked data-chat-user="{userId}" (people's names
   * elsewhere in PRISM), except the signed-in user. Safe to call repeatedly.
   */
  ChatApp.prototype.attachPersonButtons = function (scope) {
    if (this.stopped) return;
    scope.querySelectorAll('[data-chat-user]').forEach((node) => {
      const userId = node.dataset.chatUser;
      // A hidden mark (the MCO on a project, for "Chat about this") names nobody on the page.
      if (!userId || userId === this.me || node.hidden || node.querySelector(':scope > .pm-chat-person')) return;
      const name = node.dataset.chatName || node.textContent.trim();
      const button = el('button', 'pm-chat-person');
      button.type = 'button';
      button.title = `Chat with ${name}`;
      button.setAttribute('aria-label', `Chat with ${name}`);
      button.append(icon('chat-dots'));
      button.addEventListener('click', (event) => {
        event.preventDefault();
        event.stopPropagation();
        this.openWindow(userId, { focus: true });
      });
      node.append(button);
    });
  };

  ChatApp.prototype.renderLauncherBadge = function () {
    const total = this.unreadTotal();
    document.querySelectorAll('[data-chat-unread]').forEach((badge) => {
      badge.hidden = total === 0;
      const count = badge.querySelector('[data-chat-unread-count]');
      if (count) count.textContent = countLabel(total);
    });
    const quiet = this.isQuiet() ? ', do not disturb is on' : '';
    this.launchers.forEach((b) => {
      b.setAttribute('aria-label', `${total ? `Open chat, ${total} unread` : 'Open chat'}${quiet}`);
      b.classList.toggle('is-quiet', !!quiet);
    });
    return total;
  };
})(window);
