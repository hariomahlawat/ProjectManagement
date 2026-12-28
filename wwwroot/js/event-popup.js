// The Windows pop-up for event notices (docs/ux/calendar.md, "Notices"). It is the browser's own
// notification, shown while PRISM is open: nothing leaves the LAN. It says how many events there
// are, never what they are, because others may see the screen.
//
// A choice per browser, like the browser's own permission, switched on My account and off until
// then. Where the browser has no notifications, or PRISM is not opened over https, its row stays
// hidden and nothing pops up.
(function (window) {
  'use strict';

  const document = window.document;
  const KEY = 'prism.calendar.popup';
  const SHOWN = 'prism.calendar.popped'; // the notices a pop-up was shown for, in any tab
  const FRESH_MS = 16 * 60 * 60 * 1000; // a morning notice is for that day
  const TITLE = 'PRISM Calendar';
  const CHANGES = {
    EventMoved: 'An event has moved',
    EventChanged: 'An event has a new place or end time',
    EventCancelled: 'An event is cancelled',
    EventAdded: 'A new event at short notice',
    EventRestored: 'A cancelled event is back on'
  };
  const HELP = {
    off: 'Turn on Event notices first.',
    denied: 'Blocked by this browser. Allow notifications for PRISM (the padlock beside the address), then turn this on.',
    cannot: 'This browser cannot show pop-ups from PRISM. The bell still tells you.'
  };

  const supported = () => typeof window.Notification === 'function' && window.isSecureContext !== false;

  function chosen() {
    try { return window.localStorage.getItem(KEY) === 'on'; } catch (_) { return false; }
  }

  function choose(on) {
    try { window.localStorage.setItem(KEY, on ? 'on' : 'off'); } catch (_) { /* no storage: stays off */ }
  }

  let noticesOn = true; // Event notices, the person's own switch
  let known = 0; // the newest notice this page has heard of

  /** Notice id to when its pop-up was shown, for as long as the notice could pop up again. */
  function shownBefore() {
    try {
      const shown = Object.entries(JSON.parse(window.localStorage.getItem(SHOWN)) || {});
      return Object.fromEntries(shown.filter(([, at]) => Date.now() - at < FRESH_MS));
    } catch (_) { return {}; }
  }

  const isOn = () => supported() && chosen() && window.Notification.permission === 'granted';

  /** Answers whether the browser made it. Every open tab gets the notice; one tag, one pop-up. */
  function show(body, tag, route) {
    try {
      const image = document.querySelector('link[rel="icon"][sizes="32x32"]');
      const note = new window.Notification(TITLE, { body, tag, icon: image ? image.href : undefined });
      note.onclick = () => {
        note.close();
        // A new tab: this one may hold something half typed.
        if (!route || !window.open(route, '_blank')) window.focus();
      };
      return true;
    } catch (_) {
      return false; // a phone's browser: allowed, but not from a page
    }
  }

  function announce(notice) {
    if (!notice) return;
    known = Math.max(known, notice.id);
    if (notice.module !== 'Calendar' || !noticesOn || !isOn()) return;
    const body = notice.eventType === 'EventsComing' ? notice.title : CHANGES[notice.eventType];
    const route = /^\/Calendar(\?|$)/.test(notice.route || '') ? notice.route : '/Calendar';
    const before = shownBefore();
    if (!body || before[notice.id]) return;
    show(body, `prism-calendar-${notice.id}`, route);
    try { window.localStorage.setItem(SHOWN, JSON.stringify({ ...before, [notice.id]: Date.now() })); } catch (_) { /* may show again */ }
  }

  // Sent by notifications.js for a notice that has just arrived.
  document.addEventListener('prism:notification', (event) => announce(event.detail));

  const waiting = (notice) => notice.module === 'Calendar' && !notice.seenUtc && !notice.readUtc
    && Date.now() - Date.parse(notice.createdUtc) < FRESH_MS;

  // The bell's list read again, as it is every so often while the live connection is down.
  document.addEventListener('prism:notifications', (event) => {
    const since = known;
    event.detail.filter((notice) => notice.id > since).sort((a, b) => a.id - b.id).forEach((notice) => {
      known = Math.max(known, notice.id);
      if (waiting(notice)) announce(notice);
    });
  });

  /** PRISM opened after the morning notice went out: its pop-up now, once, unless already seen. */
  function catchUp() {
    const bell = document.querySelector('[data-notification-bell]');
    if (!bell) return;
    if (bell.dataset.eventNoticesOn === 'false') noticesOn = false;
    let notices = [];
    try { notices = JSON.parse(bell.querySelector('[data-notification-bootstrap]').textContent); } catch (_) { /* none */ }
    known = Math.max(known, Number(bell.dataset.latestNotificationId) || 0, ...notices.map((notice) => notice.id));
    const morning = notices.find((notice) => notice.module === 'Calendar' && notice.eventType === 'EventsComing');
    if (morning && waiting(morning)) announce(morning);
  }

  /** The browser's question, as a promise in old and new browsers alike. */
  function ask() {
    return new Promise((resolve) => {
      try {
        const answer = window.Notification.requestPermission(resolve);
        if (answer && typeof answer.then === 'function') answer.then(resolve, () => resolve('default'));
      } catch (_) {
        resolve('default');
      }
    });
  }

  function bindSwitch() {
    const row = document.querySelector('[data-event-popup-row]');
    if (!row || !supported()) return;
    const button = row.querySelector('[role="switch"]');
    const help = row.querySelector('[data-event-popup-help]');
    const usual = help.textContent;
    noticesOn = row.dataset.eventNoticesOn !== 'false';

    const render = (problem) => {
      button.setAttribute('aria-checked', String(noticesOn && isOn()));
      button.disabled = !noticesOn;
      const text = !noticesOn ? HELP.off : HELP[problem] || (window.Notification.permission === 'denied' ? HELP.denied : usual);
      if (help.textContent !== text) help.textContent = text;
    };

    button.addEventListener('click', async () => {
      if (isOn()) {
        choose(false);
        render();
        return;
      }
      if (window.Notification.permission === 'default') await ask();
      let problem = null;
      if (window.Notification.permission === 'granted') {
        // What it will look like, and proof that this browser shows it.
        const shown = show('This is how an event notice will show.', 'prism-calendar-sample', null);
        choose(shown);
        if (!shown) problem = 'cannot';
      }
      render(problem);
    });
    document.addEventListener('prism:event-notices', (event) => { noticesOn = event.detail.on; render(); });
    window.addEventListener('storage', (event) => { if (event.key === KEY) render(); });
    render();
    row.hidden = false;
  }

  function start() {
    bindSwitch();
    catchUp();
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start, { once: true });
  else start();
})(window);
