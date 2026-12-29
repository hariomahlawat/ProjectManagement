import { NotebookApi, NotebookApiError } from './notebook-api.js';
import { createAutosave } from './notebook-autosave.js';
import { createChecklistEditor, splitToLength } from './notebook-checklist-editor.js';
import { reconcileMutation, requireMutationItem } from './notebook-reconcile.js';
import { getFirstValidationMessage, getValidationMessages } from './notebook-errors.js';
import { initNotebookColourPicker, applyNotebookSurfaceColour } from './notebook-colour-picker.js';
import { initNotebookLabelPicker, normaliseLabels } from './notebook-label-picker.js';
import { confirmNotebookAction } from './notebook-confirm-dialog.js';
import { createReminderScheduler, toIstPartsFromIso } from './notebook-reminder-scheduler.js';
import { resizeTextareaToContent } from './notebook-textarea-autosize.js';

export const ConflictType = Object.freeze({
  StaleDraft: 'stale-draft',
  ExternalUpdate: 'external-update',
  VersionConflict: 'version-conflict'
});

export const SaveState = Object.freeze({
  Idle: 'idle',
  Saving: 'saving',
  Saved: 'saved',
  Forbidden: 'forbidden',
  Error: 'error'
});


export const EditorSelectors = Object.freeze({
  template: '#notebook-editor-template',
  editor: '[data-notebook-editor]',
  title: '[data-modal-title]',
  body: '[data-modal-body]',
  checklist: '[data-modal-checklist]',
  pin: '[data-modal-pin]',
  saveState: '[data-notebook-save-state]',
  conflict: '[data-notebook-conflict]',
  conflictMessage: '[data-notebook-conflict-message]',
  useLocal: '[data-notebook-use-local]',
  reloadLatest: '[data-notebook-reload-latest]',
  copyLocal: '[data-notebook-copy-local]'
});

export function requireEditorElement(root, selector) {
  const element = root?.querySelector?.(selector);
  if (!element) {
    const error = new Error(`Notebook editor template is missing required element: ${selector}`);
    error.code = 'notebook_editor_template_invalid';
    throw error;
  }
  return element;
}

export function cloneNotebookEditorTemplate(documentRef = document) {
  const template = documentRef?.querySelector?.(EditorSelectors.template);
  if (!template || template.tagName !== 'TEMPLATE') {
    const error = new Error(`Notebook editor template was not found: ${EditorSelectors.template}`);
    error.code = 'notebook_editor_template_missing';
    throw error;
  }

  const editor = template.content?.firstElementChild?.cloneNode(true);
  if (!editor?.matches?.(EditorSelectors.editor)) {
    const error = new Error(`Notebook editor template must contain a single ${EditorSelectors.editor} root element.`);
    error.code = 'notebook_editor_template_invalid';
    throw error;
  }

  [
    EditorSelectors.title,
    EditorSelectors.body,
    EditorSelectors.checklist,
    EditorSelectors.pin,
    EditorSelectors.saveState,
    EditorSelectors.conflict,
    EditorSelectors.conflictMessage,
    EditorSelectors.useLocal,
    EditorSelectors.reloadLatest,
    EditorSelectors.copyLocal
  ].forEach((selector) => requireEditorElement(editor, selector));

  return editor;
}

export function shouldTreatDraftAsConflict(draft, currentItem) {
  return Boolean(draft?.sourceVersion && currentItem?.version && draft.sourceVersion !== currentItem.version);
}

// The note may have become a checklist, or plain text, since the draft was kept. Its words are then
// shown in the form the note has now; without this the editor would show an empty box.
export function fitDraftToType(draft, type) {
  if (!draft?.type || !type || (draft.type === 'Checklist') === (type === 'Checklist')) return draft;
  const rows = Array.isArray(draft.checklistRows) ? draft.checklistRows : [];
  if (type === 'Checklist') {
    const lines = String(draft.body ?? '').split(/\r?\n/).filter((text) => text.trim()).flatMap((text) => splitToLength(text.trim()));
    return { ...draft, type, body: '', checklistRows: [...rows, ...lines.map((text) => ({ text, isDone: false }))] };
  }
  const hasText = (text) => String(text ?? '').trim();
  // The text first, an empty line, then the rows: as the server does when check boxes are hidden.
  const parts = [draft.body, rows.map((row) => row?.text).filter(hasText).join('\n')].filter(hasText);
  return { ...draft, type, body: parts.join('\n\n'), checklistRows: [] };
}

// A draft that already matches the saved note needs no question: the last save simply arrived after
// the page was left. Spaces at the ends and row numbers differ between the two and do not count.
export function draftMatchesItem(draft, currentItem) {
  const title = (value) => { const text = String(value ?? '').trim(); return text === 'Untitled' ? '' : text; };
  const body = (value) => String(value ?? '').replace(/\r\n/g, '\n').trim();
  const rows = (value) => JSON.stringify((Array.isArray(value) ? value : [])
    .map((row) => [String(row?.text ?? '').trim(), Boolean(row?.isDone)])
    .filter(([text]) => text.length > 0));
  return title(draft?.title) === title(currentItem?.title)
    && body(draft?.body) === body(currentItem?.body)
    && rows(draft?.checklistRows) === rows(currentItem?.checklistRows);
}

// Browsers let a request outlive the page only up to 64 KB, counted over all such requests.
export const LEAVE_SAVE_MAX_BYTES = 60_000;

export function canSaveWhileLeaving(payload) {
  return new TextEncoder().encode(JSON.stringify(payload ?? {})).length <= LEAVE_SAVE_MAX_BYTES;
}

export function shouldIgnoreSaveResult(saveResult, currentConflictGeneration) {
  return Number.isInteger(saveResult?.conflictGenerationAtDispatch)
    && saveResult.conflictGenerationAtDispatch !== currentConflictGeneration;
}

export function serialiseNotebookContent({ title = '', body = '', type = 'Note', checklistRows = [] } = {}) {
  const sections = [String(title).trim(), String(body).trim()].filter(Boolean);
  if (type === 'Checklist') {
    const rows = (Array.isArray(checklistRows) ? checklistRows : [])
      .filter((row) => String(row?.text ?? '').trim().length > 0)
      .map((row) => `${row?.isDone ? '☑' : '☐'} ${String(row.text).trim()}`);
    if (rows.length) sections.push(rows.join('\n'));
  }
  return sections.join('\n\n');
}


// The body grows with its content; the dialog scrolls instead of a small inner box.
const NOTEBOOK_BODY_UNBOUNDED_HEIGHT = 1_000_000;

export function resizeNotebookBodyEditor(textarea, itemType = 'Note') {
  const isChecklist = String(itemType || '').toLowerCase() === 'checklist';
  return resizeTextareaToContent(textarea, {
    minimumHeight: isChecklist ? 46 : 64,
    maximumHeight: NOTEBOOK_BODY_UNBOUNDED_HEIGHT
  });
}

// "Edited 14:05" today, "Edited 21 Oct" this year, "Edited 21 Oct 2025" otherwise (IST).
export function formatNotebookEditedAt(value, now = new Date()) {
  const date = value ? new Date(value) : null;
  if (!date || Number.isNaN(date.getTime())) return '';
  const zone = 'Asia/Kolkata';
  const dayKey = (d) => d.toLocaleDateString('en-CA', { timeZone: zone });
  const yearOf = (d) => d.toLocaleDateString('en-GB', { timeZone: zone, year: 'numeric' });
  if (dayKey(date) === dayKey(now)) {
    return `Edited ${date.toLocaleTimeString('en-GB', { timeZone: zone, hour: '2-digit', minute: '2-digit', hour12: false })}`;
  }
  const options = { timeZone: zone, day: 'numeric', month: 'short' };
  if (yearOf(date) !== yearOf(now)) options.year = 'numeric';
  return `Edited ${date.toLocaleDateString('en-GB', options)}`;
}

// Longer than any ordinary answer of a busy server.
const SETTING_TIMEOUT_MS = 30_000;

