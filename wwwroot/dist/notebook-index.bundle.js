var __getOwnPropNames = Object.getOwnPropertyNames;
var __esm = (fn, res) => function __init() {
  return fn && (res = (0, fn[__getOwnPropNames(fn)[0]])(fn = 0)), res;
};
var __commonJS = (cb, mod) => function __require() {
  return mod || (0, cb[__getOwnPropNames(cb)[0]])((mod = { exports: {} }).exports, mod), mod.exports;
};

// wwwroot/js/notebook/notebook-utils.js
function getPassiveNotebookCardOpenTarget(target, shell) {
  if (!target?.closest || !shell?.contains) return null;
  const card = target.closest("[data-note-id]");
  if (!card || !shell.contains(card)) return null;
  if (shell.classList.contains("is-rearranging") || shell.classList.contains("is-pointer-dragging")) return null;
  if (target.closest(CARD_OPEN_INTERACTIVE_SELECTOR)) return null;
  if (!card.querySelector('[data-action="open-note"]')) return null;
  return card;
}
var closestAction, CARD_OPEN_INTERACTIVE_SELECTOR;
var init_notebook_utils = __esm({
  "wwwroot/js/notebook/notebook-utils.js"() {
    closestAction = (event) => event.target.closest("[data-action]");
    CARD_OPEN_INTERACTIVE_SELECTOR = [
      "a",
      "button",
      "input",
      "textarea",
      "select",
      "summary",
      "details",
      '[role="button"]',
      '[contenteditable="true"]',
      "[data-notebook-drag-handle]",
      ".notebook-card-actions"
    ].join(", ");
  }
});

// wwwroot/js/core/session-auth.js
function notifySessionExpired() {
  if (sessionExpiredShown) return;
  sessionExpiredShown = true;
  document.dispatchEvent(new CustomEvent("app:session-expired"));
}
var sessionExpiredShown;
var init_session_auth = __esm({
  "wwwroot/js/core/session-auth.js"() {
    sessionExpiredShown = false;
  }
});

