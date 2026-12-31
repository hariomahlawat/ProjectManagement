(function () {
  const DIRECT_DATE_REQUIRED_STATUSES = new Set(['InProgress']);
  const REQUEST_DATE_REQUIRED_STATUSES = new Set(['InProgress', 'Completed']);

  const STAGE_FLASH_KEY = 'prism.stage.flash';
  const DECISION_NOTES_KEY = 'prism.stage.decisionNotes';

  function escapeSelector(value) {
    if (typeof value !== 'string') {
      return '';
    }

    if (window.CSS && typeof window.CSS.escape === 'function') {
      return window.CSS.escape(value);
    }

    return value.replace(/([\0-\x1f\x7f-\x9f\s!"#$%&'()*+,./:;<=>?@\[\\\]\^`{|}~])/g, '\\$1');
  }

  function statusLabel(status) {
    switch (status) {
      case 'Completed':
        return 'Completed';
      case 'InProgress':
        return 'In progress';
      case 'Blocked':
        return 'Blocked';
      case 'Skipped':
        return 'Skipped';
      case 'NotStarted':
        return 'Not started';
      default:
        return status || '';
    }
  }

  function formatDate(isoDate) {
    if (!isoDate) {
      return '—';
    }

    const [year, month, day] = isoDate.split('-').map((part) => parseInt(part, 10));
    if (!year || !month || !day) {
      return '—';
    }

    const date = new Date(Date.UTC(year, month - 1, day));
    return date.toLocaleDateString(undefined, {
      day: '2-digit',
      month: 'short',
      year: 'numeric'
    });
  }

  function postJson(path, body, token) {
    if (!path) {
      throw new Error('Path is required');
    }

    const headers = {
      'Content-Type': 'application/json'
    };

    if (token) {
      headers['X-CSRF-TOKEN'] = token;
    }

    let requestUrl = path;
    if (typeof window !== 'undefined' && window.location) {
      try {
        const url = new URL(path, window.location.origin);
        if (url.host === window.location.host) {
          url.protocol = window.location.protocol;
        }
        requestUrl = url.toString();
      } catch (error) {
        console.warn('Failed to normalise request URL. Using raw path.', error);
      }
    }

    return fetch(requestUrl, {
      method: 'POST',
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      credentials: 'same-origin'
    });
  }

  function ensureToastContainer() {
    let container = document.getElementById('directApplyToastContainer');
    if (!container) {
      container = document.createElement('div');
      container.id = 'directApplyToastContainer';
      container.className = 'toast-container position-fixed top-0 end-0 p-3';
      container.setAttribute('aria-live', 'polite');
      container.setAttribute('aria-atomic', 'true');
      document.body.appendChild(container);
    }

    return container;
  }

  function showToast(message, variant) {
    // The shared glass toast (docs/ux/toasts.md); the code below is the fallback.
    if (window.PrismToast && message) {
        window.PrismToast.show({ tone: ({ success: 'success', danger: 'danger', error: 'danger', warning: 'warning' }[String(variant || '').toLowerCase()] || 'info'), text: message });
        return;
    }
    const container = ensureToastContainer();
    const toastEl = document.createElement('div');
    toastEl.className = `toast align-items-center text-bg-${variant} border-0`;
    toastEl.role = 'status';

    const wrapper = document.createElement('div');
    wrapper.className = 'd-flex';

    const body = document.createElement('div');
    body.className = 'toast-body';
    body.textContent = message;

    const dismiss = document.createElement('button');
    dismiss.type = 'button';
    dismiss.className = 'btn-close btn-close-white me-2 m-auto';
    dismiss.setAttribute('data-bs-dismiss', 'toast');
    dismiss.setAttribute('aria-label', 'Close');

    wrapper.appendChild(body);
    wrapper.appendChild(dismiss);
    toastEl.appendChild(wrapper);
    container.appendChild(toastEl);
    const toast = bootstrap.Toast.getOrCreateInstance(toastEl, { autohide: true, delay: 4000 });
    toastEl.addEventListener('hidden.bs.toast', () => {
      toast.dispose();
      toastEl.remove();
    });
    toast.show();
  }

  // The page's own leave guards (a remark, the plan or the content being written) answer
  // whether a reload would throw text away.
  function hasUnsavedWork() {
    const probe = new Event('beforeunload', { cancelable: true });
    window.dispatchEvent(probe);
    return probe.defaultPrevented;
  }

  function keepDecisionNotes() {
    const notes = {};
    document.querySelectorAll('[data-stage-request-item]').forEach((item) => {
      const text = item.querySelector('[data-stage-decision-note]')?.value || '';
      if (text.trim()) notes[item.getAttribute('data-request-id')] = text;
    });

    try {
      if (Object.keys(notes).length > 0) {
        window.sessionStorage.setItem(DECISION_NOTES_KEY, JSON.stringify(notes));
      }
    } catch (error) {
      console.warn('Unable to keep the decision notes.', error);
    }
  }

  function restoreDecisionNotes() {
    try {
      const stored = window.sessionStorage.getItem(DECISION_NOTES_KEY);
      if (!stored) return;
      window.sessionStorage.removeItem(DECISION_NOTES_KEY);
      const notes = JSON.parse(stored);
      document.querySelectorAll('[data-stage-request-item]').forEach((item) => {
        const field = item.querySelector('[data-stage-decision-note]');
        const text = notes[item.getAttribute('data-request-id')];
        if (field && !field.value && typeof text === 'string') field.value = text;
      });
    } catch (error) {
      console.warn('Unable to restore the decision notes.', error);
    }
  }

  function reloadKeepingNotes() {
    keepDecisionNotes();
    window.location.reload();
  }

  function queueStageRefresh(message, variant = 'success') {
    // With something half-written on the page, the user chooses when to refresh.
    if (hasUnsavedWork()) {
      if (window.PrismToast) {
        window.PrismToast.show({
          tone: variant,
          text: `${message} Save what you are writing, then refresh the page to see it.`,
          sticky: true,
          action: { label: 'Refresh', run: reloadKeepingNotes }
        });
      } else {
        showToast(`${message} Save what you are writing, then refresh the page to see it.`, variant);
      }
      return;
    }

    try {
      window.sessionStorage.setItem(STAGE_FLASH_KEY, JSON.stringify({ message, variant }));
    } catch (error) {
      console.warn('Unable to persist stage update message.', error);
    }

    reloadKeepingNotes();
  }

  function refreshAfterDecision(decision, stageLabel, warnings) {
    const approved = decision.toLowerCase() === 'approve';
    const notes = (Array.isArray(warnings) ? warnings : [])
      .filter((warning) => typeof warning === 'string' && warning.trim());
    const outcome = `${approved ? 'Approved' : 'Rejected'} change for ${stageLabel}.`;
    queueStageRefresh([outcome, ...notes].join(' '), notes.length > 0 ? 'warning' : approved ? 'success' : 'info');
  }

  function showQueuedStageMessage() {
    let stored = null;
    try {
      stored = window.sessionStorage.getItem(STAGE_FLASH_KEY);
      if (stored) {
        window.sessionStorage.removeItem(STAGE_FLASH_KEY);
      }
    } catch (error) {
      console.warn('Unable to restore stage update message.', error);
    }

    if (!stored) return;

    try {
      const payload = JSON.parse(stored);
      if (payload?.message) {
        showToast(payload.message, payload.variant || 'success');
      }
    } catch (error) {
      console.warn('Invalid stage update message.', error);
    }
  }

  function todayIso() {
    const today = new Date();
    const month = `${today.getMonth() + 1}`.padStart(2, '0');
    const day = `${today.getDate()}`.padStart(2, '0');
    return `${today.getFullYear()}-${month}-${day}`;
  }

  // A decided request leaves the page at once; its buttons, on the row, in the current
  // stage's card and in the pending list, stay off until the page is drawn again.
  function closeRequest(requestId) {
    document.querySelectorAll('[data-stage-decision-inline]').forEach((button) => {
      if (button.getAttribute('data-request-id') === String(requestId)) button.disabled = true;
    });
    document.querySelector(`[data-stage-request-item][data-request-id="${requestId}"]`)?.remove();
    updateStageRequestsContainer(document.querySelector('[data-stage-decision-list]'));
  }

  function updateStageRequestsContainer(listElement) {
    const card = document.querySelector('[data-stage-requests-card]');
    if (!card) {
      return;
    }

    const list = listElement || card.querySelector('[data-stage-decision-list]');
    const emptyState = card.querySelector('[data-stage-requests-empty]');
    const hasItems = Boolean(list && list.querySelector('[data-stage-request-item]'));

    if (hasItems) {
      if (emptyState) {
        emptyState.classList.add('d-none');
      }
      return;
    }

    if (emptyState) {
      emptyState.classList.remove('d-none');
    }

    card.remove();
  }

  function renderErrors(container, messages) {
    if (!container) return;
    const hasErrors = Array.isArray(messages) && messages.length > 0;
    if (!hasErrors) {
      container.classList.add('d-none');
      container.textContent = '';
      return;
    }

    const list = document.createElement('ul');
    list.className = 'mb-0';
    messages.forEach((message) => {
      const item = document.createElement('li');
      item.textContent = message;
      list.appendChild(item);
    });
    container.replaceChildren(list);
    container.classList.remove('d-none');
  }

  function renderMissingPredecessors(container, predecessors) {
    if (!container) return;
    const hasItems = Array.isArray(predecessors) && predecessors.length > 0;
    if (!hasItems) {
      container.classList.add('d-none');
      container.replaceChildren();
      return;
    }

    const header = document.createElement('div');
    header.className = 'fw-semibold mb-1';
    header.textContent = 'Predecessors not yet completed:';

    const list = document.createElement('ul');
    list.className = 'mb-0 ps-3';

    predecessors.forEach((predecessor) => {
      const item = document.createElement('li');
      item.textContent = predecessor;
      list.appendChild(item);
    });

    container.replaceChildren(header, list);
    container.classList.remove('d-none');
  }

  function bootDirectApply() {
    const modalEl = document.getElementById('stageDirectApplyModal');
    if (!modalEl) {
      return;
    }

    const modal = bootstrap.Modal.getOrCreateInstance(modalEl);
    const form = modalEl.querySelector('[data-direct-apply-form]');
    const modalTitle = modalEl.querySelector('[data-direct-apply-title]');
    const stageLabel = modalEl.querySelector('[data-direct-apply-stage]');
    const statusLabelEl = modalEl.querySelector('[data-direct-apply-status]');
    const dateInput = modalEl.querySelector('input[name="date"]');
    const startDateInput = modalEl.querySelector('input[name="startDate"]');
    const startDateGroup = modalEl.querySelector('[data-direct-apply-start-group]');
    const startDateHint = modalEl.querySelector('[data-direct-apply-start-hint]');
    const completionNote = modalEl.querySelector('[data-direct-apply-completion-note]');
    const noteInput = modalEl.querySelector('textarea[name="note"]');
    const projectInput = modalEl.querySelector('input[name="projectId"]');
    const stageInput = modalEl.querySelector('input[name="stageCode"]');
    const statusInput = modalEl.querySelector('input[name="status"]');
    const tokenInput = modalEl.querySelector('input[name="__RequestVerificationToken"]');
    const errorContainer = modalEl.querySelector('[data-direct-apply-errors]');
    const dateHint = modalEl.querySelector('[data-direct-apply-date-hint]');
    const dateLabel = modalEl.querySelector('[data-direct-apply-date-label]');
    const missingPredecessorsContainer = modalEl.querySelector('[data-direct-apply-missing]');
    const forceGroup = modalEl.querySelector('[data-direct-apply-force-group]');
    const forceCheckbox = modalEl.querySelector('[data-direct-apply-force]');
    const forceHint = modalEl.querySelector('[data-direct-apply-force-hint]');
    const submitButton = modalEl.querySelector('[data-direct-apply-submit]');
    const noDateWarning = modalEl.querySelector('[data-direct-apply-no-date-warning]');
    const actorCanOverride = modalEl.getAttribute('data-authorised-override') === 'true';
    let activeStatus = '';
    let activeDirectCompletion = false;
    let activeReopenStart = false;
    let activeActualToday = '';

    function updateSubmitButton(status) {
      if (!submitButton) return;
      if (status === 'Completed') {
        submitButton.textContent = actorCanOverride && !dateInput?.value
          ? 'Complete and create backfill'
          : 'Complete stage';
        return;
      }
      submitButton.textContent = status === 'InProgress'
        ? 'Start stage'
        : status === 'Skipped'
          ? 'Skip stage'
          : status === 'Reopen'
            ? 'Reopen stage'
            : 'Apply change';
    }

    function updateNoDateWarning(status) {
      if (!noDateWarning || !dateInput) return;
      const shouldShow = actorCanOverride && status === 'Completed' && !dateInput.value;
      noDateWarning.classList.toggle('d-none', !shouldShow);
      updateSubmitButton(status);
    }

    function configureStartDate(status, defaultStartDate, earliestStartDate, sourceName, isDirectCompletion, actualToday) {
      if (!startDateInput || !startDateGroup) return;

      const showStartDate = status === 'Completed';
      startDateGroup.classList.toggle('d-none', !showStartDate);
      startDateInput.disabled = !showStartDate;
      startDateInput.required = false;
      startDateInput.value = showStartDate ? (defaultStartDate || '') : '';
      startDateInput.min = showStartDate ? (earliestStartDate || '') : '';
      startDateInput.max = showStartDate ? actualToday : '';

      if (completionNote) {
        completionNote.classList.toggle('d-none', !(showStartDate && isDirectCompletion));
      }

      if (!startDateHint) return;
      if (!showStartDate) {
        startDateHint.textContent = '';
      } else if (defaultStartDate && earliestStartDate && sourceName) {
        startDateHint.textContent = `Suggested: ${formatDate(defaultStartDate)}. Same-day start on ${formatDate(earliestStartDate)}, when ${sourceName} was completed, is permitted.`;
      } else if (defaultStartDate && sourceName) {
        startDateHint.textContent = `Suggested as the day after ${sourceName} was completed. You may edit this date.`;
      } else if (defaultStartDate) {
        startDateHint.textContent = 'A start date has been prefilled from the project timeline. You may edit it.';
      } else {
        startDateHint.textContent = 'No usable predecessor completion date is recorded. The start date may be entered or left blank.';
      }
    }

    function applyDateState(status, { resetValue = false } = {}) {
      if (!dateInput) return false;
      const requiresDate = DIRECT_DATE_REQUIRED_STATUSES.has(status)
        || (status === 'Reopen' && activeReopenStart)
        || (status === 'Completed' && !actorCanOverride);
      dateInput.required = requiresDate;

      if (dateLabel) {
        dateLabel.textContent = status === 'InProgress' || (status === 'Reopen' && activeReopenStart)
          ? 'Started on'
          : status === 'Completed'
            ? 'Completed on'
            : status === 'Reopen'
              ? 'Reset to not started'
              : 'Effective date';
      }

      if (resetValue) {
        dateInput.value = status === 'Reopen' ? '' : (requiresDate ? activeActualToday : '');
      }
      if (dateHint) {
        dateHint.textContent = status === 'Reopen'
          ? activeReopenStart
            ? 'Review or enter the actual start. A suggested date becomes recorded only when you apply this change; same-day commencement is permitted.'
            : 'This resets the stage to not started and clears its actual dates.'
          : status === 'Completed' && actorCanOverride
          ? 'Optional for an authorised override; omitting it creates mandatory backfill.'
          : requiresDate
            ? 'Required'
            : 'Optional';
      }
      updateNoDateWarning(status);
      return requiresDate;
    }

    function setForceGroupVisible(visible) {
      if (!forceGroup) return;
      forceGroup.classList.toggle('d-none', !visible);
      if (!visible && forceCheckbox) {
        forceCheckbox.checked = false;
      }
    }

    function setForceHintHighlighted(highlighted) {
      if (!forceHint) return;
      forceHint.classList.toggle('text-danger', highlighted);
      forceHint.classList.toggle('fw-semibold', highlighted);
    }

    if (forceCheckbox) {
      forceCheckbox.addEventListener('change', () => {
        if (forceCheckbox.checked) {
          setForceHintHighlighted(false);
        }
      });
    }

    document.addEventListener('click', (event) => {
      const trigger = event.target.closest('[data-direct-apply]');
      if (!trigger) {
        return;
      }

      event.preventDefault();

      const projectId = trigger.getAttribute('data-project') || '';
      const stageCode = trigger.getAttribute('data-stage') || '';
      const status = trigger.getAttribute('data-status') || '';
      const stageName = trigger.getAttribute('data-stage-name') || '';
      const defaultDate = trigger.getAttribute('data-default-date') || '';
      const recordedActualStart = trigger.getAttribute('data-actual-start') || '';
      const defaultStartDate = trigger.getAttribute('data-default-start-date') || '';
      const earliestStartDate = trigger.getAttribute('data-earliest-start') || '';
      const actualToday = trigger.getAttribute('data-actual-today') || todayIso();
      const startSource = trigger.getAttribute('data-start-source') || '';
      activeStatus = status;
      activeActualToday = actualToday;
      activeReopenStart = status === 'Reopen' && trigger.getAttribute('data-reopen-start') === 'true';
      activeDirectCompletion = trigger.getAttribute('data-direct-completion') === 'true';

      if (projectInput) projectInput.value = projectId;
      if (stageInput) stageInput.value = stageCode;
      if (statusInput) statusInput.value = status;
      if (modalTitle) {
        modalTitle.textContent = activeDirectCompletion
          ? 'Complete stage directly'
          : status === 'InProgress'
            ? 'Start stage'
            : status === 'Completed'
              ? 'Complete stage'
              : 'Update stage';
      }
      if (stageLabel) stageLabel.textContent = `${stageCode ? stageCode + ' — ' : ''}${stageName}`.trim();
      if (statusLabelEl) {
        statusLabelEl.textContent = activeDirectCompletion
          ? 'Complete without a separate start action'
          : `Change to ${statusLabel(status)}`;
      }
      if (errorContainer) {
        errorContainer.classList.add('d-none');
        errorContainer.textContent = '';
      }
      renderMissingPredecessors(missingPredecessorsContainer, []);
      if (noteInput) {
        noteInput.value = '';
      }
      setForceGroupVisible(false);
      if (forceCheckbox) {
        forceCheckbox.checked = false;
      }
      setForceHintHighlighted(false);

      const requiresDate = applyDateState(status, { resetValue: true });
      if (dateInput) {
        dateInput.disabled = status === 'Reopen' && !activeReopenStart;
        dateInput.readOnly = activeReopenStart && Boolean(recordedActualStart);
        if (dateInput.readOnly && dateHint) {
          dateHint.textContent = 'The recorded actual start is kept. To change it, use Correct actual dates.';
        }
        dateInput.value = status === 'Reopen' ? (activeReopenStart ? recordedActualStart || defaultDate : '')
          : defaultDate || (status === 'Completed' ? actualToday : (requiresDate ? actualToday : ''));
        dateInput.min = status === 'InProgress' || status === 'Completed' || activeReopenStart ? earliestStartDate : '';
        dateInput.max = dateInput.disabled ? '' : actualToday;
      }
      configureStartDate(status, defaultStartDate, earliestStartDate, startSource, activeDirectCompletion, actualToday);
      updateNoDateWarning(status);

      if (submitButton) {
        submitButton.disabled = false;
      }

      modal.show();
    });

    if (!form) {
      return;
    }

    if (dateInput) {
      dateInput.addEventListener('input', () => {
        updateNoDateWarning(activeStatus);
      });
    }

    const resetControls = () => {
      renderMissingPredecessors(missingPredecessorsContainer, []);
      setForceGroupVisible(false);
      setForceHintHighlighted(false);
      if (startDateInput) {
        startDateInput.value = '';
        startDateInput.disabled = true;
      }
      startDateGroup?.classList.add('d-none');
      completionNote?.classList.add('d-none');
      if (submitButton) submitButton.disabled = false;
    };


    form.addEventListener('submit', async (event) => {
      event.preventDefault();
      if (activeReopenStart && dateInput && !dateInput.checkValidity()) {
        dateInput.reportValidity();
        return;
      }
      if (!projectInput || !stageInput || !statusInput || !tokenInput) {
        return;
      }

      if (submitButton) {
        submitButton.disabled = true;
      }

      if (errorContainer) {
        errorContainer.classList.add('d-none');
        errorContainer.textContent = '';
      }

      const payload = {
        projectId: Number.parseInt(projectInput.value, 10),
        stageCode: stageInput.value,
        status: statusInput.value,
        date: dateInput && dateInput.value ? dateInput.value : null,
        startDate: startDateInput && !startDateInput.disabled && startDateInput.value
          ? startDateInput.value
          : null,
        note: noteInput && noteInput.value ? noteInput.value.trim() : null,
        forceBackfillPredecessors: !!(forceCheckbox?.checked)
      };

      if (!payload.projectId) {
        payload.projectId = 0;
      }

      const stageCode = stageInput.value;
      const row = stageCode ? document.querySelector(`[data-stage-row="${escapeSelector(stageCode)}"]`) : null;
      if (row) {
        row.setAttribute('data-loading', 'true');
      }

      try {
        const response = await postJson('/Projects/Stages/ApplyChange', payload, tokenInput.value);

        if (response.status === 422) {
          const data = await response.json().catch(() => null);
          const messages = data?.details || ['Validation failed.'];
          renderErrors(errorContainer, messages);
          const missing = Array.isArray(data?.missingPredecessors) ? data.missingPredecessors : [];
          renderMissingPredecessors(missingPredecessorsContainer, missing);
          setForceGroupVisible(missing.length > 0);
          if (missing.length > 0) {
            const shouldHighlight = !forceCheckbox || !forceCheckbox.checked;
            setForceHintHighlighted(shouldHighlight);
            if (shouldHighlight && forceCheckbox) {
              forceCheckbox.focus();
            }
          } else {
            setForceHintHighlighted(false);
          }
          if (submitButton) submitButton.disabled = false;
          return;
        }

        if (response.status === 409) {
          const conflict = await response.json().catch(() => null);
          if (conflict?.error === 'stale') {
            showToast('Timeline changed since this page was loaded. Refreshing…', 'warning');
            setTimeout(() => {
              window.location.reload();
            }, 800);
          } else if (conflict?.error === 'plan-pending') {
            showToast('Blocked: plan version is awaiting HoD review.', 'warning');
          } else {
            showToast('Unable to update the stage right now.', 'danger');
          }
          resetControls();
          return;
        }

        if (response.status === 400) {
          showToast('The security token is no longer valid. Refresh the page and try again.', 'warning');
          resetControls();
          return;
        }

        if (response.status === 403) {
          showToast('You are not authorised to update project stages.', 'danger');
          resetControls();
          return;
        }

        if (response.status === 404) {
          showToast('Project or stage not found (stale UI).', 'warning');
          resetControls();
          return;
        }

        if (!response.ok) {
          showToast('Unable to update the stage right now.', 'danger');
          resetControls();
          return;
        }

        const data = await response.json();
        if (!data?.ok) {
          showToast('Unable to update the stage right now.', 'danger');
          resetControls();
          return;
        }

        modal.hide();

        const warnings = Array.isArray(data.warnings)
          ? data.warnings.filter((warning) => typeof warning === 'string' && warning.trim())
          : [];
        const authorisedOverride = warnings.some((warning) =>
          warning.toLowerCase().includes('authorised override'));
        const backfilledCount = Number(data.backfilled?.count || 0);
        const backfilledStages = Array.isArray(data.backfilled?.stages)
          ? data.backfilled.stages.filter(Boolean)
          : [];

        let message = 'Stage updated.';
        let variant = 'success';

        if (authorisedOverride) {
          message = 'Stage completed through an authorised override. Mandatory completion-date backfill has been created.';
          variant = 'warning';
        } else if (backfilledCount > 0) {
          const stageList = backfilledStages.length > 0 ? `: ${backfilledStages.join(', ')}` : '';
          message = `Stage updated. ${backfilledCount} predecessor stage${backfilledCount === 1 ? '' : 's'} completed with mandatory backfill${stageList}.`;
          variant = 'info';
        } else if (warnings.length > 0) {
          message = `Stage updated. ${warnings.join(' ')}`;
          variant = 'warning';
        }

        queueStageRefresh(message, variant);
      } catch (error) {
        console.error(error);
        showToast('Unable to update the stage right now.', 'danger');
        renderMissingPredecessors(missingPredecessorsContainer, []);
        setForceHintHighlighted(false);
      } finally {
        if (submitButton) submitButton.disabled = false;
        if (row) {
          row.removeAttribute('data-loading');
        }
      }
    });
  }


  function bootStageRequest() {
    const modalEl = document.getElementById('stageRequestModal');
    if (!modalEl) {
      return;
    }

    const modal = bootstrap.Modal.getOrCreateInstance(modalEl);
    const form = modalEl.querySelector('[data-stage-request-form]');
    const projectInput = modalEl.querySelector('input[name="projectId"]');
    const tokenInput = modalEl.querySelector('input[name="__RequestVerificationToken"]');
    const rowsContainer = modalEl.querySelector('[data-stage-request-rows]');
    const rowTemplate = modalEl.querySelector('[data-stage-request-row-template]');
    const addButton = modalEl.querySelector('[data-stage-request-add]');
    const errorContainer = modalEl.querySelector('[data-stage-request-errors]');
    const conflictContainer = modalEl.querySelector('[data-stage-request-conflict]');
    const summaryList = modalEl.querySelector('[data-stage-request-summary]');
    const submitButton = modalEl.querySelector('[data-stage-request-submit]');
    const titleElement = modalEl.querySelector('[data-stage-update-title]');
    const subtitleElement = modalEl.querySelector('[data-stage-update-subtitle]');

    const optionsByCode = new Map();
    document.querySelectorAll('[data-stage-request-button]').forEach((button) => {
      const code = button.getAttribute('data-stage') || '';
      if (!code || optionsByCode.has(code)) return;
      optionsByCode.set(code, {
        code,
        name: button.getAttribute('data-stage-name') || code,
        sortOrder: Number.parseInt(button.getAttribute('data-stage-sort-order') || '', 10) || 0,
        currentStatus: button.getAttribute('data-current-status') || 'NotStarted',
        actualStart: button.getAttribute('data-actual-start') || '',
        suggestedStart: button.getAttribute('data-suggested-start') || '',
        reopenSuggestedStart: button.getAttribute('data-reopen-suggested-start') || '',
        actualToday: button.getAttribute('data-actual-today') || '',
        earliestStart: button.getAttribute('data-earliest-start') || '',
        startSource: button.getAttribute('data-start-source') || '',
        pendingStatus: button.getAttribute('data-pending-status') || '',
        pendingDate: button.getAttribute('data-pending-date') || '',
        pendingStartDate: button.getAttribute('data-pending-start-date') || '',
        pendingNote: button.getAttribute('data-pending-note') || ''
      });
    });
    const stageOptions = Array.from(optionsByCode.values()).sort((a, b) => a.sortOrder - b.sortOrder);

    // A Project Officer's choice is a request decided by the HoD, so it is labelled as one
    // (discovery C2.4); the HoD's direct-apply menu keeps its own wording.
    function transitionOptions(currentStatus) {
      switch (currentStatus) {
        case 'NotStarted':
          return [
            { value: 'InProgress', label: 'Request start' },
            { value: 'Completed', label: 'Request completion (without a separate start)' },
            { value: 'Blocked', label: 'Request to mark blocked' },
            { value: 'Skipped', label: 'Request to skip' }
          ];
        case 'InProgress':
          return [
            { value: 'Completed', label: 'Request completion' },
            { value: 'Blocked', label: 'Request to mark blocked' },
            { value: 'Skipped', label: 'Request to skip' }
          ];
        case 'Blocked':
          return [
            { value: 'InProgress', label: 'Request to resume' },
            { value: 'Skipped', label: 'Request to skip' }
          ];
        case 'Completed':
        case 'Skipped':
          return [{ value: 'InProgress', label: 'Request to reopen' }];
        default:
          return [{ value: 'InProgress', label: 'Request start' }];
      }
    }

    function transitionLabel(currentStatus, targetStatus) {
      if (targetStatus === 'Completed') return 'Complete';
      if (targetStatus === 'Blocked') return 'Mark blocked';
      if (targetStatus === 'Skipped') return 'Skip';
      if (targetStatus === 'InProgress') {
        if (currentStatus === 'NotStarted') return 'Start';
        if (currentStatus === 'Blocked') return 'Resume';
        return 'Reopen';
      }
      return statusLabel(targetStatus) || 'Update';
    }

    function dateConfiguration(status) {
      switch (status) {
        case 'InProgress':
          return { label: 'Started on', required: true, hint: 'Required' };
        case 'Completed':
          return { label: 'Completed on', required: true, hint: 'Required' };
        case 'Blocked':
          return { label: 'Blocked on', required: false, hint: 'Optional' };
        case 'Skipped':
          return { label: 'Effective date', required: false, hint: 'Optional' };
        default:
          return { label: 'Effective date', required: false, hint: 'Optional' };
      }
    }

    function requiresNote(currentStatus, targetStatus) {
      return targetStatus === 'Blocked'
        || targetStatus === 'Skipped'
        || (targetStatus === 'InProgress' && ['Blocked', 'Completed', 'Skipped'].includes(currentStatus));
    }

    function stageOptionFor(code) {
      return optionsByCode.get(code) || null;
    }

    function configureTargetSelect(row, currentStatus, preferredTarget) {
      const select = row.querySelector('[data-stage-request-target]');
      if (!select) return '';
      const allowed = transitionOptions(currentStatus);
      select.innerHTML = '';
      allowed.forEach((target) => {
        const option = document.createElement('option');
        option.value = target.value;
        option.textContent = target.label;
        select.appendChild(option);
      });
      const targetExists = allowed.some((target) => target.value === preferredTarget);
      select.value = targetExists ? preferredTarget : (allowed[0]?.value || '');
      return select.value;
    }

    function setDateState(row, status, { resetValue = false, preferredValue = '' } = {}) {
      const stageSelect = row.querySelector('[data-stage-request-stage]');
      const stage = stageOptionFor(stageSelect?.value || '');
      const actualToday = stage?.actualToday || todayIso();
      const isReopenStart = status === 'InProgress' && ['Completed', 'Skipped', 'Blocked'].includes(stage?.currentStatus);
      const preservedStart = isReopenStart ? (stage?.actualStart || '') : '';
      const suggestedDate = isReopenStart
        ? (preservedStart || (stage?.currentStatus === 'Completed' ? stage?.reopenSuggestedStart || '' : ''))
        : (stage?.suggestedStart || '');
      const dateInput = row.querySelector('[data-stage-request-date]');
      const label = row.querySelector('[data-stage-request-date-label]');
      const hint = row.querySelector('[data-stage-request-date-hint]');
      const config = dateConfiguration(status);
      if (label) label.textContent = config.label;
      if (hint) {
        if (preservedStart) {
          hint.textContent = 'The recorded actual start is kept. To change it, use Correct actual dates.';
        } else if (status === 'InProgress' && suggestedDate && !preferredValue) {
          hint.textContent = stage.startSource && stage.earliestStart
            ? `Suggested: ${formatDate(suggestedDate)}. Same-day start on ${formatDate(stage.earliestStart)}, when ${stage.startSource} was completed, is permitted.`
            : stage.startSource
              ? `Suggested as the day after ${stage.startSource} was completed. You may edit it.`
              : 'Suggested from the preceding workflow stage. You may edit it.';
        } else {
          hint.textContent = config.hint;
        }
      }
      if (dateInput) {
        dateInput.required = config.required;
        dateInput.readOnly = Boolean(preservedStart);
        dateInput.min = status === 'InProgress' || status === 'Completed' ? (stage?.earliestStart || '') : '';
        dateInput.max = actualToday;
        if (preservedStart) {
          dateInput.value = preservedStart;
        } else if (preferredValue) {
          dateInput.value = preferredValue;
        } else if (resetValue) {
          dateInput.value = status === 'InProgress'
            ? (isReopenStart ? suggestedDate : (stage?.suggestedStart || actualToday))
            : (config.required ? actualToday : '');
        }
      }
    }

    function retainedStartDate(stage) {
      if (!stage) return '';
      if (stage.pendingStartDate) return stage.pendingStartDate;
      if (stage.actualStart) return stage.actualStart;
      if (stage.pendingStatus === 'InProgress' && stage.pendingDate) return stage.pendingDate;
      return stage.suggestedStart || '';
    }

    function setStartDateState(row, status, { resetValue = false, preferredValue = '' } = {}) {
      const stageSelect = row.querySelector('[data-stage-request-stage]');
      const group = row.querySelector('[data-stage-request-start-group]');
      const input = row.querySelector('[data-stage-request-start-date]');
      const hint = row.querySelector('[data-stage-request-start-hint]');
      const stage = stageOptionFor(stageSelect?.value || '');
      const visible = status === 'Completed';

      group?.classList.toggle('d-none', !visible);
      if (input) {
        input.disabled = !visible;
        input.required = false;
        input.min = visible ? (stage?.earliestStart || '') : '';
        input.max = visible ? (stage?.actualToday || todayIso()) : '';
        if (!visible) {
          input.value = '';
        } else if (preferredValue) {
          input.value = preferredValue;
        } else if (resetValue) {
          input.value = retainedStartDate(stage);
        }
      }

      if (!hint) return;
      if (!visible) {
        hint.textContent = '';
      } else if (stage?.actualStart) {
        hint.textContent = 'Existing stage start. Edit it only when the recorded date needs correction.';
      } else if (stage?.startSource && stage?.suggestedStart && stage?.earliestStart) {
        hint.textContent = `Suggested: ${formatDate(stage.suggestedStart)}. Same-day start on ${formatDate(stage.earliestStart)}, when ${stage.startSource} was completed, is permitted.`;
      } else if (stage?.startSource && stage?.suggestedStart) {
        hint.textContent = `Suggested as the day after ${stage.startSource} was completed. You may edit it.`;
      } else if (stage?.suggestedStart) {
        hint.textContent = 'Suggested from the preceding workflow stage. You may edit it.';
      } else {
        hint.textContent = 'No usable predecessor completion date is recorded. Enter a start date or leave it blank.';
      }
    }

    function refreshCarriedStartState(row) {
      const targetSelect = row.querySelector('[data-stage-request-target]');
      const startInput = row.querySelector('[data-stage-request-start-date]');
      const container = row.querySelector('[data-stage-request-carried-start]');
      const text = row.querySelector('[data-stage-request-carried-start-text]');
      if (!container || !text) return;

      const visible = targetSelect?.value === 'Completed';
      const startDate = visible ? (startInput?.value || '') : '';
      container.classList.toggle('d-none', !visible);
      text.textContent = startDate
        ? `Proposed start: ${formatDate(startDate)}. This field remains editable until submission.`
        : 'No start date will be proposed for this completion update.';
    }

    function refreshNoteState() {
      if (!rowsContainer) return;
      const rows = Array.from(rowsContainer.querySelectorAll('[data-stage-request-row]'));
      rows.forEach((row) => {
        const stageSelect = row.querySelector('[data-stage-request-stage]');
        const targetSelect = row.querySelector('[data-stage-request-target]');
        const noteInput = row.querySelector('[data-stage-request-note]');
        const qualifier = row.querySelector('[data-stage-request-note-qualifier]');
        const hint = row.querySelector('[data-stage-request-note-hint]');
        const currentStatus = row.dataset.currentStatus || stageOptionFor(stageSelect?.value || '')?.currentStatus || 'NotStarted';
        const required = requiresNote(currentStatus, targetSelect?.value || '');
        if (noteInput) noteInput.required = required;
        if (qualifier) qualifier.textContent = required ? '(required)' : '(optional)';
        if (hint) {
          hint.textContent = required
            ? 'Explain this exceptional or coordinated update for the HoD.'
            : 'Add context for the HoD where useful.';
        }
      });
    }

    function refreshStageSelectAvailability() {
      if (!rowsContainer) return;
      const selects = Array.from(rowsContainer.querySelectorAll('[data-stage-request-stage]'));
      const selectedValues = selects.map((select) => select.value).filter(Boolean);

      selects.forEach((select) => {
        Array.from(select.options).forEach((option) => {
          const selectedElsewhere = option.value !== select.value
            && selectedValues.includes(option.value);
          option.disabled = selectedElsewhere;
        });
      });

      if (addButton) {
        addButton.disabled = selects.length >= stageOptions.length;
        addButton.title = addButton.disabled ? 'All project stages are already included.' : '';
      }
    }

    function setRemoveButtonsState() {
      if (!rowsContainer) return;
      const rows = Array.from(rowsContainer.querySelectorAll('[data-stage-request-row]'));
      rows.forEach((row) => {
        const removeButton = row.querySelector('[data-stage-request-remove]');
        if (removeButton) {
          removeButton.disabled = rows.length === 1 || row.dataset.locked === 'true';
          removeButton.classList.toggle('d-none', rows.length === 1 || row.dataset.locked === 'true');
        }
      });
      refreshStageSelectAvailability();
      refreshNoteState();
    }

    function populateStageSelect(select, selectedCode) {
      if (!select) return;
      select.innerHTML = '';
      stageOptions.forEach((opt) => {
        const option = document.createElement('option');
        option.value = opt.code;
        option.textContent = `${opt.code} — ${opt.name}`;
        option.selected = selectedCode === opt.code;
        select.appendChild(option);
      });
    }

    function updateRowFromStage(row, preferredTarget = '', preferredDate = '', preferredStartDate = '', preferredNote = '') {
      const stageSelect = row.querySelector('[data-stage-request-stage]');
      const stageCode = stageSelect?.value || '';
      const stage = stageOptionFor(stageCode);
      const currentStatus = stage?.currentStatus || 'NotStarted';
      row.dataset.currentStatus = currentStatus;

      const rowTitle = row.querySelector('[data-stage-request-row-title]');
      const currentState = row.querySelector('[data-stage-request-current-state]');
      if (rowTitle) rowTitle.textContent = stage?.name || 'Stage';
      if (currentState) {
        const pendingText = stage?.pendingStatus
          ? ` · Pending: ${statusLabel(stage.pendingStatus)}`
          : '';
        currentState.textContent = `Current official status: ${statusLabel(currentStatus)}${pendingText}`;
      }

      const effectiveTarget = preferredTarget || stage?.pendingStatus || '';
      const effectiveDate = preferredDate || stage?.pendingDate || '';
      const effectiveNote = preferredNote || stage?.pendingNote || '';
      const selectedTarget = configureTargetSelect(row, currentStatus, effectiveTarget);
      setDateState(row, selectedTarget, { resetValue: !effectiveDate, preferredValue: effectiveDate });
      setStartDateState(row, selectedTarget, {
        resetValue: !preferredStartDate,
        preferredValue: preferredStartDate
      });

      const noteInput = row.querySelector('[data-stage-request-note]');
      if (noteInput) noteInput.value = effectiveNote;
      refreshCarriedStartState(row);
      refreshNoteState();
      renderSummary();
    }

    function proposalDescription(stage, currentStatus, targetStatus, requestedDate, requestedStartDate = '') {
      const stageName = stage?.name || stage?.code || 'Stage';
      const dateText = requestedDate ? formatDate(requestedDate) : null;

      if (targetStatus === 'Completed') {
        const startDate = requestedStartDate || retainedStartDate(stage);
        const parts = [];
        if (startDate) parts.push(`Start ${formatDate(startDate)}`);
        parts.push(dateText ? `Complete ${dateText}` : 'Complete');
        return `${stageName} — ${parts.join(' → ')}`;
      }

      const action = transitionLabel(currentStatus || stage?.currentStatus || 'NotStarted', targetStatus);
      const config = dateConfiguration(targetStatus);
      return `${stageName} — ${action}${dateText ? ` · ${config.label} ${dateText}` : ''}`;
    }

    function appendSummaryItem(description, kind, kindClass) {
      const item = document.createElement('li');
      item.className = 'stage-update-summary__item';

      const line = document.createElement('div');
      line.className = 'stage-update-summary__line';

      const text = document.createElement('span');
      text.textContent = description;
      line.appendChild(text);

      const badge = document.createElement('span');
      badge.className = `stage-update-summary__kind ${kindClass || ''}`.trim();
      badge.textContent = kind;
      line.appendChild(badge);

      item.appendChild(line);
      summaryList.appendChild(item);
    }

    function renderSummary() {
      if (!summaryList || !rowsContainer) return;
      summaryList.innerHTML = '';

      const rowsByStage = new Map();
      rowsContainer.querySelectorAll('[data-stage-request-row]').forEach((row) => {
        const stageSelect = row.querySelector('[data-stage-request-stage]');
        const targetSelect = row.querySelector('[data-stage-request-target]');
        const dateInput = row.querySelector('[data-stage-request-date]');
        const startDateInput = row.querySelector('[data-stage-request-start-date]');
        const noteInput = row.querySelector('[data-stage-request-note]');
        if (!stageSelect?.value || !targetSelect?.value) return;
        rowsByStage.set(stageSelect.value, {
          currentStatus: row.dataset.currentStatus || stageOptionFor(stageSelect.value)?.currentStatus || 'NotStarted',
          targetStatus: targetSelect.value,
          requestedDate: dateInput?.value || '',
          requestedStartDate: startDateInput?.value || '',
          note: noteInput?.value?.trim() || ''
        });
      });

      let itemCount = 0;
      stageOptions.forEach((stage) => {
        const row = rowsByStage.get(stage.code);
        const hasPending = Boolean(stage.pendingStatus);

        if (hasPending && row) {
          const changed = row.targetStatus !== stage.pendingStatus
            || row.requestedDate !== (stage.pendingDate || '')
            || row.requestedStartDate !== (stage.pendingStartDate || '')
            || row.note !== (stage.pendingNote || '').trim();

          if (changed) {
            appendSummaryItem(
              proposalDescription(stage, stage.currentStatus, stage.pendingStatus, stage.pendingDate, stage.pendingStartDate),
              'Existing pending',
              ''
            );
            appendSummaryItem(
              proposalDescription(stage, row.currentStatus, row.targetStatus, row.requestedDate, row.requestedStartDate),
              'Current revision',
              'is-revision'
            );
            itemCount += 2;
          } else {
            appendSummaryItem(
              proposalDescription(stage, stage.currentStatus, stage.pendingStatus, stage.pendingDate, stage.pendingStartDate),
              'Pending update',
              ''
            );
            itemCount += 1;
          }
          return;
        }

        if (hasPending) {
          appendSummaryItem(
            proposalDescription(stage, stage.currentStatus, stage.pendingStatus, stage.pendingDate, stage.pendingStartDate),
            'Existing pending',
            ''
          );
          itemCount += 1;
          return;
        }

        if (row) {
          appendSummaryItem(
            proposalDescription(stage, row.currentStatus, row.targetStatus, row.requestedDate, row.requestedStartDate),
            'New update',
            'is-new'
          );
          itemCount += 1;
        }
      });

      if (itemCount === 0) {
        const empty = document.createElement('li');
        empty.textContent = 'No stages selected yet.';
        summaryList.appendChild(empty);
      }
    }

    // Each cloned row gets unique ids so its labels and hints are tied to their controls
    // for assistive technology (discovery C5: the template's labels had no "for").
    let rowSequence = 0;
    function linkRowLabels(row) {
      rowSequence += 1;
      const controls = [
        ['stage', '[data-stage-request-stage]'],
        ['target', '[data-stage-request-target]'],
        ['start', '[data-stage-request-start-date]'],
        ['date', '[data-stage-request-date]'],
        ['note', '[data-stage-request-note]']
      ];
      controls.forEach(([name, selector]) => {
        const control = row.querySelector(selector);
        if (!control || !control.parentElement) return;
        const id = `stage-request-${rowSequence}-${name}`;
        control.id = id;
        const label = control.parentElement.querySelector('label');
        if (label) label.htmlFor = id;
        const hint = control.parentElement.querySelector('.form-text');
        if (hint) {
          hint.id = `${id}-hint`;
          control.setAttribute('aria-describedby', hint.id);
        }
      });
    }

    function createRow({ stageCode = '', targetStatus = '', requestedDate = '', requestedStartDate = '', note = '', locked = false } = {}) {
      if (!rowsContainer || !rowTemplate) return null;
      const fragment = rowTemplate.content.cloneNode(true);
      const row = fragment.querySelector('[data-stage-request-row]');
      if (!row) return null;
      row.dataset.locked = locked ? 'true' : 'false';
      linkRowLabels(row);

      const stageSelect = row.querySelector('[data-stage-request-stage]');
      const selectedCodes = rowsContainer
        ? new Set(Array.from(rowsContainer.querySelectorAll('[data-stage-request-stage]')).map((select) => select.value).filter(Boolean))
        : new Set();
      const defaultStageCode = stageCode || stageOptions.find((option) => !selectedCodes.has(option.code))?.code || stageOptions[0]?.code || '';
      populateStageSelect(stageSelect, defaultStageCode);
      if (stageSelect && locked) {
        stageSelect.disabled = true;
        stageSelect.setAttribute('aria-readonly', 'true');
      }

      rowsContainer.appendChild(fragment);
      updateRowFromStage(row, targetStatus, requestedDate, requestedStartDate, note);

      const removeButton = row.querySelector('[data-stage-request-remove]');
      removeButton?.addEventListener('click', () => {
        row.remove();
        setRemoveButtonsState();
        renderSummary();
      });

      stageSelect?.addEventListener('change', () => {
        updateRowFromStage(row);
        refreshStageSelectAvailability();
      });

      const targetSelect = row.querySelector('[data-stage-request-target]');
      targetSelect?.addEventListener('change', () => {
        setDateState(row, targetSelect.value, { resetValue: true });
        setStartDateState(row, targetSelect.value, { resetValue: true });
        refreshCarriedStartState(row);
        refreshNoteState();
        renderSummary();
      });

      row.querySelector('[data-stage-request-date]')?.addEventListener('input', renderSummary);
      row.querySelector('[data-stage-request-start-date]')?.addEventListener('input', () => {
        refreshCarriedStartState(row);
        renderSummary();
      });
      row.querySelector('[data-stage-request-note]')?.addEventListener('input', renderSummary);

      setRemoveButtonsState();
      renderSummary();
      return row;
    }

    document.addEventListener('click', (event) => {
      const trigger = event.target.closest('[data-stage-request]');
      if (!trigger || trigger.disabled) return;
      event.preventDefault();

      const projectId = trigger.getAttribute('data-project') || '';
      const stageCode = trigger.getAttribute('data-stage') || '';
      const stageName = trigger.getAttribute('data-stage-name') || stageCode || 'stage';
      const pendingStatus = trigger.getAttribute('data-pending-status') || '';
      const pendingDate = trigger.getAttribute('data-pending-date') || '';
      const pendingStartDate = trigger.getAttribute('data-pending-start-date') || '';
      const pendingNote = trigger.getAttribute('data-pending-note') || '';
      const isEditingPending = Boolean(pendingStatus);

      if (projectInput) projectInput.value = projectId;
      if (rowsContainer) {
        rowsContainer.innerHTML = '';
        createRow({
          stageCode,
          targetStatus: pendingStatus,
          requestedDate: pendingDate,
          requestedStartDate: pendingStartDate,
          note: pendingNote,
          locked: true
        });
      }

      if (titleElement) titleElement.textContent = isEditingPending ? `Edit ${stageName} stage update` : `Update ${stageName} stage`;
      if (subtitleElement) {
        subtitleElement.textContent = isEditingPending
          ? 'Revise the update currently awaiting HoD approval.'
          : 'Submit the proposed status and date for HoD approval.';
      }
      conflictContainer?.classList.toggle('d-none', !isEditingPending);
      if (errorContainer) {
        errorContainer.classList.add('d-none');
        errorContainer.textContent = '';
      }
      if (submitButton) {
        submitButton.disabled = false;
        submitButton.textContent = 'Submit for approval';
      }
      modal.show();
    });

    addButton?.addEventListener('click', () => createRow());

    if (!form) return;

    form.addEventListener('submit', async (event) => {
      event.preventDefault();
      if (!projectInput || !rowsContainer || !tokenInput) return;

      refreshNoteState();
      const invalidControl = form.querySelector(':invalid');
      if (invalidControl) {
        invalidControl.reportValidity();
        return;
      }

      if (submitButton) submitButton.disabled = true;
      if (errorContainer) {
        errorContainer.classList.add('d-none');
        errorContainer.textContent = '';
      }

      const stagesPayload = [];
      rowsContainer.querySelectorAll('[data-stage-request-row]').forEach((row) => {
        const stageSelect = row.querySelector('[data-stage-request-stage]');
        const targetSelect = row.querySelector('[data-stage-request-target]');
        const dateInput = row.querySelector('[data-stage-request-date]');
        const startDateInput = row.querySelector('[data-stage-request-start-date]');
        const noteInput = row.querySelector('[data-stage-request-note]');
        if (!stageSelect?.value || !targetSelect?.value) return;
        stagesPayload.push({
          stageCode: stageSelect.value,
          requestedStatus: targetSelect.value,
          requestedDate: dateInput?.value || null,
          requestedStartDate: targetSelect.value === 'Completed' && startDateInput?.value
            ? startDateInput.value
            : null,
          note: noteInput?.value?.trim() || null
        });
      });

      if (stagesPayload.length === 0) {
        renderErrors(errorContainer, ['Select at least one stage to update.']);
        if (submitButton) submitButton.disabled = false;
        return;
      }

      const stageCodes = stagesPayload.map((stage) => stage.stageCode.toLowerCase());
      const duplicateStage = stageCodes.find((code, index) => stageCodes.indexOf(code) !== index);
      if (duplicateStage) {
        renderErrors(errorContainer, ['Include each stage once in this submission. You can revise the same stage again at any time through a later update.']);
        if (submitButton) submitButton.disabled = false;
        return;
      }

      const payload = {
        projectId: Number.parseInt(projectInput.value, 10) || 0,
        stages: stagesPayload
      };

      try {
        const response = await postJson('/Projects/Stages/RequestChange', payload, tokenInput.value);
        if (response.status === 403) {
          renderErrors(errorContainer, ['Only the Project Officer assigned to this project can submit stage updates.']);
          if (submitButton) submitButton.disabled = false;
          return;
        }
        if (response.status === 422) {
          const data = await response.json().catch(() => null);
          const details = Array.isArray(data?.details) ? data.details : [];
          const rawMessages = details.length > 0
            ? details.flatMap((item) => {
              const errs = Array.isArray(item?.errors) && item.errors.length > 0
                ? item.errors
                : [];
              return errs;
            })
            : [];
          if (Array.isArray(data?.errors)) rawMessages.push(...data.errors);
          const messages = Array.from(new Set(
            rawMessages
              .filter((message) => typeof message === 'string' && message.trim())
              .map((message) => message.trim())
          ));
          renderErrors(errorContainer, messages.length > 0 ? messages : ['The stage update could not be submitted.']);
          if (submitButton) submitButton.disabled = false;
          return;
        }
        if (!response.ok) {
          renderErrors(errorContainer, ['Unable to submit the stage update right now.']);
          if (submitButton) submitButton.disabled = false;
          return;
        }
        const data = await response.json().catch(() => null);
        if (!data?.ok) {
          renderErrors(errorContainer, ['Unable to submit the stage update right now.']);
          if (submitButton) submitButton.disabled = false;
          return;
        }

        modal.hide();
        queueStageRefresh(`${stagesPayload.length} stage update${stagesPayload.length === 1 ? '' : 's'} sent for HoD approval. ${stagesPayload.length === 1 ? 'It shows' : 'They show'} on the timeline as pending until the HoD decides.`, 'success');
      } catch (error) {
        console.error(error);
        renderErrors(errorContainer, ['Unable to submit the stage update right now.']);
        if (submitButton) submitButton.disabled = false;
      }
    });
  }
  function bootInlineStageDecisions() {
    document.addEventListener('click', async (event) => {
      const button = event.target.closest('[data-stage-decision-inline]');
      if (!button) {
        return;
      }

      event.preventDefault();

      if (button.disabled) {
        return;
      }

      const decisionRaw = button.getAttribute('data-decision') || '';
      const decision = decisionRaw.trim();
      if (!decision) {
        return;
      }

      const requestId = Number.parseInt(button.getAttribute('data-request-id') || '', 10);
      if (!requestId) {
        return;
      }

      const dropdownMenu = button.closest('.dropdown-menu');
      if (dropdownMenu) {
        const toggle = dropdownMenu.previousElementSibling;
        if (toggle) {
          const dropdown = bootstrap.Dropdown.getOrCreateInstance(toggle);
          dropdown.hide();
        }
      }

      const stageCode = button.getAttribute('data-stage') || '';
      const stageLabel = button.getAttribute('data-stage-name') || stageCode || 'stage';
      const tokenInput = document.querySelector('[data-stage-decision-token]');
      const token = tokenInput ? tokenInput.value : '';

      if (!token) {
        showToast('Unable to update the stage right now.', 'danger');
        return;
      }

      button.disabled = true;
      let decided = false;
      const places = document.querySelectorAll(
        `[data-stage-row="${escapeSelector(stageCode)}"]${button.closest('[data-current-stage-card]') ? ', [data-current-stage-card]' : ''}`);
      places.forEach((place) => place.setAttribute('data-loading', 'true'));

      try {
        const response = await postJson('/Projects/Stages/DecideChange', {
          requestId,
          decision,
          decisionNote: null
        }, token || '');

        if (response.status === 403) {
          showToast('You are not allowed to decide this request.', 'danger');
          return;
        }

        if (response.status === 404 || response.status === 409) {
          const message = response.status === 404
            ? 'Request not found.'
            : 'This request has already been decided.';
          decided = true;
          closeRequest(requestId);
          queueStageRefresh(message, 'warning');
          return;
        }

        if (response.status === 422) {
          // The server says why, for example that an earlier stage has no completion date.
          const refused = await response.json().catch(() => null);
          showToast(refused?.error || 'Unable to update the stage right now.', 'danger');
          return;
        }

        if (!response.ok) {
          showToast('Unable to update the stage right now.', 'danger');
          return;
        }

        const data = await response.json().catch(() => null);
        if (!data?.ok) {
          showToast('Unable to update the stage right now.', 'danger');
          return;
        }

        // The current stage's card, the rows, the header and the banner can all change with one
        // decision, so the page is drawn again by the server.
        decided = true;
        closeRequest(requestId);
        refreshAfterDecision(decision, stageLabel, data.warnings);
      } catch (error) {
        console.error(error);
        showToast('Unable to update the stage right now.', 'danger');
      } finally {
        button.disabled = decided;
        places.forEach((place) => place.removeAttribute('data-loading'));
      }
    });
  }

  function bootStageDecisions() {
    const list = document.querySelector('[data-stage-decision-list]');
    if (!list) {
      return;
    }

    const tokenInput = document.querySelector('[data-stage-decision-token]');
    const token = tokenInput ? tokenInput.value : '';
    list.addEventListener('click', async (event) => {
      const button = event.target.closest('[data-stage-decision]');
      if (!button) {
        return;
      }

      event.preventDefault();

      if (button.disabled) {
        return;
      }

      const decisionRaw = button.getAttribute('data-stage-decision') || '';
      const decision = decisionRaw.trim();
      if (!decision) {
        return;
      }

      const item = button.closest('[data-stage-request-item]');
      if (!item) {
        return;
      }

      const requestId = Number.parseInt(item.getAttribute('data-request-id') || '', 10);
      if (!requestId) {
        return;
      }

      const stageCode = item.getAttribute('data-stage-code') || '';
      const stageLabel = item.getAttribute('data-stage-label') || stageCode || 'stage';
      const noteInput = item.querySelector('[data-stage-decision-note]');
      const note = noteInput && noteInput.value ? noteInput.value.trim() : null;
      const errorContainer = item.querySelector('[data-stage-decision-error]');
      const buttons = item.querySelectorAll('[data-stage-decision]');

      const enableControls = () => {
        buttons.forEach((btn) => {
          btn.disabled = false;
        });
        if (noteInput) {
          noteInput.disabled = false;
        }
      };

      buttons.forEach((btn) => {
        btn.disabled = true;
      });
      if (noteInput) {
        noteInput.disabled = true;
      }

      if (errorContainer) {
        errorContainer.classList.add('d-none');
        errorContainer.textContent = '';
      }

      let removed = false;

      try {
        console.debug('[DecideChange] requestId:', requestId, 'decision:', decision);
        const response = await postJson('/Projects/Stages/DecideChange', {
          requestId,
          decision,
          decisionNote: note
        }, token || '');

        if (response.status === 403) {
          showToast('You are not allowed to decide this request.', 'danger');
          enableControls();
          return;
        }

        if (response.status === 404 || response.status === 409) {
          const message = response.status === 404
            ? 'Request not found.'
            : 'This request has already been decided.';
          removed = true;
          closeRequest(requestId);
          queueStageRefresh(message, 'warning');
          return;
        }

        if (response.status === 422) {
          const data422 = await response.json().catch(() => null);
          const message = data422?.error || 'Validation failed.';
          if (errorContainer) {
            errorContainer.textContent = message;
            errorContainer.classList.remove('d-none');
          }
          enableControls();
          return;
        }

        if (!response.ok) {
          showToast('Unable to update the stage right now.', 'danger');
          enableControls();
          return;
        }

        const data = await response.json().catch(() => null);
        if (!data?.ok) {
          showToast('Unable to update the stage right now.', 'danger');
          enableControls();
          return;
        }

        // The current stage's card, the rows, the header and the banner can all change with one
        // decision, so the page is drawn again by the server.
        removed = true;
        closeRequest(requestId);
        refreshAfterDecision(decision, stageLabel, data.warnings);
      } catch (error) {
        console.error(error);
        showToast('Unable to update the stage right now.', 'danger');
      } finally {
        if (!removed) {
          enableControls();
        }
      }
    });
  }

  function boot() {
    if (typeof bootstrap === 'undefined' || !bootstrap.Modal || !bootstrap.Toast) {
      return;
    }

    showQueuedStageMessage();
    restoreDecisionNotes();
    bootDirectApply();
    bootStageRequest();
    bootInlineStageDecisions();
    bootStageDecisions();
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', boot, { once: true });
  } else {
    boot();
  }
})();
