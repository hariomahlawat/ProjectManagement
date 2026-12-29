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
  let renaming = Promise.resolve();

  const setFeedback = (text = '', error = false) => {
    feedback.textContent = text;
    feedback.hidden = !text;
    feedback.classList.toggle('is-error', error);
  };

  function render(labels = getNotebookLabelCatalog()) {
    list.innerHTML = '';
    empty.hidden = labels.length !== 0;
    labels.forEach((label) => {
      const row = document.createElement('div');
      row.className = 'notebook-label-manager__row';
      row.dataset.labelId = String(label.id);
      row.dataset.originalName = label.name;
      row.innerHTML = `
        <i class="bi bi-tag" aria-hidden="true"></i>
        <input value="${escapeHtml(label.name)}" maxlength="60" aria-label="Label name ${escapeHtml(label.name)}" />
        <span title="${label.count} labelled items">${label.count}</span>
        <button type="button" data-label-rename hidden aria-label="Save ${escapeHtml(label.name)}"><i class="bi bi-check-lg"></i></button>
        <button type="button" data-label-delete aria-label="Delete ${escapeHtml(label.name)}"><i class="bi bi-trash"></i></button>`;
      list.appendChild(row);
    });
  }

  async function load() {
    loading.hidden = false;
    empty.hidden = true;
    try {
      const labels = await refreshNotebookLabelCatalog();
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
    try {
      busy = true;
      createButton.disabled = true;
      setFeedback('Creating…');
      const result = await NotebookApi.createLabel(name);
      setNotebookLabelCatalog(result.labels || []);
      render(result.labels || []);
      createInput.value = '';
      setFeedback('Label created.');
      options.onCatalogChange?.(result.labels || []);
      createInput.focus();
    } catch (error) {
      setFeedback(error.message || 'Unable to create the label.', true);
    } finally {
      busy = false;
      createButton.disabled = false;
    }
  }

  const typedName = (row) => normaliseLabelName(row.querySelector('input').value);
  const showWhetherChanged = (row) => { row.querySelector('[data-label-rename]').hidden = typedName(row) === row.dataset.originalName; };

  // A new name is saved on Enter and on leaving its box, so "Done" never throws it away.
  function saveName(row) {
    renaming = renaming.then(() => renameRow(row));
    return renaming;
  }

  async function renameRow(row) {
    const input = row.querySelector('input');
    const previousName = row.dataset.originalName;
    const name = typedName(row);
    if (!row.isConnected || name === previousName) { showWhetherChanged(row); return; }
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
      if (saved && String(saved.id) === row.dataset.labelId) {
        // Only this row changes: the person may already be typing in the next one.
        row.dataset.originalName = saved.name;
        if (typedName(row) === name) input.value = saved.name;
        input.setAttribute('aria-label', `Label name ${saved.name}`);
        row.querySelector('[data-label-rename]').setAttribute('aria-label', `Save ${saved.name}`);
        row.querySelector('[data-label-delete]').setAttribute('aria-label', `Delete ${saved.name}`);
        showWhetherChanged(row);
      } else {
        render(labels);
        if (!root.contains(document.activeElement) && !root.hidden) createInput.focus();
      }
      setFeedback(root.hidden ? '' : 'Label updated.');
      if (root.hidden) showNotebookToast({ message: 'Label updated.', tone: 'neutral' });
      options.onCatalogChange?.(labels);
      const currentTag = new URL(location.href).searchParams.get('tag');
      if (currentTag && currentTag.toLocaleLowerCase() === previousName.toLocaleLowerCase()) {
        location.assign(`/Notebook?view=labels&tag=${encodeURIComponent(name)}`);
      }
    } catch (error) {
      input.value = previousName;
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
    await load();
    queueMicrotask(() => createInput.focus());
  };

  const close = () => {
    // Leaving the box saves a new name; do it before the window goes.
    if (list.contains(document.activeElement)) document.activeElement.blur();
    root.hidden = true;
    document.body.classList.remove('notebook-modal-open');
    setFeedback('');
    if (opener?.isConnected) opener.focus();
    opener = null;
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
      try {
        busy = true;
        await renaming;
        setFeedback('Deleting…');
        const result = await NotebookApi.deleteLabel(id);
        setNotebookLabelCatalog(result.labels || []);
        announceNotebookLabelChange(row.dataset.originalName, null);
        render(result.labels || []);
        createInput.focus();
        setFeedback('');
        showNotebookToast({ message: 'Label deleted.', tone: 'neutral' });
        options.onCatalogChange?.(result.labels || []);
        const currentTag = new URL(location.href).searchParams.get('tag');
        if (currentTag && currentTag.toLocaleLowerCase() === row.dataset.originalName.toLocaleLowerCase()) {
          location.assign('/Notebook?view=home');
        }
      } catch (error) {
        setFeedback(error.message || 'Unable to delete the label.', true);
      } finally { busy = false; }
    }
  });

  document.addEventListener('keydown', (event) => {
    // The "Delete label?" question on top closes first, by itself.
    if (event.key !== 'Escape' || event.defaultPrevented || root.hidden || document.querySelector('dialog[open]')) return;
    event.preventDefault();
    close();
  });
  render(getNotebookLabelCatalog());
  return { open, close, reload: load, render };
}

function escapeHtml(value) {
  return String(value).replace(/[&<>'"]/g, (character) => ({ '&':'&amp;','<':'&lt;','>':'&gt;',"'":'&#39;','"':'&quot;' }[character]));
}