// SECTION: Notebook modal editor lifecycle and coordinated mutations
export function initNotebookEditor(board, view, options = {}) {
  let modal;
  let item;
  let autosave;
  let checklist;
  let colourPicker;
  let labelPicker;
  let reminderScheduler;
  let trigger;
  let openedByPushState = false;
  let currentSaveError = null;
  let draftSourceVersion = null;
  let blockedByValidation = false;
  let lastValidationFingerprint = null;
  let conflictGeneration = 0;
  let directSaveSequence = 0;
  let noteSession = 0; // a new number whenever a note is opened or closed
  let settingQueue = Promise.resolve();
  let settingInProgress = null;
  let settingsUnsent = 0;
  let settingsRunning = 0;
  let unansweredTexts = []; // what was sent when no answer came back
  let isClosing = false;
  let isLeavingByChoice = false;

  const conflictState = {
    active: false,
    type: null,
    pendingServerItem: null,
    localDraft: null,
    message: null,
    resolving: false,
    error: null,
    pendingColour: null,
    pendingLabels: null,
    pendingReminder: null,
    pendingPinned: null
  };

  const shell = options.shell || document.querySelector('.notebook-shell');
  const dirtyState = { title: false, body: false, checklist: false };
  const editRevision = { title: 0, body: 0, checklist: 0 };
  const buildNoteUrl = (id) => {
    const url = new URL(location.href);
    id ? url.searchParams.set('note', id) : url.searchParams.delete('note');
    return url;
  };
  const focusableSelector = 'a[href],button:not([disabled]),textarea:not([disabled]),input:not([disabled]),select:not([disabled]),[tabindex]:not([tabindex="-1"])';

  // An answer can arrive after its note was closed and another one opened. It must not touch that one.
  function sameNote() {
    const session = noteSession;
    return () => Boolean(item) && session === noteSession;
  }

  function startNoteSession() {
    noteSession += 1;
    settingQueue = Promise.resolve();
    settingInProgress = null;
    settingsUnsent = 0;
    settingsRunning = 0;
    unansweredTexts = [];
  }

  function accessLevel(target = item) {
    return String(target?.accessLevel || 'None').toLowerCase();
  }

  function hasCapability(target, property, minimumAccess) {
    if (typeof target?.[property] === 'boolean') return target[property];
    const rank = { none: 0, viewer: 1, editor: 2, owner: 3 };
    return (rank[accessLevel(target)] || 0) >= minimumAccess;
  }

  const canEditContent = (target = item) => hasCapability(target, 'canEditContent', 2);
  const canManageMetadata = (target = item) => hasCapability(target, 'canManageMetadata', 3);

  function refreshEditorLayout() {
    if (!modal) return;
    resizeNotebookBodyEditor(modal.querySelector('[data-modal-body]'), item?.type || 'Note');
    if (item?.type === 'Checklist') checklist?.refreshLayout?.();
  }

  function applyAccessMode(target = item) {
    if (!modal || !target) return;
    const editable = canEditContent(target);
    const metadata = canManageMetadata(target);
    const title = modal.querySelector('[data-modal-title]');
    const body = modal.querySelector('[data-modal-body]');
    const toolbar = modal.querySelector('[data-notebook-editor-toolbar]');
    const labelHost = modal.querySelector('[data-notebook-label-picker]');
    const reminderRoot = modal.querySelector('[data-notebook-edit-reminder]');
    const banner = modal.querySelector('[data-notebook-access-banner]');
    const bannerText = modal.querySelector('[data-notebook-access-text]');
    const bannerIcon = modal.querySelector('[data-notebook-access-icon]');

    if (title) title.readOnly = !editable;
    if (body) body.readOnly = !editable;
    checklist?.setReadOnly?.(!editable);
    if (toolbar) toolbar.hidden = !metadata;
    if (labelHost) labelHost.hidden = !metadata;
    if (reminderRoot) reminderRoot.hidden = !metadata;
    modal.classList.toggle('is-read-only', !editable);

    const level = accessLevel(target);
    if (banner) banner.hidden = level === 'owner';
    if (bannerText && level !== 'owner') {
      const owner = target.ownerDisplayName || 'the note owner';
      bannerText.textContent = level === 'viewer'
        ? `View only · Shared by ${owner}`
        : level === 'editor'
          ? `Can edit · Shared by ${owner}`
          : 'You no longer have access to this note.';
    }
    if (bannerIcon) bannerIcon.className = `bi ${level === 'editor' ? 'bi-pencil-square' : level === 'none' ? 'bi-shield-x' : 'bi-eye'}`;
  }

  function setSaveStatus(text, state = SaveState.Idle) {
    const el = modal?.querySelector('[data-notebook-save-state]');
    if (el) {
      el.textContent = text || '';
      el.dataset.state = state;
    }

    const retry = modal?.querySelector('[data-notebook-retry]');
    const reloadApplication = modal?.querySelector('[data-notebook-reload-application]');
    const discard = modal?.querySelector('[data-modal-discard]');
    const signIn = modal?.querySelector('[data-notebook-sign-in]');
    const copy = modal?.querySelector('[data-notebook-copy-unsaved]');

    if (retry) retry.hidden = !['network', 'server', 'error'].includes(state);
    if (reloadApplication) reloadApplication.hidden = state !== 'client-version';
    if (discard) discard.hidden = !['network', 'server', 'error', 'client-version', 'session-expired', 'forbidden'].includes(state);
    if (signIn) signIn.hidden = state !== 'session-expired';
    if (copy) copy.hidden = !['session-expired', 'forbidden', 'network', 'server', 'error'].includes(state);
  }

  // SECTION: Labels shown on the open note
  // The label picker keeps its chips inside a popover; these chips keep the note's
  // labels visible while editing. Owners can click one to open the picker.
  function setEditorLabels(values) {
    labelPicker?.setValue(values);
    const root = modal?.querySelector('[data-notebook-editor-labels]');
    if (!root) return;
    const names = (Array.isArray(values) ? values : []).map((label) => label?.name ?? label).filter(Boolean);
    const editable = canManageMetadata();
    root.replaceChildren(...names.map((name) => {
      const chip = document.createElement(editable ? 'button' : 'span');
      chip.className = 'notebook-tag-chip';
      chip.textContent = name;
      if (editable) {
        chip.type = 'button';
        chip.title = 'Edit labels';
        chip.dataset.editorLabelChip = '';
      }
      return chip;
    }));
    root.hidden = names.length === 0;
  }

  // An untouched note shows when it was last edited; after a save the status reads "Saved".
  function showLastEdited(target = item) {
    setSaveStatus(formatNotebookEditedAt(target?.updatedAtUtc), SaveState.Idle);
  }

  function renderConflictState() {
    const panel = modal?.querySelector('[data-notebook-conflict]');
    const message = modal?.querySelector('[data-notebook-conflict-message]');
    const pin = modal?.querySelector('[data-modal-pin]');
    const useLocal = modal?.querySelector('[data-notebook-use-local]');
    const reloadLatestButton = modal?.querySelector('[data-notebook-reload-latest]');
    const copyLocal = modal?.querySelector('[data-notebook-copy-local]');
    const reminderToggle = modal?.querySelector('[data-notebook-edit-reminder-toggle]');
    const reminderSave = modal?.querySelector('[data-notebook-edit-reminder-save]');
    const reminderRemove = modal?.querySelector('[data-notebook-edit-reminder-remove]');
    if (!panel) return;

    panel.hidden = !conflictState.active;
    if (message) {
      message.textContent = conflictState.resolving
        ? 'Saving your changes…'
        : (conflictState.error || conflictState.message || 'This note changed elsewhere.');
    }
    if (pin) pin.disabled = conflictState.active;
    if (reminderToggle) reminderToggle.disabled = conflictState.active;
    if (reminderSave) reminderSave.disabled = conflictState.active || conflictState.resolving;
    if (reminderRemove) reminderRemove.disabled = conflictState.active || conflictState.resolving;
    const onlySetting = !hasDirtyChanges() && hasPendingSettings();
    if (useLocal) {
      useLocal.disabled = conflictState.resolving;
      useLocal.textContent = onlySetting ? 'Apply setting' : 'Use my changes';
    }
    if (copyLocal) copyLocal.hidden = onlySetting;
    if (reloadLatestButton) reloadLatestButton.disabled = conflictState.resolving;
    if (copyLocal) copyLocal.disabled = conflictState.resolving;

    if (conflictState.active) setSaveStatus('', SaveState.Idle);
  }

  function clearConflictState() {
    conflictState.active = false;
    conflictState.type = null;
    conflictState.pendingServerItem = null;
    conflictState.localDraft = null;
    conflictState.message = null;
    conflictState.resolving = false;
    conflictState.error = null;
    conflictState.pendingColour = null;
    conflictState.pendingLabels = null;
    conflictState.pendingReminder = null;
    conflictState.pendingPinned = null;
    renderConflictState();
  }

  function isConflictBlocked() {
    return conflictState.active;
  }

  function activateConflict({ type, pendingServerItem = null, localDraft = null, pendingColour = undefined, pendingLabels = undefined, pendingReminder = undefined, pendingPinned = undefined, message }) {
    conflictGeneration += 1;
    conflictState.active = true;
    conflictState.type = type;
    if (pendingServerItem) conflictState.pendingServerItem = pendingServerItem;
    conflictState.localDraft = localDraft ?? conflictState.localDraft;
    if (pendingColour !== undefined) conflictState.pendingColour = pendingColour;
    if (pendingLabels !== undefined) conflictState.pendingLabels = pendingLabels;
    if (pendingReminder !== undefined) conflictState.pendingReminder = pendingReminder;
    if (pendingPinned !== undefined) conflictState.pendingPinned = pendingPinned;
    conflictState.message = message || 'This note changed elsewhere.';
    conflictState.resolving = false;
    conflictState.error = null;
    autosave?.cancel?.({ abortActive: true });
    preserveUnsavedDraft();
    renderConflictState();
  }

  function buildCurrentPayload() {
    return buildUpdatePayload({
      title: modal.querySelector('[data-modal-title]').value,
      body: modal.querySelector('[data-modal-body]').value,
      type: item.type,
      checklistRows: item.type === 'Checklist' ? checklist.getRows() : []
    });
  }

  function markChanged(field) {
    if (!canEditContent()) return;
    editRevision[field] += 1;
    dirtyState[field] = true;
    if (!draftSourceVersion) draftSourceVersion = item?.version ?? null;
  }

  function resetDirtyState() {
    dirtyState.title = false;
    dirtyState.body = false;
    dirtyState.checklist = false;
  }

  function resetEditRevision() {
    editRevision.title = 0;
    editRevision.body = 0;
    editRevision.checklist = 0;
  }

  function applySubmittedRevision(submittedRevision = {}) {
    dirtyState.title = editRevision.title !== submittedRevision.title;
    dirtyState.body = editRevision.body !== submittedRevision.body;
    dirtyState.checklist = editRevision.checklist !== submittedRevision.checklist;
  }

  function hasDirtyChanges() {
    return dirtyState.title || dirtyState.body || dirtyState.checklist;
  }

  function scheduleAutosave() {
    if (!canEditContent()) return;
    if (isConflictBlocked()) {
      preserveUnsavedDraft();
      renderConflictState();
      return;
    }

    const nextPayload = buildCurrentPayload();
    const nextFingerprint = validationFingerprint(nextPayload);
    if (blockedByValidation && nextFingerprint === lastValidationFingerprint) return;
    if (blockedByValidation) clearValidationBlock();
    autosave?.schedule(nextPayload);
  }

  function clearValidationBlock() {
    blockedByValidation = false;
    lastValidationFingerprint = null;
    renderValidationErrors([]);
  }

  function configureAutosave() {
    autosave?.stop();
    autosave = null;
    if (!canEditContent()) return;
    const still = sameNote();
    autosave = createAutosave({
      save: saveLatest,
      onSaving: () => {
        if (still() && !isConflictBlocked()) setSaveStatus('Saving…', SaveState.Saving);
      },
      onPersisted: (result) => (still() ? applyPersistedResponse(result) : undefined),
      onSaveError: (error) => (still() ? handleEditorError(error) : { retryable: false }),
      onReconcileError: () => (still() ? handleReconcileError() : undefined)
    });
  }

  function renderPin() {
    const pin = modal.querySelector('[data-modal-pin]');
    pin?.classList.toggle('is-active', Boolean(item?.isPinned));
    if (pin) {
      const isOwner = canManageMetadata();
      pin.hidden = !isOwner;
      pin.setAttribute('aria-label', item?.isPinned ? 'Unpin note' : 'Pin note');
      pin.disabled = conflictState.active || !isOwner;
    }
  }

  function setReminderStatus(message = '', isError = false) {
    const status = modal?.querySelector('[data-notebook-edit-reminder-status]');
    if (!status) return;
    status.textContent = message;
    status.classList.toggle('is-error', Boolean(isError));
  }

  function setReminderPanelExpanded(expanded) {
    const toggle = modal?.querySelector('[data-notebook-edit-reminder-toggle]');
    const panel = modal?.querySelector('[data-notebook-edit-reminder-panel]');
    if (!toggle || !panel) return;
    const open = Boolean(expanded);
    panel.hidden = !open;
    toggle.setAttribute('aria-expanded', String(open));
    toggle.classList.toggle('is-expanded', open);

    if (open && !item?.reminderAtUtc && !reminderScheduler?.getValue?.().date) {
      reminderScheduler?.setDefault?.();
    }
  }

  function renderReminderEditor(target = item) {
    const root = modal?.querySelector('[data-notebook-edit-reminder]');
    if (!root || !target) return;
    const canManage = canManageMetadata(target);
    root.hidden = !canManage;
    if (!canManage) return;

    const value = root.querySelector('[data-notebook-edit-reminder-value]');
    const priority = root.querySelector('[data-notebook-edit-reminder-priority]');
    const remove = root.querySelector('[data-notebook-edit-reminder-remove]');
    const parts = toIstPartsFromIso(target.reminderAtUtc);

    reminderScheduler?.setValue?.(parts, { markTouched: false, validate: false });
    if (priority) priority.value = target.priority || 'Normal';
    if (value) value.textContent = target.reminderDisplay || (target.reminderAtUtc ? 'Reminder set' : 'None');
    if (remove) remove.hidden = !target.reminderAtUtc;
    setReminderStatus('');
  }

  async function saveReminder() {
    if (!item || !canManageMetadata() || isConflictBlocked()) return;
    const save = modal.querySelector('[data-notebook-edit-reminder-save]');
    const remove = modal.querySelector('[data-notebook-edit-reminder-remove]');
    const priority = modal.querySelector('[data-notebook-edit-reminder-priority]')?.value || 'Normal';
    const schedule = reminderScheduler?.getValue?.() || {};
    const validation = reminderScheduler?.validate?.({ focus: true }) || { valid: false, message: 'Choose a reminder date and time.' };
    if (!validation.valid || !schedule.iso) {
      // The date and time boxes already say what is wrong.
      setReminderStatus(validation.valid ? 'Choose a future reminder date and time.' : '', true);
      return;
    }

    save.disabled = true;
    if (remove) remove.disabled = true;
    setReminderStatus('Saving…');
    try {
      await applySetting({
        send: () => NotebookApi.setReminder(item.id, schedule.iso, priority, item.version),
        show: () => { renderReminderEditor(item); setReminderPanelExpanded(false); },
        undo: (error) => setReminderStatus(error?.message || 'Unable to save the reminder.', true),
        pending: { pendingReminder: { reminderAtUtc: schedule.iso, priority } },
        name: 'reminder'
      });
    } finally {
      save.disabled = false;
      if (remove) remove.disabled = false;
    }
  }

  async function removeReminder() {
    if (!item || !item.reminderAtUtc || !canManageMetadata() || isConflictBlocked()) return;
    const save = modal.querySelector('[data-notebook-edit-reminder-save]');
    const remove = modal.querySelector('[data-notebook-edit-reminder-remove]');
    remove.disabled = true;
    if (save) save.disabled = true;
    setReminderStatus('Removing…');
    const priority = item.priority || 'Normal';
    try {
      await applySetting({
        send: () => NotebookApi.setReminder(item.id, null, priority, item.version),
        show: () => { renderReminderEditor(item); setReminderPanelExpanded(false); },
        undo: (error) => setReminderStatus(error?.message || 'Unable to remove the reminder.', true),
        pending: { pendingReminder: { reminderAtUtc: null, priority } },
        name: 'reminder'
      });
    } finally {
      remove.disabled = false;
      if (save) save.disabled = false;
    }
  }

  function applyAuthoritativeItem(updated) {
    item = updated;
    colourPicker?.setValue(updated.colorKey || '');
    setEditorLabels((updated.labels || []).map((label) => label?.name ?? label));
    const isOwner = canManageMetadata(updated);
    const labelHost = modal.querySelector('[data-notebook-label-picker]');
    if (labelHost) labelHost.hidden = !isOwner;
    modal.dataset.itemType = String(updated.type || 'Note').toLowerCase();
    const shareButton = modal.querySelector('[data-action="share-note-editor"]');
    if (shareButton) {
      const label = isOwner ? 'Manage collaborators' : 'View collaborators';
      shareButton.setAttribute('aria-label', label);
      shareButton.title = label;
      const icon = shareButton.querySelector('i');
      if (icon) icon.className = `bi ${isOwner ? 'bi-person-plus' : 'bi-people'}`;
    }
    applyNotebookSurfaceColour(modal.querySelector('.notebook-modal__dialog'), updated.colorKey || '');
    modal.querySelector('[data-modal-title]').value = updated.title === 'Untitled' ? '' : (updated.title || ''); // server default for an empty title
    modal.querySelector('[data-modal-body]').value = updated.body || '';
    refreshEditorLayout();
    modal.querySelector('[data-modal-checklist]').hidden = updated.type !== 'Checklist';
    if (updated.type === 'Checklist') checklist.reconcileRows(updated.checklistRows || []);
    else checklist.setRows([]);
    resetDirtyState();
    resetEditRevision();
    draftSourceVersion = updated.version ?? null;
    clearValidationBlock();
    applyAccessMode(updated);
    renderReminderEditor(updated);
    configureAutosave();
    renderPin();
  }

  function renderMode() {
    applyAuthoritativeItem(item);
    clearConflictState();
    currentSaveError = null;
    showLastEdited();
  }

  function build() {
    modal = cloneNotebookEditorTemplate(document);
    document.body.appendChild(modal);

    const titleInput = requireEditorElement(modal, EditorSelectors.title);
    const bodyInput = requireEditorElement(modal, EditorSelectors.body);
    const checklistRoot = requireEditorElement(modal, EditorSelectors.checklist);
    const pinButton = requireEditorElement(modal, EditorSelectors.pin);

    checklist = createChecklistEditor(checklistRoot, {
      onRefused: (message) => options.showGlobalError?.(message),
      onChange: () => {
        markChanged('checklist');
        scheduleAutosave();
      }
    });

    reminderScheduler = createReminderScheduler(
      requireEditorElement(modal, '[data-notebook-edit-reminder-scheduler]')
    );

    colourPicker = initNotebookColourPicker(
      requireEditorElement(modal, '[data-notebook-colour-picker]'),
      {
        value: '',
        onSelect: changeColour
      }
    );
    labelPicker = initNotebookLabelPicker(
      requireEditorElement(modal, '[data-notebook-label-picker]'),
      {
        value: [],
        onChange: changeLabels
      }
    );

    modal.addEventListener('click', (event) => {
      // The second click of a double click on a card lands here, on the background: not a wish to close.
      if (event.detail > 1 && event.target.closest('.notebook-modal__backdrop')) return;
      if (event.target.closest('[data-close]')) requestClose();
      if (event.target.closest('[data-editor-label-chip]')) {
        event.stopPropagation();
        modal.querySelector('[data-notebook-editor-toolbar] [data-label-picker-toggle]')?.click();
      }
    });
    modal.addEventListener('keydown', trapFocus);
    titleInput.addEventListener('input', () => {
      markChanged('title');
      scheduleAutosave();
    });
    bodyInput.addEventListener('input', () => {
      resizeNotebookBodyEditor(bodyInput, item?.type || 'Note');
      markChanged('body');
      scheduleAutosave();
    });
    pinButton.addEventListener('click', pinItem);
    modal.querySelector('[data-notebook-edit-reminder-toggle]')?.addEventListener('click', () => {
      const expanded = modal.querySelector('[data-notebook-edit-reminder-toggle]')?.getAttribute('aria-expanded') === 'true';
      setReminderPanelExpanded(!expanded);
    });
    modal.querySelector('[data-notebook-edit-reminder-save]')?.addEventListener('click', saveReminder);
    modal.querySelector('[data-notebook-edit-reminder-remove]')?.addEventListener('click', removeReminder);
    modal.querySelector('[data-notebook-retry]')?.addEventListener('click', retrySave);
    modal.querySelector('[data-notebook-reload-application]')?.addEventListener('click', reloadApplication);
    modal.querySelector('[data-notebook-sign-in]')?.addEventListener('click', signInAgain);
    modal.querySelector('[data-notebook-copy-unsaved]')?.addEventListener('click', copyUnsavedContent);
    modal.querySelector('[data-modal-discard]')?.addEventListener('click', discardChangesAndClose);
    requireEditorElement(modal, EditorSelectors.useLocal).addEventListener('click', useMyChanges);
    requireEditorElement(modal, EditorSelectors.reloadLatest).addEventListener('click', reloadLatest);
    requireEditorElement(modal, EditorSelectors.copyLocal).addEventListener('click', copyLocalChanges);

    // Leaving or refreshing the page, or closing the tab, within the autosave delay.
    window.addEventListener('pagehide', saveBeforeLeaving);
    document.addEventListener('visibilitychange', () => {
      if (document.visibilityState === 'hidden') saveBeforeLeaving();
    });
    window.addEventListener('beforeunload', warnBeforeLeaving);
  }

  function hasUnsavedWork() {
    return Boolean(item && modal && !modal.hidden && hasDirtyChanges());
  }

  // Sends what was typed at once (the request outlives the page) and keeps a copy in this tab in
  // case it does not arrive; the copy is offered when the note is opened again.
  function saveBeforeLeaving() {
    if (!hasUnsavedWork()) return;
    preserveUnsavedDraft();
    if (!isConflictBlocked()) autosave?.flush?.().catch(() => {});
  }

  // Asks only when leaving would lose something: the last save was refused or failed, the note is
  // in conflict, the text is too long to be sent while the page closes, or newer text still waits
  // for a running save or setting to answer (a page that is gone cannot send it any more).
  function warnBeforeLeaving(event) {
    if (isLeavingByChoice || !hasUnsavedWork()) return;
    if (!currentSaveError && !isConflictBlocked() && !settingsRunning && !autosave?.hasQueuedChanges?.() && canSaveWhileLeaving(buildCurrentPayload())) return;
    event.preventDefault();
    event.returnValue = '';
  }

  function reloadApplication() {
    if (hasUnsavedWork()) preserveUnsavedDraft();
    isLeavingByChoice = true;
    window.location.reload();
  }

  // SECTION: Settings (colour, pin, labels, reminder) and text, one after the other
  // Each makes a new version of the note. Sent at the same time, one of them would be refused as
  // somebody else's change: a setting waits for the settings and the text before it, and words typed
  // while a setting is on its way wait for its answer.
  function saveSetting({ send, canRepeat = () => true }, still) {
    settingsUnsent += 1;
    settingsRunning += 1;
    const work = settingQueue.then(async () => {
      let request;
      try {
        await autosave?.flush();
        if (!still()) throw cancelledRequest();
        if (isConflictBlocked()) throw new NotebookApiError('This note changed elsewhere.', { status: 409, code: 'notebook_concurrency_conflict' });
        request = sendSetting(send, canRepeat, still).then((response) => {
          const updated = requireMutationItem(response);
          if (still()) { item = updated; draftSourceVersion = updated.version; }
          return response;
        });
        settingInProgress = request.catch(() => {});
      } finally {
        if (still()) settingsUnsent -= 1;
      }
      return request;
    }).finally(() => { if (still()) settingsRunning -= 1; });
    settingQueue = work.catch(() => {});
    return work;
  }

  async function sendSetting(send, canRepeat, still) {
    try {
      return await answerInTime(send());
    } catch (error) {
      const before = item;
      if (error?.status !== 409 || !still() || !await adoptVersionWithKnownText(still) || !canRepeat(before)) throw error;
      return answerInTime(send());
    }
  }

  // Without this, one answer that never comes would hold back everything typed after it.
  function answerInTime(request) {
    let timer;
    const late = new Promise((_, reject) => {
      timer = window.setTimeout(() => reject(new NotebookApiError('The notebook service did not answer in time.', { status: 0, code: 'notebook_network_error' })), SETTING_TIMEOUT_MS);
    });
    return Promise.race([request, late]).finally(() => window.clearTimeout(timer));
  }

  function cancelledRequest() {
    return new NotebookApiError('The notebook request was cancelled.', { status: 0, code: 'notebook_request_aborted' });
  }

  // The newer version holds a text this editor already knows: the one it opened or saved last, or one it
  // sent without getting an answer. Then only a setting changed, or it is our own save, and nobody's
  // words can be overwritten: carry on from that version. Any other text is a conflict.
  async function adoptVersionWithKnownText(still) {
    let latest;
    try { latest = await NotebookApi.getItem(item.id); } catch { return false; }
    if (!still() || !latest?.version || latest.type !== item.type) return false;
    if (![item, ...unansweredTexts].some((text) => draftMatchesItem(text, latest))) return false;
    item = latest;
    if (item.type === 'Checklist') checklist.forgetMissingRows(item.checklistRows);
    renderPin();
    return true;
  }

  async function applySetting({ name, send, canRepeat, show, undo, pending, preservePosition = true, prepend = false }) {
    const still = sameNote();
    let response;
    try {
      response = await saveSetting({ send, canRepeat }, still);
    } catch (error) {
      if (!still()) {
        options.showGlobalError?.(`The ${name} of the note you closed could not be saved. ${error?.message || ''}`.trim());
      } else if (error?.status === 409) {
        activateConflict({
          type: ConflictType.VersionConflict,
          pendingServerItem: error?.currentItem ?? null,
          ...pending,
          message: `This note changed elsewhere. Resolve the conflict before changing the ${name}.`
        });
      } else {
        undo?.(error);
        // A refused setting says nothing about the text: that is still saved when it changes.
        if (error?.status !== 400) handleEditorError(error);
        else if (!blockedByValidation) setSaveStatus(error.message || `The ${name} could not be saved.`, SaveState.Error);
      }
      return;
    }

    if (still()) show();
    await reconcileMutation({
      response, board, view, getCardHtml: NotebookApi.getCardHtml,
      applyCounts: options.applyCounts, preservePosition, prepend,
      showGlobalError: options.showGlobalError,
      reconcileFailureMessage: `The ${name} was saved, but the board could not refresh. Reload the page.`
    });
    if (still()) showSettingSaved();
  }

  // "Saved" is about the whole note: not while text is waiting or was refused.
  function showSettingSaved() {
    if (hasDirtyChanges() || isConflictBlocked()) return;
    currentSaveError = null;
    setSaveStatus('Saved', SaveState.Saved);
  }

  // The text and the lines are read when they are sent, not when typed: the answer before this one may
  // have given lines new numbers, and what is recorded as sent must be what was sent.
  async function saveLatest(data, operation = {}) {
    const still = sameNote();
    await settingInProgress;
    if (!still() || operation.signal?.aborted) throw cancelledRequest();
    let sent = buildCurrentPayload();
    try {
      const result = await saveEditorPayload(sent, operation);
      unansweredTexts = [];
      return result;
    } catch (error) {
      if (!still()) throw error;
      if (error?.status === 409 && !operation.signal?.aborted && await adoptVersionWithKnownText(still) && !operation.signal?.aborted) {
        sent = buildCurrentPayload();
        const result = await saveEditorPayload(sent, operation);
        unansweredTexts = [];
        return result;
      }
      if (!error?.status) unansweredTexts = [...unansweredTexts.slice(-19), structuredCloneSafe(sent)];
      throw error;
    }
  }

  async function saveEditorPayload(data, operation = {}) {
    if (!canEditContent()) {
      throw new NotebookApiError('This note is shared with you in view-only mode.', { status: 403, code: 'notebook_view_only' });
    }
    const submittedRows = item.type === 'Checklist' ? structuredCloneSafe(data.checklistRows || []) : [];
    const submittedRevision = { ...editRevision };
    const requestPayload = { ...data, version: item.version };
    const conflictGenerationAtDispatch = Number.isInteger(operation.conflictGenerationAtDispatch)
      ? operation.conflictGenerationAtDispatch
      : conflictGeneration;
    assertValidVersion(requestPayload.version);
    const requestOptions = operation.signal ? { signal: operation.signal } : {};
    if (canSaveWhileLeaving(requestPayload)) requestOptions.keepalive = true;
    const response = item.type === 'Checklist'
      ? await NotebookApi.updateChecklist(item.id, requestPayload, requestOptions)
      : await NotebookApi.updateContent(item.id, requestPayload, requestOptions);
    return {
      response,
      submittedRows,
      submittedRevision,
      operationSequence: operation.sequence ?? ++directSaveSequence,
      conflictGenerationAtDispatch,
      deliberateConflictResolution: operation.deliberateConflictResolution === true
    };
  }

  async function applyPersistedResponse(saveResult) {
    if (shouldIgnoreSaveResult(saveResult, conflictGeneration)) {
      preserveUnsavedDraft();
      return;
    }

    const response = saveResult?.response ?? saveResult;
    const submittedRows = Array.isArray(saveResult?.submittedRows) ? saveResult.submittedRows : [];
    const submittedRevision = saveResult?.submittedRevision ?? { ...editRevision };
    item = requireMutationItem(response);
    if (item.type === 'Checklist' && Array.isArray(item.checklistRows)) {
      checklist.reconcileRows(item.checklistRows, submittedRows);
    }
    applySubmittedRevision(submittedRevision);
    clearValidationBlock();
    currentSaveError = null;
    draftSourceVersion = item.version ?? draftSourceVersion;

    const resolvedConflict = conflictState.active && saveResult?.deliberateConflictResolution === true;
    if (resolvedConflict) clearConflictState();

    if (hasDirtyChanges() || conflictState.active) preserveUnsavedDraft();
    else clearStoredDraft(item?.id);

    if (conflictState.active) renderConflictState();
    else setSaveStatus('Saved', SaveState.Saved);

    await reconcileMutation({
      response,
      board,
      view,
      getCardHtml: NotebookApi.getCardHtml,
      applyCounts: options.applyCounts,
      preservePosition: true,
      showGlobalError: options.showGlobalError,
      renderFailureMessage: 'The note was saved, but its card could not refresh. Reload the page.',
      reconcileFailureMessage: 'The note was saved, but the board could not refresh. Reload the page.'
    });

    if (resolvedConflict && hasDirtyChanges()) scheduleAutosave();
  }

  function handleReconcileError() {
    options.showGlobalError?.('The note was saved, but the board could not refresh. Reload the page.');
    setSaveStatus('Saved', SaveState.Saved);
  }

  function handleEditorError(error) {
    currentSaveError = classifyNotebookSaveError(error);

    if (error?.code === 'notebook_request_aborted' && conflictState.active) {
      return { retryable: false };
    }

    if (currentSaveError.kind === 'conflict') {
      const pendingServerItem = error?.currentItem
        ?? (error?.currentVersion ? { ...(conflictState.pendingServerItem || item), version: error.currentVersion } : null);
      activateConflict({
        type: ConflictType.VersionConflict,
        pendingServerItem,
        message: conflictState.resolving
          ? 'This note changed again before your changes could be saved.'
          : 'This note changed elsewhere.'
      });
    } else if (conflictState.active) {
      conflictState.resolving = false;
      conflictState.error = currentSaveError.message;
      preserveUnsavedDraft();
      renderConflictState();
    } else {
      if (hasDirtyChanges()) preserveUnsavedDraft();
      setSaveStatus(currentSaveError.message, currentSaveError.kind);
    }

    if (currentSaveError.kind === 'forbidden') {
      preserveUnsavedDraft();
      autosave?.cancel?.({ abortActive: true });
      autosave?.stop?.();
      autosave = null;
      applyAccessMode({ ...(item || {}), accessLevel: 'Viewer', canEditContent: false, canManageMetadata: false });
      void refreshAccessAfterForbidden();
    }

    if (currentSaveError.kind === 'validation') {
      renderValidationErrors(currentSaveError.validationErrors);
      const submittedPayload = buildCurrentPayload();
      blockedByValidation = true;
      lastValidationFingerprint = validationFingerprint(submittedPayload);
      autosave?.cancel?.();
    }

    if (isDevelopment()) {
      const submittedPayload = buildCurrentPayload();
      console.error('Notebook update failed', {
        noteId: item?.id,
        status: error?.status,
        code: error?.code,
        errors: error?.errors,
        responseText: error?.responseText,
        payload: describeUpdatePayload(submittedPayload)
      });
    }

    return { retryable: isRetryableSaveError(error) && !isConflictBlocked() };
  }

  async function refreshAccessAfterForbidden() {
    if (!item?.id) return;
    const still = sameNote();
    try {
      const latest = await NotebookApi.getItem(item.id);
      if (!still()) return;
      item = latest;
      applyAccessMode(latest);
      renderPin();
      if (accessLevel(latest) === 'viewer') {
        setSaveStatus('Your permission was changed to View only. Unsaved changes were not saved.', SaveState.Forbidden);
      } else if (canEditContent(latest)) {
        configureAutosave();
        setSaveStatus('Only the note owner can change that setting.', SaveState.Forbidden);
      }
    } catch (refreshError) {
      if (!still()) return;
      if (refreshError?.status === 404 || refreshError?.status === 403) {
        applyAccessMode({ ...(item || {}), accessLevel: 'None', canEditContent: false, canManageMetadata: false });
        setSaveStatus('Your access to this note was removed. Unsaved changes were not saved.', SaveState.Forbidden);
      }
    }
  }

  function isDevelopment() {
    return document.documentElement.dataset.environment === 'Development' || location.hostname === 'localhost';
  }

  async function disposeCurrentItem() {
    if (!item) return;
    if (!autosave) return;
    if (isConflictBlocked()) {
      preserveUnsavedDraft();
      autosave.cancel();
    } else {
      await autosave.flush();
      if (hasDirtyChanges()) preserveUnsavedDraft();
    }
    autosave.stop();
    autosave = null;
  }

  function setBackgroundInert(inert) {
    if (shell) shell.inert = inert;
    if (modal) modal.inert = false;
    document.body.classList.toggle('notebook-modal-open', inert);
  }

  function trapFocus(event) {
    if (event.key !== 'Tab' || modal.hidden) return;
    const focusable = [...modal.querySelectorAll(focusableSelector)].filter((element) => element.offsetParent !== null);
    if (!focusable.length) {
      event.preventDefault();
      return;
    }
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  }

  function preserveUnsavedDraft() {
    // Only what was typed here is a draft. The untouched text of an out-of-date note is not.
    if (!item?.id || !modal || !hasDirtyChanges()) return;
    const draft = {
      itemId: item.id,
      userId: currentUserId(),
      type: item.type,
      title: modal.querySelector('[data-modal-title]').value,
      body: modal.querySelector('[data-modal-body]').value,
      checklistRows: item.type === 'Checklist' ? checklist.getRows() : [],
      sourceVersion: draftSourceVersion || item.version,
      savedAtUtc: new Date().toISOString()
    };
    // An emptied note is not worth offering back.
    if (!serialiseNotebookContent(draft)) { clearStoredDraft(item.id); return; }
    try { sessionStorage.setItem(`notebook-draft:${item.id}`, JSON.stringify(draft)); }
    catch { /* storage full or switched off: the text is still in the open note */ }
  }

  function currentUserId() {
    return shell?.dataset?.currentUserId || '';
  }

  function clearStoredDraft(itemId) {
    if (itemId) sessionStorage.removeItem(`notebook-draft:${itemId}`);
  }

  function readStoredDraft(itemId) {
    const key = `notebook-draft:${itemId}`;
    const raw = sessionStorage.getItem(key);
    if (!raw) return null;
    try {
      const draft = JSON.parse(raw);
      // Written by someone else who used this tab before: not for these eyes.
      return draft?.userId && draft.userId !== currentUserId() ? null : draft;
    } catch {
      sessionStorage.removeItem(key);
      return null;
    }
  }

  async function restoreStoredDraftIfNeeded() {
    if (!canEditContent()) return;
    const storedDraft = fitDraftToType(readStoredDraft(item.id), item.type);
    if (!storedDraft) return;

    if (draftMatchesItem(storedDraft, item)) {
      clearStoredDraft(item.id);
      return;
    }

    const stale = shouldTreatDraftAsConflict(storedDraft, item);
    const prompt = stale
      ? 'A newer saved version exists. Restore your local changes for review?'
      : 'Restore your unsaved local draft for this note?';
    const confirmed = await confirmNotebookAction({
      title: stale ? 'Review local changes?' : 'Restore unsaved draft?',
      message: prompt,
      confirmText: stale ? 'Review changes' : 'Restore draft',
      tone: stale ? 'warning' : 'primary'
    });
    if (!confirmed) return;

    modal.querySelector('[data-modal-title]').value = storedDraft.title || '';
    modal.querySelector('[data-modal-body]').value = storedDraft.body || '';
    refreshEditorLayout();
    if (item.type === 'Checklist') {
      checklist.setRows(storedDraft.checklistRows || []);
      checklist.forgetMissingRows(item.checklistRows);
    }
    draftSourceVersion = storedDraft.sourceVersion || item.version;
    markChanged('title');
    markChanged('body');
    if (item.type === 'Checklist') markChanged('checklist');

    if (stale) {
      activateConflict({
        type: ConflictType.StaleDraft,
        pendingServerItem: item,
        localDraft: storedDraft,
        message: 'A newer saved version exists.'
      });
    } else {
      scheduleAutosave();
    }
  }

  function signInAgain() {
    preserveUnsavedDraft();
    isLeavingByChoice = true;
    const returnUrl = window.location.pathname + window.location.search + window.location.hash;
    window.location.assign('/Identity/Account/Login?ReturnUrl=' + encodeURIComponent(returnUrl));
  }

  async function copyUnsavedContent() {
    const copied = await copyLocalChanges();
    if (copied) {
      const state = currentSaveError?.kind || SaveState.Error;
      const message = state === 'session-expired'
        ? 'Unsaved note text copied. Sign in again before saving.'
        : 'Unsaved note text copied.';
      setSaveStatus(message, state);
    }
  }

  async function writeTextToClipboard(text) {
    if (navigator.clipboard?.writeText) {
      try {
        await navigator.clipboard.writeText(text);
        return true;
      } catch {
        // Fall through to the compatibility path.
      }
    }

    const textarea = document.createElement('textarea');
    textarea.value = text;
    textarea.setAttribute('readonly', '');
    textarea.style.position = 'fixed';
    textarea.style.opacity = '0';
    document.body.appendChild(textarea);
    textarea.select();
    let copied = false;
    try { copied = document.execCommand?.('copy') === true; }
    finally { textarea.remove(); }
    return copied;
  }

  async function copyLocalChanges() {
    const text = serialiseNotebookContent({
      ...buildCurrentPayload(),
      type: item?.type
    });
    const copied = await writeTextToClipboard(text);
    const copyButton = modal?.querySelector('[data-notebook-copy-local]');
    if (copyButton) {
      const original = copyButton.textContent;
      copyButton.textContent = copied ? 'Copied' : 'Copy failed';
      window.setTimeout(() => { copyButton.textContent = original; }, 1500);
    }
    if (!copied && conflictState.active) {
      conflictState.error = 'The note could not be copied automatically. Select and copy the text manually.';
      renderConflictState();
    }
    return copied;
  }

  async function retrySave() {
    if (isConflictBlocked() || !canEditContent() || !autosave) return;
    const button = modal.querySelector('[data-notebook-retry]');
    button.disabled = true;
    try {
      clearValidationBlock();
      autosave.schedule(buildCurrentPayload());
      await autosave.flush();
    } finally {
      button.disabled = false;
    }
  }

  function closeEditor({ fromHistory = false } = {}) {
    const closedId = item?.id;
    autosave?.stop();
    autosave = null;
    modal.hidden = true;
    setBackgroundInert(false);
    item = null;
    startNoteSession();
    currentSaveError = null;
    clearConflictState();
    clearValidationBlock();
    if (!fromHistory) {
      if (openedByPushState) history.back();
      else history.replaceState(history.state, '', buildNoteUrl(null));
    }
    (board.findCard(closedId)?.querySelector?.('[data-action="open-note"]') || trigger)?.focus?.({ preventScroll: true });
  }

  async function discardChangesAndClose() {
    const confirmed = await confirmNotebookAction({ title: 'Discard unsaved changes?', message: 'Your unsaved changes will be lost and the note will close.', confirmText: 'Discard changes', tone: 'danger' });
    if (!confirmed) return;
    const itemId = item?.id;
    autosave?.cancel?.();
    clearStoredDraft(itemId);
    resetDirtyState();
    closeEditor();
  }

  function hasPendingSettings() {
    return [conflictState.pendingColour, conflictState.pendingLabels, conflictState.pendingReminder, conflictState.pendingPinned]
      .some((value) => value !== null && value !== undefined);
  }

  async function useMyChanges() {
    if (!conflictState.active || conflictState.resolving || !item || !canEditContent()) return;

    const still = sameNote();
    const metadataOnlyConflict = !hasDirtyChanges() && hasPendingSettings();
    const confirmed = await confirmNotebookAction(metadataOnlyConflict
      ? {
          title: 'Apply this setting to the latest note?',
          message: 'The latest saved note content will be kept and your setting will be applied to it.',
          detail: 'Use Reload latest instead to discard this setting.',
          confirmText: 'Apply setting',
          tone: 'warning'
        }
      : {
          title: 'Replace the newer saved version?',
          message: 'Your current changes will be saved over the newer version of this note.',
          detail: 'Use Reload latest instead to keep the newer saved version.',
          confirmText: 'Use my changes',
          tone: 'warning'
        });
    if (!confirmed || !still()) return;

    const resolutionGeneration = conflictGeneration;
    conflictState.resolving = true;
    conflictState.error = null;
    renderConflictState();
    preserveUnsavedDraft();

    try {
      // Always the note as it is on the server now: the copy that came with the conflict can be
      // incomplete or already out of date, and it would replace what is in the box.
      const latest = await NotebookApi.getItem(item.id);
      if (!still() || resolutionGeneration !== conflictGeneration) return;

      const { pendingColour, pendingLabels, pendingReminder, pendingPinned } = conflictState;
      const hasPendingMetadata = hasPendingSettings();
      const hasLocalContentChanges = hasDirtyChanges();

      currentSaveError = null;
      clearValidationBlock();

      if (hasLocalContentChanges) {
        // Content conflicts deliberately replay the local content against the latest
        // server version. Without a change of the text here, the newer text always stays.
        if (latest.type !== item.type) {
          throw new NotebookApiError('The checkboxes of this note were shown or hidden meanwhile. Copy your changes, then reload the latest version.', { code: 'notebook_type_changed' });
        }
        if (latest.type === 'Checklist') checklist.forgetMissingRows(latest.checklistRows);
        item.version = latest.version;
        draftSourceVersion = latest.version;
        const result = await saveEditorPayload(buildCurrentPayload(), {
          sequence: ++directSaveSequence,
          conflictGenerationAtDispatch: resolutionGeneration,
          deliberateConflictResolution: !hasPendingMetadata
        });
        if (!still()) return;
        await applyPersistedResponse(result);
      } else {
        applyAuthoritativeItem(latest);
      }

      const settings = [
        [pendingColour, () => NotebookApi.setColour(item.id, pendingColour, item.version), showColour],
        [pendingLabels, () => NotebookApi.setLabels(item.id, pendingLabels, item.version), showLabels],
        [pendingReminder, () => NotebookApi.setReminder(item.id, pendingReminder.reminderAtUtc, pendingReminder.priority || 'Normal', item.version),
          () => { renderReminderEditor(item); setReminderPanelExpanded(false); }],
        [pendingPinned, () => NotebookApi.setPinned(item.id, pendingPinned, item.version), renderPin]
      ];
      for (const [value, send, show] of settings) {
        if (value === null || value === undefined) continue;
        const response = await send();
        const updated = requireMutationItem(response);
        if (still()) { item = updated; draftSourceVersion = updated.version; show(); }
        await reconcileMutation({
          response, board, view, getCardHtml: NotebookApi.getCardHtml,
          applyCounts: options.applyCounts, preservePosition: true,
          showGlobalError: options.showGlobalError
        });
        if (!still()) return;
      }

      if (hasPendingMetadata || !hasLocalContentChanges) {
        clearConflictState();
        renderPin();
        showSettingSaved();
        if (hasDirtyChanges()) scheduleAutosave();
      }
    } catch (error) {
      if (still()) handleEditorError(error);
    } finally {
      if (still() && conflictState.active) {
        conflictState.resolving = false;
        renderConflictState();
      }
    }
  }

  async function reloadLatest() {
    if (!item || conflictState.resolving) return;
    const still = sameNote();
    if (hasDirtyChanges()) {
      const confirmed = await confirmNotebookAction({ title: 'Reload the latest version?', message: 'Your unsaved local changes will be discarded.', confirmText: 'Reload latest', tone: 'danger' });
      if (!confirmed) return;
    }

    const button = modal.querySelector('[data-notebook-reload-latest]');
    button.disabled = true;
    try {
      const latest = await NotebookApi.getItem(item.id);
      if (!still()) return;
      applyAuthoritativeItem(latest);
      clearStoredDraft(item.id);
      clearConflictState();
      currentSaveError = null;
      setSaveStatus('Saved', SaveState.Saved);
    } catch (error) {
      if (!still()) return;
      if (conflictState.active) {
        conflictState.message = error?.message || 'Unable to load the latest saved version.';
        renderConflictState();
      } else {
        setSaveStatus(error?.message || 'Unable to reload the note.', SaveState.Error);
      }
    } finally {
      button.disabled = false;
    }
  }

  async function changeColour(colorKey, previousColorKey) {
    if (!item || !canManageMetadata() || isConflictBlocked()) {
      colourPicker?.setValue(previousColorKey || '');
      return;
    }

    colourPicker?.setBusy(true);
    applyNotebookSurfaceColour(modal.querySelector('.notebook-modal__dialog'), colorKey);
    try {
      await applySetting({
        send: () => NotebookApi.setColour(item.id, colorKey, item.version),
        show: showColour,
        undo: () => showColour(previousColorKey),
        pending: { pendingColour: colorKey },
        name: 'colour'
      });
    } finally {
      colourPicker?.setBusy(false);
    }
  }

  function showColour(colorKey = item.colorKey) {
    colourPicker?.setValue(colorKey || '');
    applyNotebookSurfaceColour(modal.querySelector('.notebook-modal__dialog'), colorKey || '');
  }

  function showLabels() {
    setEditorLabels((item.labels || []).map((label) => label?.name ?? label));
  }

  async function changeLabels(labels, previousLabels) {
    if (!item || !canManageMetadata() || isConflictBlocked()) {
      setEditorLabels(previousLabels || []);
      return;
    }
    const nextLabels = normaliseLabels(labels);
    const labelsOf = (note) => JSON.stringify((note?.labels || []).map((label) => label?.name ?? label).sort());
    labelPicker?.setBusy(true);
    try {
      await applySetting({
        send: () => NotebookApi.setLabels(item.id, nextLabels, item.version),
        // The whole set is replaced: labels given in another window meanwhile must not vanish unasked.
        canRepeat: (before) => labelsOf(before) === labelsOf(item),
        show: showLabels,
        undo: () => setEditorLabels(previousLabels || []),
        pending: { pendingLabels: nextLabels },
        name: 'labels'
      });
    } finally {
      labelPicker?.setBusy(false);
    }
  }

  async function pinItem() {
    if (!item || !canManageMetadata() || isConflictBlocked()) return;
    const button = modal.querySelector('[data-modal-pin]');
    const pinned = !item.isPinned;
    button.disabled = true;
    try {
      await applySetting({
        send: () => NotebookApi.setPinned(item.id, pinned, item.version),
        show: renderPin,
        pending: { pendingPinned: pinned },
        preservePosition: false,
        prepend: true,
        name: 'pin'
      });
    } finally {
      button.disabled = conflictState.active;
    }
  }

  async function open(id, openOptions = {}) {
    if (!modal) build();
    if (item && item.id !== id) await disposeCurrentItem();
    trigger = document.activeElement;
    item = await NotebookApi.getItem(id);
    startNoteSession();
    renderMode();
    await restoreStoredDraftIfNeeded();
    modal.hidden = false;
    refreshEditorLayout();
    setBackgroundInert(true);
    (canEditContent() ? modal.querySelector('[data-modal-title]') : modal.querySelector('[data-close]:not(.notebook-modal__backdrop)'))?.focus();
    options.onOpen?.(item, modal);
    if (openOptions.pushHistory !== false) {
      openedByPushState = true;
      history.pushState({ ...(history.state || {}), notebookModal: true, notebookNoteId: id }, '', buildNoteUrl(id));
    } else {
      openedByPushState = false;
    }
  }

  // The note stays open after a Back: put its address back, so the next Back or Close works.
  function stayOpenAfterBack(fromHistory) {
    if (!fromHistory || !item) return;
    openedByPushState = true;
    history.pushState({ ...(history.state || {}), notebookModal: true, notebookNoteId: item.id }, '', buildNoteUrl(item.id));
  }

  function confirmCloseWithoutSaving() {
    const reason = currentSaveError?.message || 'Your last changes could not be saved.';
    return confirmNotebookAction({
      title: 'Close without saving?',
      message: `Your last changes to this note are not saved. ${reason}`,
      detail: canEditContent()
        ? 'PRISM keeps them in this browser tab and offers them when you open the note again.'
        : 'Copy your text first if you need it.',
      confirmText: 'Close without saving',
      cancelText: 'Keep editing',
      tone: 'warning'
    });
  }

  async function requestClose({ fromHistory = false } = {}) {
    if (!item || !modal || modal.hidden) return;
    if (isClosing) { stayOpenAfterBack(fromHistory); return; }
    isClosing = true;
    const closeButton = modal.querySelector('[data-close]:not(.notebook-modal__backdrop)');
    closeButton.disabled = true;
    try {
      if (isConflictBlocked()) {
        preserveUnsavedDraft();
        autosave?.cancel?.();
        closeEditor({ fromHistory });
        return;
      }

      // A second setting still waits for the answer to the first: it is sent before the note closes.
      if (settingsUnsent) await settingQueue;
      if (isConflictBlocked()) { stayOpenAfterBack(fromHistory); return; }

      // A refused or failed save has already been explained in the editor by the autosave.
      try { await autosave?.flush(); } catch { /* handled below */ }
      if (isConflictBlocked()) { stayOpenAfterBack(fromHistory); return; }
      if (hasDirtyChanges()) {
        preserveUnsavedDraft();
        if (!await confirmCloseWithoutSaving()) { stayOpenAfterBack(fromHistory); return; }
      }
      closeEditor({ fromHistory });
    } finally {
      isClosing = false;
      closeButton.disabled = false;
    }
  }

  function syncExternalUpdate(updated) {
    if (!item || item.id !== updated.id) return;
    const lostEditAccess = canEditContent(item) && !canEditContent(updated);
    if (lostEditAccess && (hasDirtyChanges() || autosave?.hasPending?.())) {
      preserveUnsavedDraft();
      autosave?.cancel?.({ abortActive: true });
      autosave?.stop?.();
      autosave = null;
      item = updated;
      applyAccessMode(updated);
      renderPin();
      setSaveStatus('Your permission was changed to View only. Unsaved changes were not saved.', SaveState.Forbidden);
      return;
    }
    // Shared with someone, for example: the text is the one these words were added to.
    if (hasDirtyChanges() && !isConflictBlocked() && item.type === updated.type && draftMatchesItem(item, updated)) {
      item = updated;
      draftSourceVersion = updated.version;
      renderPin();
      return;
    }
    if (hasDirtyChanges() || autosave?.hasPending?.() || settingsRunning) {
      activateConflict({ type: ConflictType.ExternalUpdate, pendingServerItem: updated, message: 'This note changed elsewhere.' });
      return;
    }

    applyAuthoritativeItem(updated);
    clearStoredDraft(updated.id);
    showLastEdited(updated);
  }

  return {
    open,
    requestClose,
    isOpen: () => Boolean(item && modal && !modal.hidden),
    syncExternalUpdate,
    getCurrentItem: () => item
  };
}

