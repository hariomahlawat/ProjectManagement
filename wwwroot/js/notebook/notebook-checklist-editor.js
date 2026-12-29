import { resizeTextareaToContent } from './notebook-textarea-autosize.js';

// SECTION: Shared notebook checklist row editor
const parseNullableInt = (value) => value ? Number.parseInt(value, 10) : null;

// SECTION: Client-side checklist identity helpers
export function createClientKey() {
  if (globalThis.crypto && typeof globalThis.crypto.randomUUID === 'function') {
    return globalThis.crypto.randomUUID();
  }

  return [Date.now().toString(36), Math.random().toString(36).slice(2), Math.random().toString(36).slice(2)].join('-');
}

// The same limits as on the server.
export const MAX_CHECKLIST_LINE_LENGTH = 500;
export const MAX_CHECKLIST_LINES = 200;

export function splitToLength(text, maxLength = MAX_CHECKLIST_LINE_LENGTH) {
  const parts = [];
  let rest = text;
  while (rest.length > maxLength) {
    const space = rest.lastIndexOf(' ', maxLength);
    const end = space > maxLength / 2 ? space : maxLength;
    parts.push(rest.slice(0, end));
    rest = rest.slice(end).trimStart();
  }
  return [...parts, rest];
}

export function createChecklistEditor(root, options = {}) {
  const maxLength = options.maxLength || MAX_CHECKLIST_LINE_LENGTH;
  const textareaMinimumHeight = options.textareaMinimumHeight || 38;
  const textareaMaximumHeight = options.textareaMaximumHeight || 150;
  let rows = [];
  let isReconciling = false;
  let readOnly = Boolean(options.readOnly);
  const notify = () => { if (!isReconciling && !readOnly) options.onChange?.(); };

  // SECTION: Row state and DOM construction
  function normalizeRow(row = {}, index = 0) {
    return {
      id: row.id ?? null,
      clientKey: normaliseClientKey(row),
      text: row.text || '',
      isDone: Boolean(row.isDone),
      sortOrder: Number.isFinite(row.sortOrder) ? row.sortOrder : (index + 1) * 1000,
      element: row.element || null
    };
  }

  function normaliseClientKey(row = {}) {
    if (row.clientKey) return row.clientKey;
    return row.id === null || row.id === undefined ? createClientKey() : null;
  }

  function rowTemplate(row) {
    const wrapper = document.createElement('div');
    wrapper.className = 'notebook-checklist-row';
    wrapper.dataset.checklistRow = '';
    wrapper.innerHTML = `<label class="notebook-checklist-row__check" aria-label="Checklist item completion"><input type="checkbox" data-checklist-done><span aria-hidden="true"></span></label><textarea data-checklist-text rows="1" maxlength="${maxLength}" placeholder="List item" aria-label="Checklist item"></textarea><button type="button" class="notebook-checklist-remove" data-checklist-remove aria-label="Remove checklist item" title="Remove item"><i class="bi bi-x-lg" aria-hidden="true"></i></button>`;
    row.element = wrapper;
    updateRowElement(row, { forceContent: true });
    return wrapper;
  }

  function updateRowElement(row, { forceContent = false } = {}) {
    if (!row.element) return;
    row.element.dataset.rowId = row.id ?? '';
    row.element.dataset.clientKey = row.clientKey || '';
    const done = row.element.querySelector('[data-checklist-done]');
    const text = row.element.querySelector('[data-checklist-text]');
    if (done && (forceContent || done.checked !== Boolean(row.isDone))) done.checked = Boolean(row.isDone);
    if (text && (forceContent || text.value !== (row.text || ''))) text.value = row.text || '';
    resizeTextArea(text);
    applyRowAccess(row.element);
  }

  function applyRowAccess(element) {
    if (!element) return;
    element.classList.toggle('is-read-only', readOnly);
    const done = element.querySelector('[data-checklist-done]');
    const text = element.querySelector('[data-checklist-text]');
    const remove = element.querySelector('[data-checklist-remove]');
    if (done) done.disabled = readOnly;
    if (text) text.readOnly = readOnly;
    if (remove) remove.hidden = readOnly;
  }

  function readRowElement(row, index) {
    if (!row.element) return row;
    row.id = parseNullableInt(row.element.dataset.rowId);
    row.clientKey = row.element.dataset.clientKey || row.clientKey || normaliseClientKey(row);
    row.text = row.element.querySelector('[data-checklist-text]')?.value || '';
    row.isDone = Boolean(row.element.querySelector('[data-checklist-done]')?.checked);
    row.sortOrder = (index + 1) * 1000;
    return row;
  }

  function findRowByElement(element) {
    return rows.find((row) => row.element === element) || null;
  }

  function resizeTextArea(textarea) {
    if (!textarea) return;
    resizeTextareaToContent(textarea, {
      minimumHeight: textareaMinimumHeight,
      maximumHeight: textareaMaximumHeight
    });
  }

  function refreshLayout() {
    root.querySelectorAll('[data-checklist-text]').forEach(resizeTextArea);
  }

  // SECTION: Focus and scroll preservation
  function captureFocusState() {
    const active = document.activeElement;
    const row = active?.closest?.('[data-checklist-row]');
    if (!row || !root.contains(row)) return null;
    return {
      rowId: row.dataset.rowId || null,
      clientKey: row.dataset.clientKey || null,
      selectionStart: typeof active.selectionStart === 'number' ? active.selectionStart : null,
      selectionEnd: typeof active.selectionEnd === 'number' ? active.selectionEnd : null
    };
  }

  function restoreFocusState(state) {
    if (!state) return;
    const row = rows.find((candidate) => (state.rowId && String(candidate.id) === state.rowId) || (state.clientKey && candidate.clientKey === state.clientKey));
    const input = row?.element?.querySelector('[data-checklist-text]');
    if (!input) return;
    input.focus();
    if (state.selectionStart !== null && typeof input.setSelectionRange === 'function') {
      const end = state.selectionEnd ?? state.selectionStart;
      input.setSelectionRange(Math.min(state.selectionStart, input.value.length), Math.min(end, input.value.length));
    }
  }



  function findMatchingRow(target, byId, byClientKey) {
    if (target?.id !== null && target?.id !== undefined) {
      const byPermanentId = byId.get(String(target.id));
      if (byPermanentId) return byPermanentId;
    }

    if (target?.clientKey) return byClientKey.get(target.clientKey) ?? null;

    return null;
  }

  function appendReconciledRow(reconciled, row, seenRows, seenIdentities) {
    const identity = row.id !== null && row.id !== undefined ? `id:${row.id}` : (row.clientKey ? `client:${row.clientKey}` : null);

    if (seenRows.has(row) || (identity && seenIdentities.has(identity))) return;

    seenRows.add(row);
    if (identity) seenIdentities.add(identity);
    reconciled.push(row);
  }

  function wasAddedAfterDispatch(localRow, submittedById, submittedByClientKey) {
    return !findMatchingRow(localRow, submittedById, submittedByClientKey);
  }

  function removeStaleRowElements(reconciledRows) {
    const retainedElements = new Set(reconciledRows.map((row) => row.element).filter(Boolean));
    root.querySelectorAll('[data-checklist-row]').forEach((element) => {
      if (!retainedElements.has(element)) element.remove();
    });
  }

  // SECTION: Add-item control
  function ensureAddItemControl() {
    let button = root.querySelector('[data-checklist-add]');
    if (!button) {
      button = document.createElement('button');
      button.type = 'button';
      button.className = 'notebook-checklist-add';
      button.dataset.checklistAdd = '';
      button.innerHTML = '<i class="bi bi-plus-lg" aria-hidden="true"></i><span>List item</span>';
      root.append(button);
    }
    button.hidden = readOnly;
    button.disabled = readOnly;
    return button;
  }

  function setReadOnly(value) {
    readOnly = Boolean(value);
    root.classList.toggle('is-read-only', readOnly);
    rows.forEach((row) => applyRowAccess(row.element));
    const add = ensureAddItemControl();
    add.hidden = readOnly;
    add.disabled = readOnly;
  }

  // SECTION: Public row operations
  function setRows(nextRows) {
    root.replaceChildren();
    rows = (nextRows || []).map(normalizeRow);
    rows.forEach((row) => root.append(rowTemplate(row)));
    ensureAddItemControl();
  }

  function addRow(afterElement = null, row = {}) {
    if (readOnly) return null;
    const insertAt = afterElement ? rows.findIndex((candidate) => candidate.element === afterElement) + 1 : rows.length;
    const model = normalizeRow(row, insertAt);
    const el = rowTemplate(model);
    if (afterElement) afterElement.after(el); else root.insertBefore(el, ensureAddItemControl());
    rows.splice(insertAt < 0 ? rows.length : insertAt, 0, model);
    return el;
  }

  function removeRow(element) {
    if (readOnly) return;
    const row = findRowByElement(element);
    const prev = element.previousElementSibling;
    rows = rows.filter((candidate) => candidate !== row);
    element.remove();
    (prev?.querySelector('[data-checklist-text]') || root.querySelector('[data-checklist-text]'))?.focus();
    notify();
  }

  function getRows() {
    rows.forEach(readRowElement);
    return rows
      .map((row, index) => ({ id: row.id, clientKey: row.clientKey, text: row.text.trim(), isDone: row.isDone, sortOrder: index }))
      .filter((row) => row.text.length > 0);
  }

  // Rows somebody else deleted meanwhile are saved as new rows; the server no longer knows their ids.
  function forgetMissingRows(serverRows = []) {
    const known = new Set(serverRows.map((row) => String(row.id)));
    rows.forEach(readRowElement);
    rows.filter((row) => row.id !== null && !known.has(String(row.id))).forEach((row) => {
      row.id = null;
      row.clientKey = createClientKey();
      updateRowElement(row);
    });
  }

  function reconcileRows(serverRows, submittedRows = null) {
    isReconciling = true;
    const focusState = captureFocusState();
    const scrollTop = root.scrollTop;
    try {
      rows.forEach(readRowElement);
      const originalLocalRows = [...rows];
      const hasSubmittedSnapshot = Array.isArray(submittedRows);
      const baseRows = hasSubmittedSnapshot ? submittedRows : [];
      const submittedById = new Map(baseRows.filter((row) => row.id !== null && row.id !== undefined).map((row) => [String(row.id), row]));
      const submittedByClientKey = new Map(baseRows.filter((row) => row.clientKey).map((row) => [row.clientKey, row]));
      const localById = new Map(originalLocalRows.filter((row) => row.id !== null && row.id !== undefined).map((row) => [String(row.id), row]));
      const localByClientKey = new Map(originalLocalRows.filter((row) => row.clientKey).map((row) => [row.clientKey, row]));
      const reconciled = [];
      const seenRows = new Set();
      const seenIdentities = new Set();

      (serverRows || []).forEach((serverRow, index) => {
        const submittedRow = findMatchingRow(serverRow, submittedById, submittedByClientKey);
        let localRow = findMatchingRow(serverRow, localById, localByClientKey);

        if (hasSubmittedSnapshot && submittedRow && !localRow) return;

        if (!localRow) localRow = normalizeRow(serverRow, index);
        localRow.id = serverRow.id ?? localRow.id;
        localRow.clientKey = serverRow.clientKey ?? localRow.clientKey ?? normaliseClientKey(localRow);
        if (!submittedRow || localRow.text === (submittedRow.text ?? '')) localRow.text = serverRow.text || '';
        if (!submittedRow || localRow.isDone === Boolean(submittedRow.isDone)) localRow.isDone = Boolean(serverRow.isDone);
        localRow.sortOrder = serverRow.sortOrder ?? (index + 1) * 1000;
        if (!localRow.element) rowTemplate(localRow);
        updateRowElement(localRow);
        appendReconciledRow(reconciled, localRow, seenRows, seenIdentities);
      });

      // Lines the save did not carry (still empty, or typed meanwhile) stay where the person put them.
      if (hasSubmittedSnapshot) originalLocalRows.forEach((localRow, index) => {
        if (!wasAddedAfterDispatch(localRow, submittedById, submittedByClientKey) || seenRows.has(localRow)) return;
        const before = originalLocalRows.slice(0, index).reverse().find((row) => seenRows.has(row));
        seenRows.add(localRow);
        reconciled.splice(before ? reconciled.indexOf(before) + 1 : 0, 0, localRow);
      });

      removeStaleRowElements(reconciled);
      rows = reconciled;
      // Only lines that are out of place are moved: moving one under a pressed mouse button loses the click.
      rows.forEach((row, index) => {
        const inPlace = root.querySelectorAll('[data-checklist-row]')[index];
        if (inPlace !== row.element) root.insertBefore(row.element, inPlace || ensureAddItemControl());
      });
      ensureAddItemControl();
      root.scrollTop = scrollTop;
      restoreFocusState(focusState);
      // A line that was emptied is gone on the server; words typed in it again make a new line.
      if (hasSubmittedSnapshot) forgetMissingRows(serverRows || []);
    } finally {
      isReconciling = false;
    }
  }

  // Several lines pasted into one become lines of their own; a line too long for one box continues in the next.
  function handlePaste(event) {
    if (isReconciling || readOnly) return;
    const input = event.target.closest('[data-checklist-text]');
    const pasted = event.clipboardData?.getData('text/plain') || '';
    if (!input || !pasted) return;
    const before = input.value.slice(0, input.selectionStart ?? input.value.length);
    const after = input.value.slice(input.selectionEnd ?? input.value.length);
    if (!/[\r\n]/.test(pasted.trim()) && before.length + pasted.length + after.length <= maxLength) return;
    event.preventDefault();

    const lines = pasted.split(/\r?\n|\r/).filter((line) => line.trim()).map(readPastedLine);
    if (!lines.length) return;
    lines[0].text = before + lines[0].text;
    const last = lines[lines.length - 1];
    const caretFromEnd = after.length;
    last.text += after;
    const parts = lines.flatMap((line) => splitToLength(line.text, maxLength).map((text) => ({ text, isDone: line.isDone })));

    let element = input.closest('[data-checklist-row]');
    const first = findRowByElement(element);
    // More lines than can be saved: nothing is changed, and the copied text is still in the clipboard.
    const others = rows.filter((row) => row !== first && row.element?.querySelector('[data-checklist-text]')?.value.trim()).length;
    if (others + parts.length > MAX_CHECKLIST_LINES) {
      options.onRefused?.(`Not pasted. A checklist can have at most ${MAX_CHECKLIST_LINES} lines; this would make ${others + parts.length}.`);
      return;
    }
    first.text = parts[0].text;
    first.isDone = Boolean(element.querySelector('[data-checklist-done]')?.checked) || (!before.trim() && !after.trim() && parts[0].isDone);
    updateRowElement(first);
    parts.slice(1).forEach((part) => { element = addRow(element, part); resizeTextArea(element.querySelector('[data-checklist-text]')); });
    const target = element.querySelector('[data-checklist-text]');
    target.focus();
    const caret = Math.max(0, target.value.length - caretFromEnd);
    target.setSelectionRange?.(caret, caret);
    notify();
  }

  // "- milk", "• milk", "☐ milk" and "☑ milk" (as PRISM copies a checklist) are the line "milk".
  function readPastedLine(line) {
    const match = /^\s*(?:([☐☑✓✔])\s*|[-*•▪◦‣–]\s+)?(.*?)\s*$/u.exec(line);
    return { text: match[2], isDone: '☑✓✔'.includes(match[1] || ' ') };
  }

  // SECTION: Checklist event wiring
  function handleInput(event) { if (isReconciling || readOnly) return; if (event.target.matches('[data-checklist-text]')) { resizeTextArea(event.target); notify(); } }
  function handleChange(event) { if (isReconciling || readOnly) return; if (event.target.matches('[data-checklist-done]')) notify(); }
  function handleClick(event) { if (isReconciling || readOnly) return; if (event.target.closest('[data-checklist-add]')) { addRow().querySelector('[data-checklist-text]')?.focus(); return; } const button = event.target.closest('[data-checklist-remove]'); if (button) removeRow(button.closest('[data-checklist-row]')); }
  function handleKeydown(event) { if (isReconciling || readOnly) return; const input = event.target.closest('[data-checklist-text]'); if (!input) return; const row = input.closest('[data-checklist-row]'); if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) { event.preventDefault(); addRow(row).querySelector('[data-checklist-text]').focus(); notify(); } if (event.key === 'Backspace' && input.value.length === 0 && root.querySelectorAll('[data-checklist-row]').length > 1) { event.preventDefault(); removeRow(row); } }
  function destroy() { root.removeEventListener('input', handleInput); root.removeEventListener('change', handleChange); root.removeEventListener('click', handleClick); root.removeEventListener('keydown', handleKeydown); root.removeEventListener('paste', handlePaste); root.replaceChildren(); rows = []; }

  root.addEventListener('input', handleInput);
  root.addEventListener('change', handleChange);
  root.addEventListener('click', handleClick);
  root.addEventListener('keydown', handleKeydown);
  root.addEventListener('paste', handlePaste);
  setReadOnly(readOnly);

  return { setRows, getRows, addRow, removeRow, reconcileRows, forgetMissingRows, setReadOnly, refreshLayout, isReadOnly: () => readOnly, replaceRows: setRows, renderRows: setRows, getFocusedRowState: captureFocusState, restoreFocusedRowState: restoreFocusState, focusFirst: () => { if (!readOnly) (root.querySelector('[data-checklist-text]') || ensureAddItemControl())?.focus(); }, clear: () => setRows([]), destroy };
}
