import { NotebookApi } from './notebook-api.js';
import { announceNotebookLabelChange, getNotebookLabelCatalog, normaliseLabelName, refreshNotebookLabelCatalog, setNotebookLabelCatalog } from './notebook-label-picker.js';
import { confirmNotebookAction } from './notebook-confirm-dialog.js';
import { showNotebookToast } from './notebook-toast.js';

export function initNotebookLabelManager(root, options = {}) {
  if (!root) return null;
  const feedback = root.querySelector('[data-label-manager-feedback]');
  const list = root.querySelector('[data-label-manager-list]');
  const empty = root.querySelector('[data-label-manager-empty]');
  const loading = root.querySelector('[data-label-manager-loading]');
  const createInput = root.querySelector('[data-label-manager-create-input]');
  const createButton = root.querySelector('[data-label-manager-create]');
  let busy = false;
  let opener = null;
  let queue = Promise.resolve();
  let shownLabel;

  const setFeedback = (text = '', error = false) => {
    feedback.textContent = text;
    feedback.hidden = !text;
    feedback.classList.toggle('is-error', error);
    feedback.setAttribute('role', error ? 'alert' : 'status');
  };

  // One change at a time, so an earlier answer never overwrites the result of a later change.
  function inTurn(work) {
    queue = queue.then(work);
    return queue;
  }

  function createRow(label) {
    const row = document.createElement('div');
    row.className = 'notebook-label-manager__row';
    row.dataset.labelId = String(label.id);
    row.dataset.originalName = label.name;
    row.innerHTML = `
        <i class="bi bi-tag" aria-hidden="true"></i>
        <input value="${escapeHtml(label.name)}" maxlength="60" />
        <span></span>
        <button type="button" data-label-rename hidden><i class="bi bi-check-lg"></i></button>
        <button type="button" data-label-delete><i class="bi bi-trash"></i></button>`;
    return row;
  }

  // Rows stay in place: only what changed is touched, so a name being typed is never lost.
  function render(labels = getNotebookLabelCatalog()) {
    empty.hidden = labels.length !== 0;
    const rows = new Map([...list.children].map((row) => [row.dataset.labelId, row]));
    let next = null;
    [...labels].reverse().forEach((label) => {
      let row = rows.get(String(label.id));
      rows.delete(String(label.id));
      if (!row) {
        row = createRow(label);
        list.insertBefore(row, next);
      }
      next = row;
      const input = row.querySelector('input');
      if (label.name !== row.dataset.originalName && typedName(row) === row.dataset.originalName) input.value = label.name;
      row.dataset.originalName = label.name;
      input.setAttribute('aria-label', `Label name ${label.name}`);
      const count = row.querySelector('span');
      count.textContent = label.count;
      count.title = `${label.count} labelled items`;
      row.querySelector('[data-label-rename]').setAttribute('aria-label', `Save ${label.name}`);
      row.querySelector('[data-label-delete]').setAttribute('aria-label', `Delete ${label.name}`);
      showWhetherChanged(row);
    });
    rows.forEach((row) => {
      const hadFocus = row.contains(document.activeElement);
      row.remove();
      if (hadFocus) createInput.focus();
    });
  }

  // The page behind may show the notes of a label that has a new name or is gone. It is loaded again
  // only once this window is closed and everything is saved.
  function followShownLabel(from, to) {
    const shown = shownLabel === undefined ? new URL(location.href).searchParams.get('tag') : shownLabel;
    if (shown && shown.toLocaleLowerCase() === from.toLocaleLowerCase()) shownLabel = to;
  }

  function leaveIfNeeded() {
    if (shownLabel === undefined) return;
    location.assign(shownLabel ? `/Notebook?view=labels&tag=${encodeURIComponent(shownLabel)}` : '/Notebook?view=home');
  }

  async function load() {
    loading.hidden = false;
    empty.hidden = true;
    try {
      const labels = await refreshNotebookLabelCatalog();
      // Sorted again on opening, but never under someone who is editing.
      if (!list.contains(document.activeElement) && [...list.children].every((row) => typedName(row) === row.dataset.originalName)) list.replaceChildren();
      render(labels);
    } catch (error) {
      setFeedback(error.message || 'Unable to load labels.', true);
    } finally {
      loading.hidden = true;
    }
  }

  async function createLabel() {
    const name = normaliseLabelName(createInput.value);
    if (!name || busy) {
      if (!name) { setFeedback('Enter a label name.', true); createInput.focus(); }
      return;
    }
    const same = getNotebookLabelCatalog().find((label) => label.name.toLocaleLowerCase() === name.toLocaleLowerCase());
    if (same) {
      setFeedback(`The label “${same.name}” already exists.`, true);
      list.querySelector(`[data-label-id="${same.id}"]`)?.scrollIntoView?.({ block: 'nearest' });
      createInput.select();
      return;
    }
    busy = true;
    createButton.disabled = true;
    await inTurn(async () => {
      try {
        setFeedback('Creating…');
        const result = await NotebookApi.createLabel(name);
        setNotebookLabelCatalog(result.labels || []);
        render(result.labels || []);
        createInput.value = '';
        setFeedback('Label created.');
        options.onCatalogChange?.(result.labels || []);
      } catch (error) {
        setFeedback(error.message || 'Unable to create the label.', true);
      }
    });
    busy = false;
    createButton.disabled = false;
    if (!root.hidden && !list.contains(document.activeElement)) createInput.focus();
  }

  const typedName = (row) => normaliseLabelName(row.querySelector('input').value);
  const showWhetherChanged = (row) => {
    const tick = row.querySelector('[data-label-rename]');
    const hadFocus = document.activeElement === tick;
    tick.hidden = typedName(row) === row.dataset.originalName;
    if (hadFocus && tick.hidden) row.querySelector('[data-label-delete]').focus();
  };

  // A new name is saved on Enter and on leaving its box, so "Done" never throws it away.
  const saveName = (row) => inTurn(() => renameRow(row));

  async function renameRow(row) {
    // The label was joined with another one, or deleted, in the meantime.
    if (!row.isConnected) return;
    const input = row.querySelector('input');
    const previousName = row.dataset.originalName;
    const name = typedName(row);
    if (name === previousName) { showWhetherChanged(row); return; }
    if (!name) {
      input.value = previousName;
      showWhetherChanged(row);
      setFeedback('A label needs a name. The old name is kept.', true);
      return;
    }
    try {
      setFeedback('Saving…');
      const result = await NotebookApi.renameLabel(Number(row.dataset.labelId), name);
      const labels = result.labels || [];
      setNotebookLabelCatalog(labels);
      // Renaming to an existing name joins the two; its own spelling is the one that stays.
      const saved = labels.find((label) => label.name.toLocaleLowerCase() === name.toLocaleLowerCase());
      announceNotebookLabelChange(previousName, saved?.name || name);
      const own = labels.find((label) => String(label.id) === row.dataset.labelId);
      if (own) {
        // Words typed during the save stay, also when they are the old name again.
        if (typedName(row) === name && own.name !== name) input.value = own.name;
        row.dataset.originalName = own.name;
      }
      render(labels);
      setFeedback(root.hidden ? '' : 'Label updated.');
      if (root.hidden) showNotebookToast({ message: 'Label updated.', tone: 'neutral' });
      options.onCatalogChange?.(labels);
      followShownLabel(previousName, saved?.name || name);
    } catch (error) {
      // Words typed since then stay.
      if (typedName(row) === name) input.value = previousName;
      showWhetherChanged(row);
      const message = error.message || 'Unable to rename the label.';
      setFeedback(message, true);
      if (root.hidden) showNotebookToast({ message, tone: 'error' });
    }
  }

  const open = async () => {
    if (root.hidden) opener = document.activeElement;
    root.hidden = false;
    document.body.classList.add('notebook-modal-open');
    setFeedback('');
    await inTurn(load);
    if (!root.hidden && !list.contains(document.activeElement)) createInput.focus();
  };

  const close = () => {
    // Leaving the box saves a new name; do it before the window goes.
    if (list.contains(document.activeElement)) document.activeElement.blur();
    root.hidden = true;
    document.body.classList.remove('notebook-modal-open');
    setFeedback('');
    if (opener?.isConnected) opener.focus();
    opener = null;
    inTurn(() => { if (root.hidden) leaveIfNeeded(); });
  };

  createButton.addEventListener('click', createLabel);
  createInput.addEventListener('keydown', (event) => {
    if (event.key === 'Enter') { event.preventDefault(); createLabel(); }
    if (event.key === 'Escape' && createInput.value) { event.preventDefault(); createInput.value = ''; }
  });

  list.addEventListener('input', (event) => showWhetherChanged(event.target.closest('[data-label-id]')));
  list.addEventListener('change', (event) => saveName(event.target.closest('[data-label-id]')));
  list.addEventListener('keydown', (event) => {
    const row = event.target.matches('input') ? event.target.closest('[data-label-id]') : null;
    if (!row) return;
    if (event.key === 'Enter' && !event.isComposing) { event.preventDefault(); saveName(row); }
    if (event.key === 'Escape' && typedName(row) !== row.dataset.originalName) {
      event.preventDefault();
      event.target.value = row.dataset.originalName;
      showWhetherChanged(row);
    }
  });

  // Tab stays inside this window while it is open.
  root.addEventListener('keydown', (event) => {
    if (event.key !== 'Tab') return;
    const stops = [...root.querySelectorAll('section input, section button')].filter((element) => !element.hidden && !element.disabled);
    const last = stops[stops.length - 1];
    if (event.shiftKey && (document.activeElement === stops[0] || !stops.includes(document.activeElement))) { event.preventDefault(); last.focus(); }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); stops[0].focus(); }
  });

  root.addEventListener('click', async (event) => {
    if (event.target.closest('[data-label-manager-close]')) { close(); return; }
    const row = event.target.closest('[data-label-id]');
    if (!row || busy) return;
    if (event.target.closest('[data-label-rename]')) { saveName(row); return; }
    const id = Number(row.dataset.labelId);
    const input = row.querySelector('input');

    if (event.target.closest('[data-label-delete]')) {
      const confirmed = await confirmNotebookAction({
        title: 'Delete label?',
        message: `The label “${input.value}” will be removed from all notes.`,
        detail: 'The notes themselves will not be deleted.',
        confirmText: 'Delete label',
        tone: 'danger'
      });
      if (!confirmed) return;
      busy = true;
      await inTurn(async () => {
        try {
          setFeedback('Deleting…');
          const result = await NotebookApi.deleteLabel(id);
          setNotebookLabelCatalog(result.labels || []);
          announceNotebookLabelChange(row.dataset.originalName, null);
          render(result.labels || []);
          setFeedback('');
          showNotebookToast({ message: 'Label deleted.', tone: 'neutral' });
          options.onCatalogChange?.(result.labels || []);
          if (!root.hidden && !list.contains(document.activeElement)) createInput.focus();
          followShownLabel(row.dataset.originalName, null);
        } catch (error) {
          setFeedback(error.message || 'Unable to delete the label.', true);
        }
      });
      busy = false;
    }
  });

  document.addEventListener('keydown', (event) => {
    // The "Delete label?" question on top closes first, by itself.
    if (event.key !== 'Escape' || event.defaultPrevented || root.hidden || document.querySelector('dialog[open]')) return;
    event.preventDefault();
    close();
  });
  render(getNotebookLabelCatalog());
  return { open, close, reload: () => inTurn(load), render };
}

function escapeHtml(value) {
  return String(value).replace(/[&<>'"]/g, (character) => ({ '&':'&amp;','<':'&lt;','>':'&gt;',"'":'&#39;','"':'&quot;' }[character]));
}