// SECTION: Notebook content update payload validation and diagnostics
const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;

export function assertValidVersion(version) {
  if (typeof version !== 'string' || !guidPattern.test(version)) {
    throw new NotebookApiError('The note version is invalid. Reload the note and try again.', {
      status: 0,
      code: 'notebook_invalid_local_version'
    });
  }
}

export function buildUpdatePayload({ title, body, type = 'Note', checklistRows = [] }) {
  const payload = {
    title: String(title ?? '').trim(),
    body: String(body ?? '').trim()
  };

  if (type === 'Checklist') payload.checklistRows = Array.isArray(checklistRows) ? checklistRows : [];
  return payload;
}

export function structuredCloneSafe(value) {
  if (typeof structuredClone === 'function') return structuredClone(value);
  return JSON.parse(JSON.stringify(value));
}

// After a refused save nothing is sent again until something really changed: any word, line or tick counts.
export function validationFingerprint(payload) {
  return JSON.stringify({
    title: payload?.title ?? null,
    body: payload?.body ?? null,
    type: payload?.type,
    priority: payload?.priority,
    reminderAtUtc: payload?.reminderAtUtc,
    labelsIsArray: Array.isArray(payload?.labels),
    checklistRows: Array.isArray(payload?.checklistRows)
      ? payload.checklistRows.map((row) => [row?.id ?? null, row?.text ?? '', Boolean(row?.isDone)])
      : null
  });
}

