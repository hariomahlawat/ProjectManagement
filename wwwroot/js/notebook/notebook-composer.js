import { NotebookApi, NotebookApiError } from './notebook-api.js';
import { createChecklistEditor } from './notebook-checklist-editor.js';
import { canSaveWhileLeaving } from './notebook-editor.js';
import { reconcileMutation } from './notebook-reconcile.js';
import { applyNotebookSurfaceColour, initNotebookColourPicker } from './notebook-colour-picker.js';
import { initNotebookLabelPicker, refreshNotebookLabelCatalog } from './notebook-label-picker.js';
import { resizeTextareaToContent } from './notebook-textarea-autosize.js';
import { createReminderScheduler, formatReminderSummary, isFutureIstSchedule } from './notebook-reminder-scheduler.js';

const QUICK_DRAFT_PREFIX = 'prism.notebook.quickDraft';
const DRAFT_DEBOUNCE_MS = 250;
const BROKEN_OFF_MS = 1000;

// SECTION: Expandable notebook composer component
export function initNotebookComposer(root, board, view, options = {}) {
  if (!root) return null;
  const collapsed = root.querySelector('[data-composer-collapsed]');
  const expanded = root.querySelector('[data-composer-expanded]');
  const title = root.querySelector('[data-composer-title]');
  const body = root.querySelector('[data-composer-body]');
  const checklistRoot = root.querySelector('[data-composer-checklist]');
  const status = root.querySelector('[data-composer-status]');
  const pin = root.querySelector('[data-composer-pin]');
  const closeButton = root.querySelector('[data-composer-close]');
  const checklistButton = root.querySelector('[data-composer-open-checklist]');
  const colourPickerRoot = root.querySelector('[data-notebook-colour-picker]');
  const labelPickerRoot = root.querySelector('[data-notebook-label-picker]');
  const reminderPanel = root.querySelector('[data-composer-reminder-panel]');
  const reminderToggle = root.querySelector('[data-composer-reminder-toggle]');
  const reminderChip = root.querySelector('[data-composer-reminder-chip]');
  const reminderText = root.querySelector('[data-composer-reminder-text]');
  const showGlobalError = options.showGlobalError || (() => {});
  const applyCounts = options.applyCounts || (() => {});
  const currentUserId = root.closest('.notebook-shell')?.dataset.currentUserId || 'current';
  const draftKey = `${QUICK_DRAFT_PREFIX}:${currentUserId}`;

  let mode = 'collapsed';
  let isPinned = false;
  let created = null;
  let isSaving = false;
  let draftTimer = null;
  let clientRequestId = crypto.randomUUID();
  let colourPicker = null;
  let labelPicker = null;
  let reminder = null; // { date, time, iso } once a future time is chosen

  const checklist = createChecklistEditor(checklistRoot, { onChange: scheduleDraftSave, onRefused: showGlobalError });
  colourPicker = colourPickerRoot ? initNotebookColourPicker(colourPickerRoot, {
    value: '',
    onSelect: (value) => {
      applyNotebookSurfaceColour(root, value);
      scheduleDraftSave();
    }
  }) : null;
  labelPicker = labelPickerRoot ? initNotebookLabelPicker(labelPickerRoot, {
    value: [],
    onChange: () => scheduleDraftSave(),
    onError: (error) => showGlobalError(error?.message || 'Unable to create the label.')
  }) : null;

  // SECTION: Reminder for the new note
  // Any valid future time becomes the reminder immediately and shows as a chip; a preset
  // also closes the panel. A note with a reminder appears under Reminders.
  const scheduler = reminderPanel ? createReminderScheduler(reminderPanel, {
    onChange: (value) => {
      if (value.iso && isFutureIstSchedule(value.date, value.time)) setReminder(value);
    }
  }) : null;

  function renderReminder() {
    if (reminderChip) reminderChip.hidden = !reminder;
    if (reminderText) reminderText.textContent = reminder ? formatReminderSummary(reminder.date, reminder.time) : '';
    reminderToggle?.classList.toggle('is-active', Boolean(reminder));
  }

  function setReminder(value) {
    reminder = { date: value.date, time: value.time, iso: value.iso };
    renderReminder();
    scheduleDraftSave();
  }

  function setReminderPanelOpen(open) {
    if (!reminderPanel) return;
    reminderPanel.hidden = !open;
    reminderToggle?.setAttribute('aria-expanded', String(open));
    if (open) scheduler?.updatePresentation();
  }

  function clearReminder() {
    reminder = null;
    scheduler?.clear();
    setReminderPanelOpen(false);
    renderReminder();
  }

  const refreshBodyLayout = () => {
    if (!body || mode === 'checklist') return;
    resizeTextareaToContent(body, { minimumHeight: 56, maximumHeight: 200 });
  };

  const setStatus = (text, isError = false) => {
    if (!status) return;
    status.textContent = text || '';
    status.classList.toggle('is-error', isError);
  };
  const setDisabled = (disabled) => {
    // What is typed while the note is being saved would not be part of it.
    title.readOnly = disabled;
    body.readOnly = disabled;
    checklist.setReadOnly(disabled);
    if (closeButton) closeButton.disabled = disabled;
    if (checklistButton) checklistButton.disabled = disabled;
    if (pin) pin.disabled = disabled;
    if (reminderToggle) reminderToggle.disabled = disabled;
    colourPicker?.setBusy(disabled);
    labelPicker?.setBusy(disabled);
  };
  const renderPinState = () => {
    if (!pin) return;
    pin.classList.toggle('is-active', isPinned);
    pin.setAttribute('aria-pressed', isPinned ? 'true' : 'false');
    const label = isPinned ? 'Unpin note' : 'Pin note';
    pin.setAttribute('aria-label', label);
    pin.title = label;
  };

  const setMode = (next, { persist = true } = {}) => {
    mode = next;
    root.dataset.state = next;
    collapsed.hidden = next !== 'collapsed';
    expanded.hidden = next === 'collapsed';
    body.hidden = next === 'checklist';
    checklistRoot.hidden = next !== 'checklist';
    if (next === 'checklist') checklist.refreshLayout?.();
    else queueMicrotask(refreshBodyLayout);
    if (persist) scheduleDraftSave();
  };

  // SECTION: Composer payload composition
  const payload = () => ({
    title: title.value.trim(),
    body: body.value.trim(),
    type: mode === 'checklist' ? 'Checklist' : 'Note',
    priority: 'Normal',
    reminderAtUtc: reminder?.iso ?? null,
    colorKey: colourPicker?.getValue() || null,
    isPinned,
    labels: labelPicker?.getValue() || [],
    clientRequestId,
    checklistRows: mode === 'checklist'
      ? checklist.getRows()
        .map((row, index) => ({ id: row.id, text: row.text.trim(), isDone: row.isDone, sortOrder: (index + 1) * 1000 }))
        .filter((row) => row.text.length > 0)
      : []
  });
  const meaningful = (data) => Boolean(data.title || data.body || data.checklistRows.length);

  function clearStoredDraft() {
    sessionStorage.removeItem(draftKey);
  }

  function writeDraft({ isBeingSent = false } = {}) {
    draftTimer = null;
    if (isSaving) return;
    const data = payload();
    if (!meaningful(data)) {
      clearStoredDraft();
      return;
    }
    sessionStorage.setItem(draftKey, JSON.stringify({
      title: title.value,
      body: body.value,
      mode: mode === 'checklist' ? 'checklist' : 'note',
      checklistRows: checklist.getRows(),
      isPinned,
      colorKey: colourPicker?.getValue() || null,
      labels: labelPicker?.getValue() || [],
      reminder,
      clientRequestId,
      isBeingSent,
      savedAtUtc: new Date().toISOString()
    }));
  }

  function scheduleDraftSave() {
    if (draftTimer) window.clearTimeout(draftTimer);
    draftTimer = window.setTimeout(() => writeDraft(), DRAFT_DEBOUNCE_MS);
  }

  function readStoredDraft() {
    const raw = sessionStorage.getItem(draftKey);
    if (!raw) return null;
    try {
      const parsed = JSON.parse(raw);
      if (!parsed || typeof parsed !== 'object') throw new Error('Invalid Notebook draft.');
      return parsed;
    } catch {
      clearStoredDraft();
      return null;
    }
  }

  const reset = ({ clearDraft = true } = {}) => {
    if (draftTimer) window.clearTimeout(draftTimer);
    draftTimer = null;
    title.value = '';
    body.value = '';
    checklist.clear();
    isPinned = false;
    colourPicker?.setValue('');
    labelPicker?.setValue([]);
    applyNotebookSurfaceColour(root, '');
    created = null;
    clientRequestId = crypto.randomUUID();
    renderPinState();
    clearReminder();
    setStatus('');
    refreshBodyLayout();
    if (clearDraft) clearStoredDraft();
  };

  function restoreDraft() {
    const draft = readStoredDraft();
    if (!draft) return false;
    title.value = String(draft.title || '');
    body.value = String(draft.body || '');
    checklist.setRows(Array.isArray(draft.checklistRows) ? draft.checklistRows : []);
    isPinned = Boolean(draft.isPinned);
    colourPicker?.setValue(draft.colorKey || '');
    labelPicker?.setValue(Array.isArray(draft.labels) ? draft.labels : []);
    applyNotebookSurfaceColour(root, draft.colorKey || '');
    renderPinState();
    if (draft.reminder?.date && draft.reminder?.time && isFutureIstSchedule(draft.reminder.date, draft.reminder.time)) {
      scheduler?.setValue(draft.reminder);
      setReminder({ ...draft.reminder, iso: scheduler?.getValue().iso ?? draft.reminder.iso });
    }
    if (typeof draft.clientRequestId === 'string' && draft.clientRequestId) clientRequestId = draft.clientRequestId;
    setMode(draft.mode === 'checklist' ? 'checklist' : 'note', { persist: false });
    // The page was left while this was being saved, for example by a click on a link: finish it.
    // The server knows the request by its id, so nothing is made twice.
    if (draft.isBeingSent) closeComposer();
    return true;
  }

  // SECTION: Mutation and reconciliation lifecycle
  // Closed by its button or Escape: the cursor goes back to "Take a note".
  async function dismissComposer() {
    const closed = await closeComposer();
    // Saving takes a moment: someone who is already typing elsewhere keeps the cursor there.
    const active = document.activeElement;
    if (closed && (!active || active === document.body || root.contains(active))) root.querySelector('[data-composer-open-note]')?.focus?.();
    return closed;
  }

  async function closeComposer() {
    let data = payload();
    if (!meaningful(data)) {
      reset();
      setMode('collapsed', { persist: false });
      return true;
    }
    if (isSaving) return false;
    // Whatever is in the reminder fields is what gets saved: an earlier accepted time must
    // not be submitted in place of an edited one, and an invalid or past time keeps the box
    // open (with the panel and its error showing) instead of being silently dropped.
    const entered = scheduler?.getValue();
    if (entered && (entered.date || entered.time)) {
      const check = scheduler.validate({ focus: true });
      if (!check.valid) {
        setReminderPanelOpen(true);
        scheduler.validate({ focus: true }); // opening the panel clears the message; show it again
        setStatus('Fix the reminder time or remove it.', true);
        return false;
      }
      setReminder(scheduler.getValue());
      data = payload();
    }
    colourPicker?.close();
    labelPicker?.close();
    if (draftTimer) window.clearTimeout(draftTimer);
    draftTimer = null;
    writeDraft({ isBeingSent: true });
    isSaving = true;
    setDisabled(true);
    setStatus('Saving…');
    try {
      if (!created) created = await NotebookApi.createItem(data, { keepalive: canSaveWhileLeaving(data) });
      if (!created?.item) {
        throw new NotebookApiError('The create response did not contain the new note.', { code: 'notebook_invalid_mutation_response' });
      }

      await reconcileMutation({
        response: created,
        board,
        view: view || 'home',
        getCardHtml: NotebookApi.getCardHtml,
        applyCounts,
        preservePosition: false,
        prepend: true,
        showGlobalError,
        renderFailureMessage: 'The note was saved, but its card could not be rendered. Reload the page.',
        reconcileFailureMessage: 'The note was saved, but the board could not refresh. Reload the page.'
      });
      if (data.labels.length > 0) {
        try { await refreshNotebookLabelCatalog(); }
        catch (error) { console.warn('Notebook label counts could not be refreshed after quick capture.', error); }
      }
      reset();
      setMode('collapsed', { persist: false });
      return true;
    } catch (error) {
      // Leaving the page also breaks the request off. That is no failure: this page is gone before the
      // draft is written again, it stays marked as being sent, and the next page finishes it.
      draftTimer = window.setTimeout(() => writeDraft(), BROKEN_OFF_MS);
      setStatus(`Not saved. ${error.message || ''} Press Close to try again.`.replace(/\s+/g, ' '), true);
      return false;
    } finally {
      isSaving = false;
      setDisabled(false);
    }
  }

  root.querySelector('[data-composer-open-note]')?.addEventListener('click', () => {
    if (isSaving) return;
    setMode('note');
    body.focus();
  });
  checklistButton?.addEventListener('click', () => {
    if (isSaving) return;
    setMode('checklist');
    if (checklist.getRows().length === 0) checklist.setRows([{ text: '' }]);
    checklist.focusFirst();
  });
  closeButton?.addEventListener('click', dismissComposer);
  reminderToggle?.addEventListener('click', () => setReminderPanelOpen(reminderPanel?.hidden ?? false));
  root.querySelector('[data-composer-reminder-toggle-chip]')?.addEventListener('click', () => setReminderPanelOpen(true));
  root.querySelector('[data-composer-reminder-clear]')?.addEventListener('click', () => { clearReminder(); scheduleDraftSave(); });
  reminderPanel?.addEventListener('click', (event) => {
    if (event.target.closest('[data-reminder-preset]') && reminder) setReminderPanelOpen(false);
  });
  root.querySelector('[data-composer-open-reminder]')?.addEventListener('click', () => {
    if (isSaving) return;
    setMode('note');
    setReminderPanelOpen(true);
    title.focus();
  });

  // Clicking anywhere outside the open composer saves and closes it, as in Keep. Dialogs,
  // toasts and the label manager are separate surfaces and do not count as "outside".
  document.addEventListener('pointerdown', (event) => {
    if (mode === 'collapsed' || isSaving || root.contains(event.target)) return;
    if (event.target.closest?.('.notebook-modal, .notebook-toast-region, [data-notebook-label-manager], .notebook-confirm, .modal')) return;
    closeComposer();
  });
  pin?.addEventListener('click', () => {
    if (isSaving) return;
    isPinned = !isPinned;
    renderPinState();
    scheduleDraftSave();
  });
  title?.addEventListener('input', scheduleDraftSave);
  body?.addEventListener('input', () => {
    refreshBodyLayout();
    scheduleDraftSave();
  });
  // The draft lives only in this tab: closing the tab would lose the text, so ask first.
  function handleLeaving(event) {
    writeDraft();
    if (mode === 'collapsed' || !meaningful(payload())) return;
    if (isSaving && canSaveWhileLeaving(payload())) return;
    event.preventDefault();
    event.returnValue = '';
  }
  window.addEventListener('beforeunload', handleLeaving);

  // A quick-capture draft survives an accidental refresh in the current browser session.
  if (!restoreDraft()) renderPinState();

  return {
    close: dismissComposer,
    isOpen: () => mode !== 'collapsed',
    destroy() {
      if (draftTimer) window.clearTimeout(draftTimer);
      labelPicker?.destroy?.();
      window.removeEventListener('beforeunload', handleLeaving);
    }
  };
}