// wwwroot/js/notebook/notebook-api.js
function isDevelopment() {
  return document.documentElement.dataset.environment === "Development" || location.hostname === "localhost";
}
function logNotebookRequest(url, method, headers, body) {
  if (!isDevelopment() || !isUnsafeMethod(method)) return;
  console.debug("Notebook API request", {
    url,
    method,
    contentType: headers.get("Content-Type"),
    hasAntiForgeryToken: headers.has("X-CSRF-TOKEN"),
    hasBody: body !== void 0 && body !== null
  });
}
function logNotebookFailure(error) {
  if (!isDevelopment()) return;
  console.error("Notebook API request failed", {
    url: error.url,
    method: error.method,
    status: error.status,
    code: error.code,
    errors: error.errors,
    responseText: error.responseText
  });
}
function getAntiForgeryToken() {
  const tokenInput = document.querySelector('#notebook-antiforgery-token input[name="__RequestVerificationToken"]');
  const value = tokenInput?.value?.trim();
  if (!value) {
    throw new NotebookApiError("Notebook security token is unavailable. Refresh the page and try again.", {
      status: 0,
      code: "notebook_antiforgery_missing"
    });
  }
  return value;
}
function isUnsafeMethod(method) {
  const normalised = (method || "GET").toUpperCase();
  return !["GET", "HEAD", "OPTIONS", "TRACE"].includes(normalised);
}
function getDefaultNotebookErrorMessage(status) {
  switch (status) {
    case 400:
      return "The notebook request was invalid.";
    case 401:
      return "Your session has expired. Sign in again.";
    case 403:
      return "You are not authorised to perform this action.";
    case 404:
      return "The note could not be found.";
    case 409:
      return "The note was changed elsewhere.";
    case 415:
      return "The request format is not supported.";
    default:
      return "The notebook operation failed.";
  }
}
function jsonRequestOptions(method, payload, options = {}) {
  if (payload === void 0 || typeof payload === "function" || typeof payload === "symbol") {
    throw new NotebookApiError("Notebook request payload is invalid.", {
      status: 0,
      code: "notebook_invalid_client_payload"
    });
  }
  let body;
  try {
    body = JSON.stringify(payload);
  } catch (error) {
    throw new NotebookApiError("Notebook request payload could not be serialised.", {
      status: 0,
      code: "notebook_payload_serialisation_failed",
      cause: error
    });
  }
  if (typeof body !== "string" || body.length === 0) {
    throw new NotebookApiError("Notebook request payload is empty.", {
      status: 0,
      code: "notebook_empty_client_payload"
    });
  }
  const headers = new Headers(options.headers || {});
  headers.set("Content-Type", "application/json; charset=utf-8");
  return {
    ...options,
    method: String(method).toUpperCase(),
    headers,
    body
  };
}
function isLoginResponse(response) {
  if (!response) return false;
  const responseUrl = response.url || "";
  return Boolean(response.redirected && responseUrl.includes("/Identity/Account/Login"));
}
function createSessionExpiredError(context) {
  notifySessionExpired();
  return new NotebookApiError("Your session has expired. Sign in again.", {
    status: 401,
    code: "notebook_session_expired",
    url: context.url,
    method: context.method
  });
}
async function parseNotebookResponse(response, context) {
  if (isLoginResponse(response)) throw createSessionExpiredError(context);
  if (response.status === 204) return null;
  const contentType = response.headers.get("content-type") || "";
  if (contentType.includes("text/html") && (response.url || "").includes("/Identity/Account/Login")) {
    throw createSessionExpiredError(context);
  }
  let payload = null;
  let rawText = null;
  if (contentType.includes("application/json") || contentType.includes("application/problem+json")) {
    try {
      payload = await response.json();
    } catch {
      payload = null;
    }
  } else {
    rawText = await response.text();
  }
  if (!response.ok) {
    if (response.status === 401) notifySessionExpired();
    throw new NotebookApiError(
      payload?.message || payload?.detail || payload?.title || payload?.error || rawText || getDefaultNotebookErrorMessage(response.status),
      {
        status: response.status,
        code: payload?.code,
        errors: payload?.errors,
        responseText: rawText,
        url: context.url,
        method: context.method,
        currentVersion: payload?.currentVersion ?? null,
        currentItem: payload?.currentItem ?? null
      }
    );
  }
  return payload ?? rawText;
}
async function request(url, options = {}) {
  const method = String(options.method || "GET").toUpperCase();
  const headers = new Headers(options.headers || {});
  if (!headers.has("Accept")) headers.set("Accept", "application/json");
  const hasBody = options.body !== void 0 && options.body !== null;
  const isFormData = typeof FormData !== "undefined" && options.body instanceof FormData;
  if (hasBody && !isFormData && !headers.has("Content-Type")) {
    headers.set("Content-Type", "application/json; charset=utf-8");
  }
  if (isUnsafeMethod(method)) headers.set("X-CSRF-TOKEN", getAntiForgeryToken());
  logNotebookRequest(url, method, headers, options.body);
  let response;
  try {
    response = await fetch(url, { ...options, method, headers, credentials: "same-origin" });
  } catch (error) {
    if (error?.name === "AbortError") {
      throw new NotebookApiError("The notebook request was cancelled.", {
        status: 0,
        code: "notebook_request_aborted",
        url,
        method,
        cause: error
      });
    }
    const apiError = new NotebookApiError("The notebook service could not be reached.", {
      status: 0,
      code: "notebook_network_error",
      url,
      method,
      cause: error
    });
    logNotebookFailure(apiError);
    throw apiError;
  }
  try {
    return await parseNotebookResponse(response, { url, method });
  } catch (error) {
    if (error instanceof NotebookApiError) logNotebookFailure(error);
    throw error;
  }
}
var NotebookApiError, NotebookApi;
var init_notebook_api = __esm({
  "wwwroot/js/notebook/notebook-api.js"() {
    init_session_auth();
    NotebookApiError = class extends Error {
      constructor(message, { status = 0, code = null, errors = null, responseText = null, url = null, method = null, cause = null, currentVersion = null, currentItem = null } = {}) {
        super(message);
        this.name = "NotebookApiError";
        this.status = status;
        this.code = code;
        this.errors = errors;
        this.responseText = responseText;
        this.url = url;
        this.method = method;
        this.cause = cause;
        this.currentVersion = currentVersion;
        this.currentItem = currentItem;
      }
    };
    NotebookApi = {
      createItem: (payload, options = {}) => request("/api/notebook/items", jsonRequestOptions("POST", payload, options)),
      getItem: (id, options = {}) => request(`/api/notebook/items/${encodeURIComponent(id)}`, options),
      updateItem: (id, payload) => request(`/api/notebook/items/${encodeURIComponent(id)}`, jsonRequestOptions("PATCH", payload)),
      updateContent: (id, payload, options = {}) => request(`/api/notebook/items/${encodeURIComponent(id)}/content`, jsonRequestOptions("PATCH", payload, options)),
      updateChecklist: (id, payload, options = {}) => request(`/api/notebook/items/${encodeURIComponent(id)}/checklist`, jsonRequestOptions("PUT", payload, options)),
      setPinned: (id, isPinned, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/pin`, jsonRequestOptions("POST", { isPinned, version })),
      setReminder: (id, reminderAtUtc, priority, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/reminder`, jsonRequestOptions("PUT", { reminderAtUtc: reminderAtUtc || null, priority: priority || "Normal", version })),
      reorderItems: (section, items) => request("/api/notebook/order", jsonRequestOptions("PUT", { section, items })),
      setColour: (id, colorKey, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/colour`, jsonRequestOptions("POST", { colorKey: colorKey || null, version })),
      getLabels: () => request("/api/notebook/labels"),
      getSystemItemPreference: (key) => request(`/api/notebook/system-items/${encodeURIComponent(key)}`),
      updateSystemItemPreference: (key, payload) => request(`/api/notebook/system-items/${encodeURIComponent(key)}`, jsonRequestOptions("PATCH", payload)),
      setSystemItemPlacement: (key, isPinned, position) => request(`/api/notebook/system-items/${encodeURIComponent(key)}/placement`, jsonRequestOptions("PUT", { isPinned: Boolean(isPinned), position: Number(position) || 0 })),
      createLabel: (name) => request("/api/notebook/labels", jsonRequestOptions("POST", { name })),
      setLabels: (id, labels, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/labels`, jsonRequestOptions("POST", { labels, version })),
      renameLabel: (id, name) => request(`/api/notebook/labels/${encodeURIComponent(id)}`, jsonRequestOptions("PATCH", { name })),
      deleteLabel: (id) => request(`/api/notebook/labels/${encodeURIComponent(id)}`, { method: "DELETE" }),
      archiveItem: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/archive`, jsonRequestOptions("POST", { version })),
      completeItem: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/complete`, jsonRequestOptions("POST", { version })),
      reopenItem: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/reopen`, jsonRequestOptions("POST", { version })),
      duplicateItem: (id) => request(`/api/notebook/items/${encodeURIComponent(id)}/duplicate`, jsonRequestOptions("POST", {})),
      deleteItem: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}`, jsonRequestOptions("DELETE", { version })),
      moveToTrash: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/trash`, jsonRequestOptions("POST", { version })),
      restoreFromTrash: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/restore-from-trash`, jsonRequestOptions("POST", { version })),
      deletePermanently: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/permanent`, jsonRequestOptions("DELETE", { version })),
      emptyTrash: () => request("/api/notebook/trash", { method: "DELETE" }),
      restoreItem: (id, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/restore`, jsonRequestOptions("POST", { version })),
      showCheckboxes: (id, version, restore = null) => request(`/api/notebook/items/${encodeURIComponent(id)}/show-checkboxes`, jsonRequestOptions("POST", restore ? { version, restore } : { version })),
      hideCheckboxes: (id, version, restore = null) => request(`/api/notebook/items/${encodeURIComponent(id)}/hide-checkboxes`, jsonRequestOptions("POST", restore ? { version, restore } : { version })),
      toggleChecklistItem: (itemId, rowId, isDone, version) => request(`/api/notebook/items/${encodeURIComponent(itemId)}/checklist-items/${encodeURIComponent(rowId)}`, jsonRequestOptions("PATCH", { isDone, version })),
      getCounts: () => request("/api/notebook/counts"),
      getCollaborators: (id) => request(`/api/notebook/items/${encodeURIComponent(id)}/collaborators`),
      searchCollaborators: (id, query, options = {}) => request(`/api/notebook/items/${encodeURIComponent(id)}/collaborator-search?query=${encodeURIComponent(query)}`, options),
      addCollaborator: (id, userId, role = "Viewer", version) => request(`/api/notebook/items/${encodeURIComponent(id)}/collaborators`, jsonRequestOptions("POST", { userId, role, version })),
      updateCollaboratorRole: (id, userId, role, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/collaborators/${encodeURIComponent(userId)}`, jsonRequestOptions("PATCH", { role, version })),
      removeCollaborator: (id, userId, version) => request(`/api/notebook/items/${encodeURIComponent(id)}/collaborators/${encodeURIComponent(userId)}`, jsonRequestOptions("DELETE", { version })),
      leaveCollaboration: (id) => request(`/api/notebook/items/${encodeURIComponent(id)}/leave`, jsonRequestOptions("POST", {})),
      getCardHtml: (id, view = "home") => request(`/api/notebook/items/${encodeURIComponent(id)}/card?view=${encodeURIComponent(view)}`, { headers: { Accept: "text/html" } })
    };
  }
});

// wwwroot/js/notebook/notebook-errors.js
function getValidationMessages(error) {
  const errors = error?.errors;
  if (!errors || typeof errors !== "object") return [];
  return Object.entries(errors).flatMap(([field, value]) => {
    const messages = Array.isArray(value) ? value : [value];
    return messages.filter((message) => typeof message === "string" && message.trim().length > 0).map((message) => ({ field, message: message.trim() }));
  });
}
function getFirstValidationMessage(error) {
  const messages = getValidationMessages(error);
  if (messages.length > 0) return messages[0].message;
  return error?.message || "The note contains invalid information.";
}
var NotebookCardHtmlError, NotebookBoardTargetError;
var init_notebook_errors = __esm({
  "wwwroot/js/notebook/notebook-errors.js"() {
    NotebookCardHtmlError = class extends Error {
      constructor(message) {
        super(message);
        this.name = "NotebookCardHtmlError";
        this.code = "notebook_invalid_card_html";
      }
    };
    NotebookBoardTargetError = class extends Error {
      constructor(message) {
        super(message);
        this.name = "NotebookBoardTargetError";
        this.code = "notebook_target_board_missing";
      }
    };
  }
});

// wwwroot/js/notebook/notebook-board.js
function createNotebookBoard(root = document) {
  const findCard = (id) => root.querySelector(`[data-note-id="${CSS.escape(id)}"]`);
  const getSection = (isPinned) => root.querySelector(`[data-notebook-section="${isPinned ? "pinned" : "others"}"]`);
  const getBoard = (isPinned) => {
    const namedBoard = root.querySelector(`[data-notebook-board="${isPinned ? "pinned" : "others"}"]`);
    return namedBoard || root.querySelector('[data-notebook-board]:not([data-notebook-board="pinned"]):not([data-notebook-board="others"])');
  };
  function htmlToCardElement(html, expectedId) {
    if (typeof html !== "string" || !html.trim()) {
      throw new NotebookCardHtmlError("Notebook card HTML was empty.");
    }
    const template = document.createElement("template");
    template.innerHTML = html.trim();
    const elements = template.content.children;
    if (elements.length !== 1) {
      throw new NotebookCardHtmlError("Notebook card response must contain exactly one root element.");
    }
    const card = elements[0];
    if (!card.matches("[data-note-id]")) {
      throw new NotebookCardHtmlError("Notebook card response did not contain a note card.");
    }
    if (expectedId !== void 0 && expectedId !== null && card.dataset.noteId !== String(expectedId)) {
      throw new NotebookCardHtmlError("Notebook card response did not match the requested note.");
    }
    return card;
  }
  function refreshBoardLayout(board) {
    if (!board) return;
    const count = board.querySelectorAll(VISUAL_CARD_SELECTOR).length;
    board.dataset.itemCount = String(count);
    const policy = board.dataset.layoutPolicy || "fixed-grid";
    const useMasonry = policy === "masonry-always" || policy === "masonry-threshold" && count > 4;
    board.dataset.layout = useMasonry ? "masonry" : "grid";
    const EventCtor = board.ownerDocument?.defaultView?.CustomEvent;
    if (EventCtor) board.dispatchEvent(new EventCtor("notebook:masonry-refresh", { bubbles: true }));
  }
  const refreshSectionVisibility = () => {
    root.querySelectorAll("[data-notebook-board]").forEach(refreshBoardLayout);
    ["pinned", "others"].forEach((name) => {
      const section = root.querySelector(`[data-notebook-section="${name}"]`);
      const board = root.querySelector(`[data-notebook-board="${name}"]`);
      if (!section || !board) return;
      const count = Number(board.dataset.itemCount || 0);
      if (name === "pinned") section.hidden = count === 0;
      const countEl = root.querySelector(`[data-notebook-count="${name}"]`);
      if (countEl) countEl.textContent = String(count);
    });
    root.querySelectorAll("[data-notebook-group]").forEach((section) => {
      const count = section.querySelector("[data-notebook-board]")?.querySelectorAll(VISUAL_CARD_SELECTOR).length || 0;
      section.hidden = count === 0;
      const countEl = section.querySelector("[data-notebook-group-count]");
      if (countEl) countEl.textContent = String(count);
    });
    const othersHeader = root.querySelector('[data-notebook-section-header="others"]');
    if (othersHeader) {
      const countOf = (name) => Number(root.querySelector(`[data-notebook-board="${name}"]`)?.dataset.itemCount || 0);
      othersHeader.hidden = countOf("pinned") === 0 || countOf("others") === 0;
    }
  };
  const refreshEmptyState = () => {
    const empty = root.querySelector('[data-notebook-empty-state="current"]') || root.querySelector("[data-notebook-empty-state]") || root.querySelector("[data-notebook-empty]");
    if (!empty) return;
    const notebookCount = [...root.querySelectorAll("[data-notebook-board]")].reduce((total, board) => total + board.querySelectorAll(":scope > [data-note-id]").length, 0);
    const systemCount = root.querySelectorAll("[data-notebook-system-card]").length;
    empty.hidden = notebookCount + systemCount > 0;
  };
  const groupBoardFor = (card) => {
    const key = card?.dataset?.reminderGroup;
    return key ? root.querySelector(`[data-notebook-group="${key}"] [data-notebook-board]`) : null;
  };
  const keepCurrentBoard = (current) => current?.parentElement?.matches?.("[data-notebook-board]") && !root.querySelector('[data-notebook-board="pinned"]');
  const upsertCard = (id, html, isPinned, options = {}) => {
    const current = findCard(id);
    const fragment = htmlToCardElement(html, id);
    const targetBoard = groupBoardFor(fragment) || (keepCurrentBoard(current) ? current.parentElement : getBoard(isPinned));
    if (!targetBoard) throw new NotebookBoardTargetError(`Notebook board "${isPinned ? "pinned" : "others"}" was not found.`);
    const sameBoard = current && current.parentElement === targetBoard;
    const preservePosition = options.preservePosition !== false;
    if (sameBoard && preservePosition) {
      current.replaceWith(fragment);
    } else {
      current?.remove();
      options.prepend === false ? targetBoard.append(fragment) : targetBoard.prepend(fragment);
    }
    refreshSectionVisibility();
    refreshEmptyState();
    return fragment;
  };
  const replaceCard = (id, html) => {
    const current = findCard(id);
    if (!current) return null;
    const fragment = htmlToCardElement(html, id);
    current.replaceWith(fragment);
    refreshSectionVisibility();
    refreshEmptyState();
    return fragment;
  };
  const insertCard = (html, pinned = false) => {
    const fragment = htmlToCardElement(html);
    const board = groupBoardFor(fragment) || getBoard(pinned);
    if (!board) throw new NotebookBoardTargetError(`Notebook board "${pinned ? "pinned" : "others"}" was not found.`);
    board.prepend(fragment);
    refreshSectionVisibility();
    refreshEmptyState();
    return fragment;
  };
  const removeCard = (id) => {
    findCard(id)?.remove();
    refreshSectionVisibility();
    refreshEmptyState();
  };
  return { findCard, getSection, getBoard, replaceCard, insertCard, upsertCard, removeCard, refreshSectionVisibility, refreshBoardLayout, refreshEmptyState, htmlToCardElement };
}
var VISUAL_CARD_SELECTOR;
var init_notebook_board = __esm({
  "wwwroot/js/notebook/notebook-board.js"() {
    init_notebook_errors();
    VISUAL_CARD_SELECTOR = ":scope > [data-note-id], :scope > [data-notebook-system-card]";
  }
});

// wwwroot/js/notebook/notebook-textarea-autosize.js
function resizeTextareaToContent(textarea, options = {}) {
  if (!textarea?.style) return { height: 0, overflowing: false };
  const minimumHeight = normalisePositiveNumber(options.minimumHeight, 38);
  const maximumHeight = Math.max(
    minimumHeight,
    normalisePositiveNumber(options.maximumHeight, 280)
  );
  textarea.style.height = "auto";
  const measuredHeight = Number.isFinite(Number(textarea.scrollHeight)) ? Number(textarea.scrollHeight) : 0;
  const contentHeight = Math.max(minimumHeight, measuredHeight);
  const height = Math.min(contentHeight, maximumHeight);
  const overflowing = contentHeight > maximumHeight;
  textarea.style.height = `${height}px`;
  textarea.style.overflowY = overflowing ? "auto" : "hidden";
  return { height, overflowing };
}
function normalisePositiveNumber(value, fallback) {
  const number = Number(value);
  return Number.isFinite(number) && number > 0 ? number : fallback;
}
var init_notebook_textarea_autosize = __esm({
  "wwwroot/js/notebook/notebook-textarea-autosize.js"() {
  }
});

// wwwroot/js/notebook/notebook-checklist-editor.js
function createClientKey() {
  if (globalThis.crypto && typeof globalThis.crypto.randomUUID === "function") {
    return globalThis.crypto.randomUUID();
  }
  return [Date.now().toString(36), Math.random().toString(36).slice(2), Math.random().toString(36).slice(2)].join("-");
}
function splitToLength(text, maxLength = MAX_CHECKLIST_LINE_LENGTH) {
  const parts = [];
  let rest = text;
  while (rest.length > maxLength) {
    const space = rest.lastIndexOf(" ", maxLength);
    const end = space > maxLength / 2 ? space : maxLength;
    parts.push(rest.slice(0, end));
    rest = rest.slice(end).trimStart();
  }
  return [...parts, rest];
}
function createChecklistEditor(root, options = {}) {
  const maxLength = options.maxLength || MAX_CHECKLIST_LINE_LENGTH;
  const textareaMinimumHeight = options.textareaMinimumHeight || 38;
  const textareaMaximumHeight = options.textareaMaximumHeight || 150;
  let rows = [];
  let isReconciling = false;
  let readOnly = Boolean(options.readOnly);
  const notify = () => {
    if (!isReconciling && !readOnly) options.onChange?.();
  };
  function normalizeRow(row = {}, index = 0) {
    return {
      id: row.id ?? null,
      clientKey: normaliseClientKey(row),
      text: row.text || "",
      isDone: Boolean(row.isDone),
      sortOrder: Number.isFinite(row.sortOrder) ? row.sortOrder : (index + 1) * 1e3,
      element: row.element || null
    };
  }
  function normaliseClientKey(row = {}) {
    if (row.clientKey) return row.clientKey;
    return row.id === null || row.id === void 0 ? createClientKey() : null;
  }
  function rowTemplate(row) {
    const wrapper = document.createElement("div");
    wrapper.className = "notebook-checklist-row";
    wrapper.dataset.checklistRow = "";
    wrapper.innerHTML = `<label class="notebook-checklist-row__check" aria-label="Checklist item completion"><input type="checkbox" data-checklist-done><span aria-hidden="true"></span></label><textarea data-checklist-text rows="1" maxlength="${maxLength}" placeholder="List item" aria-label="Checklist item"></textarea><button type="button" class="notebook-checklist-remove" data-checklist-remove aria-label="Remove checklist item" title="Remove item"><i class="bi bi-x-lg" aria-hidden="true"></i></button>`;
    row.element = wrapper;
    updateRowElement(row, { forceContent: true });
    return wrapper;
  }
  function updateRowElement(row, { forceContent = false } = {}) {
    if (!row.element) return;
    row.element.dataset.rowId = row.id ?? "";
    row.element.dataset.clientKey = row.clientKey || "";
    const done = row.element.querySelector("[data-checklist-done]");
    const text = row.element.querySelector("[data-checklist-text]");
    if (done && (forceContent || done.checked !== Boolean(row.isDone))) done.checked = Boolean(row.isDone);
    if (text && (forceContent || text.value !== (row.text || ""))) text.value = row.text || "";
    resizeTextArea(text);
    applyRowAccess(row.element);
  }
  function applyRowAccess(element) {
    if (!element) return;
    element.classList.toggle("is-read-only", readOnly);
    const done = element.querySelector("[data-checklist-done]");
    const text = element.querySelector("[data-checklist-text]");
    const remove = element.querySelector("[data-checklist-remove]");
    if (done) done.disabled = readOnly;
    if (text) text.readOnly = readOnly;
    if (remove) remove.hidden = readOnly;
  }
  function readRowElement(row, index) {
    if (!row.element) return row;
    row.id = parseNullableInt(row.element.dataset.rowId);
    row.clientKey = row.element.dataset.clientKey || row.clientKey || normaliseClientKey(row);
    row.text = row.element.querySelector("[data-checklist-text]")?.value || "";
    row.isDone = Boolean(row.element.querySelector("[data-checklist-done]")?.checked);
    row.sortOrder = (index + 1) * 1e3;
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
    root.querySelectorAll("[data-checklist-text]").forEach(resizeTextArea);
  }
  function captureFocusState() {
    const active = document.activeElement;
    const row = active?.closest?.("[data-checklist-row]");
    if (!row || !root.contains(row)) return null;
    return {
      rowId: row.dataset.rowId || null,
      clientKey: row.dataset.clientKey || null,
      selectionStart: typeof active.selectionStart === "number" ? active.selectionStart : null,
      selectionEnd: typeof active.selectionEnd === "number" ? active.selectionEnd : null
    };
  }
  function restoreFocusState(state3) {
    if (!state3) return;
    const row = rows.find((candidate) => state3.rowId && String(candidate.id) === state3.rowId || state3.clientKey && candidate.clientKey === state3.clientKey);
    const input = row?.element?.querySelector("[data-checklist-text]");
    if (!input) return;
    input.focus();
    if (state3.selectionStart !== null && typeof input.setSelectionRange === "function") {
      const end = state3.selectionEnd ?? state3.selectionStart;
      input.setSelectionRange(Math.min(state3.selectionStart, input.value.length), Math.min(end, input.value.length));
    }
  }
  function findMatchingRow(target, byId, byClientKey) {
    if (target?.id !== null && target?.id !== void 0) {
      const byPermanentId = byId.get(String(target.id));
      if (byPermanentId) return byPermanentId;
    }
    if (target?.clientKey) return byClientKey.get(target.clientKey) ?? null;
    return null;
  }
  function appendReconciledRow(reconciled, row, seenRows, seenIdentities) {
    const identity = row.id !== null && row.id !== void 0 ? `id:${row.id}` : row.clientKey ? `client:${row.clientKey}` : null;
    if (seenRows.has(row) || identity && seenIdentities.has(identity)) return;
    seenRows.add(row);
    if (identity) seenIdentities.add(identity);
    reconciled.push(row);
  }
  function wasAddedAfterDispatch(localRow, submittedById, submittedByClientKey) {
    return !findMatchingRow(localRow, submittedById, submittedByClientKey);
  }
  function removeStaleRowElements(reconciledRows) {
    const retainedElements = new Set(reconciledRows.map((row) => row.element).filter(Boolean));
    root.querySelectorAll("[data-checklist-row]").forEach((element) => {
      if (!retainedElements.has(element)) element.remove();
    });
  }
  function ensureAddItemControl() {
    let button = root.querySelector("[data-checklist-add]");
    if (!button) {
      button = document.createElement("button");
      button.type = "button";
      button.className = "notebook-checklist-add";
      button.dataset.checklistAdd = "";
      button.innerHTML = '<i class="bi bi-plus-lg" aria-hidden="true"></i><span>List item</span>';
      root.append(button);
    }
    button.hidden = readOnly;
    button.disabled = readOnly;
    return button;
  }
  function setReadOnly(value) {
    readOnly = Boolean(value);
    root.classList.toggle("is-read-only", readOnly);
    rows.forEach((row) => applyRowAccess(row.element));
    const add = ensureAddItemControl();
    add.hidden = readOnly;
    add.disabled = readOnly;
  }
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
    if (afterElement) afterElement.after(el);
    else root.insertBefore(el, ensureAddItemControl());
    rows.splice(insertAt < 0 ? rows.length : insertAt, 0, model);
    return el;
  }
  function removeRow(element) {
    if (readOnly) return;
    const row = findRowByElement(element);
    const prev = element.previousElementSibling;
    rows = rows.filter((candidate) => candidate !== row);
    element.remove();
    (prev?.querySelector("[data-checklist-text]") || root.querySelector("[data-checklist-text]"))?.focus();
    notify();
  }
  function getRows() {
    rows.forEach(readRowElement);
    return rows.map((row, index) => ({ id: row.id, clientKey: row.clientKey, text: row.text.trim(), isDone: row.isDone, sortOrder: index })).filter((row) => row.text.length > 0);
  }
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
      const submittedById = new Map(baseRows.filter((row) => row.id !== null && row.id !== void 0).map((row) => [String(row.id), row]));
      const submittedByClientKey = new Map(baseRows.filter((row) => row.clientKey).map((row) => [row.clientKey, row]));
      const localById = new Map(originalLocalRows.filter((row) => row.id !== null && row.id !== void 0).map((row) => [String(row.id), row]));
      const localByClientKey = new Map(originalLocalRows.filter((row) => row.clientKey).map((row) => [row.clientKey, row]));
      const reconciled = [];
      const seenRows = /* @__PURE__ */ new Set();
      const seenIdentities = /* @__PURE__ */ new Set();
      (serverRows || []).forEach((serverRow, index) => {
        const submittedRow = findMatchingRow(serverRow, submittedById, submittedByClientKey);
        let localRow = findMatchingRow(serverRow, localById, localByClientKey);
        if (hasSubmittedSnapshot && submittedRow && !localRow) return;
        if (!localRow) localRow = normalizeRow(serverRow, index);
        localRow.id = serverRow.id ?? localRow.id;
        localRow.clientKey = serverRow.clientKey ?? localRow.clientKey ?? normaliseClientKey(localRow);
        if (!submittedRow || localRow.text === (submittedRow.text ?? "")) localRow.text = serverRow.text || "";
        if (!submittedRow || localRow.isDone === Boolean(submittedRow.isDone)) localRow.isDone = Boolean(serverRow.isDone);
        localRow.sortOrder = serverRow.sortOrder ?? (index + 1) * 1e3;
        if (!localRow.element) rowTemplate(localRow);
        updateRowElement(localRow);
        appendReconciledRow(reconciled, localRow, seenRows, seenIdentities);
      });
      if (hasSubmittedSnapshot) originalLocalRows.forEach((localRow, index) => {
        if (!wasAddedAfterDispatch(localRow, submittedById, submittedByClientKey) || seenRows.has(localRow)) return;
        const before = originalLocalRows.slice(0, index).reverse().find((row) => seenRows.has(row));
        seenRows.add(localRow);
        reconciled.splice(before ? reconciled.indexOf(before) + 1 : 0, 0, localRow);
      });
      removeStaleRowElements(reconciled);
      rows = reconciled;
      rows.forEach((row, index) => {
        const inPlace = root.querySelectorAll("[data-checklist-row]")[index];
        if (inPlace !== row.element) root.insertBefore(row.element, inPlace || ensureAddItemControl());
      });
      ensureAddItemControl();
      root.scrollTop = scrollTop;
      restoreFocusState(focusState);
      if (hasSubmittedSnapshot) forgetMissingRows(serverRows || []);
    } finally {
      isReconciling = false;
    }
  }
  function handlePaste(event) {
    if (isReconciling || readOnly) return;
    const input = event.target.closest("[data-checklist-text]");
    const pasted = event.clipboardData?.getData("text/plain") || "";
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
    let element = input.closest("[data-checklist-row]");
    const first = findRowByElement(element);
    const others = rows.filter((row) => row !== first && row.element?.querySelector("[data-checklist-text]")?.value.trim()).length;
    if (others + parts.length > MAX_CHECKLIST_LINES) {
      options.onRefused?.(`Not pasted. A checklist can have at most ${MAX_CHECKLIST_LINES} lines; this would make ${others + parts.length}.`);
      return;
    }
    first.text = parts[0].text;
    first.isDone = Boolean(element.querySelector("[data-checklist-done]")?.checked) || !before.trim() && !after.trim() && parts[0].isDone;
    updateRowElement(first);
    parts.slice(1).forEach((part) => {
      element = addRow(element, part);
      resizeTextArea(element.querySelector("[data-checklist-text]"));
    });
    const target = element.querySelector("[data-checklist-text]");
    target.focus();
    const caret = Math.max(0, target.value.length - caretFromEnd);
    target.setSelectionRange?.(caret, caret);
    notify();
  }
  function readPastedLine(line) {
    const match = /^\s*(?:([☐☑✓✔])\s*|[-*•▪◦‣–]\s+)?(.*?)\s*$/u.exec(line);
    return { text: match[2], isDone: "☑✓✔".includes(match[1] || " ") };
  }
  function handleInput(event) {
    if (isReconciling || readOnly) return;
    if (event.target.matches("[data-checklist-text]")) {
      resizeTextArea(event.target);
      notify();
    }
  }
  function handleChange(event) {
    if (isReconciling || readOnly) return;
    if (event.target.matches("[data-checklist-done]")) notify();
  }
  function handleClick(event) {
    if (isReconciling || readOnly) return;
    if (event.target.closest("[data-checklist-add]")) {
      addRow().querySelector("[data-checklist-text]")?.focus();
      return;
    }
    const button = event.target.closest("[data-checklist-remove]");
    if (button) removeRow(button.closest("[data-checklist-row]"));
  }
  function handleKeydown2(event) {
    if (isReconciling || readOnly) return;
    const input = event.target.closest("[data-checklist-text]");
    if (!input) return;
    const row = input.closest("[data-checklist-row]");
    if (event.key === "Enter" && !event.shiftKey && !event.isComposing) {
      event.preventDefault();
      addRow(row).querySelector("[data-checklist-text]").focus();
      notify();
    }
    if (event.key === "Backspace" && input.value.length === 0 && root.querySelectorAll("[data-checklist-row]").length > 1) {
      event.preventDefault();
      removeRow(row);
    }
  }
  function destroy() {
    root.removeEventListener("input", handleInput);
    root.removeEventListener("change", handleChange);
    root.removeEventListener("click", handleClick);
    root.removeEventListener("keydown", handleKeydown2);
    root.removeEventListener("paste", handlePaste);
    root.replaceChildren();
    rows = [];
  }
  root.addEventListener("input", handleInput);
  root.addEventListener("change", handleChange);
  root.addEventListener("click", handleClick);
  root.addEventListener("keydown", handleKeydown2);
  root.addEventListener("paste", handlePaste);
  setReadOnly(readOnly);
  return { setRows, getRows, addRow, removeRow, reconcileRows, forgetMissingRows, setReadOnly, refreshLayout, isReadOnly: () => readOnly, replaceRows: setRows, renderRows: setRows, getFocusedRowState: captureFocusState, restoreFocusedRowState: restoreFocusState, focusFirst: () => {
    if (!readOnly) (root.querySelector("[data-checklist-text]") || ensureAddItemControl())?.focus();
  }, clear: () => setRows([]), destroy };
}
var parseNullableInt, MAX_CHECKLIST_LINE_LENGTH, MAX_CHECKLIST_LINES;
var init_notebook_checklist_editor = __esm({
  "wwwroot/js/notebook/notebook-checklist-editor.js"() {
    init_notebook_textarea_autosize();
    parseNullableInt = (value) => value ? Number.parseInt(value, 10) : null;
    MAX_CHECKLIST_LINE_LENGTH = 500;
    MAX_CHECKLIST_LINES = 200;
  }
});

// wwwroot/js/notebook/notebook-autosave.js
function isPlainObject(value) {
  if (value === null || typeof value !== "object" || Array.isArray(value)) return false;
  const prototype = Object.getPrototypeOf(value);
  return prototype === Object.prototype || prototype === null;
}
function clonePayload(payload) {
  if (typeof structuredClone === "function") return structuredClone(payload);
  return JSON.parse(JSON.stringify(payload));
}
function assertPayloadObject(payload) {
  if (!isPlainObject(payload)) throw new TypeError("Autosave payload must be a plain object.");
}
function createAutosave({ save, delay = 800, onSaving, onPersisted, onSaveError, onReconcileError, onSaved, onError }) {
  let timer = null;
  let activePromise = null;
  let latestPayload = null;
  let dirty = false;
  let stopped = false;
  let activeController = null;
  let operationSequence = 0;
  async function runLoop() {
    if (activePromise) return activePromise;
    activePromise = (async () => {
      while (!stopped && dirty && latestPayload) {
        const payload = latestPayload;
        dirty = false;
        await onSaving?.();
        let result;
        try {
          activeController = typeof AbortController !== "undefined" ? new AbortController() : null;
          const operation = {
            sequence: ++operationSequence,
            signal: activeController?.signal ?? null
          };
          result = await save(payload, operation);
        } catch (error) {
          const disposition = await (onSaveError || onError)?.(error);
          dirty = disposition?.retryable === true;
          if (!dirty) latestPayload = null;
          throw error;
        } finally {
          activeController = null;
        }
        try {
          await (onPersisted || onSaved)?.(result);
        } catch (error) {
          await onReconcileError?.(error, result);
        }
      }
    })();
    try {
      return await activePromise;
    } finally {
      activePromise = null;
    }
  }
  function schedule(payload) {
    if (stopped) return;
    assertPayloadObject(payload);
    latestPayload = clonePayload(payload);
    dirty = true;
    if (timer) window.clearTimeout(timer);
    timer = window.setTimeout(() => {
      timer = null;
      runLoop().catch(() => {
      });
    }, delay);
  }
  async function flush() {
    if (timer) {
      window.clearTimeout(timer);
      timer = null;
    }
    if (activePromise) await activePromise;
    if (dirty) await runLoop();
  }
  function cancel({ abortActive = true } = {}) {
    if (timer) {
      window.clearTimeout(timer);
      timer = null;
    }
    dirty = false;
    latestPayload = null;
    if (abortActive) activeController?.abort();
  }
  function stop() {
    stopped = true;
    cancel();
  }
  return {
    schedule,
    flush,
    cancel,
    stop,
    hasPending: () => Boolean(timer || activePromise || dirty),
    // Newer text that can only be sent once the running save has answered.
    hasQueuedChanges: () => Boolean(activePromise && dirty),
    hasActiveRequest: () => Boolean(activeController)
  };
}
var init_notebook_autosave = __esm({
  "wwwroot/js/notebook/notebook-autosave.js"() {
  }
});

// wwwroot/js/notebook/notebook-reconcile.js
function requireMutationItem(response, message = "The notebook response did not contain an updated item.") {
  if (!response?.item) {
    throw new NotebookApiError(message, { code: "notebook_invalid_mutation_response" });
  }
  return response.item;
}
function updateCardConcurrencyState(card, item) {
  if (!card || !item) return;
  card.dataset.version = item.version;
  card.dataset.isPinned = String(item.isPinned).toLowerCase();
  card.dataset.status = item.status;
}
function logReconciliationFailure(item, stage, error) {
  console.error("Notebook card reconciliation failed", { itemId: item?.id, stage, error });
}
async function reconcileMutation({
  response,
  board,
  view = "home",
  getCardHtml,
  applyCounts,
  preservePosition = true,
  prepend = false,
  showGlobalError,
  existingCard = null,
  command = "unknown",
  renderFailureMessage = "The note was updated, but its card could not be rendered. Reload the page.",
  reconcileFailureMessage = "The note was updated, but the board could not refresh. Reload the page."
}) {
  const item = requireMutationItem(response);
  applyCounts?.(response.counts);
  updateCardConcurrencyState(existingCard || board?.findCard?.(item.id), item);
  let html = response.cardHtml;
  if (!html) {
    console.warn("Notebook mutation response did not contain card HTML.", { itemId: item.id, command });
    try {
      html = await getCardHtml(item.id, view);
    } catch (error) {
      logReconciliationFailure(item, "server-card-rendering", error);
      showGlobalError?.(renderFailureMessage);
      return { item, reconciled: false, code: "notebook_card_render_failed" };
    }
  }
  if (typeof html !== "string" || !html.trim()) {
    const error = new NotebookCardHtmlError("Notebook card response was empty.");
    logReconciliationFailure(item, "empty-card-response", error);
    showGlobalError?.(renderFailureMessage);
    return { item, reconciled: false, code: "notebook_empty_card_response" };
  }
  try {
    board.upsertCard(item.id, html, item.isPinned, { preservePosition, prepend });
    return { item, reconciled: true };
  } catch (error) {
    const classification = classifyReconciliationError(error);
    logReconciliationFailure(item, classification.stage, error);
    showGlobalError?.(classification.isRenderFailure ? renderFailureMessage : reconcileFailureMessage);
    updateCardConcurrencyState(existingCard || board?.findCard?.(item.id), item);
    return { item, reconciled: false, code: classification.code };
  }
}
function classifyReconciliationError(error) {
  switch (error?.code) {
    case "notebook_invalid_card_html":
      return { stage: "invalid-card-html", code: "notebook_invalid_card_html", isRenderFailure: true };
    case "notebook_target_board_missing":
      return { stage: "target-board", code: "notebook_target_board_missing", isRenderFailure: false };
    case "notebook_board_update_failed":
      return { stage: "card-replacement", code: "notebook_board_update_failed", isRenderFailure: false };
    default:
      return { stage: "card-replacement", code: "notebook_board_reconcile_failed", isRenderFailure: false };
  }
}
function withLatestVersion(card, run, getItem) {
  const id = card.dataset.noteId;
  const work = (lastActionOnNote.get(id) ?? Promise.resolve()).then(() => runOnLatestVersion(card, run, getItem));
  const done = work.catch(() => {
  });
  lastActionOnNote.set(id, done);
  done.then(() => {
    if (lastActionOnNote.get(id) === done) lastActionOnNote.delete(id);
  });
  return work;
}
async function runOnLatestVersion(card, run, getItem) {
  try {
    const response = await run(card.dataset.version);
    if (response?.item?.version) card.dataset.version = response.item.version;
    return response;
  } catch (error) {
    if (error?.status !== 409) throw error;
    const latest = error.currentItem ?? await getItem(card.dataset.noteId);
    card.dataset.version = latest.version;
    return run(latest.version);
  }
}
var lastActionOnNote;
var init_notebook_reconcile = __esm({
  "wwwroot/js/notebook/notebook-reconcile.js"() {
    init_notebook_api();
    init_notebook_errors();
    lastActionOnNote = /* @__PURE__ */ new Map();
  }
});

// wwwroot/js/notebook/notebook-colour-picker.js
function normaliseNotebookColour(value) {
  const key = String(value || "").trim().toLowerCase();
  return ALLOWED_COLOURS.includes(key) ? key : "";
}
function applyNotebookSurfaceColour(element, value) {
  if (!element) return;
  const key = normaliseNotebookColour(value);
  element.classList.remove(...COLOUR_CLASSES);
  if (key) element.classList.add(`notebook-surface-colour-${key}`);
  element.dataset.colourValue = key;
}
function setNotebookColourSelection(root, value) {
  if (!root) return;
  const key = normaliseNotebookColour(value);
  root.dataset.colourValue = key;
  root.querySelectorAll("[data-colour-choice]").forEach((choice) => {
    const selected = normaliseNotebookColour(choice.dataset.colourChoice) === key;
    choice.classList.toggle("is-selected", selected);
    choice.setAttribute("aria-checked", String(selected));
  });
}
function closeNotebookColourPickers(scope = document, except = null) {
  scope.querySelectorAll("[data-notebook-colour-picker]").forEach((picker) => {
    if (picker === except) return;
    const popover = picker.querySelector("[data-colour-picker-popover]");
    const toggle = picker.querySelector("[data-colour-picker-toggle]");
    if (popover) popover.hidden = true;
    if (toggle) toggle.setAttribute("aria-expanded", "false");
  });
}
function initNotebookColourPicker(root, options = {}) {
  if (!root) throw new Error("Notebook colour picker root is required.");
  const toggle = root.querySelector("[data-colour-picker-toggle]");
  const popover = root.querySelector("[data-colour-picker-popover]");
  if (!toggle || !popover) throw new Error("Notebook colour picker markup is incomplete.");
  let value = normaliseNotebookColour(options.value ?? root.dataset.colourValue);
  let busy = false;
  setNotebookColourSelection(root, value);
  const close = () => {
    popover.hidden = true;
    toggle.setAttribute("aria-expanded", "false");
  };
  const open = () => {
    closeNotebookColourPickers(document, root);
    popover.hidden = false;
    toggle.setAttribute("aria-expanded", "true");
    popover.querySelector(".is-selected,[data-colour-choice]")?.focus?.();
  };
  const setValue = (next, { notify = false } = {}) => {
    const normalised = normaliseNotebookColour(next);
    const previous = value;
    value = normalised;
    setNotebookColourSelection(root, value);
    if (notify && previous !== value) options.onSelect?.(value, previous);
  };
  toggle.addEventListener("click", (event) => {
    event.preventDefault();
    event.stopPropagation();
    if (busy) return;
    popover.hidden ? open() : close();
  });
  popover.addEventListener("click", async (event) => {
    const choice = event.target.closest("[data-colour-choice]");
    if (!choice || busy) return;
    event.preventDefault();
    event.stopPropagation();
    const next = normaliseNotebookColour(choice.dataset.colourChoice);
    const previous = value;
    setValue(next);
    close();
    if (previous === next) return;
    busy = true;
    root.classList.add("is-busy");
    try {
      await options.onSelect?.(next, previous);
    } catch (error) {
      setValue(previous);
      throw error;
    } finally {
      busy = false;
      root.classList.remove("is-busy");
    }
  });
  root.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && !popover.hidden) {
      event.preventDefault();
      close();
      toggle.focus();
    }
  });
  return {
    open,
    close,
    getValue: () => value,
    setValue,
    setBusy(next) {
      busy = Boolean(next);
      root.classList.toggle("is-busy", busy);
      toggle.disabled = busy;
    }
  };
}
var ALLOWED_COLOURS, COLOUR_CLASSES;
var init_notebook_colour_picker = __esm({
  "wwwroot/js/notebook/notebook-colour-picker.js"() {
    ALLOWED_COLOURS = Object.freeze(["", "white", "blue", "amber", "green", "rose", "slate"]);
    COLOUR_CLASSES = ALLOWED_COLOURS.filter(Boolean).map((key) => `notebook-surface-colour-${key}`);
  }
});

// wwwroot/js/notebook/notebook-label-picker.js
function normaliseLabelName(value) {
  return String(value || "").trim().replace(/^#+/, "").trim();
}
function normaliseLabels(values) {
  const seen = /* @__PURE__ */ new Set();
  return (Array.isArray(values) ? values : []).map(normaliseLabelName).filter((name) => {
    if (!name) return false;
    const key = name.toLocaleLowerCase();
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}
function normaliseCatalogue(labels = []) {
  return (Array.isArray(labels) ? labels : []).map((label) => ({
    id: Number(label?.id || 0),
    name: normaliseLabelName(label?.name),
    count: Number(label?.count || 0)
  })).filter((label) => label.id > 0 && label.name).sort((a, b) => a.name.localeCompare(b.name));
}
function cataloguesEqual(current, next) {
  if (current.length !== next.length) return false;
  return current.every((label, index) => {
    const candidate = next[index];
    return label.id === candidate.id && label.name === candidate.name && label.count === candidate.count;
  });
}
function cloneCatalogue() {
  return state.labels.map((label) => ({ ...label }));
}
function dispatchCatalogueChanged(documentRef, labels) {
  if (!documentRef?.dispatchEvent) return;
  const EventCtor = documentRef.defaultView?.CustomEvent ?? globalThis.CustomEvent;
  if (!EventCtor) return;
  documentRef.dispatchEvent(new EventCtor("notebook:labels-changed", {
    detail: { labels: labels.map((label) => ({ ...label })) }
  }));
}
function setNotebookLabelCatalog(labels = [], documentRef = document, options = {}) {
  const next = normaliseCatalogue(labels);
  const changed = !cataloguesEqual(state.labels, next);
  state.labels = next;
  state.initialised = options.markInitialised !== false;
  if (changed && options.notify !== false) {
    dispatchCatalogueChanged(documentRef, state.labels);
  }
  return cloneCatalogue();
}
function announceNotebookLabelChange(from, to, documentRef = document) {
  documentRef.dispatchEvent(new CustomEvent("notebook:label-replaced", { detail: { from, to } }));
}
function replaceLabelName(values, from, to) {
  const key = normaliseLabelName(from).toLocaleLowerCase();
  return normaliseLabels((values || []).map((name) => normaliseLabelName(name).toLocaleLowerCase() === key ? to || "" : name));
}
function hydrateNotebookLabelCatalog(documentRef = document) {
  if (state.initialised) return cloneCatalogue();
  const script = documentRef?.querySelector?.("#notebook-label-catalog");
  let labels = [];
  if (script) {
    try {
      labels = JSON.parse(script.textContent || "[]");
    } catch {
      labels = [];
    }
  }
  return setNotebookLabelCatalog(labels, documentRef, {
    notify: false,
    markInitialised: true
  });
}
function getNotebookLabelCatalog() {
  return cloneCatalogue();
}
async function refreshNotebookLabelCatalog(documentRef = document) {
  const labels = await NotebookApi.getLabels();
  return setNotebookLabelCatalog(labels || [], documentRef, {
    notify: true,
    markInitialised: true
  });
}
function initNotebookLabelPicker(root, options = {}) {
  if (!root) return null;
  const documentRef = root.ownerDocument || document;
  const toggle = root.querySelector("[data-label-picker-toggle]");
  const popover = root.querySelector("[data-label-picker-popover]");
  const close = root.querySelector("[data-label-picker-close]");
  const selectedRoot = root.querySelector("[data-label-picker-selected]");
  const input = root.querySelector("[data-label-picker-input]");
  const suggestions = root.querySelector("[data-label-picker-suggestions]");
  const create = root.querySelector("[data-label-picker-create]");
  const floatingHost = root.closest("[data-notebook-card-label-host]");
  let selected = normaliseLabels(options.value || []);
  let busy = false;
  let returnFocus = null;
  let restoreInput = false;
  let onChange = options.onChange;
  let destroyed = false;
  function setBusy(value) {
    if (destroyed) return;
    if (value && !busy) restoreInput = Boolean(input) && (documentRef.activeElement === input || documentRef.activeElement === create);
    busy = Boolean(value);
    if (toggle) toggle.disabled = busy;
    if (input) input.disabled = busy;
    suggestions?.querySelectorAll("button").forEach((button) => {
      button.disabled = busy;
    });
    if (create) create.disabled = busy;
    root.classList.toggle("is-busy", busy);
    if (!busy && restoreInput && popover && !popover.hidden) input.focus?.();
  }
  function renderSelected() {
    if (destroyed || !selectedRoot) return;
    selectedRoot.innerHTML = "";
    selected.forEach((name) => {
      const chip = documentRef.createElement("button");
      chip.type = "button";
      chip.className = "notebook-label-chip";
      chip.dataset.removeLabel = name;
      chip.setAttribute("aria-label", `Remove label ${name}`);
      chip.innerHTML = `<span>${escapeHtml(name)}</span><i class="bi bi-x"></i>`;
      selectedRoot.appendChild(chip);
    });
    selectedRoot.hidden = selected.length === 0;
  }
  function renderSuggestions() {
    if (destroyed || !input || !suggestions || !create) return;
    const queryText = normaliseLabelName(input.value);
    const query = queryText.toLocaleLowerCase();
    const selectedKeys = new Set(selected.map((x) => x.toLocaleLowerCase()));
    const catalogue = getNotebookLabelCatalog();
    const matches = catalogue.filter((label) => !query || label.name.toLocaleLowerCase().includes(query));
    suggestions.innerHTML = "";
    matches.slice(0, 50).forEach((label) => {
      const checked = selectedKeys.has(label.name.toLocaleLowerCase());
      const button = documentRef.createElement("button");
      button.type = "button";
      button.className = "notebook-label-picker__suggestion";
      button.dataset.toggleLabel = label.name;
      button.setAttribute("role", "option");
      button.setAttribute("aria-selected", String(checked));
      button.innerHTML = `<i class="bi ${checked ? "bi-check-square" : "bi-square"}" aria-hidden="true"></i><span>${escapeHtml(label.name)}</span><small>${label.count}</small>`;
      suggestions.appendChild(button);
    });
    const exact = catalogue.some((label) => label.name.toLocaleLowerCase() === query);
    create.hidden = !queryText || exact;
    create.textContent = queryText ? `Create “${queryText}”` : "";
  }
  async function commit(next) {
    if (busy || destroyed) return;
    const previous = selected;
    const active = documentRef.activeElement;
    const tickedName = active?.dataset?.toggleLabel;
    const inList = Boolean(active && popover?.contains?.(active));
    selected = normaliseLabels(next);
    renderSelected();
    renderSuggestions();
    try {
      setBusy(true);
      await onChange?.([...selected], [...previous]);
    } catch (error) {
      selected = previous;
      renderSelected();
      renderSuggestions();
      throw error;
    } finally {
      setBusy(false);
      if (inList && !popover.hidden && !popover.contains(documentRef.activeElement)) {
        const row = [...suggestions.querySelectorAll("[data-toggle-label]")].find((button) => button.dataset.toggleLabel === tickedName);
        (row || close)?.focus?.();
      }
    }
  }
  function positionFloating(anchor) {
    if (!floatingHost || !anchor) return;
    const view = documentRef.defaultView || window;
    const rect = anchor.getBoundingClientRect();
    const width = Math.min(320, view.innerWidth - 24);
    const left = Math.min(Math.max(12, rect.left), view.innerWidth - width - 12);
    const top = Math.min(rect.bottom + 8, view.innerHeight - 360);
    floatingHost.style.left = `${left}px`;
    floatingHost.style.top = `${Math.max(12, top)}px`;
    floatingHost.style.width = `${width}px`;
  }
  function chooseSide() {
    if (floatingHost || !toggle?.getBoundingClientRect || !popover.classList) return;
    popover.classList.remove("is-below");
    const view = documentRef.defaultView || window;
    if (view.getComputedStyle?.(popover).position === "fixed") return;
    const header2 = documentRef.querySelector("header")?.getBoundingClientRect?.().bottom ?? 0;
    const button = toggle.getBoundingClientRect();
    const above = button.top - Math.max(0, header2);
    const below = view.innerHeight - button.bottom;
    popover.classList.toggle("is-below", popover.getBoundingClientRect().height + 16 > above && below > above);
  }
  function open(anchor = null, openOptions = {}) {
    if (busy || destroyed || !popover) return;
    returnFocus = openOptions.returnFocus || (() => toggle?.focus?.());
    if (floatingHost) {
      floatingHost.hidden = false;
      positionFloating(anchor);
    }
    popover.hidden = false;
    toggle?.setAttribute("aria-expanded", "true");
    renderSelected();
    renderSuggestions();
    chooseSide();
    queueMicrotask(() => input?.focus());
  }
  function closePicker() {
    if (destroyed || !popover) return;
    popover.hidden = true;
    toggle?.setAttribute("aria-expanded", "false");
    if (input) input.value = "";
    renderSuggestions();
    if (floatingHost) floatingHost.hidden = true;
  }
  function dismiss() {
    closePicker();
    returnFocus?.();
  }
  const handleDocumentKeydown = (event) => {
    if (event.key !== "Escape" || event.defaultPrevented || !popover || popover.hidden) return;
    event.preventDefault();
    dismiss();
  };
  const handleToggleClick = () => popover?.hidden ? open(toggle) : closePicker();
  const handleInput = () => renderSuggestions();
  const handleInputKeydown = (event) => {
    if (event.key === "Enter") {
      event.preventDefault();
      const first = suggestions?.querySelector("[data-toggle-label]");
      if (first) first.click();
      else if (create && !create.hidden) create.click();
    }
  };
  const handleSuggestionClick = (event) => {
    const button = event.target.closest("[data-toggle-label]");
    if (!button) return;
    const name = button.dataset.toggleLabel;
    const exists = selected.some((value) => value.toLocaleLowerCase() === name.toLocaleLowerCase());
    const next = exists ? selected.filter((value) => value.toLocaleLowerCase() !== name.toLocaleLowerCase()) : [...selected, name];
    commit(next).catch(() => {
    });
  };
  const handleSelectedClick = (event) => {
    const button = event.target.closest("[data-remove-label]");
    if (!button) return;
    const key = button.dataset.removeLabel.toLocaleLowerCase();
    commit(selected.filter((value) => value.toLocaleLowerCase() !== key)).catch(() => {
    });
  };
  const handleCreateClick = async () => {
    const name = normaliseLabelName(input?.value);
    if (!name || busy || destroyed) return;
    try {
      setBusy(true);
      const result = await NotebookApi.createLabel(name);
      setNotebookLabelCatalog(result?.labels || [], documentRef);
      const canonical = result?.label?.name || name;
      if (input) input.value = "";
      setBusy(false);
      await commit([...selected, canonical]);
    } catch (error) {
      setBusy(false);
      options.onError?.(error);
    }
  };
  const handleDocumentClick = (event) => {
    if (destroyed || !popover || popover.hidden) return;
    if (event.target.isConnected === false) return;
    if (root.contains(event.target) || floatingHost?.contains(event.target)) return;
    closePicker();
  };
  const handleCatalogChanged = () => renderSuggestions();
  const handleLabelReplaced = (event) => {
    selected = replaceLabelName(selected, event.detail?.from, event.detail?.to);
    renderSelected();
    renderSuggestions();
  };
  toggle?.addEventListener("click", handleToggleClick);
  close?.addEventListener("click", dismiss);
  input?.addEventListener("input", handleInput);
  input?.addEventListener("keydown", handleInputKeydown);
  suggestions?.addEventListener("click", handleSuggestionClick);
  selectedRoot?.addEventListener("click", handleSelectedClick);
  create?.addEventListener("click", handleCreateClick);
  documentRef.addEventListener("click", handleDocumentClick);
  documentRef.addEventListener("keydown", handleDocumentKeydown, true);
  documentRef.addEventListener("notebook:labels-changed", handleCatalogChanged);
  documentRef.addEventListener("notebook:label-replaced", handleLabelReplaced);
  renderSelected();
  renderSuggestions();
  return {
    getValue: () => [...selected],
    setValue: (value) => {
      selected = normaliseLabels(value);
      renderSelected();
      renderSuggestions();
    },
    setBusy,
    setOnChange: (handler) => {
      onChange = handler;
    },
    configure: ({ value, onChange: nextOnChange } = {}) => {
      if (value !== void 0) selected = normaliseLabels(value);
      if (nextOnChange !== void 0) onChange = nextOnChange;
      renderSelected();
      renderSuggestions();
    },
    open,
    close: closePicker,
    refresh: () => refreshNotebookLabelCatalog(documentRef),
    destroy: () => {
      if (destroyed) return;
      destroyed = true;
      toggle?.removeEventListener("click", handleToggleClick);
      close?.removeEventListener("click", dismiss);
      input?.removeEventListener("input", handleInput);
      input?.removeEventListener("keydown", handleInputKeydown);
      suggestions?.removeEventListener("click", handleSuggestionClick);
      selectedRoot?.removeEventListener("click", handleSelectedClick);
      create?.removeEventListener("click", handleCreateClick);
      documentRef.removeEventListener("click", handleDocumentClick);
      documentRef.removeEventListener("keydown", handleDocumentKeydown, true);
      documentRef.removeEventListener("notebook:labels-changed", handleCatalogChanged);
      documentRef.removeEventListener("notebook:label-replaced", handleLabelReplaced);
      if (floatingHost) floatingHost.hidden = true;
    }
  };
}
function escapeHtml(value) {
  return String(value).replace(/[&<>'"]/g, (character) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "'": "&#39;", '"': "&quot;" })[character]);
}
var state;
var init_notebook_label_picker = __esm({
  "wwwroot/js/notebook/notebook-label-picker.js"() {
    init_notebook_api();
    state = {
      labels: [],
      initialised: false
    };
  }
});

// wwwroot/js/notebook/notebook-confirm-dialog.js
function initNotebookConfirmDialog(root = document.querySelector("[data-notebook-confirm]")) {
  if (!root) return null;
  if (state2.root === root) return createController();
  disposeNotebookConfirmDialog();
  state2.root = root;
  root.querySelectorAll("[data-confirm-cancel]").forEach((button) => {
    button.addEventListener("click", (event) => {
      if (event.currentTarget.classList.contains("notebook-confirm__backdrop") && state2.active?.options.allowBackdropClose === false) return;
      resolveActive(false);
    });
  });
  root.querySelector("[data-confirm-accept]")?.addEventListener("click", () => resolveActive(true));
  state2.keydownHandler = handleKeydown;
  document.addEventListener("keydown", state2.keydownHandler);
  return createController();
}
function confirmNotebookAction(options = {}) {
  if (typeof window !== "undefined" && window.PrismConfirm?.show) {
    const merged2 = { ...DEFAULTS, ...options };
    return window.PrismConfirm.show({
      title: merged2.title,
      message: merged2.message,
      detail: merged2.detail,
      confirmText: merged2.confirmText,
      cancelText: merged2.cancelText,
      tone: merged2.tone
    }).then(Boolean);
  }
  const root = state2.root ?? document.querySelector("[data-notebook-confirm]");
  if (!root) return Promise.resolve(false);
  if (!state2.root) initNotebookConfirmDialog(root);
  if (state2.active) resolveActive(false);
  const merged = { ...DEFAULTS, ...options };
  state2.previousFocus = document.activeElement;
  applyOptions(merged);
  root.hidden = false;
  document.body.classList.add("notebook-confirm-open");
  return new Promise((resolve) => {
    state2.active = { resolve, options: merged, settled: false };
    queueMicrotask(() => root.querySelector("[data-confirm-accept]")?.focus());
  });
}
function disposeNotebookConfirmDialog() {
  if (state2.active) resolveActive(false);
  if (state2.keydownHandler) document.removeEventListener("keydown", state2.keydownHandler);
  state2.root = null;
  state2.keydownHandler = null;
  state2.previousFocus = null;
}
function createController() {
  return {
    confirm: confirmNotebookAction,
    close: () => resolveActive(false),
    destroy: disposeNotebookConfirmDialog
  };
}
function applyOptions(options) {
  const root = state2.root;
  root.dataset.tone = ["danger", "warning", "primary"].includes(options.tone) ? options.tone : "primary";
  root.querySelector("[data-confirm-title]").textContent = options.title;
  root.querySelector("[data-confirm-message]").textContent = options.message;
  const detail = root.querySelector("[data-confirm-detail]");
  detail.textContent = options.detail || "";
  detail.hidden = !options.detail;
  root.querySelector("[data-confirm-accept]").textContent = options.confirmText;
  root.querySelectorAll("[data-confirm-cancel]").forEach((button) => {
    if (!button.classList.contains("notebook-confirm__backdrop") && !button.classList.contains("notebook-confirm__close")) button.textContent = options.cancelText;
  });
}
function resolveActive(value) {
  const active = state2.active;
  if (!active || active.settled) return;
  active.settled = true;
  state2.active = null;
  if (state2.root) state2.root.hidden = true;
  document.body.classList.remove("notebook-confirm-open");
  const previous = state2.previousFocus;
  state2.previousFocus = null;
  active.resolve(Boolean(value));
  queueMicrotask(() => previous?.isConnected && previous.focus?.());
}
function handleKeydown(event) {
  if (!state2.active || state2.root?.hidden) return;
  if (event.key === "Escape") {
    event.preventDefault();
    resolveActive(false);
    return;
  }
  if (event.key !== "Tab") return;
  const focusable = [...state2.root.querySelectorAll('button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])')].filter((element) => !element.hidden && element.offsetParent !== null);
  if (!focusable.length) return;
  const first = focusable[0];
  const last = focusable.at(-1);
  if (event.shiftKey && document.activeElement === first) {
    event.preventDefault();
    last.focus();
  } else if (!event.shiftKey && document.activeElement === last) {
    event.preventDefault();
    first.focus();
  }
}
var state2, DEFAULTS;
var init_notebook_confirm_dialog = __esm({
  "wwwroot/js/notebook/notebook-confirm-dialog.js"() {
    state2 = {
      root: null,
      active: null,
      previousFocus: null,
      keydownHandler: null
    };
    DEFAULTS = Object.freeze({
      title: "Confirm action",
      message: "",
      detail: "",
      confirmText: "Confirm",
      cancelText: "Cancel",
      tone: "primary",
      allowBackdropClose: true
    });
  }
});

// wwwroot/js/notebook/notebook-reminder-scheduler.js
function pad2(value) {
  return String(value).padStart(2, "0");
}
function parseDateParts(dateValue) {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(dateValue || "").trim());
  if (!match) return null;
  const year = Number(match[1]);
  const month = Number(match[2]);
  const day = Number(match[3]);
  const probe = new Date(Date.UTC(year, month - 1, day));
  if (probe.getUTCFullYear() !== year || probe.getUTCMonth() !== month - 1 || probe.getUTCDate() !== day) return null;
  return { year, month, day };
}
function parseTimeParts(timeValue) {
  const match = /^(\d{2}):(\d{2})$/.exec(String(timeValue || "").trim());
  if (!match) return null;
  const hour = Number(match[1]);
  const minute = Number(match[2]);
  if (hour > 23 || minute > 59) return null;
  return { hour, minute };
}
function istCalendarDate(date = /* @__PURE__ */ new Date()) {
  return new Date(date.getTime() + IST_OFFSET_MINUTES * MINUTE_MS);
}
function toDateValue(date) {
  return `${date.getUTCFullYear()}-${pad2(date.getUTCMonth() + 1)}-${pad2(date.getUTCDate())}`;
}
function toTimeValue(date) {
  return `${pad2(date.getUTCHours())}:${pad2(date.getUTCMinutes())}`;
}
function addIstDays(parts, days) {
  const date = new Date(Date.UTC(parts.year, parts.month - 1, parts.day) + days * DAY_MS);
  return { year: date.getUTCFullYear(), month: date.getUTCMonth() + 1, day: date.getUTCDate() };
}
function partsToDateValue(parts) {
  return `${parts.year}-${pad2(parts.month)}-${pad2(parts.day)}`;
}
function nextRoundedIstDate(now = /* @__PURE__ */ new Date(), intervalMinutes = 30) {
  const current = istCalendarDate(now);
  const minuteOfDay = current.getUTCHours() * 60 + current.getUTCMinutes();
  const roundedMinutes = (Math.floor(minuteOfDay / intervalMinutes) + 1) * intervalMinutes;
  const dayOffset = Math.floor(roundedMinutes / (24 * 60));
  const minuteWithinDay = roundedMinutes % (24 * 60);
  const dateOnly = addIstDays({
    year: current.getUTCFullYear(),
    month: current.getUTCMonth() + 1,
    day: current.getUTCDate()
  }, dayOffset);
  return {
    date: partsToDateValue(dateOnly),
    time: `${pad2(Math.floor(minuteWithinDay / 60))}:${pad2(minuteWithinDay % 60)}`
  };
}
function toIstIsoFromParts(dateValue, timeValue) {
  const date = parseDateParts(dateValue);
  const time = parseTimeParts(timeValue);
  if (!date || !time) return null;
  return `${partsToDateValue(date)}T${pad2(time.hour)}:${pad2(time.minute)}:00+05:30`;
}
function istScheduleInstant(dateValue, timeValue) {
  const date = parseDateParts(dateValue);
  const time = parseTimeParts(timeValue);
  if (!date || !time) return null;
  return new Date(Date.UTC(date.year, date.month - 1, date.day, time.hour, time.minute) - IST_OFFSET_MINUTES * MINUTE_MS);
}
function isFutureIstSchedule(dateValue, timeValue, now = /* @__PURE__ */ new Date(), minimumLeadMinutes = 1) {
  const instant = istScheduleInstant(dateValue, timeValue);
  return Boolean(instant && instant.getTime() > now.getTime() + minimumLeadMinutes * MINUTE_MS);
}
function getIstTodayValue(now = /* @__PURE__ */ new Date()) {
  return toDateValue(istCalendarDate(now));
}
function toIstPartsFromIso(value) {
  if (!value) return { date: "", time: "" };
  const instant = value instanceof Date ? value : new Date(value);
  if (Number.isNaN(instant.getTime())) return { date: "", time: "" };
  const local = istCalendarDate(instant);
  return { date: toDateValue(local), time: toTimeValue(local) };
}
function getReminderPreset(preset, now = /* @__PURE__ */ new Date()) {
  const currentIst = istCalendarDate(now);
  const today = {
    year: currentIst.getUTCFullYear(),
    month: currentIst.getUTCMonth() + 1,
    day: currentIst.getUTCDate()
  };
  if (preset === "later-today") {
    const rounded = nextRoundedIstDate(now, 30);
    const sameDay = rounded.date === partsToDateValue(today);
    const hour = Number(rounded.time.slice(0, 2));
    return sameDay && hour < 20 ? rounded : null;
  }
  if (preset === "tomorrow-morning") {
    return { date: partsToDateValue(addIstDays(today, 1)), time: "09:00" };
  }
  if (preset === "next-monday") {
    const weekday = currentIst.getUTCDay();
    const daysUntilMonday = weekday === 1 ? 7 : (8 - weekday) % 7;
    return { date: partsToDateValue(addIstDays(today, daysUntilMonday || 7)), time: "09:00" };
  }
  return null;
}
function formatReminderPresetLabel(preset, now = /* @__PURE__ */ new Date()) {
  const value = getReminderPreset(preset, now);
  if (preset === "later-today") return value ? `Later today · ${value.time}` : "Later today";
  if (!value) return "";
  if (preset === "tomorrow-morning") return `Tomorrow · ${value.time}`;
  const instant = istScheduleInstant(value.date, value.time);
  const day = new Intl.DateTimeFormat("en-GB", { weekday: "short", day: "numeric", month: "short", timeZone: "Asia/Kolkata" }).format(instant).replace(",", "");
  return `${day} · ${value.time}`;
}
function getDefaultReminderSchedule(now = /* @__PURE__ */ new Date()) {
  return getReminderPreset("later-today", now) || getReminderPreset("tomorrow-morning", now);
}
function formatReminderSummary(dateValue, timeValue, now = /* @__PURE__ */ new Date()) {
  const instant = istScheduleInstant(dateValue, timeValue);
  if (!instant) return "";
  const targetIst = istCalendarDate(instant);
  const nowIst = istCalendarDate(now);
  const targetDay = Date.UTC(targetIst.getUTCFullYear(), targetIst.getUTCMonth(), targetIst.getUTCDate());
  const today = Date.UTC(nowIst.getUTCFullYear(), nowIst.getUTCMonth(), nowIst.getUTCDate());
  const dayDifference = Math.round((targetDay - today) / DAY_MS);
  const prefix = dayDifference === 0 ? "Today" : dayDifference === 1 ? "Tomorrow" : new Intl.DateTimeFormat("en-IN", {
    weekday: "short",
    day: "numeric",
    month: "long",
    year: targetIst.getUTCFullYear() !== nowIst.getUTCFullYear() ? "numeric" : void 0,
    timeZone: "Asia/Kolkata"
  }).format(instant);
  const time = new Intl.DateTimeFormat("en-IN", {
    hour: "2-digit",
    minute: "2-digit",
    hour12: false,
    timeZone: "Asia/Kolkata"
  }).format(instant);
  return `${prefix} at ${time} IST`;
}
function createReminderScheduler(root, options = {}) {
  if (!root) throw new Error("Reminder scheduler root is required.");
  const nowProvider = options.nowProvider || (() => /* @__PURE__ */ new Date());
  const dateInput = root.querySelector("[data-reminder-date]");
  const timeInput = root.querySelector("[data-reminder-time]");
  const summary = root.querySelector("[data-reminder-summary]");
  const error = root.querySelector("[data-reminder-error]");
  const presetButtons = [...root.querySelectorAll("[data-reminder-preset]")];
  if (!dateInput || !timeInput || !summary || !error) throw new Error("Reminder scheduler markup is incomplete.");
  let touched = false;
  function setError(message = "") {
    error.textContent = message;
    error.hidden = !message;
    dateInput.setAttribute("aria-invalid", message ? "true" : "false");
    timeInput.setAttribute("aria-invalid", message ? "true" : "false");
  }
  function updatePresentation({ validate = false } = {}) {
    const now = nowProvider();
    dateInput.min = getIstTodayValue(now);
    const laterToday = getReminderPreset("later-today", now);
    presetButtons.forEach((button) => {
      const label = formatReminderPresetLabel(button.dataset.reminderPreset, now);
      if (label) button.textContent = label;
    });
    const laterButton = presetButtons.find((button) => button.dataset.reminderPreset === "later-today");
    if (laterButton) {
      laterButton.disabled = !laterToday;
      laterButton.title = laterToday ? "" : "No suitable time remains today.";
    }
    summary.textContent = formatReminderSummary(dateInput.value, timeInput.value, now);
    summary.hidden = !summary.textContent;
    if (validate && (dateInput.value || timeInput.value)) validateSchedule();
    else setError("");
  }
  function setValue(value = {}, { markTouched = false, validate = false } = {}) {
    dateInput.value = value.date || "";
    timeInput.value = value.time || "";
    touched = Boolean(markTouched);
    updatePresentation({ validate });
  }
  function setDefault() {
    setValue(getDefaultReminderSchedule(nowProvider()), { markTouched: false });
  }
  function clear() {
    setValue({}, { markTouched: false });
  }
  function getValue() {
    return {
      date: dateInput.value,
      time: timeInput.value,
      iso: toIstIsoFromParts(dateInput.value, timeInput.value),
      touched
    };
  }
  function validateSchedule({ focus = false } = {}) {
    let message = "";
    if (!dateInput.value) message = "Select a reminder date.";
    else if (!timeInput.value) message = "Select a reminder time.";
    else if (!isFutureIstSchedule(dateInput.value, timeInput.value, nowProvider())) message = "Choose a future date and time.";
    setError(message);
    if (message && focus) (!dateInput.value ? dateInput : timeInput).focus();
    return { valid: !message, message };
  }
  presetButtons.forEach((button) => button.addEventListener("click", () => {
    const value = getReminderPreset(button.dataset.reminderPreset, nowProvider());
    if (!value) return;
    setValue(value, { markTouched: true, validate: true });
    options.onChange?.(getValue());
  }));
  [dateInput, timeInput].forEach((input) => {
    input.addEventListener("input", () => {
      touched = true;
      updatePresentation();
      options.onChange?.(getValue());
    });
    input.addEventListener("change", () => {
      touched = true;
      updatePresentation({ validate: true });
      options.onChange?.(getValue());
    });
    input.addEventListener("blur", () => {
      if (dateInput.value || timeInput.value) validateSchedule();
    });
  });
  updatePresentation();
  return {
    clear,
    focus: () => dateInput.focus(),
    getValue,
    setDefault,
    setValue,
    validate: validateSchedule,
    updatePresentation
  };
}
var IST_OFFSET_MINUTES, MINUTE_MS, DAY_MS;
var init_notebook_reminder_scheduler = __esm({
  "wwwroot/js/notebook/notebook-reminder-scheduler.js"() {
    IST_OFFSET_MINUTES = 330;
    MINUTE_MS = 6e4;
    DAY_MS = 24 * 60 * MINUTE_MS;
  }
});

// wwwroot/js/notebook/notebook-editor.js
function requireEditorElement(root, selector) {
  const element = root?.querySelector?.(selector);
  if (!element) {
    const error = new Error(`Notebook editor template is missing required element: ${selector}`);
    error.code = "notebook_editor_template_invalid";
    throw error;
  }
  return element;
}
function cloneNotebookEditorTemplate(documentRef = document) {
  const template = documentRef?.querySelector?.(EditorSelectors.template);
  if (!template || template.tagName !== "TEMPLATE") {
    const error = new Error(`Notebook editor template was not found: ${EditorSelectors.template}`);
    error.code = "notebook_editor_template_missing";
    throw error;
  }
  const editor = template.content?.firstElementChild?.cloneNode(true);
  if (!editor?.matches?.(EditorSelectors.editor)) {
    const error = new Error(`Notebook editor template must contain a single ${EditorSelectors.editor} root element.`);
    error.code = "notebook_editor_template_invalid";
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
function shouldTreatDraftAsConflict(draft, currentItem) {
  return Boolean(draft?.sourceVersion && currentItem?.version && draft.sourceVersion !== currentItem.version);
}
function fitDraftToType(draft, type) {
  if (!draft?.type || !type || draft.type === "Checklist" === (type === "Checklist")) return draft;
  const rows = Array.isArray(draft.checklistRows) ? draft.checklistRows : [];
  if (type === "Checklist") {
    const lines = String(draft.body ?? "").split(/\r?\n/).filter((text) => text.trim()).flatMap((text) => splitToLength(text.trim()));
    return { ...draft, type, body: "", checklistRows: [...rows, ...lines.map((text) => ({ text, isDone: false }))] };
  }
  const hasText = (text) => String(text ?? "").trim();
  const parts = [draft.body, rows.map((row) => row?.text).filter(hasText).join("\n")].filter(hasText);
  return { ...draft, type, body: parts.join("\n\n"), checklistRows: [] };
}
function draftMatchesItem(draft, currentItem) {
  const title = (value) => {
    const text = String(value ?? "").trim();
    return text === "Untitled" ? "" : text;
  };
  const body = (value) => String(value ?? "").replace(/\r\n/g, "\n").trim();
  const rows = (value) => JSON.stringify((Array.isArray(value) ? value : []).map((row) => [String(row?.text ?? "").trim(), Boolean(row?.isDone)]).filter(([text]) => text.length > 0));
  return title(draft?.title) === title(currentItem?.title) && body(draft?.body) === body(currentItem?.body) && rows(draft?.checklistRows) === rows(currentItem?.checklistRows);
}
function canSaveWhileLeaving(payload) {
  return new TextEncoder().encode(JSON.stringify(payload ?? {})).length <= LEAVE_SAVE_MAX_BYTES;
}
function shouldIgnoreSaveResult(saveResult, currentConflictGeneration) {
  return Number.isInteger(saveResult?.conflictGenerationAtDispatch) && saveResult.conflictGenerationAtDispatch !== currentConflictGeneration;
}
function serialiseNotebookContent({ title = "", body = "", type = "Note", checklistRows = [] } = {}) {
  const sections = [String(title).trim(), String(body).trim()].filter(Boolean);
  if (type === "Checklist") {
    const rows = (Array.isArray(checklistRows) ? checklistRows : []).filter((row) => String(row?.text ?? "").trim().length > 0).map((row) => `${row?.isDone ? "☑" : "☐"} ${String(row.text).trim()}`);
    if (rows.length) sections.push(rows.join("\n"));
  }
  return sections.join("\n\n");
}
function resizeNotebookBodyEditor(textarea, itemType = "Note") {
  const isChecklist = String(itemType || "").toLowerCase() === "checklist";
  return resizeTextareaToContent(textarea, {
    minimumHeight: isChecklist ? 46 : 64,
    maximumHeight: NOTEBOOK_BODY_UNBOUNDED_HEIGHT
  });
}
function formatNotebookEditedAt(value, now = /* @__PURE__ */ new Date()) {
  const date = value ? new Date(value) : null;
  if (!date || Number.isNaN(date.getTime())) return "";
  const zone = "Asia/Kolkata";
  const dayKey = (d) => d.toLocaleDateString("en-CA", { timeZone: zone });
  const yearOf = (d) => d.toLocaleDateString("en-GB", { timeZone: zone, year: "numeric" });
  if (dayKey(date) === dayKey(now)) {
    return `Edited ${date.toLocaleTimeString("en-GB", { timeZone: zone, hour: "2-digit", minute: "2-digit", hour12: false })}`;
  }
  const options = { timeZone: zone, day: "numeric", month: "short" };
  if (yearOf(date) !== yearOf(now)) options.year = "numeric";
  return `Edited ${date.toLocaleDateString("en-GB", options)}`;
}
function initNotebookEditor(board, view, options = {}) {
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
  let noteSession = 0;
  let settingQueue = Promise.resolve();
  let settingInProgress = null;
  let settingsUnsent = 0;
  let settingsRunning = 0;
  let unansweredTexts = [];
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
  const shell = options.shell || document.querySelector(".notebook-shell");
  const dirtyState = { title: false, body: false, checklist: false };
  const editRevision = { title: 0, body: 0, checklist: 0 };
  const buildNoteUrl = (id) => {
    const url = new URL(location.href);
    id ? url.searchParams.set("note", id) : url.searchParams.delete("note");
    return url;
  };
  const focusableSelector = 'a[href],button:not([disabled]),textarea:not([disabled]),input:not([disabled]),select:not([disabled]),[tabindex]:not([tabindex="-1"])';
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
    return String(target?.accessLevel || "None").toLowerCase();
  }
  function hasCapability(target, property, minimumAccess) {
    if (typeof target?.[property] === "boolean") return target[property];
    const rank = { none: 0, viewer: 1, editor: 2, owner: 3 };
    return (rank[accessLevel(target)] || 0) >= minimumAccess;
  }
  const canEditContent = (target = item) => hasCapability(target, "canEditContent", 2);
  const canManageMetadata = (target = item) => hasCapability(target, "canManageMetadata", 3);
  function refreshEditorLayout() {
    if (!modal) return;
    resizeNotebookBodyEditor(modal.querySelector("[data-modal-body]"), item?.type || "Note");
    if (item?.type === "Checklist") checklist?.refreshLayout?.();
  }
  function applyAccessMode(target = item) {
    if (!modal || !target) return;
    const editable = canEditContent(target);
    const metadata = canManageMetadata(target);
    const title = modal.querySelector("[data-modal-title]");
    const body = modal.querySelector("[data-modal-body]");
    const toolbar = modal.querySelector("[data-notebook-editor-toolbar]");
    const labelHost = modal.querySelector("[data-notebook-label-picker]");
    const reminderRoot = modal.querySelector("[data-notebook-edit-reminder]");
    const banner = modal.querySelector("[data-notebook-access-banner]");
    const bannerText = modal.querySelector("[data-notebook-access-text]");
    const bannerIcon = modal.querySelector("[data-notebook-access-icon]");
    if (title) title.readOnly = !editable;
    if (body) body.readOnly = !editable;
    checklist?.setReadOnly?.(!editable);
    if (toolbar) toolbar.hidden = !metadata;
    if (labelHost) labelHost.hidden = !metadata;
    if (reminderRoot) reminderRoot.hidden = !metadata;
    modal.classList.toggle("is-read-only", !editable);
    const level = accessLevel(target);
    if (banner) banner.hidden = level === "owner";
    if (bannerText && level !== "owner") {
      const owner = target.ownerDisplayName || "the note owner";
      bannerText.textContent = level === "viewer" ? `View only · Shared by ${owner}` : level === "editor" ? `Can edit · Shared by ${owner}` : "You no longer have access to this note.";
    }
    if (bannerIcon) bannerIcon.className = `bi ${level === "editor" ? "bi-pencil-square" : level === "none" ? "bi-shield-x" : "bi-eye"}`;
  }
  function setSaveStatus(text, state3 = SaveState.Idle) {
    const el = modal?.querySelector("[data-notebook-save-state]");
    if (el) {
      el.textContent = text || "";
      el.dataset.state = state3;
    }
    const retry = modal?.querySelector("[data-notebook-retry]");
    const reloadApplication2 = modal?.querySelector("[data-notebook-reload-application]");
    const discard = modal?.querySelector("[data-modal-discard]");
    const signIn = modal?.querySelector("[data-notebook-sign-in]");
    const copy = modal?.querySelector("[data-notebook-copy-unsaved]");
    if (retry) retry.hidden = !["network", "server", "error"].includes(state3);
    if (reloadApplication2) reloadApplication2.hidden = state3 !== "client-version";
    if (discard) discard.hidden = !["network", "server", "error", "client-version", "session-expired", "forbidden"].includes(state3);
    if (signIn) signIn.hidden = state3 !== "session-expired";
    if (copy) copy.hidden = !["session-expired", "forbidden", "network", "server", "error"].includes(state3);
  }
  function setEditorLabels(values) {
    labelPicker?.setValue(values);
    const root = modal?.querySelector("[data-notebook-editor-labels]");
    if (!root) return;
    const names = (Array.isArray(values) ? values : []).map((label) => label?.name ?? label).filter(Boolean);
    const editable = canManageMetadata();
    root.replaceChildren(...names.map((name) => {
      const chip = document.createElement(editable ? "button" : "span");
      chip.className = "notebook-tag-chip";
      chip.textContent = name;
      if (editable) {
        chip.type = "button";
        chip.title = "Edit labels";
        chip.dataset.editorLabelChip = "";
      }
      return chip;
    }));
    root.hidden = names.length === 0;
  }
  function showLastEdited(target = item) {
    setSaveStatus(formatNotebookEditedAt(target?.updatedAtUtc), SaveState.Idle);
  }
  function renderConflictState() {
    const panel = modal?.querySelector("[data-notebook-conflict]");
    const message = modal?.querySelector("[data-notebook-conflict-message]");
    const pin = modal?.querySelector("[data-modal-pin]");
    const useLocal = modal?.querySelector("[data-notebook-use-local]");
    const reloadLatestButton = modal?.querySelector("[data-notebook-reload-latest]");
    const copyLocal = modal?.querySelector("[data-notebook-copy-local]");
    const reminderToggle = modal?.querySelector("[data-notebook-edit-reminder-toggle]");
    const reminderSave = modal?.querySelector("[data-notebook-edit-reminder-save]");
    const reminderRemove = modal?.querySelector("[data-notebook-edit-reminder-remove]");
    if (!panel) return;
    panel.hidden = !conflictState.active;
    if (message) {
      message.textContent = conflictState.resolving ? "Saving your changes…" : conflictState.error || conflictState.message || "This note changed elsewhere.";
    }
    if (pin) pin.disabled = conflictState.active;
    if (reminderToggle) reminderToggle.disabled = conflictState.active;
    if (reminderSave) reminderSave.disabled = conflictState.active || conflictState.resolving;
    if (reminderRemove) reminderRemove.disabled = conflictState.active || conflictState.resolving;
    const onlySetting = !hasDirtyChanges() && hasPendingSettings();
    if (useLocal) {
      useLocal.disabled = conflictState.resolving;
      useLocal.textContent = onlySetting ? "Apply setting" : "Use my changes";
    }
    if (copyLocal) copyLocal.hidden = onlySetting;
    if (reloadLatestButton) reloadLatestButton.disabled = conflictState.resolving;
    if (copyLocal) copyLocal.disabled = conflictState.resolving;
    if (conflictState.active) setSaveStatus("", SaveState.Idle);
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
  function activateConflict({ type, pendingServerItem = null, localDraft = null, pendingColour = void 0, pendingLabels = void 0, pendingReminder = void 0, pendingPinned = void 0, message }) {
    conflictGeneration += 1;
    conflictState.active = true;
    conflictState.type = type;
    if (pendingServerItem) conflictState.pendingServerItem = pendingServerItem;
    conflictState.localDraft = localDraft ?? conflictState.localDraft;
    if (pendingColour !== void 0) conflictState.pendingColour = pendingColour;
    if (pendingLabels !== void 0) conflictState.pendingLabels = pendingLabels;
    if (pendingReminder !== void 0) conflictState.pendingReminder = pendingReminder;
    if (pendingPinned !== void 0) conflictState.pendingPinned = pendingPinned;
    conflictState.message = message || "This note changed elsewhere.";
    conflictState.resolving = false;
    conflictState.error = null;
    autosave?.cancel?.({ abortActive: true });
    preserveUnsavedDraft();
    renderConflictState();
  }
  function buildCurrentPayload() {
    return buildUpdatePayload({
      title: modal.querySelector("[data-modal-title]").value,
      body: modal.querySelector("[data-modal-body]").value,
      type: item.type,
      checklistRows: item.type === "Checklist" ? checklist.getRows() : []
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
        if (still() && !isConflictBlocked()) setSaveStatus("Saving…", SaveState.Saving);
      },
      onPersisted: (result) => still() ? applyPersistedResponse(result) : void 0,
      onSaveError: (error) => still() ? handleEditorError(error) : { retryable: false },
      onReconcileError: () => still() ? handleReconcileError() : void 0
    });
  }
  function renderPin() {
    const pin = modal.querySelector("[data-modal-pin]");
    pin?.classList.toggle("is-active", Boolean(item?.isPinned));
    if (pin) {
      const isOwner = canManageMetadata();
      pin.hidden = !isOwner;
      pin.setAttribute("aria-label", item?.isPinned ? "Unpin note" : "Pin note");
      pin.disabled = conflictState.active || !isOwner;
    }
  }
  function setReminderStatus(message = "", isError = false) {
    const status = modal?.querySelector("[data-notebook-edit-reminder-status]");
    if (!status) return;
    status.textContent = message;
    status.classList.toggle("is-error", Boolean(isError));
  }
  function setReminderPanelExpanded(expanded) {
    const toggle = modal?.querySelector("[data-notebook-edit-reminder-toggle]");
    const panel = modal?.querySelector("[data-notebook-edit-reminder-panel]");
    if (!toggle || !panel) return;
    const open2 = Boolean(expanded);
    panel.hidden = !open2;
    toggle.setAttribute("aria-expanded", String(open2));
    toggle.classList.toggle("is-expanded", open2);
    if (open2 && !item?.reminderAtUtc && !reminderScheduler?.getValue?.().date) {
      reminderScheduler?.setDefault?.();
    }
  }
  function renderReminderEditor(target = item) {
    const root = modal?.querySelector("[data-notebook-edit-reminder]");
    if (!root || !target) return;
    const canManage = canManageMetadata(target);
    root.hidden = !canManage;
    if (!canManage) return;
    const value = root.querySelector("[data-notebook-edit-reminder-value]");
    const priority = root.querySelector("[data-notebook-edit-reminder-priority]");
    const remove = root.querySelector("[data-notebook-edit-reminder-remove]");
    const parts = toIstPartsFromIso(target.reminderAtUtc);
    reminderScheduler?.setValue?.(parts, { markTouched: false, validate: false });
    if (priority) priority.value = target.priority || "Normal";
    if (value) value.textContent = target.reminderDisplay || (target.reminderAtUtc ? "Reminder set" : "None");
    if (remove) remove.hidden = !target.reminderAtUtc;
    setReminderStatus("");
  }
  async function saveReminder() {
    if (!item || !canManageMetadata() || isConflictBlocked()) return;
    const save = modal.querySelector("[data-notebook-edit-reminder-save]");
    const remove = modal.querySelector("[data-notebook-edit-reminder-remove]");
    const priority = modal.querySelector("[data-notebook-edit-reminder-priority]")?.value || "Normal";
    const schedule = reminderScheduler?.getValue?.() || {};
    const validation = reminderScheduler?.validate?.({ focus: true }) || { valid: false, message: "Choose a reminder date and time." };
    if (!validation.valid || !schedule.iso) {
      setReminderStatus(validation.valid ? "Choose a future reminder date and time." : "", true);
      return;
    }
    save.disabled = true;
    if (remove) remove.disabled = true;
    setReminderStatus("Saving…");
    try {
      await applySetting({
        send: () => NotebookApi.setReminder(item.id, schedule.iso, priority, item.version),
        show: () => {
          renderReminderEditor(item);
          setReminderPanelExpanded(false);
        },
        undo: (error) => setReminderStatus(error?.message || "Unable to save the reminder.", true),
        pending: { pendingReminder: { reminderAtUtc: schedule.iso, priority } },
        name: "reminder"
      });
    } finally {
      save.disabled = false;
      if (remove) remove.disabled = false;
    }
  }
  async function removeReminder() {
    if (!item || !item.reminderAtUtc || !canManageMetadata() || isConflictBlocked()) return;
    const save = modal.querySelector("[data-notebook-edit-reminder-save]");
    const remove = modal.querySelector("[data-notebook-edit-reminder-remove]");
    remove.disabled = true;
    if (save) save.disabled = true;
    setReminderStatus("Removing…");
    const priority = item.priority || "Normal";
    try {
      await applySetting({
        send: () => NotebookApi.setReminder(item.id, null, priority, item.version),
        show: () => {
          renderReminderEditor(item);
          setReminderPanelExpanded(false);
        },
        undo: (error) => setReminderStatus(error?.message || "Unable to remove the reminder.", true),
        pending: { pendingReminder: { reminderAtUtc: null, priority } },
        name: "reminder"
      });
    } finally {
      remove.disabled = false;
      if (save) save.disabled = false;
    }
  }
  function applyAuthoritativeItem(updated) {
    item = updated;
    colourPicker?.setValue(updated.colorKey || "");
    setEditorLabels((updated.labels || []).map((label) => label?.name ?? label));
    const isOwner = canManageMetadata(updated);
    const labelHost = modal.querySelector("[data-notebook-label-picker]");
    if (labelHost) labelHost.hidden = !isOwner;
    modal.dataset.itemType = String(updated.type || "Note").toLowerCase();
    const shareButton = modal.querySelector('[data-action="share-note-editor"]');
    if (shareButton) {
      const label = isOwner ? "Manage collaborators" : "View collaborators";
      shareButton.setAttribute("aria-label", label);
      shareButton.title = label;
      const icon = shareButton.querySelector("i");
      if (icon) icon.className = `bi ${isOwner ? "bi-person-plus" : "bi-people"}`;
    }
    applyNotebookSurfaceColour(modal.querySelector(".notebook-modal__dialog"), updated.colorKey || "");
    modal.querySelector("[data-modal-title]").value = updated.title === "Untitled" ? "" : updated.title || "";
    modal.querySelector("[data-modal-body]").value = updated.body || "";
    refreshEditorLayout();
    modal.querySelector("[data-modal-checklist]").hidden = updated.type !== "Checklist";
    if (updated.type === "Checklist") checklist.reconcileRows(updated.checklistRows || []);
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
        markChanged("checklist");
        scheduleAutosave();
      }
    });
    reminderScheduler = createReminderScheduler(
      requireEditorElement(modal, "[data-notebook-edit-reminder-scheduler]")
    );
    colourPicker = initNotebookColourPicker(
      requireEditorElement(modal, "[data-notebook-colour-picker]"),
      {
        value: "",
        onSelect: changeColour
      }
    );
    labelPicker = initNotebookLabelPicker(
      requireEditorElement(modal, "[data-notebook-label-picker]"),
      {
        value: [],
        onChange: changeLabels
      }
    );
    modal.addEventListener("click", (event) => {
      if (event.detail > 1 && event.target.closest(".notebook-modal__backdrop")) return;
      if (event.target.closest("[data-close]")) requestClose();
      if (event.target.closest("[data-editor-label-chip]")) {
        event.stopPropagation();
        modal.querySelector("[data-notebook-editor-toolbar] [data-label-picker-toggle]")?.click();
      }
    });
    modal.addEventListener("keydown", trapFocus);
    titleInput.addEventListener("input", () => {
      markChanged("title");
      scheduleAutosave();
    });
    bodyInput.addEventListener("input", () => {
      resizeNotebookBodyEditor(bodyInput, item?.type || "Note");
      markChanged("body");
      scheduleAutosave();
    });
    pinButton.addEventListener("click", pinItem);
    modal.querySelector("[data-notebook-edit-reminder-toggle]")?.addEventListener("click", () => {
      const expanded = modal.querySelector("[data-notebook-edit-reminder-toggle]")?.getAttribute("aria-expanded") === "true";
      setReminderPanelExpanded(!expanded);
    });
    modal.querySelector("[data-notebook-edit-reminder-save]")?.addEventListener("click", saveReminder);
    modal.querySelector("[data-notebook-edit-reminder-remove]")?.addEventListener("click", removeReminder);
    modal.querySelector("[data-notebook-retry]")?.addEventListener("click", retrySave);
    modal.querySelector("[data-notebook-reload-application]")?.addEventListener("click", reloadApplication);
    modal.querySelector("[data-notebook-sign-in]")?.addEventListener("click", signInAgain);
    modal.querySelector("[data-notebook-copy-unsaved]")?.addEventListener("click", copyUnsavedContent);
    modal.querySelector("[data-modal-discard]")?.addEventListener("click", discardChangesAndClose);
    requireEditorElement(modal, EditorSelectors.useLocal).addEventListener("click", useMyChanges);
    requireEditorElement(modal, EditorSelectors.reloadLatest).addEventListener("click", reloadLatest);
    requireEditorElement(modal, EditorSelectors.copyLocal).addEventListener("click", copyLocalChanges);
    window.addEventListener("pagehide", saveBeforeLeaving);
    document.addEventListener("visibilitychange", () => {
      if (document.visibilityState === "hidden") saveBeforeLeaving();
    });
    window.addEventListener("beforeunload", warnBeforeLeaving);
  }
  function hasUnsavedWork() {
    return Boolean(item && modal && !modal.hidden && hasDirtyChanges());
  }
  function saveBeforeLeaving() {
    if (!hasUnsavedWork()) return;
    preserveUnsavedDraft();
    if (!isConflictBlocked()) autosave?.flush?.().catch(() => {
    });
  }
  function warnBeforeLeaving(event) {
    if (isLeavingByChoice || !hasUnsavedWork()) return;
    if (!currentSaveError && !isConflictBlocked() && !settingsRunning && !autosave?.hasQueuedChanges?.() && canSaveWhileLeaving(buildCurrentPayload())) return;
    event.preventDefault();
    event.returnValue = "";
  }
  function reloadApplication() {
    if (hasUnsavedWork()) preserveUnsavedDraft();
    isLeavingByChoice = true;
    window.location.reload();
  }
  function saveSetting({ send, canRepeat = () => true }, still) {
    settingsUnsent += 1;
    settingsRunning += 1;
    const work = settingQueue.then(async () => {
      let request2;
      try {
        await autosave?.flush();
        if (!still()) throw cancelledRequest();
        if (isConflictBlocked()) throw new NotebookApiError("This note changed elsewhere.", { status: 409, code: "notebook_concurrency_conflict" });
        request2 = sendSetting(send, canRepeat, still).then((response) => {
          const updated = requireMutationItem(response);
          if (still()) {
            item = updated;
            draftSourceVersion = updated.version;
          }
          return response;
        });
        settingInProgress = request2.catch(() => {
        });
      } finally {
        if (still()) settingsUnsent -= 1;
      }
      return request2;
    }).finally(() => {
      if (still()) settingsRunning -= 1;
    });
    settingQueue = work.catch(() => {
    });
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
  function answerInTime(request2) {
    let timer;
    const late = new Promise((_, reject) => {
      timer = window.setTimeout(() => reject(new NotebookApiError("The notebook service did not answer in time.", { status: 0, code: "notebook_network_error" })), SETTING_TIMEOUT_MS);
    });
    return Promise.race([request2, late]).finally(() => window.clearTimeout(timer));
  }
  function cancelledRequest() {
    return new NotebookApiError("The notebook request was cancelled.", { status: 0, code: "notebook_request_aborted" });
  }
  async function adoptVersionWithKnownText(still) {
    let latest;
    try {
      latest = await NotebookApi.getItem(item.id);
    } catch {
      return false;
    }
    if (!still() || !latest?.version || latest.type !== item.type) return false;
    if (![item, ...unansweredTexts].some((text) => draftMatchesItem(text, latest))) return false;
    item = latest;
    if (item.type === "Checklist") checklist.forgetMissingRows(item.checklistRows);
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
        options.showGlobalError?.(`The ${name} of the note you closed could not be saved. ${error?.message || ""}`.trim());
      } else if (error?.status === 409) {
        activateConflict({
          type: ConflictType.VersionConflict,
          pendingServerItem: error?.currentItem ?? null,
          ...pending,
          message: `This note changed elsewhere. Resolve the conflict before changing the ${name}.`
        });
      } else {
        undo?.(error);
        if (error?.status !== 400) handleEditorError(error);
        else if (!blockedByValidation) setSaveStatus(error.message || `The ${name} could not be saved.`, SaveState.Error);
      }
      return;
    }
    if (still()) show();
    await reconcileMutation({
      response,
      board,
      view,
      getCardHtml: NotebookApi.getCardHtml,
      applyCounts: options.applyCounts,
      preservePosition,
      prepend,
      showGlobalError: options.showGlobalError,
      reconcileFailureMessage: `The ${name} was saved, but the board could not refresh. Reload the page.`
    });
    if (still()) showSettingSaved();
  }
  function showSettingSaved() {
    if (hasDirtyChanges() || isConflictBlocked()) return;
    currentSaveError = null;
    setSaveStatus("Saved", SaveState.Saved);
  }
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
      throw new NotebookApiError("This note is shared with you in view-only mode.", { status: 403, code: "notebook_view_only" });
    }
    const submittedRows = item.type === "Checklist" ? structuredCloneSafe(data.checklistRows || []) : [];
    const submittedRevision = { ...editRevision };
    const requestPayload = { ...data, version: item.version };
    const conflictGenerationAtDispatch = Number.isInteger(operation.conflictGenerationAtDispatch) ? operation.conflictGenerationAtDispatch : conflictGeneration;
    assertValidVersion(requestPayload.version);
    const requestOptions = operation.signal ? { signal: operation.signal } : {};
    if (canSaveWhileLeaving(requestPayload)) requestOptions.keepalive = true;
    const response = item.type === "Checklist" ? await NotebookApi.updateChecklist(item.id, requestPayload, requestOptions) : await NotebookApi.updateContent(item.id, requestPayload, requestOptions);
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
    if (item.type === "Checklist" && Array.isArray(item.checklistRows)) {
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
    else setSaveStatus("Saved", SaveState.Saved);
    await reconcileMutation({
      response,
      board,
      view,
      getCardHtml: NotebookApi.getCardHtml,
      applyCounts: options.applyCounts,
      preservePosition: true,
      showGlobalError: options.showGlobalError,
      renderFailureMessage: "The note was saved, but its card could not refresh. Reload the page.",
      reconcileFailureMessage: "The note was saved, but the board could not refresh. Reload the page."
    });
    if (resolvedConflict && hasDirtyChanges()) scheduleAutosave();
  }
  function handleReconcileError() {
    options.showGlobalError?.("The note was saved, but the board could not refresh. Reload the page.");
    setSaveStatus("Saved", SaveState.Saved);
  }
  function handleEditorError(error) {
    currentSaveError = classifyNotebookSaveError(error);
    if (error?.code === "notebook_request_aborted" && conflictState.active) {
      return { retryable: false };
    }
    if (currentSaveError.kind === "conflict") {
      const pendingServerItem = error?.currentItem ?? (error?.currentVersion ? { ...conflictState.pendingServerItem || item, version: error.currentVersion } : null);
      activateConflict({
        type: ConflictType.VersionConflict,
        pendingServerItem,
        message: conflictState.resolving ? "This note changed again before your changes could be saved." : "This note changed elsewhere."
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
    if (currentSaveError.kind === "forbidden") {
      preserveUnsavedDraft();
      autosave?.cancel?.({ abortActive: true });
      autosave?.stop?.();
      autosave = null;
      applyAccessMode({ ...item || {}, accessLevel: "Viewer", canEditContent: false, canManageMetadata: false });
      void refreshAccessAfterForbidden();
    }
    if (currentSaveError.kind === "validation") {
      renderValidationErrors(currentSaveError.validationErrors);
      const submittedPayload = buildCurrentPayload();
      blockedByValidation = true;
      lastValidationFingerprint = validationFingerprint(submittedPayload);
      autosave?.cancel?.();
    }
    if (isDevelopment2()) {
      const submittedPayload = buildCurrentPayload();
      console.error("Notebook update failed", {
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
      if (accessLevel(latest) === "viewer") {
        setSaveStatus("Your permission was changed to View only. Unsaved changes were not saved.", SaveState.Forbidden);
      } else if (canEditContent(latest)) {
        configureAutosave();
        setSaveStatus("Only the note owner can change that setting.", SaveState.Forbidden);
      }
    } catch (refreshError) {
      if (!still()) return;
      if (refreshError?.status === 404 || refreshError?.status === 403) {
        applyAccessMode({ ...item || {}, accessLevel: "None", canEditContent: false, canManageMetadata: false });
        setSaveStatus("Your access to this note was removed. Unsaved changes were not saved.", SaveState.Forbidden);
      }
    }
  }
  function isDevelopment2() {
    return document.documentElement.dataset.environment === "Development" || location.hostname === "localhost";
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
    document.body.classList.toggle("notebook-modal-open", inert);
  }
  function trapFocus(event) {
    if (event.key !== "Tab" || modal.hidden) return;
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
    if (!item?.id || !modal || !hasDirtyChanges()) return;
    const draft = {
      itemId: item.id,
      userId: currentUserId(),
      type: item.type,
      title: modal.querySelector("[data-modal-title]").value,
      body: modal.querySelector("[data-modal-body]").value,
      checklistRows: item.type === "Checklist" ? checklist.getRows() : [],
      sourceVersion: draftSourceVersion || item.version,
      savedAtUtc: (/* @__PURE__ */ new Date()).toISOString()
    };
    if (!serialiseNotebookContent(draft)) {
      clearStoredDraft(item.id);
      return;
    }
    try {
      sessionStorage.setItem(`notebook-draft:${item.id}`, JSON.stringify(draft));
    } catch {
    }
  }
  function currentUserId() {
    return shell?.dataset?.currentUserId || "";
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
    const prompt = stale ? "A newer saved version exists. Restore your local changes for review?" : "Restore your unsaved local draft for this note?";
    const confirmed = await confirmNotebookAction({
      title: stale ? "Review local changes?" : "Restore unsaved draft?",
      message: prompt,
      confirmText: stale ? "Review changes" : "Restore draft",
      tone: stale ? "warning" : "primary"
    });
    if (!confirmed) return;
    modal.querySelector("[data-modal-title]").value = storedDraft.title || "";
    modal.querySelector("[data-modal-body]").value = storedDraft.body || "";
    refreshEditorLayout();
    if (item.type === "Checklist") {
      checklist.setRows(storedDraft.checklistRows || []);
      checklist.forgetMissingRows(item.checklistRows);
    }
    draftSourceVersion = storedDraft.sourceVersion || item.version;
    markChanged("title");
    markChanged("body");
    if (item.type === "Checklist") markChanged("checklist");
    if (stale) {
      activateConflict({
        type: ConflictType.StaleDraft,
        pendingServerItem: item,
        localDraft: storedDraft,
        message: "A newer saved version exists."
      });
    } else {
      scheduleAutosave();
    }
  }
  function signInAgain() {
    preserveUnsavedDraft();
    isLeavingByChoice = true;
    const returnUrl = window.location.pathname + window.location.search + window.location.hash;
    window.location.assign("/Identity/Account/Login?ReturnUrl=" + encodeURIComponent(returnUrl));
  }
  async function copyUnsavedContent() {
    const copied = await copyLocalChanges();
    if (copied) {
      const state3 = currentSaveError?.kind || SaveState.Error;
      const message = state3 === "session-expired" ? "Unsaved note text copied. Sign in again before saving." : "Unsaved note text copied.";
      setSaveStatus(message, state3);
    }
  }
  async function writeTextToClipboard(text) {
    if (navigator.clipboard?.writeText) {
      try {
        await navigator.clipboard.writeText(text);
        return true;
      } catch {
      }
    }
    const textarea = document.createElement("textarea");
    textarea.value = text;
    textarea.setAttribute("readonly", "");
    textarea.style.position = "fixed";
    textarea.style.opacity = "0";
    document.body.appendChild(textarea);
    textarea.select();
    let copied = false;
    try {
      copied = document.execCommand?.("copy") === true;
    } finally {
      textarea.remove();
    }
    return copied;
  }
  async function copyLocalChanges() {
    const text = serialiseNotebookContent({
      ...buildCurrentPayload(),
      type: item?.type
    });
    const copied = await writeTextToClipboard(text);
    const copyButton = modal?.querySelector("[data-notebook-copy-local]");
    if (copyButton) {
      const original = copyButton.textContent;
      copyButton.textContent = copied ? "Copied" : "Copy failed";
      window.setTimeout(() => {
        copyButton.textContent = original;
      }, 1500);
    }
    if (!copied && conflictState.active) {
      conflictState.error = "The note could not be copied automatically. Select and copy the text manually.";
      renderConflictState();
    }
    return copied;
  }
  async function retrySave() {
    if (isConflictBlocked() || !canEditContent() || !autosave) return;
    const button = modal.querySelector("[data-notebook-retry]");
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
      else history.replaceState(history.state, "", buildNoteUrl(null));
    }
    (board.findCard(closedId)?.querySelector?.('[data-action="open-note"]') || trigger)?.focus?.({ preventScroll: true });
  }
  async function discardChangesAndClose() {
    const confirmed = await confirmNotebookAction({ title: "Discard unsaved changes?", message: "Your unsaved changes will be lost and the note will close.", confirmText: "Discard changes", tone: "danger" });
    if (!confirmed) return;
    const itemId = item?.id;
    autosave?.cancel?.();
    clearStoredDraft(itemId);
    resetDirtyState();
    closeEditor();
  }
  function hasPendingSettings() {
    return [conflictState.pendingColour, conflictState.pendingLabels, conflictState.pendingReminder, conflictState.pendingPinned].some((value) => value !== null && value !== void 0);
  }
  async function useMyChanges() {
    if (!conflictState.active || conflictState.resolving || !item || !canEditContent()) return;
    const still = sameNote();
    const metadataOnlyConflict = !hasDirtyChanges() && hasPendingSettings();
    const confirmed = await confirmNotebookAction(metadataOnlyConflict ? {
      title: "Apply this setting to the latest note?",
      message: "The latest saved note content will be kept and your setting will be applied to it.",
      detail: "Use Reload latest instead to discard this setting.",
      confirmText: "Apply setting",
      tone: "warning"
    } : {
      title: "Replace the newer saved version?",
      message: "Your current changes will be saved over the newer version of this note.",
      detail: "Use Reload latest instead to keep the newer saved version.",
      confirmText: "Use my changes",
      tone: "warning"
    });
    if (!confirmed || !still()) return;
    const resolutionGeneration = conflictGeneration;
    conflictState.resolving = true;
    conflictState.error = null;
    renderConflictState();
    preserveUnsavedDraft();
    try {
      const latest = await NotebookApi.getItem(item.id);
      if (!still() || resolutionGeneration !== conflictGeneration) return;
      const { pendingColour, pendingLabels, pendingReminder, pendingPinned } = conflictState;
      const hasPendingMetadata = hasPendingSettings();
      const hasLocalContentChanges = hasDirtyChanges();
      currentSaveError = null;
      clearValidationBlock();
      if (hasLocalContentChanges) {
        if (latest.type !== item.type) {
          throw new NotebookApiError("The checkboxes of this note were shown or hidden meanwhile. Copy your changes, then reload the latest version.", { code: "notebook_type_changed" });
        }
        if (latest.type === "Checklist") checklist.forgetMissingRows(latest.checklistRows);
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
        [
          pendingReminder,
          () => NotebookApi.setReminder(item.id, pendingReminder.reminderAtUtc, pendingReminder.priority || "Normal", item.version),
          () => {
            renderReminderEditor(item);
            setReminderPanelExpanded(false);
          }
        ],
        [pendingPinned, () => NotebookApi.setPinned(item.id, pendingPinned, item.version), renderPin]
      ];
      for (const [value, send, show] of settings) {
        if (value === null || value === void 0) continue;
        const response = await send();
        const updated = requireMutationItem(response);
        if (still()) {
          item = updated;
          draftSourceVersion = updated.version;
          show();
        }
        await reconcileMutation({
          response,
          board,
          view,
          getCardHtml: NotebookApi.getCardHtml,
          applyCounts: options.applyCounts,
          preservePosition: true,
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
      const confirmed = await confirmNotebookAction({ title: "Reload the latest version?", message: "Your unsaved local changes will be discarded.", confirmText: "Reload latest", tone: "danger" });
      if (!confirmed) return;
    }
    const button = modal.querySelector("[data-notebook-reload-latest]");
    button.disabled = true;
    try {
      const latest = await NotebookApi.getItem(item.id);
      if (!still()) return;
      applyAuthoritativeItem(latest);
      clearStoredDraft(item.id);
      clearConflictState();
      currentSaveError = null;
      setSaveStatus("Saved", SaveState.Saved);
    } catch (error) {
      if (!still()) return;
      if (conflictState.active) {
        conflictState.message = error?.message || "Unable to load the latest saved version.";
        renderConflictState();
      } else {
        setSaveStatus(error?.message || "Unable to reload the note.", SaveState.Error);
      }
    } finally {
      button.disabled = false;
    }
  }
  async function changeColour(colorKey, previousColorKey) {
    if (!item || !canManageMetadata() || isConflictBlocked()) {
      colourPicker?.setValue(previousColorKey || "");
      return;
    }
    colourPicker?.setBusy(true);
    applyNotebookSurfaceColour(modal.querySelector(".notebook-modal__dialog"), colorKey);
    try {
      await applySetting({
        send: () => NotebookApi.setColour(item.id, colorKey, item.version),
        show: showColour,
        undo: () => showColour(previousColorKey),
        pending: { pendingColour: colorKey },
        name: "colour"
      });
    } finally {
      colourPicker?.setBusy(false);
    }
  }
  function showColour(colorKey = item.colorKey) {
    colourPicker?.setValue(colorKey || "");
    applyNotebookSurfaceColour(modal.querySelector(".notebook-modal__dialog"), colorKey || "");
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
        name: "labels"
      });
    } finally {
      labelPicker?.setBusy(false);
    }
  }
  async function pinItem() {
    if (!item || !canManageMetadata() || isConflictBlocked()) return;
    const button = modal.querySelector("[data-modal-pin]");
    const pinned = !item.isPinned;
    button.disabled = true;
    try {
      await applySetting({
        send: () => NotebookApi.setPinned(item.id, pinned, item.version),
        show: renderPin,
        pending: { pendingPinned: pinned },
        preservePosition: false,
        prepend: true,
        name: "pin"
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
    (canEditContent() ? modal.querySelector("[data-modal-title]") : modal.querySelector("[data-close]:not(.notebook-modal__backdrop)"))?.focus();
    options.onOpen?.(item, modal);
    if (openOptions.pushHistory !== false) {
      openedByPushState = true;
      history.pushState({ ...history.state || {}, notebookModal: true, notebookNoteId: id }, "", buildNoteUrl(id));
    } else {
      openedByPushState = false;
    }
  }
  function stayOpenAfterBack(fromHistory) {
    if (!fromHistory || !item) return;
    openedByPushState = true;
    history.pushState({ ...history.state || {}, notebookModal: true, notebookNoteId: item.id }, "", buildNoteUrl(item.id));
  }
  function confirmCloseWithoutSaving() {
    const reason = currentSaveError?.message || "Your last changes could not be saved.";
    return confirmNotebookAction({
      title: "Close without saving?",
      message: `Your last changes to this note are not saved. ${reason}`,
      detail: canEditContent() ? "PRISM keeps them in this browser tab and offers them when you open the note again." : "Copy your text first if you need it.",
      confirmText: "Close without saving",
      cancelText: "Keep editing",
      tone: "warning"
    });
  }
  async function requestClose({ fromHistory = false } = {}) {
    if (!item || !modal || modal.hidden) return;
    if (isClosing) {
      stayOpenAfterBack(fromHistory);
      return;
    }
    isClosing = true;
    const closeButton = modal.querySelector("[data-close]:not(.notebook-modal__backdrop)");
    closeButton.disabled = true;
    try {
      if (isConflictBlocked()) {
        preserveUnsavedDraft();
        autosave?.cancel?.();
        closeEditor({ fromHistory });
        return;
      }
      if (settingsUnsent) await settingQueue;
      if (isConflictBlocked()) {
        stayOpenAfterBack(fromHistory);
        return;
      }
      try {
        await autosave?.flush();
      } catch {
      }
      if (isConflictBlocked()) {
        stayOpenAfterBack(fromHistory);
        return;
      }
      if (hasDirtyChanges()) {
        preserveUnsavedDraft();
        if (!await confirmCloseWithoutSaving()) {
          stayOpenAfterBack(fromHistory);
          return;
        }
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
      setSaveStatus("Your permission was changed to View only. Unsaved changes were not saved.", SaveState.Forbidden);
      return;
    }
    if (hasDirtyChanges() && !isConflictBlocked() && item.type === updated.type && draftMatchesItem(item, updated)) {
      item = updated;
      draftSourceVersion = updated.version;
      renderPin();
      return;
    }
    if (hasDirtyChanges() || autosave?.hasPending?.() || settingsRunning) {
      activateConflict({ type: ConflictType.ExternalUpdate, pendingServerItem: updated, message: "This note changed elsewhere." });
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
function assertValidVersion(version) {
  if (typeof version !== "string" || !guidPattern.test(version)) {
    throw new NotebookApiError("The note version is invalid. Reload the note and try again.", {
      status: 0,
      code: "notebook_invalid_local_version"
    });
  }
}
function buildUpdatePayload({ title, body, type = "Note", checklistRows = [] }) {
  const payload = {
    title: String(title ?? "").trim(),
    body: String(body ?? "").trim()
  };
  if (type === "Checklist") payload.checklistRows = Array.isArray(checklistRows) ? checklistRows : [];
  return payload;
}
function structuredCloneSafe(value) {
  if (typeof structuredClone === "function") return structuredClone(value);
  return JSON.parse(JSON.stringify(value));
}
function validationFingerprint(payload) {
  return JSON.stringify({
    title: payload?.title ?? null,
    body: payload?.body ?? null,
    type: payload?.type,
    priority: payload?.priority,
    reminderAtUtc: payload?.reminderAtUtc,
    labelsIsArray: Array.isArray(payload?.labels),
    checklistRows: Array.isArray(payload?.checklistRows) ? payload.checklistRows.map((row) => [row?.id ?? null, row?.text ?? "", Boolean(row?.isDone)]) : null
  });
}
function describeUpdatePayload(payload) {
  return {
    titleType: typeof payload?.title,
    titleLength: typeof payload?.title === "string" ? payload.title.length : null,
    bodyType: typeof payload?.body,
    bodyLength: typeof payload?.body === "string" ? payload.body.length : null,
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
function renderValidationErrors(hostOrErrors, maybeErrors) {
  const host = Array.isArray(hostOrErrors) ? document.querySelector("[data-notebook-validation-summary]") : hostOrErrors;
  const validationErrors = Array.isArray(hostOrErrors) ? hostOrErrors : maybeErrors;
  if (!host || !Array.isArray(validationErrors) || validationErrors.length === 0) {
    if (host) {
      host.hidden = true;
      host.replaceChildren();
    }
    return;
  }
  const list = document.createElement("ul");
  validationErrors.forEach((error) => {
    const errorItem = document.createElement("li");
    errorItem.textContent = error.message;
    list.appendChild(errorItem);
  });
  host.replaceChildren(list);
  host.hidden = false;
}
function classifyNotebookSaveError(error) {
  if (error instanceof NotebookApiError) {
    if (error.status === 401) return { kind: "session-expired", message: "Your session has expired. Sign in again to save this note.", actions: ["sign-in", "copy", "discard"] };
    if (error.status === 403) return { kind: "forbidden", message: "You are not authorised to edit this note.", actions: ["copy", "discard"] };
    if (error.status === 415) return { kind: "client-version", message: "The editor is using an outdated application file. Reload the page and try again.", actions: ["reload", "discard"] };
    if (error.status === 409) return { kind: "conflict", message: "This note was changed elsewhere." };
    if (error.status === 400) return { kind: "validation", message: getFirstValidationMessage(error), validationErrors: getValidationMessages(error), retryable: false };
    if (error.status >= 500) return { kind: "server", message: error.message || "The note could not be saved because of a server error." };
  }
  return { kind: "network", message: error?.message || "The notebook service could not be reached." };
}
function isRetryableSaveError(error) {
  if (error?.code === "notebook_network_error") return true;
  return [500, 502, 503, 504].includes(error?.status);
}
var ConflictType, SaveState, EditorSelectors, LEAVE_SAVE_MAX_BYTES, NOTEBOOK_BODY_UNBOUNDED_HEIGHT, SETTING_TIMEOUT_MS, guidPattern;
var init_notebook_editor = __esm({
  "wwwroot/js/notebook/notebook-editor.js"() {
    init_notebook_api();
    init_notebook_autosave();
    init_notebook_checklist_editor();
    init_notebook_reconcile();
    init_notebook_errors();
    init_notebook_colour_picker();
    init_notebook_label_picker();
    init_notebook_confirm_dialog();
    init_notebook_reminder_scheduler();
    init_notebook_textarea_autosize();
    ConflictType = Object.freeze({
      StaleDraft: "stale-draft",
      ExternalUpdate: "external-update",
      VersionConflict: "version-conflict"
    });
    SaveState = Object.freeze({
      Idle: "idle",
      Saving: "saving",
      Saved: "saved",
      Forbidden: "forbidden",
      Error: "error"
    });
    EditorSelectors = Object.freeze({
      template: "#notebook-editor-template",
      editor: "[data-notebook-editor]",
      title: "[data-modal-title]",
      body: "[data-modal-body]",
      checklist: "[data-modal-checklist]",
      pin: "[data-modal-pin]",
      saveState: "[data-notebook-save-state]",
      conflict: "[data-notebook-conflict]",
      conflictMessage: "[data-notebook-conflict-message]",
      useLocal: "[data-notebook-use-local]",
      reloadLatest: "[data-notebook-reload-latest]",
      copyLocal: "[data-notebook-copy-local]"
    });
    LEAVE_SAVE_MAX_BYTES = 6e4;
    NOTEBOOK_BODY_UNBOUNDED_HEIGHT = 1e6;
    SETTING_TIMEOUT_MS = 3e4;
    guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;
  }
});

// wwwroot/js/notebook/notebook-composer.js
function initNotebookComposer(root, board, view, options = {}) {
  if (!root) return null;
  const collapsed = root.querySelector("[data-composer-collapsed]");
  const expanded = root.querySelector("[data-composer-expanded]");
  const title = root.querySelector("[data-composer-title]");
  const body = root.querySelector("[data-composer-body]");
  const checklistRoot = root.querySelector("[data-composer-checklist]");
  const status = root.querySelector("[data-composer-status]");
  const pin = root.querySelector("[data-composer-pin]");
  const closeButton = root.querySelector("[data-composer-close]");
  const checklistButton = root.querySelector("[data-composer-open-checklist]");
  const colourPickerRoot = root.querySelector("[data-notebook-colour-picker]");
  const labelPickerRoot = root.querySelector("[data-notebook-label-picker]");
  const reminderPanel = root.querySelector("[data-composer-reminder-panel]");
  const reminderToggle = root.querySelector("[data-composer-reminder-toggle]");
  const reminderChip = root.querySelector("[data-composer-reminder-chip]");
  const reminderText = root.querySelector("[data-composer-reminder-text]");
  const showGlobalError = options.showGlobalError || (() => {
  });
  const applyCounts = options.applyCounts || (() => {
  });
  const currentUserId = root.closest(".notebook-shell")?.dataset.currentUserId || "current";
  const draftKey = `${QUICK_DRAFT_PREFIX}:${currentUserId}`;
  let mode = "collapsed";
  let isPinned = false;
  let created = null;
  let isSaving = false;
  let draftTimer = null;
  let clientRequestId = crypto.randomUUID();
  let colourPicker = null;
  let labelPicker = null;
  let reminder = null;
  const checklist = createChecklistEditor(checklistRoot, { onChange: scheduleDraftSave, onRefused: showGlobalError });
  colourPicker = colourPickerRoot ? initNotebookColourPicker(colourPickerRoot, {
    value: "",
    onSelect: (value) => {
      applyNotebookSurfaceColour(root, value);
      scheduleDraftSave();
    }
  }) : null;
  labelPicker = labelPickerRoot ? initNotebookLabelPicker(labelPickerRoot, {
    value: [],
    onChange: () => scheduleDraftSave(),
    onError: (error) => showGlobalError(error?.message || "Unable to create the label.")
  }) : null;
  const scheduler = reminderPanel ? createReminderScheduler(reminderPanel, {
    onChange: (value) => {
      if (value.iso && isFutureIstSchedule(value.date, value.time)) setReminder(value);
    }
  }) : null;
  function renderReminder() {
    if (reminderChip) reminderChip.hidden = !reminder;
    if (reminderText) reminderText.textContent = reminder ? formatReminderSummary(reminder.date, reminder.time) : "";
    reminderToggle?.classList.toggle("is-active", Boolean(reminder));
  }
  function setReminder(value) {
    reminder = { date: value.date, time: value.time, iso: value.iso };
    renderReminder();
    scheduleDraftSave();
  }
  function setReminderPanelOpen(open) {
    if (!reminderPanel) return;
    reminderPanel.hidden = !open;
    reminderToggle?.setAttribute("aria-expanded", String(open));
    if (open) scheduler?.updatePresentation();
  }
  function clearReminder() {
    reminder = null;
    scheduler?.clear();
    setReminderPanelOpen(false);
    renderReminder();
  }
  const refreshBodyLayout = () => {
    if (!body || mode === "checklist") return;
    resizeTextareaToContent(body, { minimumHeight: 56, maximumHeight: 200 });
  };
  const setStatus = (text, isError = false) => {
    if (!status) return;
    status.textContent = text || "";
    status.classList.toggle("is-error", isError);
  };
  const setDisabled = (disabled) => {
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
    pin.classList.toggle("is-active", isPinned);
    pin.setAttribute("aria-pressed", isPinned ? "true" : "false");
    const label = isPinned ? "Unpin note" : "Pin note";
    pin.setAttribute("aria-label", label);
    pin.title = label;
  };
  const setMode = (next, { persist = true } = {}) => {
    mode = next;
    root.dataset.state = next;
    collapsed.hidden = next !== "collapsed";
    expanded.hidden = next === "collapsed";
    body.hidden = next === "checklist";
    checklistRoot.hidden = next !== "checklist";
    if (next === "checklist") checklist.refreshLayout?.();
    else queueMicrotask(refreshBodyLayout);
    if (persist) scheduleDraftSave();
  };
  const payload = () => ({
    title: title.value.trim(),
    body: body.value.trim(),
    type: mode === "checklist" ? "Checklist" : "Note",
    priority: "Normal",
    reminderAtUtc: reminder?.iso ?? null,
    colorKey: colourPicker?.getValue() || null,
    isPinned,
    labels: labelPicker?.getValue() || [],
    clientRequestId,
    checklistRows: mode === "checklist" ? checklist.getRows().map((row, index) => ({ id: row.id, text: row.text.trim(), isDone: row.isDone, sortOrder: (index + 1) * 1e3 })).filter((row) => row.text.length > 0) : []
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
      mode: mode === "checklist" ? "checklist" : "note",
      checklistRows: checklist.getRows(),
      isPinned,
      colorKey: colourPicker?.getValue() || null,
      labels: labelPicker?.getValue() || [],
      reminder,
      clientRequestId,
      isBeingSent,
      savedAtUtc: (/* @__PURE__ */ new Date()).toISOString()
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
      if (!parsed || typeof parsed !== "object") throw new Error("Invalid Notebook draft.");
      return parsed;
    } catch {
      clearStoredDraft();
      return null;
    }
  }
  const reset = ({ clearDraft = true } = {}) => {
    if (draftTimer) window.clearTimeout(draftTimer);
    draftTimer = null;
    title.value = "";
    body.value = "";
    checklist.clear();
    isPinned = false;
    colourPicker?.setValue("");
    labelPicker?.setValue([]);
    applyNotebookSurfaceColour(root, "");
    created = null;
    clientRequestId = crypto.randomUUID();
    renderPinState();
    clearReminder();
    setStatus("");
    refreshBodyLayout();
    if (clearDraft) clearStoredDraft();
  };
  function restoreDraft() {
    const draft = readStoredDraft();
    if (!draft) return false;
    title.value = String(draft.title || "");
    body.value = String(draft.body || "");
    checklist.setRows(Array.isArray(draft.checklistRows) ? draft.checklistRows : []);
    isPinned = Boolean(draft.isPinned);
    colourPicker?.setValue(draft.colorKey || "");
    labelPicker?.setValue(Array.isArray(draft.labels) ? draft.labels : []);
    applyNotebookSurfaceColour(root, draft.colorKey || "");
    renderPinState();
    if (draft.reminder?.date && draft.reminder?.time && isFutureIstSchedule(draft.reminder.date, draft.reminder.time)) {
      scheduler?.setValue(draft.reminder);
      setReminder({ ...draft.reminder, iso: scheduler?.getValue().iso ?? draft.reminder.iso });
    }
    if (typeof draft.clientRequestId === "string" && draft.clientRequestId) clientRequestId = draft.clientRequestId;
    setMode(draft.mode === "checklist" ? "checklist" : "note", { persist: false });
    if (draft.isBeingSent) closeComposer();
    return true;
  }
  async function dismissComposer() {
    const closed = await closeComposer();
    const active = document.activeElement;
    if (closed && (!active || active === document.body || root.contains(active))) root.querySelector("[data-composer-open-note]")?.focus?.();
    return closed;
  }
  async function closeComposer() {
    let data = payload();
    if (!meaningful(data)) {
      reset();
      setMode("collapsed", { persist: false });
      return true;
    }
    if (isSaving) return false;
    const entered = scheduler?.getValue();
    if (entered && (entered.date || entered.time)) {
      const check = scheduler.validate({ focus: true });
      if (!check.valid) {
        setReminderPanelOpen(true);
        scheduler.validate({ focus: true });
        setStatus("Fix the reminder time or remove it.", true);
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
    setStatus("Saving…");
    try {
      if (!created) created = await NotebookApi.createItem(data, { keepalive: canSaveWhileLeaving(data) });
      if (!created?.item) {
        throw new NotebookApiError("The create response did not contain the new note.", { code: "notebook_invalid_mutation_response" });
      }
      await reconcileMutation({
        response: created,
        board,
        view: view || "home",
        getCardHtml: NotebookApi.getCardHtml,
        applyCounts,
        preservePosition: false,
        prepend: true,
        showGlobalError,
        renderFailureMessage: "The note was saved, but its card could not be rendered. Reload the page.",
        reconcileFailureMessage: "The note was saved, but the board could not refresh. Reload the page."
      });
      if (data.labels.length > 0) {
        try {
          await refreshNotebookLabelCatalog();
        } catch (error) {
          console.warn("Notebook label counts could not be refreshed after quick capture.", error);
        }
      }
      reset();
      setMode("collapsed", { persist: false });
      return true;
    } catch (error) {
      draftTimer = window.setTimeout(() => writeDraft(), BROKEN_OFF_MS);
      setStatus(`Not saved. ${error.message || ""} Press Close to try again.`.replace(/\s+/g, " "), true);
      return false;
    } finally {
      isSaving = false;
      setDisabled(false);
    }
  }
  root.querySelector("[data-composer-open-note]")?.addEventListener("click", () => {
    if (isSaving) return;
    setMode("note");
    body.focus();
  });
  checklistButton?.addEventListener("click", () => {
    if (isSaving) return;
    setMode("checklist");
    if (checklist.getRows().length === 0) checklist.setRows([{ text: "" }]);
    checklist.focusFirst();
  });
  closeButton?.addEventListener("click", dismissComposer);
  reminderToggle?.addEventListener("click", () => setReminderPanelOpen(reminderPanel?.hidden ?? false));
  root.querySelector("[data-composer-reminder-toggle-chip]")?.addEventListener("click", () => setReminderPanelOpen(true));
  root.querySelector("[data-composer-reminder-clear]")?.addEventListener("click", () => {
    clearReminder();
    scheduleDraftSave();
  });
  reminderPanel?.addEventListener("click", (event) => {
    if (event.target.closest("[data-reminder-preset]") && reminder) setReminderPanelOpen(false);
  });
  root.querySelector("[data-composer-open-reminder]")?.addEventListener("click", () => {
    if (isSaving) return;
    setMode("note");
    setReminderPanelOpen(true);
    title.focus();
  });
  document.addEventListener("pointerdown", (event) => {
    if (mode === "collapsed" || isSaving || root.contains(event.target)) return;
    if (event.target.closest?.(".notebook-modal, .notebook-toast-region, [data-notebook-label-manager], .notebook-confirm, .modal")) return;
    closeComposer();
  });
  pin?.addEventListener("click", () => {
    if (isSaving) return;
    isPinned = !isPinned;
    renderPinState();
    scheduleDraftSave();
  });
  title?.addEventListener("input", scheduleDraftSave);
  body?.addEventListener("input", () => {
    refreshBodyLayout();
    scheduleDraftSave();
  });
  function handleLeaving(event) {
    writeDraft();
    if (mode === "collapsed" || !meaningful(payload())) return;
    if (isSaving && canSaveWhileLeaving(payload())) return;
    event.preventDefault();
    event.returnValue = "";
  }
  window.addEventListener("beforeunload", handleLeaving);
  if (!restoreDraft()) renderPinState();
  return {
    close: dismissComposer,
    isOpen: () => mode !== "collapsed",
    destroy() {
      if (draftTimer) window.clearTimeout(draftTimer);
      labelPicker?.destroy?.();
      window.removeEventListener("beforeunload", handleLeaving);
    }
  };
}
var QUICK_DRAFT_PREFIX, DRAFT_DEBOUNCE_MS, BROKEN_OFF_MS;
var init_notebook_composer = __esm({
  "wwwroot/js/notebook/notebook-composer.js"() {
    init_notebook_api();
    init_notebook_checklist_editor();
    init_notebook_editor();
    init_notebook_reconcile();
    init_notebook_colour_picker();
    init_notebook_label_picker();
    init_notebook_textarea_autosize();
    init_notebook_reminder_scheduler();
    QUICK_DRAFT_PREFIX = "prism.notebook.quickDraft";
    DRAFT_DEBOUNCE_MS = 250;
    BROKEN_OFF_MS = 1e3;
  }
});

// wwwroot/js/notebook/notebook-create-draft.js
function normaliseType(type) {
  return ["Note", "Checklist", "Reminder"].includes(type) ? type : "Note";
}
function hasMeaningfulCreateDraft(draft = {}) {
  const checklistHasText = Array.isArray(draft.checklistRows) && draft.checklistRows.some((row) => String(row?.text || "").trim().length > 0);
  return Boolean(
    String(draft.title || "").trim() || String(draft.body || "").trim() || checklistHasText || Array.isArray(draft.labels) && draft.labels.length > 0 || draft.isPinned || draft.colorKey && draft.colorKey !== "white" || draft.priority && draft.priority !== "Normal" || draft.type === "Reminder" && draft.scheduleTouched && draft.reminderDate && draft.reminderTime
  );
}
function createNotebookCreateDraftStore({ storage, userId, nowProvider = () => /* @__PURE__ */ new Date() } = {}) {
  const safeStorage = storage || globalThis.sessionStorage;
  const safeUserId = String(userId || "").trim();
  const enabled = Boolean(safeStorage && safeUserId);
  const keyFor = (type) => `notebook:create-draft:v${NOTEBOOK_CREATE_DRAFT_VERSION}:${safeUserId}:${normaliseType(type).toLowerCase()}`;
  function save(type, draft) {
    if (!enabled) return false;
    const safeType = normaliseType(type);
    const payload = {
      ...draft,
      version: NOTEBOOK_CREATE_DRAFT_VERSION,
      userId: safeUserId,
      type: safeType,
      savedAtUtc: nowProvider().toISOString()
    };
    try {
      safeStorage.setItem(keyFor(safeType), JSON.stringify(payload));
      return true;
    } catch {
      return false;
    }
  }
  function load(type) {
    if (!enabled) return null;
    const safeType = normaliseType(type);
    let raw;
    try {
      raw = safeStorage.getItem(keyFor(safeType));
    } catch {
      return null;
    }
    if (!raw) return null;
    try {
      const parsed = JSON.parse(raw);
      if (parsed?.version !== NOTEBOOK_CREATE_DRAFT_VERSION || parsed?.userId !== safeUserId || parsed?.type !== safeType) {
        try {
          safeStorage.removeItem(keyFor(safeType));
        } catch {
        }
        return null;
      }
      return parsed;
    } catch {
      try {
        safeStorage.removeItem(keyFor(safeType));
      } catch {
      }
      return null;
    }
  }
  function remove(type) {
    if (enabled) {
      try {
        safeStorage.removeItem(keyFor(type));
      } catch {
      }
    }
  }
  function removeAll() {
    ["Note", "Checklist", "Reminder"].forEach(remove);
  }
  return { enabled, keyFor, load, remove, removeAll, save };
}
var NOTEBOOK_CREATE_DRAFT_VERSION;
var init_notebook_create_draft = __esm({
  "wwwroot/js/notebook/notebook-create-draft.js"() {
    NOTEBOOK_CREATE_DRAFT_VERSION = 1;
  }
});

// wwwroot/js/notebook/notebook-create-editor.js
function toIstIso(localValue) {
  const value = String(localValue || "").trim();
  if (!value) return null;
  const match = /^(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2})$/.exec(value);
  return match ? toIstIsoFromParts(match[1], match[2]) : null;
}
function parseLabels(value) {
  const seen = /* @__PURE__ */ new Set();
  const source = Array.isArray(value) ? value : String(value || "").split(",");
  return source.map((label) => String(label || "").trim().replace(/^#+/, "").trim()).filter((label) => {
    if (!label) return false;
    const key = label.toLocaleLowerCase();
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}
function getCreateTypeUi(type) {
  const safeType = ALLOWED_TYPES.has(type) ? type : "Note";
  const names = { Note: "note", Checklist: "checklist", Reminder: "reminder" };
  return {
    type: safeType,
    actionLabel: `Create ${names[safeType]}`,
    titlePlaceholder: safeType === "Reminder" ? "Reminder title" : "Title",
    bodyPlaceholder: safeType === "Reminder" ? "Add notes…" : "Take a note…",
    showChecklist: safeType === "Checklist",
    showBody: safeType !== "Checklist",
    showReminderScheduler: safeType === "Reminder",
    openDetails: safeType === "Reminder"
  };
}
function buildCreatePayload({
  type,
  title,
  body,
  reminderDate,
  reminderTime,
  reminderLocal,
  priority,
  colorKey,
  labels,
  isPinned,
  checklistRows,
  clientRequestId
}) {
  const safeType = ALLOWED_TYPES.has(type) ? type : "Note";
  const reminderAtUtc = safeType === "Reminder" ? toIstIsoFromParts(reminderDate, reminderTime) || toIstIso(reminderLocal) : null;
  return {
    title: String(title || "").trim(),
    body: String(body || "").trim() || null,
    type: safeType,
    priority: priority || "Normal",
    reminderAtUtc,
    colorKey: colorKey || null,
    isPinned: Boolean(isPinned),
    labels: parseLabels(labels),
    clientRequestId,
    checklistRows: safeType === "Checklist" ? (checklistRows || []).map((row, index) => ({
      id: row.id ?? null,
      clientKey: row.clientKey || null,
      text: String(row.text || "").trim(),
      isDone: Boolean(row.isDone),
      sortOrder: index
    })).filter((row) => row.text.length > 0) : []
  };
}
function initNotebookCreateEditor(board, view, options = {}) {
  const showGlobalError = options.showGlobalError || (() => {
  });
  const showToast = options.showToast || (() => {
  });
  const applyCounts = options.applyCounts || (() => {
  });
  const shell = options.shell || document.querySelector(".notebook-shell");
  const nowProvider = options.nowProvider || (() => /* @__PURE__ */ new Date());
  const draftStore = createNotebookCreateDraftStore({
    storage: options.storage || globalThis.sessionStorage,
    userId: shell?.dataset?.currentUserId,
    nowProvider
  });
  let modal = null;
  let checklist = null;
  let scheduler = null;
  let isOpen = false;
  let isSubmitting = false;
  let isPinned = false;
  let clientRequestId = crypto.randomUUID();
  let colourPicker = null;
  let labelPicker = null;
  let activeDraftType = "Note";
  let draftTimer = null;
  let suppressDraftEvents = false;
  let trigger = null;
  let directReminderMode = false;
  function clearCreateQuery() {
    const url = new URL(location.href);
    url.searchParams.delete("mode");
    url.searchParams.delete("type");
    history.replaceState(history.state, "", url);
  }
  function getElements() {
    return {
      dialog: requireEditorElement(modal, ".notebook-modal__dialog"),
      title: requireEditorElement(modal, EditorSelectors.title),
      body: requireEditorElement(modal, EditorSelectors.body),
      checklistRoot: requireEditorElement(modal, EditorSelectors.checklist),
      pin: requireEditorElement(modal, EditorSelectors.pin),
      detailsToggle: requireEditorElement(modal, "[data-notebook-create-details-toggle]"),
      details: requireEditorElement(modal, "[data-notebook-create-details]"),
      typeField: requireEditorElement(modal, "[data-create-type-field]"),
      type: requireEditorElement(modal, "[data-create-type]"),
      schedulerRoot: requireEditorElement(modal, "[data-reminder-scheduler]"),
      priority: requireEditorElement(modal, "[data-create-priority]"),
      colourPickerRoot: requireEditorElement(modal, "[data-notebook-colour-picker]"),
      labelPickerRoot: requireEditorElement(modal, "[data-notebook-label-picker]"),
      feedback: requireEditorElement(modal, "[data-notebook-create-feedback]"),
      submit: requireEditorElement(modal, "[data-notebook-create-submit]"),
      discard: requireEditorElement(modal, "[data-notebook-create-discard]"),
      draftStatus: requireEditorElement(modal, "[data-notebook-create-draft-status]")
    };
  }
  function setFeedback(message = "", isError = false) {
    const { feedback } = getElements();
    feedback.textContent = message;
    feedback.hidden = !message;
    feedback.classList.toggle("is-error", isError);
  }
  function setDraftStatus(message = "") {
    const { draftStatus } = getElements();
    draftStatus.textContent = message;
  }
  function setDetailsExpanded(expanded) {
    const elements = getElements();
    const open2 = Boolean(expanded);
    elements.details.hidden = !open2;
    elements.detailsToggle.setAttribute("aria-expanded", String(open2));
    elements.detailsToggle.classList.toggle("is-expanded", open2);
  }
  function applyType(type, { preserveDetails = false } = {}) {
    const elements = getElements();
    const ui = getCreateTypeUi(type);
    elements.type.value = ui.type;
    elements.checklistRoot.hidden = !ui.showChecklist;
    elements.body.hidden = !ui.showBody;
    elements.schedulerRoot.hidden = !ui.showReminderScheduler;
    elements.typeField.hidden = directReminderMode;
    elements.detailsToggle.hidden = ui.showReminderScheduler;
    elements.title.placeholder = ui.titlePlaceholder;
    elements.body.placeholder = ui.bodyPlaceholder;
    elements.submit.textContent = ui.actionLabel;
    modal.dataset.createType = ui.type.toLowerCase();
    modal.dataset.directReminder = String(directReminderMode);
    if (ui.showChecklist && checklist.getRows().length === 0) checklist.setRows([{ text: "" }]);
    if (ui.showReminderScheduler && !scheduler.getValue().date) scheduler.setDefault();
    if (!preserveDetails || ui.openDetails) setDetailsExpanded(ui.openDetails);
  }
  function readDraft() {
    const elements = getElements();
    const schedule = scheduler.getValue();
    return {
      type: elements.type.value,
      title: elements.title.value,
      body: elements.body.value,
      reminderDate: schedule.date,
      reminderTime: schedule.time,
      scheduleTouched: schedule.touched,
      priority: elements.priority.value,
      colorKey: colourPicker?.getValue() || null,
      labels: labelPicker?.getValue() || [],
      isPinned,
      checklistRows: checklist.getRows(),
      clientRequestId
    };
  }
  function updateDraftControls(draft = readDraft()) {
    const meaningful = hasMeaningfulCreateDraft(draft);
    const { discard } = getElements();
    discard.hidden = !meaningful;
    return meaningful;
  }
  function clearDraftTimer() {
    if (draftTimer) window.clearTimeout(draftTimer);
    draftTimer = null;
  }
  function persistDraftNow(type = activeDraftType) {
    clearDraftTimer();
    if (!modal || suppressDraftEvents) return false;
    const draft = readDraft();
    const meaningful = updateDraftControls(draft);
    if (meaningful) draftStore.save(type, draft);
    else draftStore.remove(type);
    return meaningful;
  }
  function scheduleDraftSave() {
    if (suppressDraftEvents || !isOpen || isSubmitting) return;
    updateDraftControls();
    clearDraftTimer();
    draftTimer = window.setTimeout(() => {
      persistDraftNow();
      setDraftStatus("Draft saved");
      window.setTimeout(() => {
        if (isOpen) setDraftStatus("");
      }, 1200);
    }, DRAFT_SAVE_DELAY_MS);
  }
  function reset(type = "Note") {
    const elements = getElements();
    suppressDraftEvents = true;
    activeDraftType = getCreateTypeUi(type).type;
    elements.title.value = "";
    elements.body.value = "";
    elements.priority.value = "Normal";
    labelPicker?.setValue([]);
    checklist.clear();
    scheduler.clear();
    isPinned = false;
    clientRequestId = crypto.randomUUID();
    elements.pin.classList.remove("is-active");
    elements.pin.setAttribute("aria-label", "Pin item");
    colourPicker?.setValue("");
    applyNotebookSurfaceColour(elements.dialog, "");
    setFeedback("");
    setDraftStatus("");
    applyType(activeDraftType);
    suppressDraftEvents = false;
    updateDraftControls();
  }
  function applyDraft(draft) {
    if (!draft) return;
    const elements = getElements();
    suppressDraftEvents = true;
    activeDraftType = getCreateTypeUi(draft.type).type;
    elements.title.value = draft.title || "";
    elements.body.value = draft.body || "";
    elements.priority.value = draft.priority || "Normal";
    labelPicker?.setValue(Array.isArray(draft.labels) ? draft.labels : []);
    checklist.setRows(Array.isArray(draft.checklistRows) ? draft.checklistRows : []);
    scheduler.setValue(
      { date: draft.reminderDate, time: draft.reminderTime },
      { markTouched: Boolean(draft.scheduleTouched), validate: draft.type === "Reminder" }
    );
    isPinned = Boolean(draft.isPinned);
    clientRequestId = draft.clientRequestId || crypto.randomUUID();
    elements.pin.classList.toggle("is-active", isPinned);
    elements.pin.setAttribute("aria-label", isPinned ? "Unpin item" : "Pin item");
    colourPicker?.setValue(draft.colorKey || "");
    applyNotebookSurfaceColour(elements.dialog, draft.colorKey || "");
    applyType(activeDraftType);
    suppressDraftEvents = false;
    updateDraftControls();
  }
  function setBackgroundInert(inert) {
    if (shell) shell.inert = inert;
    if (modal) modal.inert = false;
    document.body.classList.toggle("notebook-modal-open", inert);
  }
  function trapFocus(event) {
    if (event.key !== "Tab" || modal.hidden) return;
    const focusable = [...modal.querySelectorAll(FOCUSABLE_SELECTOR)].filter((element) => !element.hidden && element.offsetParent !== null);
    if (!focusable.length) {
      event.preventDefault();
      getElements().dialog.focus();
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
  function closeInternal() {
    if (!modal) return;
    clearDraftTimer();
    modal.hidden = true;
    modal.classList.remove("is-create-mode");
    setBackgroundInert(false);
    isOpen = false;
    clearCreateQuery();
    trigger?.focus?.();
    trigger = null;
  }
  async function requestClose() {
    if (!modal || !isOpen || isSubmitting) return;
    const meaningful = persistDraftNow();
    closeInternal();
    if (meaningful) showToast({ message: `${activeDraftType} draft saved.`, tone: "neutral" });
  }
  async function discardDraft() {
    const draft = readDraft();
    if (hasMeaningfulCreateDraft(draft)) {
      const confirmed = await confirmNotebookAction({
        title: "Discard this draft?",
        message: "The content entered in this new notebook item will be removed.",
        confirmText: "Discard draft",
        tone: "danger",
        backdropCancels: false
      });
      if (!confirmed) return;
    }
    draftStore.remove(activeDraftType);
    reset(activeDraftType);
    closeInternal();
    showToast({ message: "Draft discarded.", tone: "neutral" });
  }
  function setTextReadOnly(readOnly) {
    const elements = getElements();
    elements.title.readOnly = readOnly;
    elements.body.readOnly = readOnly;
    checklist.setReadOnly(readOnly);
  }
  async function submit() {
    if (isSubmitting) return;
    const elements = getElements();
    const schedule = scheduler.getValue();
    const payload = buildCreatePayload({
      type: elements.type.value,
      title: elements.title.value,
      body: elements.body.value,
      reminderDate: schedule.date,
      reminderTime: schedule.time,
      priority: elements.priority.value,
      colorKey: colourPicker?.getValue() || null,
      labels: labelPicker?.getValue() || [],
      isPinned,
      checklistRows: checklist.getRows(),
      clientRequestId
    });
    if (!payload.title && !payload.body && payload.checklistRows.length === 0) {
      setFeedback("Add a title, note or checklist item before creating.", true);
      elements.title.focus();
      return;
    }
    if (payload.type === "Reminder") {
      setDetailsExpanded(true);
      const scheduleValidation = scheduler.validate({ focus: true });
      if (!scheduleValidation.valid || !payload.reminderAtUtc || !isFutureIstSchedule(schedule.date, schedule.time, nowProvider())) {
        setFeedback(scheduleValidation.message || "Choose a future reminder date and time.", true);
        return;
      }
    }
    isSubmitting = true;
    elements.submit.disabled = true;
    elements.discard.disabled = true;
    setTextReadOnly(true);
    setFeedback("Creating…");
    setDraftStatus("");
    persistDraftNow();
    try {
      const response = await NotebookApi.createItem(payload);
      if (!response?.item) {
        throw new NotebookApiError("The create response did not contain the new notebook item.", { code: "notebook_invalid_mutation_response" });
      }
      await reconcileMutation({
        response,
        board,
        view: view || "home",
        getCardHtml: NotebookApi.getCardHtml,
        applyCounts,
        preservePosition: false,
        prepend: true,
        showGlobalError,
        renderFailureMessage: "The item was created, but its card could not be rendered. Reload the page.",
        reconcileFailureMessage: "The item was created, but the board could not refresh. Reload the page."
      });
      draftStore.remove(activeDraftType);
      closeInternal();
      reset("Note");
      showToast({ message: `${payload.type} created.` });
    } catch (error) {
      setFeedback(error.message || "Unable to create the notebook item.", true);
      persistDraftNow();
    } finally {
      isSubmitting = false;
      elements.submit.disabled = false;
      elements.discard.disabled = false;
      setTextReadOnly(false);
    }
  }
  function build() {
    modal = cloneNotebookEditorTemplate(document);
    modal.classList.add("is-create-mode");
    document.body.appendChild(modal);
    const elements = getElements();
    checklist = createChecklistEditor(elements.checklistRoot, { onChange: scheduleDraftSave, onRefused: (message) => showToast({ message, tone: "warning" }) });
    scheduler = createReminderScheduler(elements.schedulerRoot, { nowProvider, onChange: scheduleDraftSave });
    colourPicker = initNotebookColourPicker(elements.colourPickerRoot, {
      value: "",
      onSelect: (value) => {
        applyNotebookSurfaceColour(elements.dialog, value);
        scheduleDraftSave();
      }
    });
    labelPicker = initNotebookLabelPicker(elements.labelPickerRoot, {
      value: [],
      onChange: scheduleDraftSave
    });
    elements.detailsToggle.hidden = false;
    elements.submit.hidden = false;
    modal.querySelector("[data-notebook-save-state]")?.closest(".notebook-save-feedback")?.setAttribute("hidden", "");
    modal.querySelector("[data-notebook-conflict]")?.setAttribute("hidden", "");
    elements.type.addEventListener("change", () => {
      const previousType = activeDraftType;
      const nextType = getCreateTypeUi(elements.type.value).type;
      const written = fitDraftToType({ type: previousType, body: elements.body.value, checklistRows: checklist.getRows() }, nextType);
      const tooLong = nextType === "Checklist" ? written.checklistRows.length > MAX_CHECKLIST_LINES && `This text has too many lines for a checklist (at most ${MAX_CHECKLIST_LINES}). It stays as it is.` : String(written.body ?? "").trim().length > MAX_BODY_LENGTH && `This checklist is too long for a note (at most ${MAX_BODY_LENGTH.toLocaleString("en-IN")} characters). It stays as it is.`;
      if (tooLong) {
        elements.type.value = previousType;
        showToast({ message: tooLong, tone: "warning" });
        return;
      }
      activeDraftType = nextType;
      draftStore.remove(previousType);
      if (written.type !== previousType) {
        elements.body.value = written.body;
        checklist.setRows(written.checklistRows);
      }
      applyType(activeDraftType, { preserveDetails: true });
      scheduleDraftSave();
    });
    elements.detailsToggle.addEventListener("click", () => setDetailsExpanded(elements.detailsToggle.getAttribute("aria-expanded") !== "true"));
    elements.pin.addEventListener("click", () => {
      if (isSubmitting) return;
      isPinned = !isPinned;
      elements.pin.classList.toggle("is-active", isPinned);
      elements.pin.setAttribute("aria-label", isPinned ? "Unpin item" : "Pin item");
      scheduleDraftSave();
    });
    [elements.title, elements.body, elements.priority].forEach((element) => {
      element.addEventListener("input", scheduleDraftSave);
      element.addEventListener("change", scheduleDraftSave);
    });
    elements.submit.addEventListener("click", submit);
    elements.discard.addEventListener("click", discardDraft);
    window.addEventListener("pagehide", () => {
      if (isOpen && !isSubmitting) persistDraftNow();
    });
    modal.addEventListener("click", (event) => {
      const closeTarget = event.target.closest("[data-close]");
      if (!closeTarget) return;
      if (closeTarget.classList.contains("notebook-modal__backdrop")) {
        event.preventDefault();
        elements.dialog.focus();
        return;
      }
      requestClose();
    });
    modal.addEventListener("keydown", (event) => {
      trapFocus(event);
      if ((event.ctrlKey || event.metaKey) && event.key === "Enter") {
        event.preventDefault();
        submit();
      }
    });
  }
  function open(type = "Note", { labels = [] } = {}) {
    if (!modal) build();
    trigger = document.activeElement;
    const safeType = getCreateTypeUi(type).type;
    directReminderMode = safeType === "Reminder";
    reset(safeType);
    const restored = draftStore.load(safeType);
    if (restored) applyDraft(restored);
    else if (labels.length) labelPicker?.setValue(labels);
    modal.hidden = false;
    modal.classList.add("is-create-mode");
    setBackgroundInert(true);
    isOpen = true;
    if (restored) {
      const restoredSchedule = scheduler.getValue();
      const reminderNeedsAttention = safeType === "Reminder" && !isFutureIstSchedule(restoredSchedule.date, restoredSchedule.time, nowProvider());
      setFeedback(
        reminderNeedsAttention ? "Draft restored. Choose a future reminder date and time." : "Draft restored.",
        reminderNeedsAttention
      );
      showToast({ message: `${safeType} draft restored.`, tone: "neutral" });
    }
    const elements = getElements();
    queueMicrotask(() => elements.title.focus());
  }
  return {
    open,
    requestClose,
    close: requestClose,
    discardDraft,
    isOpen: () => isOpen
  };
}
var ALLOWED_TYPES, MAX_BODY_LENGTH, DRAFT_SAVE_DELAY_MS, FOCUSABLE_SELECTOR;
var init_notebook_create_editor = __esm({
  "wwwroot/js/notebook/notebook-create-editor.js"() {
    init_notebook_api();
    init_notebook_checklist_editor();
    init_notebook_reconcile();
    init_notebook_editor();
    init_notebook_colour_picker();
    init_notebook_label_picker();
    init_notebook_confirm_dialog();
    init_notebook_create_draft();
    init_notebook_reminder_scheduler();
    ALLOWED_TYPES = /* @__PURE__ */ new Set(["Note", "Checklist", "Reminder"]);
    MAX_BODY_LENGTH = 2e4;
    DRAFT_SAVE_DELAY_MS = 300;
    FOCUSABLE_SELECTOR = 'a[href],button:not([disabled]),textarea:not([disabled]),input:not([disabled]),select:not([disabled]),[tabindex]:not([tabindex="-1"])';
  }
});

// wwwroot/js/notebook/notebook-toast.js
function initNotebookToastRegion(root = document.querySelector("[data-notebook-toast-region]")) {
  region = root || null;
  return { show: showNotebookToast, clear: clearNotebookToasts };
}
function showNotebookToast({ message, tone = "neutral", actionText = "", onAction = null, duration = 3500 } = {}) {
  if (typeof window !== "undefined" && window.PrismToast && message) {
    const live = prismToasts.filter((entry) => entry.handle.element.isConnected && !entry.handle.element.classList.contains("is-leaving"));
    prismToasts.length = 0;
    prismToasts.push(...live);
    if (tone === "error") {
      const duplicate2 = prismToasts.find((entry) => entry.tone === tone && entry.message === message);
      if (duplicate2) return { id: duplicate2.handle.element.id || "", close: duplicate2.handle.dismiss };
    }
    while (prismToasts.length >= MAX_VISIBLE_TOASTS) prismToasts.shift().handle.dismiss();
    const prismTone = { success: "success", error: "danger", danger: "danger", warning: "warning" }[tone] || "info";
    const handle = window.PrismToast.show({
      tone: prismTone,
      text: message,
      sticky: !(duration > 0),
      life: duration > 0 ? duration : void 0,
      action: actionText && typeof onAction === "function" ? { label: actionText, run: () => onAction() } : void 0
    });
    prismToasts.push({ tone, message, handle });
    return { id: handle.element.id || "", close: handle.dismiss };
  }
  if (!region || !message) return null;
  const duplicate = [...region.querySelectorAll(".notebook-toast")].find((existing) => existing.dataset.tone === tone && existing.firstElementChild?.textContent === message);
  if (duplicate && tone === "error") return { id: duplicate.id, close: () => removeToast(duplicate) };
  const visible = [...region.querySelectorAll(".notebook-toast")];
  visible.slice(0, Math.max(0, visible.length - (MAX_VISIBLE_TOASTS - 1))).forEach(removeToast);
  const toast = document.createElement("div");
  const id = `notebook-toast-${++nextId}`;
  toast.id = id;
  toast.className = "notebook-toast";
  toast.dataset.tone = tone;
  toast.setAttribute("role", tone === "error" ? "alert" : "status");
  const text = document.createElement("span");
  text.textContent = message;
  toast.appendChild(text);
  if (actionText && typeof onAction === "function") {
    const action = document.createElement("button");
    action.type = "button";
    action.textContent = actionText;
    action.addEventListener("click", async () => {
      action.disabled = true;
      try {
        await onAction();
        removeToast(toast);
      } catch {
        action.disabled = false;
      }
    });
    toast.appendChild(action);
  }
  const close = document.createElement("button");
  close.type = "button";
  close.className = "notebook-toast__close";
  close.setAttribute("aria-label", "Dismiss notification");
  close.textContent = "×";
  close.addEventListener("click", () => removeToast(toast));
  toast.appendChild(close);
  region.appendChild(toast);
  const timer = duration > 0 ? window.setTimeout(() => removeToast(toast), duration) : null;
  toast._notebookTimer = timer;
  return { id, close: () => removeToast(toast) };
}
function clearNotebookToasts() {
  region?.querySelectorAll(".notebook-toast").forEach(removeToast);
}
function removeToast(toast) {
  if (!toast?.isConnected) return;
  if (toast._notebookTimer) window.clearTimeout(toast._notebookTimer);
  toast.remove();
}
var region, nextId, MAX_VISIBLE_TOASTS, prismToasts;
var init_notebook_toast = __esm({
  "wwwroot/js/notebook/notebook-toast.js"() {
    region = null;
    nextId = 0;
    MAX_VISIBLE_TOASTS = 3;
    prismToasts = [];
  }
});

// wwwroot/js/notebook/notebook-label-manager.js
function initNotebookLabelManager(root, options = {}) {
  if (!root) return null;
  const feedback = root.querySelector("[data-label-manager-feedback]");
  const list = root.querySelector("[data-label-manager-list]");
  const empty = root.querySelector("[data-label-manager-empty]");
  const loading = root.querySelector("[data-label-manager-loading]");
  const createInput = root.querySelector("[data-label-manager-create-input]");
  const createButton = root.querySelector("[data-label-manager-create]");
  let busy = false;
  let opener = null;
  let queue = Promise.resolve();
  let shownLabel;
  const setFeedback = (text = "", error = false) => {
    feedback.textContent = text;
    feedback.hidden = !text;
    feedback.classList.toggle("is-error", error);
    feedback.setAttribute("role", error ? "alert" : "status");
  };
  function inTurn(work) {
    queue = queue.then(work);
    return queue;
  }
  function createRow(label) {
    const row = document.createElement("div");
    row.className = "notebook-label-manager__row";
    row.dataset.labelId = String(label.id);
    row.dataset.originalName = label.name;
    row.innerHTML = `
        <i class="bi bi-tag" aria-hidden="true"></i>
        <input value="${escapeHtml2(label.name)}" maxlength="60" />
        <span></span>
        <button type="button" data-label-rename hidden><i class="bi bi-check-lg"></i></button>
        <button type="button" data-label-delete><i class="bi bi-trash"></i></button>`;
    return row;
  }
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
      const input = row.querySelector("input");
      if (label.name !== row.dataset.originalName && typedName(row) === row.dataset.originalName) input.value = label.name;
      row.dataset.originalName = label.name;
      input.setAttribute("aria-label", `Label name ${label.name}`);
      const count = row.querySelector("span");
      count.textContent = label.count;
      count.title = `${label.count} labelled items`;
      row.querySelector("[data-label-rename]").setAttribute("aria-label", `Save ${label.name}`);
      row.querySelector("[data-label-delete]").setAttribute("aria-label", `Delete ${label.name}`);
      showWhetherChanged(row);
    });
    rows.forEach((row) => {
      const hadFocus = row.contains(document.activeElement);
      row.remove();
      if (hadFocus) createInput.focus();
    });
  }
  function followShownLabel(from, to) {
    const shown = shownLabel === void 0 ? new URL(location.href).searchParams.get("tag") : shownLabel;
    if (shown && shown.toLocaleLowerCase() === from.toLocaleLowerCase()) shownLabel = to;
  }
  function leaveIfNeeded() {
    if (shownLabel === void 0) return;
    location.assign(shownLabel ? `/Notebook?view=labels&tag=${encodeURIComponent(shownLabel)}` : "/Notebook?view=home");
  }
  async function load() {
    loading.hidden = false;
    empty.hidden = true;
    try {
      const labels = await refreshNotebookLabelCatalog();
      if (!list.contains(document.activeElement) && [...list.children].every((row) => typedName(row) === row.dataset.originalName)) list.replaceChildren();
      render(labels);
    } catch (error) {
      setFeedback(error.message || "Unable to load labels.", true);
    } finally {
      loading.hidden = true;
    }
  }
  async function createLabel() {
    const name = normaliseLabelName(createInput.value);
    if (!name || busy) {
      if (!name) {
        setFeedback("Enter a label name.", true);
        createInput.focus();
      }
      return;
    }
    const same = getNotebookLabelCatalog().find((label) => label.name.toLocaleLowerCase() === name.toLocaleLowerCase());
    if (same) {
      setFeedback(`The label “${same.name}” already exists.`, true);
      list.querySelector(`[data-label-id="${same.id}"]`)?.scrollIntoView?.({ block: "nearest" });
      createInput.select();
      return;
    }
    busy = true;
    createButton.disabled = true;
    await inTurn(async () => {
      try {
        setFeedback("Creating…");
        const result = await NotebookApi.createLabel(name);
        setNotebookLabelCatalog(result.labels || []);
        render(result.labels || []);
        createInput.value = "";
        setFeedback("Label created.");
        options.onCatalogChange?.(result.labels || []);
      } catch (error) {
        setFeedback(error.message || "Unable to create the label.", true);
      }
    });
    busy = false;
    createButton.disabled = false;
    if (!root.hidden && !list.contains(document.activeElement)) createInput.focus();
  }
  const typedName = (row) => normaliseLabelName(row.querySelector("input").value);
  const showWhetherChanged = (row) => {
    const tick = row.querySelector("[data-label-rename]");
    const hadFocus = document.activeElement === tick;
    tick.hidden = typedName(row) === row.dataset.originalName;
    if (hadFocus && tick.hidden) row.querySelector("[data-label-delete]").focus();
  };
  const saveName = (row) => inTurn(() => renameRow(row));
  async function renameRow(row) {
    if (!row.isConnected) return;
    const input = row.querySelector("input");
    const previousName = row.dataset.originalName;
    const name = typedName(row);
    if (name === previousName) {
      showWhetherChanged(row);
      return;
    }
    if (!name) {
      input.value = previousName;
      showWhetherChanged(row);
      setFeedback("A label needs a name. The old name is kept.", true);
      return;
    }
    try {
      setFeedback("Saving…");
      const result = await NotebookApi.renameLabel(Number(row.dataset.labelId), name);
      const labels = result.labels || [];
      setNotebookLabelCatalog(labels);
      const saved = labels.find((label) => label.name.toLocaleLowerCase() === name.toLocaleLowerCase());
      announceNotebookLabelChange(previousName, saved?.name || name);
      const own = labels.find((label) => String(label.id) === row.dataset.labelId);
      if (own) {
        if (typedName(row) === name && own.name !== name) input.value = own.name;
        row.dataset.originalName = own.name;
      }
      render(labels);
      setFeedback(root.hidden ? "" : "Label updated.");
      if (root.hidden) showNotebookToast({ message: "Label updated.", tone: "neutral" });
      options.onCatalogChange?.(labels);
      followShownLabel(previousName, saved?.name || name);
    } catch (error) {
      if (typedName(row) === name) input.value = previousName;
      showWhetherChanged(row);
      const message = error.message || "Unable to rename the label.";
      setFeedback(message, true);
      if (root.hidden) showNotebookToast({ message, tone: "error" });
    }
  }
  const open = async () => {
    if (root.hidden) opener = document.activeElement;
    root.hidden = false;
    document.body.classList.add("notebook-modal-open");
    setFeedback("");
    await inTurn(load);
    if (!root.hidden && !list.contains(document.activeElement)) createInput.focus();
  };
  const close = () => {
    if (list.contains(document.activeElement)) document.activeElement.blur();
    root.hidden = true;
    document.body.classList.remove("notebook-modal-open");
    setFeedback("");
    if (opener?.isConnected) opener.focus();
    opener = null;
    inTurn(() => {
      if (root.hidden) leaveIfNeeded();
    });
  };
  createButton.addEventListener("click", createLabel);
  createInput.addEventListener("keydown", (event) => {
    if (event.key === "Enter") {
      event.preventDefault();
      createLabel();
    }
    if (event.key === "Escape" && createInput.value) {
      event.preventDefault();
      createInput.value = "";
    }
  });
  list.addEventListener("input", (event) => showWhetherChanged(event.target.closest("[data-label-id]")));
  list.addEventListener("change", (event) => saveName(event.target.closest("[data-label-id]")));
  list.addEventListener("keydown", (event) => {
    const row = event.target.matches("input") ? event.target.closest("[data-label-id]") : null;
    if (!row) return;
    if (event.key === "Enter" && !event.isComposing) {
      event.preventDefault();
      saveName(row);
    }
    if (event.key === "Escape" && typedName(row) !== row.dataset.originalName) {
      event.preventDefault();
      event.target.value = row.dataset.originalName;
      showWhetherChanged(row);
    }
  });
  root.addEventListener("keydown", (event) => {
    if (event.key !== "Tab") return;
    const stops = [...root.querySelectorAll("section input, section button")].filter((element) => !element.hidden && !element.disabled);
    const last = stops[stops.length - 1];
    if (event.shiftKey && (document.activeElement === stops[0] || !stops.includes(document.activeElement))) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      stops[0].focus();
    }
  });
  root.addEventListener("click", async (event) => {
    if (event.target.closest("[data-label-manager-close]")) {
      close();
      return;
    }
    const row = event.target.closest("[data-label-id]");
    if (!row || busy) return;
    if (event.target.closest("[data-label-rename]")) {
      saveName(row);
      return;
    }
    const id = Number(row.dataset.labelId);
    const input = row.querySelector("input");
    if (event.target.closest("[data-label-delete]")) {
      const confirmed = await confirmNotebookAction({
        title: "Delete label?",
        message: `The label “${input.value}” will be removed from all notes.`,
        detail: "The notes themselves will not be deleted.",
        confirmText: "Delete label",
        tone: "danger"
      });
      if (!confirmed) return;
      busy = true;
      await inTurn(async () => {
        try {
          setFeedback("Deleting…");
          const result = await NotebookApi.deleteLabel(id);
          setNotebookLabelCatalog(result.labels || []);
          announceNotebookLabelChange(row.dataset.originalName, null);
          render(result.labels || []);
          setFeedback("");
          showNotebookToast({ message: "Label deleted.", tone: "neutral" });
          options.onCatalogChange?.(result.labels || []);
          if (!root.hidden && !list.contains(document.activeElement)) createInput.focus();
          followShownLabel(row.dataset.originalName, null);
        } catch (error) {
          setFeedback(error.message || "Unable to delete the label.", true);
        }
      });
      busy = false;
    }
  });
  document.addEventListener("keydown", (event) => {
    if (event.key !== "Escape" || event.defaultPrevented || root.hidden || document.querySelector("dialog[open]")) return;
    event.preventDefault();
    close();
  });
  render(getNotebookLabelCatalog());
  return { open, close, reload: () => inTurn(load), render };
}
function escapeHtml2(value) {
  return String(value).replace(/[&<>'"]/g, (character) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "'": "&#39;", '"': "&quot;" })[character]);
}
var init_notebook_label_manager = __esm({
  "wwwroot/js/notebook/notebook-label-manager.js"() {
    init_notebook_api();
    init_notebook_label_picker();
    init_notebook_confirm_dialog();
    init_notebook_toast();
  }
});

// wwwroot/js/notebook/notebook-drag-order.js
function directChildrenMatching(board, selector) {
  if (!board) return [];
  return [...board.children].filter((child) => child.matches?.(selector));
}
function directCards(board) {
  return directChildrenMatching(board, CARD_SELECTOR);
}
function allCards(board) {
  return directChildrenMatching(board, ALL_CARD_SELECTOR);
}
function ownedCards(board) {
  return directChildrenMatching(board, OWNED_CARD_SELECTOR);
}
function cardKey(card) {
  if (card?.dataset?.noteId) return `note:${card.dataset.noteId}`;
  if (card?.dataset?.notebookSystemHomeCard) return `system:${card.dataset.notebookSystemHomeCard}`;
  return "";
}
function serialiseBoard(board) {
  return ownedCards(board).map((card) => ({
    id: card.dataset.noteId,
    version: card.dataset.version
  }));
}
function restoreOrder(board, keys) {
  const map = new Map(allCards(board).map((card) => [cardKey(card), card]));
  keys.forEach((key) => {
    const card = map.get(key);
    if (card) board.append(card);
  });
}
function isInteractiveDragTarget(target) {
  if (!(target instanceof Element)) return true;
  if (target.closest("[data-notebook-drag-handle]")) return false;
  if (target.closest(".notebook-card-actions, .notebook-card-tags, [data-no-card-drag]")) return true;
  const interactive = target.closest('button, input, textarea, select, option, summary, details, [contenteditable="true"], [role="button"]');
  if (interactive && !interactive.matches("[data-card-passive-open]")) return true;
  const link = target.closest("a");
  return Boolean(link && !link.classList.contains("notebook-card__open-area"));
}
function captureRects(elements) {
  return new Map(elements.map((element) => [element, element.getBoundingClientRect()]));
}
function playFlip(elements, beforeRects, windowRef = window) {
  if (windowRef.matchMedia?.("(prefers-reduced-motion: reduce)").matches) return;
  elements.forEach((element) => {
    const before = beforeRects.get(element);
    if (!before) return;
    const after = element.getBoundingClientRect();
    const dx = before.left - after.left;
    const dy = before.top - after.top;
    if (Math.abs(dx) < 0.5 && Math.abs(dy) < 0.5) return;
    element.animate?.([
      { transform: `translate3d(${dx}px, ${dy}px, 0)` },
      { transform: "translate3d(0, 0, 0)" }
    ], {
      duration: FLIP_DURATION_MS,
      easing: "cubic-bezier(.2, 0, 0, 1)"
    });
  });
}
function groupVisualRows(cards) {
  const entries = cards.map((card) => ({ card, rect: card.getBoundingClientRect() })).sort((a, b) => Math.abs(a.rect.top - b.rect.top) > VISUAL_ROW_SORT_TOLERANCE_PX ? a.rect.top - b.rect.top : a.rect.left - b.rect.left);
  const rows = [];
  for (const entry of entries) {
    const row = rows.find((candidate) => Math.abs(candidate.top - entry.rect.top) <= VISUAL_ROW_MATCH_TOLERANCE_PX);
    if (row) {
      row.items.push(entry);
      row.bottom = Math.max(row.bottom, entry.rect.bottom);
    } else {
      rows.push({ top: entry.rect.top, bottom: entry.rect.bottom, items: [entry] });
    }
  }
  rows.forEach((row) => row.items.sort((a, b) => a.rect.left - b.rect.left));
  rows.sort((a, b) => a.top - b.top);
  return rows;
}
function isSingleColumn(board) {
  const columns = board.ownerDocument?.defaultView?.getComputedStyle(board)?.gridTemplateColumns;
  if (/\dpx/.test(columns || "")) return columns.trim().split(/\s+/).length === 1;
  const items = [...directCards(board), ...directChildrenMatching(board, ".notebook-card-placeholder")];
  if (items.length < 2) return false;
  const left = items[0].getBoundingClientRect().left;
  return items.every((card) => Math.abs(card.getBoundingClientRect().left - left) <= VISUAL_ROW_MATCH_TOLERANCE_PX);
}
function calculateInsertionIndex(board, x, y) {
  const cards = directCards(board);
  if (cards.length === 0) return 0;
  if (isSingleColumn(board)) {
    return cards.filter((card) => {
      const rect = card.getBoundingClientRect();
      return y >= rect.top + rect.height / 2;
    }).length;
  }
  const rows = groupVisualRows(cards);
  let selectedRow = rows[rows.length - 1];
  for (let index = 0; index < rows.length; index += 1) {
    const row = rows[index];
    const previous = rows[index - 1];
    const next = rows[index + 1];
    const upper = previous ? (previous.bottom + row.top) / 2 : Number.NEGATIVE_INFINITY;
    const lower = next ? (row.bottom + next.top) / 2 : Number.POSITIVE_INFINITY;
    if (y >= upper && y < lower) {
      selectedRow = row;
      break;
    }
  }
  const rowStart = rows.slice(0, rows.indexOf(selectedRow)).reduce((sum, row) => sum + row.items.length, 0);
  for (let index = 0; index < selectedRow.items.length; index += 1) {
    const { rect } = selectedRow.items[index];
    if (x < rect.left + rect.width / 2) return rowStart + index;
  }
  return rowStart + selectedRow.items.length;
}
function findVisualRowIndex(rows, card) {
  return rows.findIndex((row) => row.items.some((entry) => entry.card === card));
}
function sameVisualRow(firstRect, secondRect) {
  return Math.abs(firstRect.top - secondRect.top) <= VISUAL_ROW_MATCH_TOLERANCE_PX;
}
function resolveAdjacentTransition(placeholder, cards, currentIndex, normalizedIndex) {
  const direction = normalizedIndex > currentIndex ? 1 : -1;
  const crossedIndex = direction > 0 ? currentIndex : currentIndex - 1;
  const boundaryCard = cards[crossedIndex];
  if (!boundaryCard) return null;
  const boundaryRect = boundaryCard.getBoundingClientRect();
  const placeholderRect = placeholder.getBoundingClientRect();
  if (sameVisualRow(placeholderRect, boundaryRect)) {
    return {
      axis: "x",
      boundary: boundaryRect.left + boundaryRect.width / 2,
      direction,
      boundaryCard
    };
  }
  const rows = groupVisualRows(cards);
  const rowIndex = findVisualRowIndex(rows, boundaryCard);
  const row = rows[rowIndex];
  if (row) {
    if (direction > 0) {
      const previousRow = rows[rowIndex - 1];
      const boundary2 = previousRow ? (previousRow.bottom + row.top) / 2 : (placeholderRect.bottom + row.top) / 2;
      return { axis: "y", boundary: boundary2, direction, boundaryCard };
    }
    const nextRow = rows[rowIndex + 1];
    const boundary = nextRow ? (row.bottom + nextRow.top) / 2 : (row.bottom + placeholderRect.top) / 2;
    return { axis: "y", boundary, direction, boundaryCard };
  }
  return {
    axis: "y",
    boundary: (placeholderRect.top + boundaryRect.top) / 2,
    direction,
    boundaryCard
  };
}
function passesInsertionHysteresis(transition, pointer) {
  if (!transition) return true;
  const coordinate = transition.axis === "y" ? pointer.y : pointer.x;
  const signedDistance = transition.direction * (coordinate - transition.boundary);
  return signedDistance >= INSERTION_HYSTERESIS_PX;
}
function insertPlaceholderAtIndex(board, placeholder, cards, normalizedIndex) {
  const target = cards[normalizedIndex] || null;
  if (target) {
    board.insertBefore(placeholder, target);
    return;
  }
  const children = [...board.children];
  const lastReorderablePosition = cards.reduce(
    (maximum, card) => Math.max(maximum, children.indexOf(card)),
    -1
  );
  const trailingFixedCard = children.slice(lastReorderablePosition + 1).find((card) => card !== placeholder && card.matches?.(ALL_CARD_SELECTOR) && !card.matches(CARD_SELECTOR));
  if (trailingFixedCard) board.insertBefore(placeholder, trailingFixedCard);
  else board.append(placeholder);
}
function movePlaceholder(board, placeholder, desiredIndex, lastMove, pointer) {
  const cards = directCards(board);
  const currentChildren = [...board.children].filter((child) => child === placeholder || child.matches?.(CARD_SELECTOR));
  const currentIndex = currentChildren.indexOf(placeholder);
  if (currentIndex < 0) return false;
  const normalizedIndex = Math.max(0, Math.min(cards.length, desiredIndex));
  if (normalizedIndex === currentIndex) return false;
  if (lastMove && !isSingleColumn(board) && Math.abs(normalizedIndex - currentIndex) === 1) {
    const transition = resolveAdjacentTransition(
      placeholder,
      cards,
      currentIndex,
      normalizedIndex
    );
    if (!passesInsertionHysteresis(transition, pointer)) return false;
  }
  const animatedCards = directCards(board);
  const before = captureRects(animatedCards);
  insertPlaceholderAtIndex(board, placeholder, cards, normalizedIndex);
  board.dispatchEvent(new CustomEvent("notebook:masonry-refresh", { bubbles: true }));
  playFlip(animatedCards, before);
  return true;
}
function createPlaceholder(card) {
  const rect = card.getBoundingClientRect();
  const placeholder = document.createElement("div");
  placeholder.className = "notebook-card-placeholder";
  placeholder.style.width = `${rect.width}px`;
  placeholder.style.height = `${rect.height}px`;
  placeholder.setAttribute("aria-hidden", "true");
  return placeholder;
}
function createPreview(card, rect) {
  const preview = card.cloneNode(true);
  preview.removeAttribute("data-note-id");
  preview.removeAttribute("data-notebook-card-id");
  preview.removeAttribute("data-notebook-system-home-card");
  preview.classList.remove("has-open-menu", "has-open-popover");
  preview.classList.add("is-drag-preview");
  preview.setAttribute("aria-hidden", "true");
  preview.querySelectorAll("[id]").forEach((node) => node.removeAttribute("id"));
  preview.querySelectorAll("details[open]").forEach((node) => node.removeAttribute("open"));
  preview.querySelectorAll(".notebook-card-actions, [data-notebook-drag-handle]").forEach((node) => node.remove());
  Object.assign(preview.style, {
    position: "fixed",
    left: "0",
    top: "0",
    width: `${rect.width}px`,
    height: `${rect.height}px`,
    margin: "0",
    zIndex: "2147483000",
    pointerEvents: "none"
  });
  document.body.append(preview);
  return preview;
}
function initNotebookDragOrder(shell, boardController, options = {}) {
  if (!shell || shell.dataset.view !== "home") return null;
  const api = options.api;
  if (!api?.reorderItems || !api?.setSystemItemPlacement) throw new Error("Notebook reorder API is unavailable.");
  const showError = options.showError || (() => {
  });
  const liveRegion = shell.querySelector("[data-notebook-reorder-live]");
  let pointerState = null;
  let dragState = null;
  let keyboardState = null;
  let activeSave = Promise.resolve();
  let pendingSave = null;
  let framePending = false;
  let suppressClickUntil = 0;
  const announce = (message) => {
    if (liveRegion) liveRegion.textContent = message;
  };
  const isEnabled = () => shell.dataset.boardView === "grid";
  const isPartialBoard = () => {
    return [...new window.URLSearchParams(window.location.search)].some(([name, value]) => ["query", "filter", "tag"].includes(name.toLowerCase()) && value.trim() !== "");
  };
  const refreshCards = () => {
    shell.querySelectorAll(BOARD_SELECTOR).forEach((board) => {
      board.dataset.reorderEnabled = String(isEnabled());
      if (isPartialBoard()) {
        board.querySelectorAll(":scope > [data-notebook-system-home-card]").forEach((card) => {
          card.dataset.reorderable = "false";
          card.querySelector("[data-notebook-drag-handle]")?.setAttribute("hidden", "");
        });
      }
      directCards(board).forEach((card) => {
        card.draggable = false;
        card.querySelectorAll("a, img").forEach((node) => {
          node.draggable = false;
        });
        card.querySelector("[data-notebook-drag-handle]")?.toggleAttribute("hidden", !isEnabled());
      });
    });
  };
  const persist = (board, originalKeys) => {
    const section = board.dataset.notebookBoard;
    const items = serialiseBoard(board);
    pendingSave = { board, section, items, originalKeys };
    activeSave = activeSave.then(async () => {
      const job = pendingSave;
      pendingSave = null;
      if (!job) return;
      try {
        await api.reorderItems(job.section, job.items);
        const mixedCards = directCards(job.board);
        const systemCard = mixedCards.find((card) => card.dataset.notebookSystemHomeCard);
        if (systemCard) {
          const position = mixedCards.indexOf(systemCard);
          const key = systemCard.dataset.notebookSystemHomeCard;
          const response = await api.setSystemItemPlacement(key, job.section === "pinned", position);
          const preference = response?.preference;
          if (preference) {
            systemCard.dataset.systemIsPinned = String(Boolean(preference.isPinned));
            systemCard.dataset.systemHomePosition = String(Number(preference.homePosition || 0));
            systemCard.dataset.systemPreferenceVersion = preference.version || "";
          }
        }
      } catch (error) {
        restoreOrder(job.board, job.originalKeys);
        boardController.refreshSectionVisibility();
        showError(error?.message || "Could not save note order. Previous order restored.");
      }
      if (pendingSave) return persist(pendingSave.board, pendingSave.originalKeys);
    });
  };
  const updatePreview = () => {
    if (!dragState) return;
    const { preview, pointer, offsetX, offsetY } = dragState;
    preview.style.transform = `translate3d(${pointer.x - offsetX}px, ${pointer.y - offsetY}px, 0) rotate(.35deg) scale(1.018)`;
  };
  const autoScroll = () => {
    if (!dragState) return;
    const y = dragState.pointer.y;
    const viewportHeight = window.innerHeight || document.documentElement.clientHeight;
    let delta = 0;
    if (y < EDGE_SCROLL_ZONE_PX) delta = -MAX_EDGE_SCROLL_PX * (1 - y / EDGE_SCROLL_ZONE_PX);
    else if (y > viewportHeight - EDGE_SCROLL_ZONE_PX) delta = MAX_EDGE_SCROLL_PX * (1 - (viewportHeight - y) / EDGE_SCROLL_ZONE_PX);
    if (Math.abs(delta) > 0.5) window.scrollBy(0, delta);
  };
  const processPointerFrame = () => {
    framePending = false;
    if (!dragState) return;
    updatePreview();
    autoScroll();
    const targetElement = document.elementFromPoint(dragState.pointer.x, dragState.pointer.y);
    const targetBoard = targetElement?.closest?.("[data-notebook-board]");
    if (targetBoard !== dragState.board) return;
    const desiredIndex = calculateInsertionIndex(targetBoard, dragState.pointer.x, dragState.pointer.y);
    const moved = movePlaceholder(targetBoard, dragState.placeholder, desiredIndex, dragState.lastMove, dragState.pointer);
    if (moved) dragState.lastMove = { index: desiredIndex, x: dragState.pointer.x, y: dragState.pointer.y };
  };
  const scheduleFrame = () => {
    if (framePending) return;
    framePending = true;
    requestAnimationFrame(processPointerFrame);
  };
  const beginPointerDrag = (state3) => {
    const { card, board, clientX, clientY, pointerId } = state3;
    shell.dispatchEvent(new CustomEvent("notebook:drag-start", { bubbles: true, detail: { key: cardKey(card) } }));
    const rect = card.getBoundingClientRect();
    const placeholder = createPlaceholder(card);
    board.replaceChild(placeholder, card);
    const preview = createPreview(card, rect);
    card.classList.add("is-drag-source");
    shell.classList.add("is-pointer-dragging");
    shell.setPointerCapture?.(pointerId);
    dragState = {
      card,
      board,
      placeholder,
      preview,
      pointerId,
      pointer: { x: clientX, y: clientY },
      start: { x: state3.startX, y: state3.startY },
      offsetX: clientX - rect.left,
      offsetY: clientY - rect.top,
      originalKeys: state3.originalKeys,
      lastMove: null
    };
    document.body.classList.add("notebook-is-dragging");
    announce(`Picked up ${card.querySelector(".notebook-card-title")?.textContent || "note"}.`);
    updatePreview();
  };
  const cancelPointerArm = () => {
    if (pointerState?.timer) window.clearTimeout(pointerState.timer);
    pointerState?.releasePage?.();
    pointerState = null;
  };
  const finishPointerDrag = (save) => {
    if (!dragState) {
      cancelPointerArm();
      return;
    }
    const { card, board, placeholder, preview, originalKeys, pointerId, pointer, start } = dragState;
    pointerState?.releasePage?.();
    preview.remove();
    placeholder.replaceWith(card);
    board.dispatchEvent(new CustomEvent("notebook:masonry-refresh", { bubbles: true }));
    card.classList.remove("is-drag-source");
    shell.classList.remove("is-pointer-dragging");
    document.body.classList.remove("notebook-is-dragging");
    shell.releasePointerCapture?.(pointerId);
    const orderChanged = allCards(board).map(cardKey).join("|") !== originalKeys.join("|");
    const wasClick = save && !orderChanged && Math.hypot(pointer.x - start.x, pointer.y - start.y) <= CLICK_SLOP_PX;
    if (save && !orderChanged) {
      dragState = null;
      pointerState = null;
      shell.dispatchEvent(new CustomEvent("notebook:drag-end", { bubbles: true, detail: { saved: false } }));
      boardController.refreshSectionVisibility();
      if (wasClick) card.querySelector('[data-action="open-note"], [data-card-passive-open]')?.click();
      return;
    }
    if (save) {
      persist(board, originalKeys);
      suppressClickUntil = performance.now() + 300;
      announce(`Dropped at position ${directCards(board).indexOf(card) + 1} of ${directCards(board).length}.`);
    } else {
      restoreOrder(board, originalKeys);
      board.dispatchEvent(new CustomEvent("notebook:masonry-refresh", { bubbles: true }));
      announce("Rearrangement cancelled.");
    }
    dragState = null;
    pointerState = null;
    shell.dispatchEvent(new CustomEvent("notebook:drag-end", { bubbles: true, detail: { saved: Boolean(save) } }));
    boardController.refreshSectionVisibility();
  };
  const beginKeyboard = (handle, card) => {
    const board = card?.parentElement;
    if (!isEnabled() || !board?.matches(BOARD_SELECTOR)) return;
    keyboardState = { handle, card, board, originalKeys: allCards(board).map(cardKey) };
    card.classList.add("is-keyboard-dragging");
    handle.setAttribute("aria-grabbed", "true");
    announce(`Picked up ${card.querySelector(".notebook-card-title")?.textContent || "note"}, position ${directCards(board).indexOf(card) + 1} of ${directCards(board).length}.`);
  };
  const finishKeyboard = (save) => {
    if (!keyboardState) return;
    const { handle, card, board, originalKeys } = keyboardState;
    card.classList.remove("is-keyboard-dragging");
    handle.setAttribute("aria-grabbed", "false");
    if (save) {
      persist(board, originalKeys);
      announce("Note dropped.");
    } else {
      restoreOrder(board, originalKeys);
      announce("Rearrangement cancelled.");
      handle.focus({ preventScroll: true });
    }
    keyboardState = null;
  };
  const onPointerDown = (event) => {
    if (!isEnabled() || event.button !== 0 || pointerState || dragState) return;
    const card = event.target.closest('[data-note-id][data-reorderable="true"], [data-notebook-system-home-card][data-reorderable="true"]');
    const board = card?.parentElement;
    if (!card || !board?.matches(BOARD_SELECTOR) || isInteractiveDragTarget(event.target)) return;
    const state3 = {
      card,
      board,
      pointerId: event.pointerId,
      pointerType: event.pointerType,
      startX: event.clientX,
      startY: event.clientY,
      clientX: event.clientX,
      clientY: event.clientY,
      originalKeys: allCards(board).map(cardKey),
      timer: null
    };
    pointerState = state3;
    if (event.pointerType !== "mouse") {
      event.target.addEventListener("touchmove", holdPage, { passive: false });
      state3.releasePage = () => event.target.removeEventListener("touchmove", holdPage);
      state3.timer = window.setTimeout(() => {
        if (pointerState === state3) beginPointerDrag(state3);
      }, TOUCH_LONG_PRESS_MS);
    }
  };
  const onPointerMove = (event) => {
    if (dragState && event.pointerId === dragState.pointerId) {
      event.preventDefault();
      dragState.pointer = { x: event.clientX, y: event.clientY };
      scheduleFrame();
      return;
    }
    if (!pointerState || event.pointerId !== pointerState.pointerId) return;
    pointerState.clientX = event.clientX;
    pointerState.clientY = event.clientY;
    const distance = Math.hypot(event.clientX - pointerState.startX, event.clientY - pointerState.startY);
    if (pointerState.pointerType === "mouse" && distance >= DRAG_THRESHOLD_PX) {
      event.preventDefault();
      beginPointerDrag(pointerState);
      return;
    }
    if (pointerState.pointerType !== "mouse" && distance > TOUCH_CANCEL_DISTANCE_PX && !dragState) cancelPointerArm();
  };
  const onPointerUp = (event) => {
    if (dragState && event.pointerId === dragState.pointerId) finishPointerDrag(true);
    else if (pointerState && event.pointerId === pointerState.pointerId) cancelPointerArm();
  };
  const onPointerCancel = (event) => {
    if (dragState && event.pointerId === dragState.pointerId) finishPointerDrag(false);
    else if (pointerState && event.pointerId === pointerState.pointerId) cancelPointerArm();
  };
  const holdPage = (event) => {
    if (dragState && event.cancelable) event.preventDefault();
  };
  const onContextMenu = (event) => {
    if (dragState) event.preventDefault();
  };
  const onClickCapture = (event) => {
    if (performance.now() >= suppressClickUntil || !event.target.closest("[data-note-id], [data-notebook-system-home-card]")) return;
    event.preventDefault();
    event.stopImmediatePropagation();
  };
  const onKeyDown = (event) => {
    const handle = event.target.closest("[data-notebook-drag-handle]");
    if (!handle) return;
    const card = handle.closest('[data-note-id][data-reorderable="true"], [data-notebook-system-home-card][data-reorderable="true"]');
    if (!keyboardState && (event.key === " " || event.key === "Enter")) {
      event.preventDefault();
      beginKeyboard(handle, card);
      return;
    }
    if (!keyboardState || keyboardState.handle !== handle) return;
    if (event.key === "Escape") {
      event.preventDefault();
      finishKeyboard(false);
      return;
    }
    if (event.key === " " || event.key === "Enter") {
      event.preventDefault();
      finishKeyboard(true);
      return;
    }
    if (!["ArrowLeft", "ArrowUp", "ArrowRight", "ArrowDown"].includes(event.key)) return;
    event.preventDefault();
    const cards = directCards(keyboardState.board);
    const index = cards.indexOf(card);
    const delta = event.key === "ArrowLeft" || event.key === "ArrowUp" ? -1 : 1;
    const nextIndex = Math.max(0, Math.min(cards.length - 1, index + delta));
    if (nextIndex === index) return;
    const before = captureRects(cards);
    const target = cards[nextIndex];
    if (delta < 0) target.before(card);
    else target.after(card);
    keyboardState.handle.focus({ preventScroll: true });
    card.scrollIntoView?.({ block: "nearest" });
    keyboardState.board.dispatchEvent(new CustomEvent("notebook:masonry-refresh", { bubbles: true }));
    playFlip(cards, before);
    announce(`Moved to position ${directCards(keyboardState.board).indexOf(card) + 1} of ${cards.length}.`);
  };
  shell.addEventListener("pointerdown", onPointerDown);
  shell.addEventListener("pointermove", onPointerMove, { passive: false });
  shell.addEventListener("touchmove", holdPage, { passive: false });
  document.addEventListener("contextmenu", onContextMenu);
  shell.addEventListener("pointerup", onPointerUp);
  shell.addEventListener("pointercancel", onPointerCancel);
  shell.addEventListener("click", onClickCapture, true);
  shell.addEventListener("keydown", onKeyDown);
  document.addEventListener("notebook:board-view-changed", refreshCards);
  const observer = new MutationObserver(refreshCards);
  shell.querySelectorAll(BOARD_SELECTOR).forEach((board) => observer.observe(board, { childList: true }));
  refreshCards();
  return {
    refresh: refreshCards,
    destroy() {
      finishPointerDrag(false);
      observer.disconnect();
      shell.removeEventListener("pointerdown", onPointerDown);
      shell.removeEventListener("pointermove", onPointerMove);
      shell.removeEventListener("touchmove", holdPage);
      document.removeEventListener("contextmenu", onContextMenu);
      shell.removeEventListener("pointerup", onPointerUp);
      shell.removeEventListener("pointercancel", onPointerCancel);
      shell.removeEventListener("click", onClickCapture, true);
      shell.removeEventListener("keydown", onKeyDown);
      document.removeEventListener("notebook:board-view-changed", refreshCards);
    }
  };
}
var BOARD_SELECTOR, OWNED_CARD_SELECTOR, SYSTEM_CARD_SELECTOR, CARD_SELECTOR, ALL_CARD_SELECTOR, DRAG_THRESHOLD_PX, CLICK_SLOP_PX, TOUCH_LONG_PRESS_MS, TOUCH_CANCEL_DISTANCE_PX, INSERTION_HYSTERESIS_PX, VISUAL_ROW_SORT_TOLERANCE_PX, VISUAL_ROW_MATCH_TOLERANCE_PX, EDGE_SCROLL_ZONE_PX, MAX_EDGE_SCROLL_PX, FLIP_DURATION_MS;
var init_notebook_drag_order = __esm({
  "wwwroot/js/notebook/notebook-drag-order.js"() {
    BOARD_SELECTOR = '[data-notebook-board="pinned"], [data-notebook-board="others"]';
    OWNED_CARD_SELECTOR = '[data-note-id][data-reorderable="true"]';
    SYSTEM_CARD_SELECTOR = '[data-notebook-system-home-card][data-reorderable="true"]';
    CARD_SELECTOR = `${OWNED_CARD_SELECTOR}, ${SYSTEM_CARD_SELECTOR}`;
    ALL_CARD_SELECTOR = "[data-note-id], [data-notebook-system-home-card]";
    DRAG_THRESHOLD_PX = 6;
    CLICK_SLOP_PX = 16;
    TOUCH_LONG_PRESS_MS = 300;
    TOUCH_CANCEL_DISTANCE_PX = 8;
    INSERTION_HYSTERESIS_PX = 10;
    VISUAL_ROW_SORT_TOLERANCE_PX = 8;
    VISUAL_ROW_MATCH_TOLERANCE_PX = 12;
    EDGE_SCROLL_ZONE_PX = 72;
    MAX_EDGE_SCROLL_PX = 18;
    FLIP_DURATION_MS = 150;
  }
});

// wwwroot/js/notebook/notebook-masonry-grid.js
function directItems(board) {
  return [...board.querySelectorAll(ITEM_SELECTOR)];
}
function numericStyle(value, fallback) {
  const parsed = Number.parseFloat(value);
  return Number.isFinite(parsed) ? parsed : fallback;
}
function calculateMasonrySpan(height, rowHeight = DEFAULT_ROW_HEIGHT, gap = DEFAULT_GAP, space = gap) {
  if (!Number.isFinite(height) || height <= 0) return 1;
  return Math.max(1, Math.ceil((height + Math.max(gap, space)) / (rowHeight + gap)));
}
function clearMasonry(items) {
  items.forEach((item) => {
    item.style.removeProperty("grid-row-end");
    item.style.removeProperty("min-height");
  });
}
function layoutMasonryBoard(board, shell = board?.closest?.(".notebook-shell")) {
  if (!board) return;
  const isGrid = shell?.dataset?.boardView !== "list";
  const useMasonry = isGrid && board.dataset.layout === "masonry";
  const items = directItems(board);
  if (!useMasonry) {
    clearMasonry(items);
    board.classList.remove("is-masonry-ready");
    return;
  }
  board.classList.add("is-masonry-ready");
  const style = getComputedStyle(board);
  board.style.minHeight = `${board.getBoundingClientRect().height}px`;
  layoutMeasuredItems(items, style);
  board.style.removeProperty("min-height");
}
function layoutMeasuredItems(items, style) {
  clearMasonry(items);
  if (style.gridAutoRows === "auto") return;
  const rowHeight = numericStyle(style.gridAutoRows, DEFAULT_ROW_HEIGHT);
  const rowGap = numericStyle(style.rowGap, DEFAULT_GAP);
  const space = Math.max(rowGap, numericStyle(style.columnGap, rowGap));
  const heights = items.map((item) => item.getBoundingClientRect().height);
  items.forEach((item, index) => {
    const span = calculateMasonrySpan(heights[index], rowHeight, rowGap, space);
    item.style.gridRowEnd = `span ${span}`;
    if (heights[index] > 0) item.style.minHeight = `${span * (rowHeight + rowGap) - space}px`;
  });
}
function initNotebookMasonryGrid(shell, options = {}) {
  if (!shell) return null;
  const windowRef = options.windowRef || window;
  const boards = () => [...shell.querySelectorAll(BOARD_SELECTOR2)];
  let frame = 0;
  let cardObserver = null;
  const run = () => {
    frame = 0;
    boards().forEach((board) => layoutMasonryBoard(board, shell));
  };
  const schedule = () => {
    if (frame) return;
    frame = windowRef.requestAnimationFrame(run);
  };
  const observeCards = () => {
    if (!cardObserver || shell.dataset.boardView === "list") return;
    cardObserver.disconnect();
    boards().forEach((board) => directItems(board).forEach((item) => {
      cardObserver.observe(item);
      [...item.children].forEach((child) => cardObserver.observe(child));
    }));
  };
  if ("ResizeObserver" in windowRef) {
    cardObserver = new windowRef.ResizeObserver(schedule);
  }
  const boardObserver = new MutationObserver(() => {
    observeCards();
    schedule();
  });
  boards().forEach((board) => boardObserver.observe(board, { childList: true, subtree: true }));
  const onImageLoad = (event) => {
    if (event.target instanceof HTMLImageElement && event.target.closest(BOARD_SELECTOR2)) schedule();
  };
  const onBoardView = () => {
    observeCards();
    schedule();
  };
  const onExplicitRefresh = () => schedule();
  shell.addEventListener("load", onImageLoad, true);
  shell.addEventListener("notebook:masonry-refresh", onExplicitRefresh);
  document.addEventListener("notebook:board-view-changed", onBoardView);
  windowRef.addEventListener("resize", schedule, { passive: true });
  observeCards();
  schedule();
  return {
    refresh: schedule,
    destroy() {
      if (frame) windowRef.cancelAnimationFrame(frame);
      cardObserver?.disconnect();
      boardObserver.disconnect();
      shell.removeEventListener("load", onImageLoad, true);
      shell.removeEventListener("notebook:masonry-refresh", onExplicitRefresh);
      document.removeEventListener("notebook:board-view-changed", onBoardView);
      windowRef.removeEventListener("resize", schedule);
    }
  };
}
var BOARD_SELECTOR2, ITEM_SELECTOR, DEFAULT_ROW_HEIGHT, DEFAULT_GAP;
var init_notebook_masonry_grid = __esm({
  "wwwroot/js/notebook/notebook-masonry-grid.js"() {
    BOARD_SELECTOR2 = "[data-notebook-board]";
    ITEM_SELECTOR = [
      ":scope > [data-note-id]",
      ":scope > [data-notebook-system-home-card]",
      ":scope > .notebook-card-placeholder"
    ].join(", ");
    DEFAULT_ROW_HEIGHT = 8;
    DEFAULT_GAP = 12;
  }
});

// wwwroot/js/notebook/notebook-rail-sheet.js
function copyItem(item) {
  const copy = item.cloneNode(true);
  copy.querySelectorAll("[data-notebook-count]").forEach((node) => node.removeAttribute("data-notebook-count"));
  return copy;
}
function header(documentRef, { text, id, className, action, label, onAction }) {
  const row = documentRef.createElement("div");
  row.className = `notebook-rail-sheet__header ${className || ""}`.trim();
  const title = documentRef.createElement("h2");
  title.textContent = text;
  if (id) title.id = id;
  const button = documentRef.createElement("button");
  button.type = "button";
  button.textContent = action;
  if (label) button.setAttribute("aria-label", label);
  button.addEventListener("click", onAction);
  row.append(title, button);
  return row;
}
function initNotebookRailSheet(shell, { openLabelManager } = {}) {
  const rail = shell?.querySelector(".notebook-rail");
  const sheet = shell?.querySelector("[data-notebook-rail-sheet]");
  const opener = rail?.querySelector("[data-notebook-rail-more]");
  if (!rail || !sheet || !opener) return null;
  const documentRef = shell.ownerDocument;
  const render = () => {
    const items = [...rail.children].filter((node) => node.matches("a.notebook-rail__item") && !node.hidden).map(copyItem);
    const isStorage = (item) => /[?&]view=(archive|completed|trash)\b/i.test(item.getAttribute("href") || "");
    const labels = [...rail.querySelectorAll(".notebook-rail__item--label")].map(copyItem);
    sheet.replaceChildren(
      header(documentRef, { text: "Notebook", id: "notebook-rail-sheet-title", action: "Close", onAction: () => sheet.close() }),
      ...items.filter((item) => !isStorage(item)),
      header(documentRef, {
        text: "Labels",
        className: "notebook-rail-sheet__header--labels",
        action: labels.length ? "Edit" : "Create",
        label: labels.length ? "Edit labels" : "Create label",
        onAction: () => {
          sheet.close();
          openLabelManager?.();
        }
      }),
      ...labels,
      documentRef.createElement("hr"),
      ...items.filter(isStorage)
    );
  };
  opener.addEventListener("click", () => {
    render();
    sheet.showModal();
  });
  sheet.addEventListener("click", (event) => {
    if (event.target === sheet) sheet.close();
  });
  return { render };
}
var init_notebook_rail_sheet = __esm({
  "wwwroot/js/notebook/notebook-rail-sheet.js"() {
  }
});

// wwwroot/js/notebook/notebook-collaborators.js
function initNotebookCollaborators(root, options = {}) {
  const dialog = root?.querySelector("[data-notebook-collaborators-dialog]");
  if (!dialog) return null;
  const panel = dialog.querySelector(".notebook-collaborators-dialog__panel");
  const list = dialog.querySelector("[data-collaborator-list]");
  const empty = dialog.querySelector("[data-collaborators-empty]");
  const management = dialog.querySelector("[data-collaborators-management]");
  const intro = dialog.querySelector("[data-collaborators-intro]");
  const search = dialog.querySelector("[data-collaborator-search]");
  const searchWrap = dialog.querySelector("[data-collaborators-search-wrap]");
  const results = dialog.querySelector("[data-collaborator-search-results]");
  const spinner = dialog.querySelector("[data-collaborator-search-spinner]");
  const status = dialog.querySelector("[data-collaborators-status]");
  const sharePanel = dialog.querySelector("[data-collaborator-share-panel]");
  const shareAvatar = dialog.querySelector("[data-share-avatar]");
  const shareName = dialog.querySelector("[data-share-name]");
  const shareEmail = dialog.querySelector("[data-share-email]");
  const shareRole = dialog.querySelector("[data-share-role]");
  const shareConfirm = dialog.querySelector("[data-share-confirm]");
  let activeCard = null;
  let opener = null;
  let currentItem = null;
  let selectedUser = null;
  let searchTimer = 0;
  let searchController = null;
  let busy = false;
  const setStatus = (message = "") => {
    status.textContent = message;
  };
  const canManage = () => Boolean(currentItem?.canManageCollaborators ?? String(currentItem?.accessLevel || activeCard?.dataset?.accessLevel || "").toLowerCase() === "owner");
  function clearSearchResults() {
    results.hidden = true;
    results.replaceChildren();
  }
  function clearSelection({ preserveSearch = false } = {}) {
    selectedUser = null;
    sharePanel.hidden = true;
    shareConfirm.disabled = false;
    shareRole.value = "Viewer";
    if (!preserveSearch) search.value = "";
  }
  function returnFocus() {
    if (opener?.isConnected && !opener.closest("details:not([open])")) opener.focus();
    if (opener && document.activeElement === opener) return;
    const id = activeCard?.dataset?.noteId;
    const card = id ? [...document.querySelectorAll("[data-notebook-card-id]")].find((item) => item.dataset.notebookCardId === id) : null;
    card?.querySelector('[data-action="open-note"]')?.focus();
  }
  function close() {
    clearTimeout(searchTimer);
    searchController?.abort();
    dialog.hidden = true;
    document.body.classList.remove("notebook-dialog-open");
    returnFocus();
    opener = null;
    clearSearchResults();
    clearSelection();
    setStatus("");
    activeCard = null;
    currentItem = null;
    busy = false;
  }
  function render(rows) {
    list.replaceChildren();
    const collaborators = Array.isArray(rows) ? rows : [];
    const nonOwners = collaborators.filter((row) => !row.isOwner);
    empty.hidden = nonOwners.length > 0;
    collaborators.forEach((row) => {
      const item = document.createElement("div");
      item.className = "notebook-collaborator-row";
      const role = normaliseRole(row.role);
      const permission = row.isOwner ? '<span class="notebook-collaborator-role">Owner</span>' : canManage() ? `<label class="notebook-collaborator-role-control"><span class="visually-hidden">Permission for ${escapeHtml3(row.displayName)}</span><select data-collaborator-role="${escapeHtml3(row.userId)}" data-current-role="${role}" aria-label="Permission for ${escapeHtml3(row.displayName)}"><option value="Viewer" ${role === "Viewer" ? "selected" : ""}>View only</option><option value="Editor" ${role === "Editor" ? "selected" : ""}>Can edit</option></select></label>` : `<span class="notebook-collaborator-role">${roleLabel(role)}</span>`;
      item.innerHTML = `
        <span class="notebook-collaborator-avatar">${escapeHtml3(row.initials || initials(row.displayName))}</span>
        <span class="notebook-collaborator-row__identity"><strong>${escapeHtml3(row.displayName)}</strong><small>${escapeHtml3(row.email)}</small></span>
        ${permission}
        ${!row.isOwner && canManage() ? `<button type="button" class="notebook-dialog-icon text-danger" data-remove-collaborator="${escapeHtml3(row.userId)}" aria-label="Remove ${escapeHtml3(row.displayName)}" title="Remove collaborator"><i class="bi bi-x-circle"></i></button>` : ""}`;
      list.appendChild(item);
    });
    management.hidden = !canManage();
    searchWrap.hidden = !canManage();
    intro.textContent = canManage() ? "Share this note and control whether each person can edit or only view it." : "People who currently have access to this note.";
  }
  async function refresh() {
    const rows = await NotebookApi.getCollaborators(currentItem.id);
    currentItem.collaborators = rows;
    render(rows);
  }
  async function open(card) {
    activeCard = card;
    opener = document.activeElement;
    dialog.hidden = false;
    document.body.classList.add("notebook-dialog-open");
    panel.focus?.();
    clearSelection();
    clearSearchResults();
    setStatus("Loading collaborators…");
    try {
      currentItem = await NotebookApi.getItem(card.dataset.noteId);
      await refresh();
      setStatus("");
      if (canManage()) search.focus();
    } catch (error) {
      setStatus(error?.message || "Unable to load collaborators.");
      options.showError?.(error?.message || "Unable to load collaborators.");
    }
  }
  async function reconcile(response) {
    const updated = requireMutationItem(response);
    updateCardConcurrencyState(activeCard, updated);
    await reconcileMutation({
      response,
      board: options.board,
      view: options.view,
      getCardHtml: NotebookApi.getCardHtml,
      applyCounts: options.applyCounts,
      preservePosition: true,
      showGlobalError: options.showError,
      existingCard: activeCard
    });
    activeCard = document.querySelector(`[data-note-id="${updated.id}"]`) || activeCard;
    currentItem = updated;
    options.onItemUpdated?.(updated);
    await refresh();
  }
  function selectSearchResult(row) {
    selectedUser = row;
    shareAvatar.textContent = row.initials || initials(row.displayName);
    shareName.textContent = row.displayName || "PRISM user";
    shareEmail.textContent = row.email || "";
    shareRole.value = "Viewer";
    sharePanel.hidden = false;
    clearSearchResults();
    shareRole.focus();
  }
  search.addEventListener("input", () => {
    clearTimeout(searchTimer);
    searchController?.abort();
    clearSelection({ preserveSearch: true });
    clearSearchResults();
    const query = search.value.trim();
    if (query.length < 2 || !currentItem || !canManage()) return;
    searchTimer = setTimeout(async () => {
      searchController = new AbortController();
      spinner.hidden = false;
      try {
        const rows = await NotebookApi.searchCollaborators(currentItem.id, query, { signal: searchController.signal });
        results.replaceChildren();
        rows.forEach((row) => {
          const button = document.createElement("button");
          button.type = "button";
          button.className = "notebook-collaborator-result";
          button.dataset.selectCollaborator = row.userId;
          button.innerHTML = `<span class="notebook-collaborator-avatar">${escapeHtml3(row.initials || initials(row.displayName))}</span><span><strong>${escapeHtml3(row.displayName)}</strong><small>${escapeHtml3(row.email)}</small></span><i class="bi bi-chevron-right"></i>`;
          button.addEventListener("click", () => selectSearchResult(row));
          results.appendChild(button);
        });
        if (!rows.length) results.innerHTML = '<p class="notebook-collaborator-result-empty">No matching active PRISM users.</p>';
        results.hidden = false;
      } catch (error) {
        if (error?.code !== "notebook_request_aborted") options.showError?.(error?.message || "User search failed.");
      } finally {
        spinner.hidden = true;
        searchController = null;
      }
    }, 250);
  });
  const onLatest = (run) => withLatestVersion({ dataset: { noteId: currentItem.id, version: currentItem.version } }, run, NotebookApi.getItem);
  shareConfirm.addEventListener("click", async () => {
    if (!selectedUser || !currentItem || busy) return;
    busy = true;
    shareConfirm.disabled = true;
    setStatus(`Sharing with ${selectedUser.displayName}…`);
    try {
      await reconcile(await onLatest((version) => NotebookApi.addCollaborator(currentItem.id, selectedUser.userId, shareRole.value, version)));
      setStatus(`${selectedUser.displayName} now has ${roleLabel(shareRole.value).toLowerCase()} access.`);
      clearSelection();
      search.focus();
    } catch (error) {
      setStatus("");
      options.showError?.(error?.message || "Collaborator could not be added.");
    } finally {
      busy = false;
      shareConfirm.disabled = false;
    }
  });
  dialog.querySelector("[data-share-cancel]")?.addEventListener("click", () => {
    clearSelection();
    clearSearchResults();
    search.focus();
  });
  list.addEventListener("change", async (event) => {
    const select = event.target.closest("[data-collaborator-role]");
    if (!select || !currentItem || busy) return;
    const previousRole = select.dataset.currentRole || "Viewer";
    if (select.value === previousRole) return;
    busy = true;
    select.disabled = true;
    setStatus("Changing permission…");
    try {
      await reconcile(await onLatest((version) => NotebookApi.updateCollaboratorRole(currentItem.id, select.dataset.collaboratorRole, select.value, version)));
      setStatus(`Permission changed to ${roleLabel(select.value)}.`);
    } catch (error) {
      select.value = previousRole;
      setStatus("");
      options.showError?.(error?.message || "Permission could not be changed.");
    } finally {
      busy = false;
      select.disabled = false;
    }
  });
  list.addEventListener("click", async (event) => {
    const remove = event.target.closest("[data-remove-collaborator]");
    if (!remove || !currentItem || busy) return;
    const name = remove.closest(".notebook-collaborator-row")?.querySelector("strong")?.textContent?.trim() || "This person";
    const confirmed = await confirmNotebookAction({
      title: `Remove ${name}?`,
      message: `${name} will immediately lose access to this shared note.`,
      confirmText: "Remove",
      tone: "danger"
    });
    if (!confirmed) return;
    busy = true;
    remove.disabled = true;
    setStatus(`Removing ${name}…`);
    try {
      await reconcile(await onLatest((version) => NotebookApi.removeCollaborator(currentItem.id, remove.dataset.removeCollaborator, version)));
      setStatus(`${name} no longer has access.`);
    } catch (error) {
      setStatus("");
      options.showError?.(error?.message || "Collaborator could not be removed.");
    } finally {
      busy = false;
      remove.disabled = false;
    }
  });
  dialog.addEventListener("click", (event) => {
    if (event.target.closest("[data-collaborators-close]")) close();
  });
  document.addEventListener("keydown", (event) => {
    if (event.key !== "Escape" || dialog.hidden || document.querySelector("dialog[open]")) return;
    event.preventDefault();
    close();
  });
  return { open, close };
}
function initials(value) {
  return String(value || "").trim().split(/\s+/).filter(Boolean).slice(0, 2).map((part) => part[0]?.toUpperCase()).join("");
}
var escapeHtml3, normaliseRole, roleLabel;
var init_notebook_collaborators = __esm({
  "wwwroot/js/notebook/notebook-collaborators.js"() {
    init_notebook_api();
    init_notebook_reconcile();
    init_notebook_confirm_dialog();
    escapeHtml3 = (value) => String(value || "").replace(/[&<>"']/g, (character) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[character]);
    normaliseRole = (role) => String(role).toLowerCase() === "viewer" || Number(role) === 1 ? "Viewer" : "Editor";
    roleLabel = (role) => normaliseRole(role) === "Viewer" ? "View only" : "Can edit";
  }
});

// wwwroot/js/notebook/notebook-app.js
function renderNotebookLabelNavigation(shell, labels = []) {
  if (!shell) return;
  const safeLabels = Array.isArray(labels) ? labels : [];
  const rail = shell.querySelector("[data-notebook-label-rail]");
  if (rail) {
    rail.innerHTML = "";
    const currentTag = new URL(location.href).searchParams.get("tag");
    safeLabels.forEach((label) => {
      const link = document.createElement("a");
      link.href = `/Notebook?view=labels&tag=${encodeURIComponent(label.name)}`;
      link.className = "notebook-rail__item notebook-rail__item--label";
      if (currentTag && currentTag.toLocaleLowerCase() === String(label.name).toLocaleLowerCase()) {
        link.classList.add("is-active");
      }
      const count = Number(label.count || 0);
      link.innerHTML = `<i class="bi bi-tag" aria-hidden="true"></i><span>${escapeLabelHtml(label.name)}</span><b>${count > 0 ? count : ""}</b>`;
      rail.appendChild(link);
    });
  }
  const group = shell.querySelector("[data-notebook-label-group]");
  if (group) group.hidden = safeLabels.length === 0;
  const create = shell.querySelector("[data-notebook-label-create]");
  if (create) create.hidden = safeLabels.length !== 0;
  const directory = shell.querySelector("[data-notebook-label-directory-list]");
  if (directory) {
    directory.innerHTML = "";
    safeLabels.forEach((label) => {
      const link = document.createElement("a");
      link.href = `/Notebook?view=labels&tag=${encodeURIComponent(label.name)}`;
      link.innerHTML = `<i class="bi bi-tag"></i>${escapeLabelHtml(label.name)} <span>${Number(label.count || 0)}</span>`;
      directory.appendChild(link);
    });
  }
  const empty = shell.querySelector("[data-notebook-label-directory-empty]");
  if (empty) empty.hidden = safeLabels.length !== 0;
}
function parseCardLabels(card) {
  try {
    return JSON.parse(card?.dataset?.labels || "[]");
  } catch {
    return [];
  }
}
function isNotebookSystemCard(card) {
  return Boolean(card?.dataset?.notebookSystemCard);
}
function applySystemCardColour(card, colorKey) {
  if (!card) return;
  const resolved = normaliseNotebookColour(colorKey);
  [...card.classList].filter((name) => name.startsWith("notebook-card-color-")).forEach((name) => card.classList.remove(name));
  card.classList.add(`notebook-card-color-${resolved}`);
  card.querySelectorAll("[data-colour-choice]").forEach((choice) => {
    const selected = normaliseNotebookColour(choice.dataset.colourChoice) === resolved;
    choice.classList.toggle("is-selected", selected);
    choice.setAttribute("aria-checked", String(selected));
  });
}
function renderCardTags(card, labels = []) {
  const root = card?.querySelector?.("[data-system-card-tags], .notebook-card-tags");
  if (!root) return;
  const values = Array.isArray(labels) ? labels.filter(Boolean) : [];
  root.innerHTML = "";
  values.slice(0, 3).forEach((label) => {
    const link = document.createElement("a");
    link.className = "notebook-tag-chip";
    link.href = `/Notebook?view=labels&tag=${encodeURIComponent(label)}`;
    link.setAttribute("aria-label", `Open label ${label}`);
    link.textContent = label;
    root.appendChild(link);
  });
  if (values.length > 3) {
    const more = document.createElement("span");
    more.className = "notebook-tag-chip";
    more.textContent = `+${values.length - 3}`;
    root.appendChild(more);
  }
  root.hidden = values.length === 0;
}
function renderSystemHomeControl(card, showInHome) {
  const host = card?.querySelector?.("[data-system-home-control]");
  if (!host || card.dataset.notebookSystemHomeCard) return;
  host.innerHTML = "";
  if (!showInHome) {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "notebook-system-home-toggle";
    button.dataset.action = "system-add-home";
    button.title = "Add this live PRISM note to All Notes";
    button.innerHTML = '<i class="bi bi-journal-plus" aria-hidden="true"></i><span>Add to My Notebook</span>';
    host.appendChild(button);
    return;
  }
  const details = document.createElement("details");
  details.className = "notebook-card-more";
  details.innerHTML = `
    <summary class="notebook-action-button" aria-label="More actions" aria-expanded="false"><i class="bi bi-three-dots"></i></summary>
    <div class="notebook-card-more__menu" role="menu">
      <button type="button" role="menuitem" data-action="system-remove-home">
        <i class="bi bi-journal-minus" aria-hidden="true"></i> Remove from My Notebook
      </button>
    </div>`;
  host.appendChild(details);
}
function applySystemPreference(card, preference) {
  if (!card || !preference) return;
  card.dataset.systemShowHome = String(Boolean(preference.showInHome));
  card.dataset.systemIsPinned = String(Boolean(preference.isPinned));
  card.dataset.systemHomePosition = String(Number(preference.homePosition || 0));
  card.dataset.systemPreferenceVersion = preference.version || "";
  card.dataset.labels = JSON.stringify(Array.isArray(preference.labels) ? preference.labels : []);
  applySystemCardColour(card, preference.colorKey || "white");
  renderCardTags(card, preference.labels || []);
  const showInHome = Boolean(preference.showInHome);
  const homeState = card.querySelector("[data-system-home-state]");
  if (homeState) homeState.hidden = !showInHome;
  renderSystemHomeControl(card, showInHome);
  card.classList.toggle("is-system-pinned", Boolean(preference.isPinned));
  const pinState = card.querySelector("[data-system-pin-state]");
  if (pinState) pinState.hidden = !Boolean(preference.isPinned);
  const pin = card.querySelector('[data-action="system-pin-note"]');
  if (pin) {
    const pinned = Boolean(preference.isPinned);
    pin.classList.toggle("is-active", pinned);
    pin.title = pinned ? "Unpin" : "Pin";
    pin.setAttribute("aria-label", pinned ? "Unpin system note" : "Pin system note");
    const icon = pin.querySelector("i");
    if (icon) icon.className = `bi ${pinned ? "bi-pin-angle-fill" : "bi-pin-angle"}`;
  }
}
function escapeLabelHtml(value) {
  return String(value || "").replace(/[&<>'"]/g, (character) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "'": "&#39;", '"': "&quot;" })[character]);
}
async function updateSystemPreferenceWithSingleRetry(key, payload) {
  try {
    return await NotebookApi.updateSystemItemPreference(key, payload);
  } catch (error) {
    if (error?.status === 409) return NotebookApi.updateSystemItemPreference(key, payload);
    throw error;
  }
}
function initNotebookLabelGroup(shell) {
  const group = shell.querySelector("[data-notebook-label-group]");
  const toggle = group?.querySelector("[data-notebook-label-group-toggle]");
  const list = group?.querySelector("[data-notebook-label-rail]");
  if (!group || !toggle || !list) return;
  const apply = (collapsed) => {
    group.dataset.collapsed = String(collapsed);
    toggle.setAttribute("aria-expanded", String(!collapsed));
    list.hidden = collapsed;
  };
  let stored = false;
  try {
    stored = localStorage.getItem(LABEL_GROUP_STORAGE_KEY) === "true";
  } catch {
    stored = false;
  }
  apply(stored && String(shell.dataset.view || "").toLowerCase() !== "labels");
  toggle.addEventListener("click", () => {
    const collapsed = group.dataset.collapsed !== "true";
    apply(collapsed);
    try {
      localStorage.setItem(LABEL_GROUP_STORAGE_KEY, String(collapsed));
    } catch {
    }
  });
}
function initNotebookApp() {
  const shell = document.querySelector(".notebook-shell");
  if (!shell) return;
  initNotebookConfirmDialog();
  initNotebookToastRegion();
  const view = new URL(location.href).searchParams.get("view") || "home";
  const board = createNotebookBoard(shell);
  let composer;
  const showGlobalError = (message) => {
    const text = message || "Notebook action failed.";
    if (!showNotebookToast({ message: text, tone: "error", duration: 0 })) shell.dataset.error = text;
  };
  const UNDO_TOAST_MS = 6e3;
  const rememberCardPlace = (card) => ({ board: card?.parentElement || null, next: card?.nextElementSibling || null });
  const syncEmptyTrashButton = () => {
    const button = document.querySelector("[data-empty-notebook-trash]");
    if (button) button.hidden = !shell.querySelector("[data-notebook-board] [data-note-id]");
  };
  function restoreCardPlace(id, place) {
    const restored = board.findCard(id);
    if (!restored || !place?.board?.isConnected) return;
    const next = place.next?.isConnected && place.next.parentElement === place.board ? place.next : null;
    place.board.insertBefore(restored, next);
    board.refreshSectionVisibility();
    board.refreshEmptyState();
    syncEmptyTrashButton();
  }
  function offerUndo({ message, id, place, undo }) {
    showNotebookToast({
      message,
      actionText: "Undo",
      duration: UNDO_TOAST_MS,
      onAction: async () => {
        try {
          const restored = await undo();
          applyCounts(restored?.counts);
          const response = view === "trash" ? { ...restored, cardHtml: null } : restored;
          await reconcileMutation({ response, board, view, getCardHtml: NotebookApi.getCardHtml, applyCounts, preservePosition: false, prepend: true, showGlobalError });
          restoreCardPlace(id, place);
        } catch (error) {
          showGlobalError(error?.message || "Undo failed.");
        }
      }
    });
  }
  const systemSharedCount = Math.max(0, Number.parseInt(shell.dataset.systemSharedCount || "0", 10) || 0);
  let systemHomeCount = Math.max(0, Number.parseInt(shell.dataset.systemHomeCount || "0", 10) || 0);
  const applyCounts = (counts) => {
    if (!counts) return;
    Object.entries(counts).forEach(([key, value]) => {
      const numericValue = Number(value) || 0;
      const normalizedKey = key.toLowerCase();
      const displayValue = normalizedKey === "shared" ? numericValue + systemSharedCount : normalizedKey === "home" ? numericValue + systemHomeCount : numericValue;
      shell.querySelectorAll(`[data-notebook-count="${key}"]`).forEach((el) => {
        el.textContent = displayValue > 0 || !el.closest(".notebook-rail") ? String(displayValue) : "";
        if (key.toLowerCase() === "overdue") {
          const isCurrentView = String(shell.dataset.view || "").toLowerCase() === "overdue";
          el.closest(".notebook-rail__item")?.toggleAttribute("hidden", displayValue <= 0 && !isCurrentView);
        }
      });
    });
  };
  const refreshCounts = async () => applyCounts(await NotebookApi.getCounts());
  const labels = hydrateNotebookLabelCatalog(document);
  const editor = initNotebookEditor(board, view, { shell, showGlobalError, applyCounts, onOpen: (item, modal) => renderEditorMoreMenu(item, modal) });
  function fillEditorMoreMenu(item, more, menu) {
    const card = item?.id ? board.findCard(item.id) : null;
    const sources = card ? [...card.querySelectorAll('[data-action="complete-note"], .notebook-card-more__menu > [data-action], .notebook-card-more__menu > .notebook-menu-separator')] : [];
    const entries = [];
    sources.forEach((source, index) => {
      if (source.classList.contains("notebook-menu-separator")) {
        if (entries.length && index < sources.length - 1) entries.push(Object.assign(document.createElement("span"), { className: "notebook-menu-separator" }));
        return;
      }
      const button = document.createElement("button");
      button.type = "button";
      button.setAttribute("role", "menuitem");
      button.dataset.editorAction = source.dataset.action;
      button.textContent = source.dataset.action === "complete-note" ? "Mark as done" : source.textContent.trim();
      if (source.classList.contains("text-danger")) button.classList.add("text-danger");
      entries.push(button);
    });
    menu.replaceChildren(...entries);
    more.hidden = !entries.some((entry) => entry.tagName === "BUTTON");
  }
  function renderEditorMoreMenu(item, modal) {
    const more = modal?.querySelector("[data-notebook-editor-more]");
    const menu = more?.querySelector("[data-notebook-editor-more-menu]");
    if (!more || !menu) return;
    more.removeAttribute("open");
    fillEditorMoreMenu(item, more, menu);
    if (!more.dataset.positionBound) {
      more.dataset.positionBound = "true";
      more.addEventListener("toggle", () => {
        if (!more.open) return;
        fillEditorMoreMenu(editor.getCurrentItem?.(), more, menu);
        const anchor = more.querySelector("summary").getBoundingClientRect();
        menu.style.position = "fixed";
        menu.style.top = `${Math.round(anchor.bottom + 6)}px`;
        menu.style.right = `${Math.round(document.documentElement.clientWidth - anchor.right)}px`;
      });
      more.closest(".notebook-modal__dialog")?.addEventListener("scroll", () => more.removeAttribute("open"), { passive: true });
    }
  }
  document.addEventListener("click", async (event) => {
    const choice = event.target.closest("[data-notebook-editor-more-menu] [data-editor-action]");
    const more = document.querySelector("[data-notebook-editor-more][open]");
    if (more && !event.target.closest("[data-notebook-editor-more]")) more.removeAttribute("open");
    if (!choice) return;
    event.preventDefault();
    choice.closest("details")?.removeAttribute("open");
    const id = editor.getCurrentItem?.()?.id;
    await editor.requestClose();
    if (!id || editor.isOpen()) return;
    board.findCard(id)?.querySelector(`[data-action="${CSS.escape(choice.dataset.editorAction)}"]`)?.click();
  });
  const labelsOfThisPage = () => {
    const tag = new URL(location.href).searchParams.get("tag")?.trim();
    if (!tag) return [];
    return [getNotebookLabelCatalog().find((label) => label.name.toLocaleLowerCase() === tag.toLocaleLowerCase())?.name ?? tag];
  };
  const createEditor = initNotebookCreateEditor(board, view, { shell, showGlobalError, applyCounts, showToast: showNotebookToast });
  const labelManager = initNotebookLabelManager(document.querySelector("[data-notebook-label-manager]"), {
    showGlobalError,
    onCatalogChange: (labels2) => renderNotebookLabelNavigation(shell, labels2)
  });
  document.querySelectorAll("[data-open-label-manager]").forEach((button) => button.addEventListener("click", () => labelManager?.open()));
  initNotebookRailSheet(shell, { openLabelManager: () => labelManager?.open() });
  if (shell.dataset.openLabelManagerOnLoad === "true") {
    queueMicrotask(() => labelManager?.open());
  }
  let activeLabelCard = null;
  const cardLabelPicker = initNotebookLabelPicker(
    document.querySelector("[data-notebook-card-label-host] [data-notebook-label-picker]"),
    {
      value: [],
      onError: (error) => showGlobalError(error?.message || "Unable to create the label."),
      onChange: async (labels2) => {
        const card = activeLabelCard;
        if (!card) return;
        if (isNotebookSystemCard(card)) {
          const key = card.dataset.systemItemKey || card.dataset.notebookSystemCard;
          const response = await updateSystemPreferenceWithSingleRetry(key, { labels: labels2 });
          applySystemPreference(card, response?.preference);
          const catalogue = await refreshNotebookLabelCatalog();
          renderNotebookLabelNavigation(shell, catalogue);
          return;
        }
        if (!card.dataset.noteId) return;
        const apply = async (version) => {
          const response = await NotebookApi.setLabels(card.dataset.noteId, labels2, version);
          const updated = requireMutationItem(response);
          updateCardConcurrencyState(card, updated);
          await reconcileMutation({
            response,
            board,
            view,
            getCardHtml: NotebookApi.getCardHtml,
            applyCounts,
            preservePosition: true,
            showGlobalError,
            existingCard: card
          });
          editor.syncExternalUpdate?.(updated);
          activeLabelCard = shell.querySelector(`[data-note-id="${updated.id}"]`) ?? card;
          const catalogue = await refreshNotebookLabelCatalog();
          renderNotebookLabelNavigation(shell, catalogue);
        };
        try {
          await apply(card.dataset.version);
        } catch (error) {
          if (error?.status === 409 && await confirmNotebookAction({ title: "Apply labels to the latest version?", message: "This note changed elsewhere. Your selected labels can be applied to the latest saved version.", confirmText: "Apply labels", tone: "warning" })) {
            const latest = error.currentItem ?? await NotebookApi.getItem(card.dataset.noteId);
            await apply(latest.version);
            return;
          }
          throw error;
        }
      }
    }
  );
  document.addEventListener("notebook:label-replaced", (event) => {
    const { from, to } = event.detail || {};
    shell.querySelectorAll("[data-note-id][data-labels]").forEach((card) => {
      const labels2 = parseCardLabels(card);
      if (!labels2.some((name) => name.toLocaleLowerCase() === String(from).toLocaleLowerCase())) return;
      const next = replaceLabelName(labels2, from, to);
      card.dataset.labels = JSON.stringify(next);
      renderCardTags(card, next);
    });
    shell.querySelector("[data-notebook-board]")?.dispatchEvent(new CustomEvent("notebook:masonry-refresh", { bubbles: true }));
  });
  document.addEventListener("notebook:labels-changed", async (event) => {
    const nextLabels = Array.isArray(event.detail?.labels) ? event.detail.labels : [];
    renderNotebookLabelNavigation(shell, nextLabels);
    const cards = [...shell.querySelectorAll("[data-notebook-system-card]")];
    if (cards.length === 0) return;
    const key = cards[0].dataset.systemItemKey || cards[0].dataset.notebookSystemCard;
    if (!key) return;
    try {
      const response = await NotebookApi.getSystemItemPreference(key);
      cards.forEach((card) => applySystemPreference(card, response?.preference));
    } catch {
    }
  });
  renderNotebookLabelNavigation(shell, labels);
  initNotebookLabelGroup(shell);
  composer = initNotebookComposer(shell.querySelector("[data-notebook-composer]"), board, view, { showGlobalError, applyCounts });
  const storageKey = "prism.notebook.view";
  const legacyStorageKeys = ["notebook.boardView", "notebook-board-view"];
  const viewButtons = [...shell.querySelectorAll("[data-notebook-view]")];
  const storedView = localStorage.getItem(storageKey) || legacyStorageKeys.map((key) => localStorage.getItem(key)).find(Boolean) || shell.dataset.boardView || "grid";
  legacyStorageKeys.forEach((key) => localStorage.removeItem(key));
  function applyBoardView(next) {
    const selected = next === "list" ? "list" : "grid";
    shell.dataset.boardView = selected;
    localStorage.setItem(storageKey, selected);
    viewButtons.forEach((button) => {
      const active = button.dataset.notebookView === selected;
      button.classList.toggle("is-active", active);
      button.setAttribute("aria-pressed", String(active));
    });
    document.dispatchEvent(new CustomEvent("notebook:board-view-changed", { detail: { view: selected } }));
  }
  viewButtons.forEach((button) => button.addEventListener("click", () => applyBoardView(button.dataset.notebookView)));
  applyBoardView(storedView);
  const masonryGrid = initNotebookMasonryGrid(shell);
  const dragOrder = initNotebookDragOrder(shell, board, { api: NotebookApi, showError: showGlobalError, showToast: showNotebookToast });
  const collaborators = initNotebookCollaborators(document, { board, view, applyCounts, showError: showGlobalError, onItemUpdated: (updated) => editor.syncExternalUpdate?.(updated) });
  const resetSystemColourPopoverPosition = (picker) => {
    if (!picker?.closest?.("[data-notebook-system-card]")) return;
    const popover = picker.querySelector("[data-colour-picker-popover]");
    if (!popover) return;
    ["left", "right", "top", "bottom"].forEach((property) => popover.style.removeProperty(property));
    delete popover.dataset.floatingPlacement;
  };
  const positionSystemColourPopover = (picker) => {
    const card = picker?.closest?.("[data-notebook-system-card]");
    const popover = picker?.querySelector?.("[data-colour-picker-popover]");
    const toggle = picker?.querySelector?.("[data-colour-picker-toggle]");
    if (!card || !popover || !toggle || popover.hidden) return;
    if (window.matchMedia?.("(max-width: 700px)").matches) {
      resetSystemColourPopoverPosition(picker);
      return;
    }
    resetSystemColourPopoverPosition(picker);
    const pickerRect = picker.getBoundingClientRect();
    const popoverRect = popover.getBoundingClientRect();
    const mainRect = shell.querySelector(".notebook-main")?.getBoundingClientRect();
    const viewportGutter = 12;
    const contentGutter = 8;
    const gap = 8;
    const leftBound = Math.max(viewportGutter, (mainRect?.left ?? 0) + contentGutter);
    const rightBound = Math.min(window.innerWidth - viewportGutter, (mainRect?.right ?? window.innerWidth) - contentGutter);
    const topBound = viewportGutter;
    const bottomBound = window.innerHeight - viewportGutter;
    const maxLeft = Math.max(leftBound, rightBound - popoverRect.width);
    const clamp = (value, minimum, maximum) => Math.min(Math.max(value, minimum), maximum);
    const preferredLeft = pickerRect.right - popoverRect.width;
    const globalLeft = clamp(preferredLeft, leftBound, maxLeft);
    const aboveTop = pickerRect.top - popoverRect.height - gap;
    const belowTop = pickerRect.bottom + gap;
    const canOpenAbove = aboveTop >= topBound;
    const canOpenBelow = belowTop + popoverRect.height <= bottomBound;
    let globalTop;
    let placement;
    if (canOpenAbove || !canOpenBelow) {
      globalTop = clamp(aboveTop, topBound, Math.max(topBound, bottomBound - popoverRect.height));
      placement = "above";
    } else {
      globalTop = clamp(belowTop, topBound, Math.max(topBound, bottomBound - popoverRect.height));
      placement = "below";
    }
    popover.style.left = `${Math.round(globalLeft - pickerRect.left)}px`;
    popover.style.right = "auto";
    popover.style.top = `${Math.round(globalTop - pickerRect.top)}px`;
    popover.style.bottom = "auto";
    popover.dataset.floatingPlacement = placement;
  };
  let systemColourRepositionFrame = 0;
  const scheduleOpenSystemColourReposition = () => {
    if (systemColourRepositionFrame) cancelAnimationFrame(systemColourRepositionFrame);
    systemColourRepositionFrame = requestAnimationFrame(() => {
      systemColourRepositionFrame = 0;
      shell.querySelectorAll("[data-notebook-system-card] [data-notebook-colour-picker]").forEach((picker) => {
        const popover = picker.querySelector("[data-colour-picker-popover]");
        if (popover && !popover.hidden) positionSystemColourPopover(picker);
      });
    });
  };
  window.addEventListener("resize", scheduleOpenSystemColourReposition, { passive: true });
  document.addEventListener("scroll", scheduleOpenSystemColourReposition, { passive: true, capture: true });
  const syncCardFloatingState = () => {
    shell.querySelectorAll(".notebook-card").forEach((card) => {
      const hasOpenColour = [...card.querySelectorAll("[data-colour-picker-popover]")].some((popover) => !popover.hidden);
      card.classList.toggle("has-open-popover", hasOpenColour);
    });
  };
  const closeCardColourPickers = (except = null) => {
    closeNotebookColourPickers(document, except);
    shell.querySelectorAll("[data-notebook-system-card] [data-notebook-colour-picker]").forEach((picker) => {
      if (picker !== except) resetSystemColourPopoverPosition(picker);
    });
    syncCardFloatingState();
  };
  const closeNotebookMenus = (except = null, { restoreFocus = false } = {}) => {
    shell.querySelectorAll(".notebook-card-more[open]").forEach((menu) => {
      if (menu === except) return;
      menu.removeAttribute("open");
      menu.querySelector("summary")?.setAttribute("aria-expanded", "false");
      menu.closest(".notebook-card")?.classList.remove("has-open-menu");
      if (restoreFocus) menu.querySelector("summary")?.focus?.();
    });
  };
  document.addEventListener("toggle", (event) => {
    const menu = event.target?.matches?.(".notebook-card-more") ? event.target : null;
    if (!menu || !shell.contains(menu)) return;
    const summary = menu.querySelector("summary");
    summary?.setAttribute("aria-expanded", String(menu.open));
    menu.closest(".notebook-card")?.classList.toggle("has-open-menu", menu.open);
    if (menu.open) {
      closeNotebookMenus(menu);
      closeCardColourPickers();
    }
  }, true);
  document.addEventListener("pointerdown", (event) => {
    if (!event.target.closest(".notebook-card-more")) closeNotebookMenus();
  }, true);
  const onLatestVersion = (card, run) => withLatestVersion(card, run, NotebookApi.getItem);
  const showLatestCard = async (card) => {
    try {
      const html = await NotebookApi.getCardHtml(card.dataset.noteId, view);
      board.upsertCard(card.dataset.noteId, html, card.dataset.isPinned === "true", { preservePosition: true });
    } catch {
    }
  };
  document.addEventListener("keydown", (event) => {
    if (event.key !== "Escape" || event.defaultPrevented) return;
    const openColours = [...shell.querySelectorAll(".notebook-card [data-colour-picker-popover]")].find((popover) => !popover.hidden);
    if (openColours) {
      event.preventDefault();
      closeCardColourPickers();
      openColours.closest("[data-notebook-colour-picker]")?.querySelector("[data-colour-picker-toggle]")?.focus();
      return;
    }
    const openMenu = shell.querySelector(".notebook-card-more[open]");
    if (!openMenu) return;
    event.preventDefault();
    closeNotebookMenus(null, { restoreFocus: true });
  });
  shell.addEventListener("notebook:drag-start", () => {
    closeNotebookMenus();
    closeCardColourPickers();
  });
  const keepKeyboardPlace = (event, card, selector = '[data-action="open-note"]') => {
    if (event.detail !== 0 || !card?.dataset.noteId) return () => {
    };
    const id = card.dataset.noteId;
    const neighbours = [card.nextElementSibling, card.previousElementSibling];
    return () => {
      const active = document.activeElement;
      if (active && active !== document.body && !active.disabled) return;
      const place = board.findCard(id) || neighbours.find((item) => item?.isConnected);
      (place?.querySelector(selector) || place?.querySelector('[data-action="open-note"]'))?.focus({ preventScroll: true });
    };
  };
  document.addEventListener("click", async (event) => {
    const cardColourToggle = event.target.closest(".notebook-card [data-colour-picker-toggle]");
    if (cardColourToggle) {
      event.preventDefault();
      event.stopPropagation();
      const picker = cardColourToggle.closest("[data-notebook-colour-picker]");
      const popover = picker?.querySelector("[data-colour-picker-popover]");
      if (!picker || !popover) return;
      const shouldOpen = popover.hidden;
      closeNotebookMenus();
      closeCardColourPickers(shouldOpen ? picker : null);
      popover.hidden = !shouldOpen;
      cardColourToggle.setAttribute("aria-expanded", String(shouldOpen));
      if (shouldOpen) positionSystemColourPopover(picker);
      else resetSystemColourPopoverPosition(picker);
      syncCardFloatingState();
      if (shouldOpen) popover.querySelector(".is-selected,[data-colour-choice]")?.focus?.();
      return;
    }
    const cardColourChoice = event.target.closest(".notebook-card [data-colour-choice]");
    if (cardColourChoice) {
      event.preventDefault();
      event.stopPropagation();
      const card2 = cardColourChoice.closest(".notebook-card");
      if (!card2) return;
      const picker = cardColourChoice.closest("[data-notebook-colour-picker]");
      const colorKey = normaliseNotebookColour(cardColourChoice.dataset.colourChoice);
      const keepPlace = keepKeyboardPlace(event, card2);
      cardColourChoice.disabled = true;
      try {
        if (isNotebookSystemCard(card2)) {
          const key = card2.dataset.systemItemKey || card2.dataset.notebookSystemCard;
          const response2 = await updateSystemPreferenceWithSingleRetry(key, { colorKey });
          applySystemPreference(card2, response2?.preference);
          return;
        }
        const response = await NotebookApi.setColour(card2.dataset.noteId, colorKey, card2.dataset.version);
        const updated = requireMutationItem(response);
        updateCardConcurrencyState(card2, updated);
        await reconcileMutation({
          response,
          board,
          view,
          getCardHtml: NotebookApi.getCardHtml,
          applyCounts,
          preservePosition: true,
          showGlobalError,
          existingCard: card2,
          reconcileFailureMessage: "The note colour was changed, but the board could not refresh. Reload the page."
        });
        editor.syncExternalUpdate?.(updated);
      } catch (error) {
        if (error?.status === 409 && await confirmNotebookAction({ title: "Apply colour to the latest version?", message: "This note changed elsewhere. The selected colour can be applied to the latest saved version.", confirmText: "Apply colour", tone: "warning" })) {
          try {
            const latest = error.currentItem ?? await NotebookApi.getItem(card2.dataset.noteId);
            const retryResponse = await NotebookApi.setColour(card2.dataset.noteId, colorKey, latest.version);
            const updated = requireMutationItem(retryResponse);
            await reconcileMutation({
              response: retryResponse,
              board,
              view,
              getCardHtml: NotebookApi.getCardHtml,
              applyCounts,
              preservePosition: true,
              showGlobalError,
              existingCard: card2
            });
            editor.syncExternalUpdate?.(updated);
          } catch (retryError) {
            showGlobalError(retryError.message || "Unable to change the note colour.");
          }
        } else {
          showGlobalError(error.message || "Unable to change the note colour.");
        }
      } finally {
        cardColourChoice.disabled = false;
        closeCardColourPickers();
        keepPlace();
      }
      return;
    }
    if (!event.target.closest("[data-notebook-colour-picker]")) closeCardColourPickers();
    const createTrigger = event.target.closest("[data-notebook-create-type]");
    if (createTrigger) {
      event.preventDefault();
      createEditor.open(createTrigger.dataset.notebookCreateType || "Note", { labels: labelsOfThisPage() });
      return;
    }
    const action = closestAction(event);
    if (!action) {
      const card2 = getPassiveNotebookCardOpenTarget(event.target, shell);
      if (card2) {
        event.preventDefault();
        try {
          await editor.open(card2.dataset.noteId);
        } catch (error) {
          showGlobalError(error.message || "Unable to open the note.");
        }
      }
      return;
    }
    if (action.closest(".notebook-card-more__menu")) closeNotebookMenus();
    const card = action.closest("[data-note-id]");
    const systemCard = action.closest("[data-notebook-system-card]");
    const actionCard = card || systemCard;
    const id = card?.dataset.noteId;
    if (action.dataset.action === "label-note" && actionCard) {
      event.preventDefault();
      action.closest("details")?.removeAttribute("open");
      closeNotebookMenus();
      closeCardColourPickers();
      activeLabelCard = actionCard;
      cardLabelPicker?.configure({ value: parseCardLabels(actionCard) });
      const labelledId = actionCard.dataset.noteId;
      cardLabelPicker?.open(action, { returnFocus: () => (labelledId ? board.findCard(labelledId)?.querySelector('[data-action="open-note"]') : actionCard.querySelector('[data-action="label-note"]'))?.focus?.() });
      return;
    }
    if (systemCard && ["system-add-home", "system-remove-home", "system-pin-note"].includes(action.dataset.action)) {
      event.preventDefault();
      action.closest("details")?.removeAttribute("open");
      action.disabled = true;
      const key = systemCard.dataset.systemItemKey || systemCard.dataset.notebookSystemCard;
      try {
        if (action.dataset.action === "system-add-home") {
          await updateSystemPreferenceWithSingleRetry(key, { showInHome: true });
          window.location.assign("/Notebook?view=home");
          return;
        }
        if (action.dataset.action === "system-remove-home") {
          const response = await updateSystemPreferenceWithSingleRetry(key, { showInHome: false });
          applySystemPreference(systemCard, response?.preference);
          if (view === "home") {
            systemCard.remove();
            systemHomeCount = 0;
            shell.dataset.systemHomeCount = "0";
            board.refreshSectionVisibility();
            board.refreshEmptyState();
            dragOrder?.refresh?.();
            await refreshCounts();
          }
          showNotebookToast({ message: "Removed from All Notes. It remains available in Shared with me.", tone: "neutral" });
          return;
        }
        if (action.dataset.action === "system-pin-note") {
          const nextPinned = systemCard.dataset.systemIsPinned !== "true";
          const response = await updateSystemPreferenceWithSingleRetry(key, { isPinned: nextPinned });
          applySystemPreference(systemCard, response?.preference);
          if (view === "home") {
            const target = board.getBoard(nextPinned);
            target?.prepend(systemCard);
            systemCard.dataset.notebookSystemHomeCard = key;
            systemCard.dataset.reorderable = "true";
            board.refreshSectionVisibility();
            board.refreshEmptyState();
            dragOrder?.refresh?.();
          }
          return;
        }
      } catch (error) {
        showGlobalError(error?.message || "Unable to update the PRISM note.");
      } finally {
        action.disabled = false;
      }
      return;
    }
    if (action.dataset.action === "share-note" && card) {
      event.preventDefault();
      action.closest("details")?.removeAttribute("open");
      collaborators?.open(card);
      return;
    }
    if (action.dataset.action === "share-note-editor") {
      event.preventDefault();
      const current = editor.getCurrentItem?.();
      if (!current?.id) return;
      const editorCard = shell.querySelector(`[data-note-id="${current.id}"]`) || { dataset: { noteId: current.id, accessLevel: current.accessLevel || "Owner", version: current.version } };
      collaborators?.open(editorCard);
      return;
    }
    if (action.dataset.action === "leave-note" && card) {
      event.preventDefault();
      action.closest("details")?.removeAttribute("open");
      const confirmed = await confirmNotebookAction({ title: "Leave shared note?", message: "The note will be removed from your notebook. The owner and other collaborators will keep access.", confirmText: "Leave note", tone: "warning" });
      if (!confirmed) return;
      try {
        const response = await NotebookApi.leaveCollaboration(id);
        board.removeCard(id);
        applyCounts(response?.counts);
        showNotebookToast({ message: "You left the shared note.", tone: "neutral" });
      } catch (error) {
        showGlobalError(error?.message || "Unable to leave the shared note.");
      }
      return;
    }
    if (action.dataset.action === "open-note" && id) {
      event.preventDefault();
      try {
        await editor.open(id);
      } catch (error) {
        showGlobalError(error.message || "Unable to open the note.");
      }
      return;
    }
    if (action.dataset.action === "toggle-checklist" && card) {
      event.preventDefault();
      const keepPlace = keepKeyboardPlace(event, card, `[data-action="toggle-checklist"][data-row-id="${action.dataset.rowId}"]`);
      action.disabled = true;
      try {
        const response = await onLatestVersion(card, (version) => NotebookApi.toggleChecklistItem(card.dataset.noteId, action.dataset.rowId, action.dataset.isDone !== "true", version));
        const updated = requireMutationItem(response);
        updateCardConcurrencyState(card, updated);
        await reconcileMutation({ response, board, view, getCardHtml: NotebookApi.getCardHtml, applyCounts, preservePosition: true, showGlobalError, existingCard: card });
        editor.syncExternalUpdate?.(updated);
      } catch (error) {
        showGlobalError(error.message || "Checklist update failed.");
        await showLatestCard(card);
      } finally {
        action.disabled = false;
        keepPlace();
      }
    }
    if (["pin-note", "archive-note", "complete-note", "reopen-note", "restore-note", "duplicate-note", "delete-note", "convert-note", "restore-trash-note", "delete-permanently"].includes(action.dataset.action) && id) {
      event.preventDefault();
      const keepPlace = keepKeyboardPlace(event, card);
      action.disabled = true;
      try {
        if (action.dataset.action === "pin-note") {
          const response = await onLatestVersion(card, (version) => NotebookApi.setPinned(id, card.dataset.isPinned !== "true", version));
          const updated = requireMutationItem(response);
          updateCardConcurrencyState(card, updated);
          await reconcileMutation({ response, board, view, getCardHtml: NotebookApi.getCardHtml, applyCounts, preservePosition: false, prepend: true, showGlobalError, existingCard: card, reconcileFailureMessage: `The note was ${updated.isPinned ? "pinned" : "unpinned"}, but the board could not refresh. Reload the page.` });
        }
        const moveOff = async ({ run, message, undo }) => {
          const place = rememberCardPlace(card);
          const response = await run();
          board.removeCard(response?.removedItemId || id);
          applyCounts(response?.counts);
          syncEmptyTrashButton();
          const moved = { dataset: { noteId: id, version: response?.item?.version || card.dataset.version } };
          offerUndo({ message, id, place, undo: () => onLatestVersion(moved, undo) });
        };
        if (action.dataset.action === "archive-note") await moveOff({ run: () => onLatestVersion(card, (version) => NotebookApi.archiveItem(id, version)), message: "Note archived.", undo: (version) => NotebookApi.restoreItem(id, version) });
        if (action.dataset.action === "complete-note") await moveOff({ run: () => onLatestVersion(card, (version) => NotebookApi.completeItem(id, version)), message: "Marked as done.", undo: (version) => NotebookApi.reopenItem(id, version) });
        if (action.dataset.action === "reopen-note") await moveOff({ run: () => onLatestVersion(card, (version) => NotebookApi.reopenItem(id, version)), message: "Note reopened.", undo: (version) => NotebookApi.completeItem(id, version) });
        if (action.dataset.action === "restore-note") {
          if (view === "archive" || view === "archived") {
            await moveOff({ run: () => onLatestVersion(card, (version) => NotebookApi.restoreItem(id, version)), message: "Note restored.", undo: (version) => NotebookApi.archiveItem(id, version) });
          } else {
            const response = await onLatestVersion(card, (version) => NotebookApi.restoreItem(id, version));
            const updated = requireMutationItem(response);
            updateCardConcurrencyState(card, updated);
            await reconcileMutation({ response, board, view, getCardHtml: NotebookApi.getCardHtml, applyCounts, preservePosition: false, prepend: true, showGlobalError, existingCard: card });
          }
        }
        if (action.dataset.action === "duplicate-note") {
          const response = await NotebookApi.duplicateItem(id);
          await reconcileMutation({ response, board, view, getCardHtml: NotebookApi.getCardHtml, applyCounts, preservePosition: false, prepend: true, showGlobalError });
          showNotebookToast({ message: "Copy created." });
        }
        if (action.dataset.action === "delete-note") await moveOff({ run: () => onLatestVersion(card, (version) => NotebookApi.moveToTrash(id, version)), message: "Note moved to Trash.", undo: (version) => NotebookApi.restoreFromTrash(id, version) });
        if (action.dataset.action === "restore-trash-note") await moveOff({ run: () => onLatestVersion(card, (version) => NotebookApi.restoreFromTrash(id, version)), message: "Note restored.", undo: (version) => NotebookApi.moveToTrash(id, version) });
        if (action.dataset.action === "delete-permanently") {
          const confirmed = await confirmNotebookAction({ title: "Delete permanently?", message: "This note and its checklist data will be permanently removed.", detail: "This action cannot be undone.", confirmText: "Delete permanently", tone: "danger", backdropCancels: false });
          if (!confirmed) return;
          const response = await NotebookApi.deletePermanently(id, card.dataset.version);
          board.removeCard(response?.removedItemId || id);
          applyCounts(response?.counts);
          syncEmptyTrashButton();
          showNotebookToast({ message: "Note permanently deleted." });
        }
        if (action.dataset.action === "convert-note") {
          const toChecklist = action.dataset.convertTo === "Checklist";
          const convert = toChecklist ? NotebookApi.showCheckboxes : NotebookApi.hideCheckboxes;
          const convertBack = toChecklist ? NotebookApi.hideCheckboxes : NotebookApi.showCheckboxes;
          const before = await NotebookApi.getItem(id);
          const response = await convert(id, before.version);
          const converted = requireMutationItem(response);
          updateCardConcurrencyState(card, converted);
          await reconcileMutation({ response, board, view, getCardHtml: NotebookApi.getCardHtml, applyCounts, preservePosition: true, showGlobalError, existingCard: card });
          const hadTicks = (before.checklistRows || []).some((row) => row.isDone);
          offerUndo({
            message: toChecklist ? "Checkboxes shown." : hadTicks ? "Checkboxes hidden. The ticks are not kept." : "Checkboxes hidden.",
            id,
            place: rememberCardPlace(board.findCard(id)),
            undo: async () => {
              const restored = await convertBack(id, converted.version, { body: before.body, checklistRows: before.checklistRows || [] });
              editor.syncExternalUpdate?.(requireMutationItem(restored));
              return restored;
            }
          });
        }
      } catch (error) {
        showGlobalError(error.message || "Notebook action failed.");
      } finally {
        action.disabled = false;
        keepPlace();
      }
    }
  });
  document.querySelector("[data-empty-notebook-trash]")?.addEventListener("click", async (event) => {
    const button = event.currentTarget;
    const confirmed = await confirmNotebookAction({ title: "Empty Trash?", message: "All notes in Trash will be permanently deleted.", detail: "This action cannot be undone.", confirmText: "Empty Trash", tone: "danger", backdropCancels: false });
    if (!confirmed) return;
    button.disabled = true;
    try {
      const response = await NotebookApi.emptyTrash();
      document.querySelectorAll("[data-notebook-board] [data-note-id]").forEach((card) => card.remove());
      applyCounts(response?.counts);
      board.refreshSectionVisibility();
      board.refreshEmptyState();
      button.hidden = true;
      const removed = Number(response?.removed || 0);
      showNotebookToast({ message: `${removed} ${removed === 1 ? "item" : "items"} permanently deleted.` });
    } catch (error) {
      showGlobalError(error.message || "Trash could not be emptied.");
      button.disabled = false;
    }
  });
  document.addEventListener("keydown", async (event) => {
    if (event.key !== "Escape" || event.defaultPrevented || document.querySelector("dialog[open]")) return;
    if (createEditor.isOpen()) {
      event.preventDefault();
      await createEditor.requestClose();
      return;
    }
    if (editor.isOpen()) {
      event.preventDefault();
      await editor.requestClose();
      return;
    }
    if (composer?.isOpen()) {
      event.preventDefault();
      await composer.close();
    }
  });
  window.addEventListener("popstate", async () => {
    try {
      const id = new URL(location.href).searchParams.get("note");
      id ? await editor.open(id, { pushHistory: false }) : await editor.requestClose({ fromHistory: true });
    } catch (error) {
      showGlobalError(error.message || "Unable to open the note.");
    }
  });
  const initialUrl = new URL(location.href);
  if (initialUrl.searchParams.get("mode") === "new") {
    createEditor.open(initialUrl.searchParams.get("type") || "Note", { labels: labelsOfThisPage() });
  }
  const directId = initialUrl.searchParams.get("note");
  if (directId) editor.open(directId, { pushHistory: false }).catch((error) => {
    showGlobalError(error.message || "Unable to open the note.");
    const url = new URL(location.href);
    url.searchParams.delete("note");
    history.replaceState(history.state, "", url);
  });
}
var LABEL_GROUP_STORAGE_KEY;
var init_notebook_app = __esm({
  "wwwroot/js/notebook/notebook-app.js"() {
    init_notebook_utils();
    init_notebook_api();
    init_notebook_board();
    init_notebook_composer();
    init_notebook_editor();
    init_notebook_create_editor();
    init_notebook_reconcile();
    init_notebook_colour_picker();
    init_notebook_label_manager();
    init_notebook_label_picker();
    init_notebook_confirm_dialog();
    init_notebook_toast();
    init_notebook_drag_order();
    init_notebook_masonry_grid();
    init_notebook_rail_sheet();
    init_notebook_collaborators();
    LABEL_GROUP_STORAGE_KEY = "prism.notebook.labelsCollapsed";
  }
});

// wwwroot/js/pages/notebook-index.js
var require_notebook_index = __commonJS({
  "wwwroot/js/pages/notebook-index.js"() {
    init_notebook_app();
    document.addEventListener("DOMContentLoaded", initNotebookApp);
  }
});
export default require_notebook_index();
//# sourceMappingURL=notebook-index.bundle.js.map