export function describeUpdatePayload(payload) {
  return {
    titleType: typeof payload?.title,
    titleLength: typeof payload?.title === 'string' ? payload.title.length : null,
    bodyType: typeof payload?.body,
    bodyLength: typeof payload?.body === 'string' ? payload.body.length : null,
    typeValue: payload?.type,
    typeValueType: typeof payload?.type,
    priorityValue: payload?.priority,
    priorityValueType: typeof payload?.priority,
    reminderAtUtc: payload?.reminderAtUtc,
    labelsIsArray: Array.isArray(payload?.labels),
    labelsCount: Array.isArray(payload?.labels) ? payload.labels.length : null,
    checklistRowsIsArray: Array.isArray(payload?.checklistRows),
    checklistRowCount: Array.isArray(payload?.checklistRows) ? payload.checklistRows.length : null
  };
}

export function renderValidationErrors(hostOrErrors, maybeErrors) {
  const host = Array.isArray(hostOrErrors) ? document.querySelector('[data-notebook-validation-summary]') : hostOrErrors;
  const validationErrors = Array.isArray(hostOrErrors) ? hostOrErrors : maybeErrors;

  if (!host || !Array.isArray(validationErrors) || validationErrors.length === 0) {
    if (host) {
      host.hidden = true;
      host.replaceChildren();
    }
    return;
  }

  const list = document.createElement('ul');
  validationErrors.forEach((error) => {
    const errorItem = document.createElement('li');
    errorItem.textContent = error.message;
    list.appendChild(errorItem);
  });

  host.replaceChildren(list);
  host.hidden = false;
}

// SECTION: Notebook save error classification for authentication-aware UI
export function classifyNotebookSaveError(error) {
  if (error instanceof NotebookApiError) {
    if (error.status === 401) return { kind: 'session-expired', message: 'Your session has expired. Sign in again to save this note.', actions: ['sign-in', 'copy', 'discard'] };
    if (error.status === 403) return { kind: 'forbidden', message: 'You are not authorised to edit this note.', actions: ['copy', 'discard'] };
    if (error.status === 415) return { kind: 'client-version', message: 'The editor is using an outdated application file. Reload the page and try again.', actions: ['reload', 'discard'] };
    if (error.status === 409) return { kind: 'conflict', message: 'This note was changed elsewhere.' };
    if (error.status === 400) return { kind: 'validation', message: getFirstValidationMessage(error), validationErrors: getValidationMessages(error), retryable: false };
    if (error.status >= 500) return { kind: 'server', message: error.message || 'The note could not be saved because of a server error.' };
  }
  return { kind: 'network', message: error?.message || 'The notebook service could not be reached.' };
}

// SECTION: Notebook autosave retry policy
export function isRetryableSaveError(error) {
  if (error?.code === 'notebook_network_error') return true;
  return [500, 502, 503, 504].includes(error?.status);
}
