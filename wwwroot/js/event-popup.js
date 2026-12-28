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
  const TITLE = 'PRISM Calendar';
  const CHANGES = {
    EventMoved: 'An event has moved',
    EventCancelled: 'An event is cancelled',
    EventAdded: 'A new event at short notice'
  };
  const HELP = {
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

  const isOn = () => supported() && chosen() && window.Notification.permission === 'granted';

  /** Answers whether the browser made it. Every open tab gets the notice; one tag, one pop-up. */
  function show(body, tag, route) {
    try {
      const image = document.querySelector('link[rel="icon"][sizes="32x32"]');
      const note = new window.Notification(TITLE, { body, tag, icon: image ? image.href : undefined });
      note.onclick = () => {
        note.close();
        window.focus();
        if (route) window.location.assign(route);
      };
      return true;
    } catch (_) {
      return false; // a phone's browser: allowed, but not from a page
    }
  }

  // Sent by notifications.js for a notice that has just arrived, not for ones already in the bell.
  document.addEventListener('prism:notification', (event) => {
    const notice = event.detail;
    if (!notice || notice.module !== 'Calendar' || !isOn()) return;
    const body = notice.eventType === 'EventsComing' ? notice.title : CHANGES[notice.eventType];
    const route = /^\/Calendar(\?|$)/.test(notice.route || '') ? notice.route : '/Calendar';
    if (body) show(body, `prism-calendar-${notice.id}`, route);
  });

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

    const render = (problem) => {
      button.setAttribute('aria-checked', String(isOn()));
      const text = HELP[problem] || (window.Notification.permission === 'denied' ? HELP.denied : usual);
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
    window.addEventListener('storage', (event) => { if (event.key === KEY) render(); });
    render();
    row.hidden = false;
  }

  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', bindSwitch, { once: true });
  else bindSwitch();
})(window);
