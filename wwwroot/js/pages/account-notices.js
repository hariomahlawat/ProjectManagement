// The Event notices switch on My account, without loading the page again: the page stays where
// it is, the focus stays on the switch and its new state is read out. If the save cannot be
// confirmed the form is posted the ordinary way, which also works without this script.
(function (window) {
  'use strict';

  const document = window.document;
  const form = document.querySelector('[data-event-notices]');
  if (!form) return;
  const button = form.querySelector('[role="switch"]');
  const next = form.querySelector('[name="on"]');
  let saving = false;

  form.addEventListener('submit', async (event) => {
    event.preventDefault();
    if (saving) return;
    saving = true;
    const on = next.value === 'true';
    try {
      const response = await window.fetch(form.action, { method: 'POST', body: new window.FormData(form), credentials: 'same-origin' });
      // Signed out: the answer is the sign-in page, from another address.
      if (!response.ok || new URL(response.url).pathname !== window.location.pathname) throw new Error('not saved');
      button.setAttribute('aria-checked', String(on));
      next.value = String(!on);
      document.dispatchEvent(new window.CustomEvent('prism:event-notices', { detail: { on } }));
    } catch (_) {
      form.submit();
    } finally {
      saving = false;
    }
  });
})(window);
