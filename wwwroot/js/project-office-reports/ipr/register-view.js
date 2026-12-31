(() => {
  'use strict';

  // IPR register view: instant filters, grouping and the record panel.
  // Rows carry their status facts from the server (data-counted / data-closed come from
  // IprStatusPolicy), so this file only matches rows against the chosen filters. The URL
  // keeps the same parameter names the server binds, so links, reloads and Export agree.

  const root = document.querySelector('[data-ipr-register]');
  if (!root) return;

  const rowsBody = root.querySelector('[data-ipr-rows]');
  const rows = Array.from(root.querySelectorAll('[data-ipr-row]'));
  const panel = root.querySelector('[data-ipr-panel]');
  const scrim = root.querySelector('[data-ipr-panel-scrim]');
  const exportLinks = Array.from(document.querySelectorAll('[data-ipr-export]'));
  const viewLinks = Array.from(document.querySelectorAll('[data-ipr-view]'));
  const CLOSED = ['Rejected', 'Withdrawn'];
  const GROUP_LABELS = { project: 'Project', status: 'Status', year: 'Filing year' };

  let records = [];
  try {
    records = JSON.parse(document.getElementById('iprRecordData')?.textContent || '[]');
  } catch {
    records = [];
  }
  const recordsById = new Map(records.map(record => [String(record.Id), record]));

  // Pending-age bands come from the server (IprQueryFilter.PendingAgeRange), never re-typed here.
  const ageBands = (() => {
    try { return JSON.parse(root.dataset.iprAgeBands || '{}'); } catch { return {}; }
  })();

  const initial = (() => {
    try { return JSON.parse(root.dataset.iprState || '{}'); } catch { return {}; }
  })();

  const state = {
    query: initial.query || '',
    types: Array.isArray(initial.types) ? initial.types.slice() : [],
    statuses: Array.isArray(initial.statuses) ? initial.statuses.slice() : [],
    year: initial.year || '',
    dateBasis: initial.dateBasis || 'Filed',
    // Inclusive date window (yyyy-MM-dd) on the basis date, from a Command desk drill-down.
    from: initial.from || '',
    to: initial.to || '',
    rangeLabel: initial.rangeLabel || '',
    linkage: initial.linkage || 'All',
    evidence: initial.evidence || 'All',
    pendingAge: initial.pendingAge || 'Any',
    projectId: initial.projectId || '',
    group: initial.group || '',
    // Column key, "-" in front for descending; '-filed' is the order the server sends.
    sort: initial.sort || '-filed',
    selectedId: initial.selectedRecordId || ''
  };

  const rowFacts = rows.map(row => ({
    row,
    id: row.dataset.id,
    type: row.dataset.type,
    status: row.dataset.status,
    counted: row.dataset.counted === 'true',
    closed: row.dataset.closed === 'true',
    files: Number.parseInt(row.dataset.files || '0', 10) || 0,
    projectId: row.dataset.projectId || '',
    project: row.dataset.project || '',
    filedYear: row.dataset.filedYear || '',
    grantedYear: row.dataset.grantedYear || '',
    // yyyy-MM-dd in IST, so a date window compares as text.
    filedOn: row.dataset.filedOn || '',
    grantedOn: row.dataset.grantedOn || '',
    pendingDays: row.dataset.pendingDays === undefined || row.dataset.pendingDays === '' ? null : Number(row.dataset.pendingDays),
    // Title, filing number and project, one per line; matched separately like the server.
    searchFields: (row.dataset.search || '').split('\n').map(field => field.toLowerCase())
  }));

  // ---- Filtering ---------------------------------------------------------------------------

  const statusScope = statuses => {
    if (statuses.length === 0) return 'counted';
    if (statuses.length === 1 && (statuses[0] === 'Filed' || statuses[0] === 'Granted')) return statuses[0];
    if (statuses.every(status => CLOSED.includes(status))) return 'closed';
    return '';
  };

  const statusesForScope = scope => ({
    counted: [],
    Filed: ['Filed'],
    Granted: ['Granted'],
    closed: CLOSED.slice()
  })[scope] || [];

  // Same rule as IprQueryFilter.SearchWords: every word in some field, in any order.
  const searchWords = text => Array.from(new Set(text.toLowerCase().split(/\s+/).filter(Boolean))).slice(0, 12);

  const matches = (fact, filters) => {
    if (filters.statuses.length === 0) {
      if (!fact.counted) return false;
    } else if (!filters.statuses.includes(fact.status)) {
      return false;
    }
    if (filters.types.length === 1 && fact.type !== filters.types[0]) return false;
    if (filters.projectId) {
      if (fact.projectId !== filters.projectId) return false;
    } else if (filters.linkage === 'Unassigned' && fact.projectId) {
      return false;
    } else if (filters.linkage === 'Linked' && !fact.projectId) {
      return false;
    }
    if (filters.pendingAge && filters.pendingAge !== 'Any') {
      const band = ageBands[filters.pendingAge];
      if (band) {
        if (fact.status !== 'Filed' || fact.pendingDays === null) return false;
        if (fact.pendingDays < band.min || (band.max !== null && fact.pendingDays >= band.max)) return false;
      }
    }
    if (filters.evidence === 'Missing' && fact.files > 0) return false;
    if (filters.evidence === 'Available' && fact.files === 0) return false;
    if (filters.year) {
      const year = filters.dateBasis === 'Protected' ? fact.grantedYear : fact.filedYear;
      if (year !== filters.year) return false;
    }
    if (filters.from || filters.to) {
      // Inclusive window on the basis date, like IprQueryFilter's FiledFrom/To and ProtectedFrom/To.
      const on = filters.dateBasis === 'Protected' ? fact.grantedOn : fact.filedOn;
      if (!on) return false;
      if (filters.from && on < filters.from) return false;
      if (filters.to && on > filters.to) return false;
    }
    if (filters.query && !searchWords(filters.query).every(word => fact.searchFields.some(field => field.includes(word)))) return false;
    return true;
  };

  const countWith = patch => {
    const filters = Object.assign({}, state, patch);
    return rowFacts.reduce((total, fact) => total + (matches(fact, filters) ? 1 : 0), 0);
  };

  // ---- Grouping ----------------------------------------------------------------------------

  // A group is keyed by what identifies it and shown by its label. Projects are keyed by id,
  // because two projects may share a name; unlinked records sort first.
  const groupOf = fact => {
    if (state.group === 'project') {
      return fact.projectId
        ? { key: `project:${fact.projectId}`, label: fact.project, rank: 1 }
        : { key: 'project:none', label: 'Not linked to a project', rank: 0 };
    }
    if (state.group === 'status') {
      const label = fact.status === 'Filed' ? 'Pending' : fact.status === 'Granted' ? 'Granted' : 'Closed';
      return { key: label, label, rank: ['Pending', 'Granted', 'Closed'].indexOf(label) };
    }
    const year = fact.filedYear || 'No filing date';
    return { key: year, label: year, rank: 0 };
  };

  const groupOrder = (left, right) => {
    if (left.rank !== right.rank) return left.rank - right.rank;
    if (state.group === 'year') return right.label.localeCompare(left.label);
    return left.label.localeCompare(right.label) || left.key.localeCompare(right.key);
  };

  // ---- Sorting -----------------------------------------------------------------------------

  const STATUS_ORDER = ['Filed', 'Granted', 'Rejected', 'Withdrawn'];
  const SORT_VALUES = {
    title: fact => fact.searchFields[0],
    project: fact => fact.project.toLowerCase(),
    type: fact => fact.type,
    status: fact => String(STATUS_ORDER.indexOf(fact.status)),
    filed: fact => fact.filedOn,
    granted: fact => fact.grantedOn
  };
  const sortParts = () => ({ key: state.sort.replace(/^-/, ''), descending: state.sort.startsWith('-') });

  // Records without the value stay at the end both ways; equal ones keep the register's own order.
  const inOrder = facts => {
    const { key, descending } = sortParts();
    const valueOf = SORT_VALUES[key];
    return facts.slice().sort((left, right) => {
      const a = valueOf(left);
      const b = valueOf(right);
      if (!a || !b) return (a ? 0 : 1) - (b ? 0 : 1);
      return a.localeCompare(b, 'en', { numeric: true }) * (descending ? -1 : 1);
    });
  };

  const render = () => {
    const ordered = inOrder(rowFacts);
    const visible = ordered.filter(fact => matches(fact, state));
    const visibleSet = new Set(visible);

    rowsBody.querySelectorAll('[data-ipr-group-row]').forEach(element => element.remove());

    if (state.group) {
      const groups = new Map();
      visible.forEach(fact => {
        const group = groupOf(fact);
        if (!groups.has(group.key)) groups.set(group.key, Object.assign(group, { members: [] }));
        groups.get(group.key).members.push(fact);
      });
      Array.from(groups.values()).sort(groupOrder).forEach(group => {
        const members = group.members;
        const header = document.createElement('tr');
        header.className = 'ipr-table__group';
        header.dataset.iprGroupRow = '';
        const cell = document.createElement('th');
        cell.colSpan = 7;
        cell.scope = 'rowgroup';
        const label = document.createElement('span');
        label.textContent = group.label;
        const count = document.createElement('small');
        count.textContent = `${members.length} ${members.length === 1 ? 'filing' : 'filings'}`;
        cell.append(label, count);
        header.append(cell);
        rowsBody.append(header);
        members.forEach(fact => rowsBody.append(fact.row));
      });
      rowFacts.filter(fact => !visibleSet.has(fact)).forEach(fact => rowsBody.append(fact.row));
    } else {
      ordered.forEach(fact => rowsBody.append(fact.row));
    }

    rowFacts.forEach(fact => {
      fact.row.hidden = !visibleSet.has(fact);
      fact.row.classList.toggle('is-selected', fact.id === state.selectedId);
    });

    renderControls(visible.length);
    syncUrl();
  };

  // ---- Controls ----------------------------------------------------------------------------

  const queryInput = root.querySelector('[data-ipr-filter-query]');
  const typeButtons = Array.from(root.querySelectorAll('[data-ipr-filter-type]'));
  const statusButtons = Array.from(root.querySelectorAll('[data-ipr-filter-status]'));
  const flagButtons = Array.from(root.querySelectorAll('[data-ipr-filter-flag]'));
  const yearSelect = root.querySelector('[data-ipr-filter-year]');
  const yearLabel = root.querySelector('[data-ipr-year-label]');
  const groupSelect = root.querySelector('[data-ipr-group]');
  const resultCount = root.querySelector('[data-ipr-result-count]');
  const clearButtons = Array.from(root.querySelectorAll('[data-ipr-clear]'));
  const empty = root.querySelector('[data-ipr-empty]');
  const projectChip = root.querySelector('[data-ipr-project-chip]');
  const ageChip = root.querySelector('[data-ipr-age-chip]');
  const rangeChip = root.querySelector('[data-ipr-range-chip]');

  const sortChoice = root.querySelector('[data-ipr-sort-choice]');
  const sortButtons = Array.from(root.querySelectorAll('[data-ipr-sort]'));
  if (!SORT_VALUES[sortParts().key]) state.sort = '-filed';

  // Phones: the filters wait behind one button, which says how many are on.
  const filterToggle = root.querySelector('[data-ipr-filter-toggle]');
  const filterTotal = root.querySelector('[data-ipr-filter-total]');
  const orderNote = root.querySelector('[data-ipr-order]');
  filterToggle?.addEventListener('click', () => {
    const open = root.classList.toggle('is-filters-open');
    filterToggle.setAttribute('aria-expanded', open ? 'true' : 'false');
  });
  const filterCount = () => [
    state.types.length, state.statuses.length, state.year, state.from || state.to,
    state.projectId || state.linkage !== 'All', state.evidence !== 'All', state.pendingAge !== 'Any'
  ].filter(Boolean).length;

  const setPressed = (button, on) => {
    button.classList.toggle('is-on', on);
    button.setAttribute('aria-pressed', on ? 'true' : 'false');
  };

  const setCount = (button, value) => {
    const target = button.querySelector('[data-ipr-count]');
    if (target) target.textContent = String(value);
  };

  const hasFilters = () => Boolean(
    state.query || state.types.length || state.statuses.length || state.year || state.from || state.to ||
    state.linkage !== 'All' || state.evidence !== 'All' || state.projectId || state.pendingAge !== 'Any');

  const renderControls = visibleCount => {
    const typeValue = state.types.length === 1 ? state.types[0] : 'all';
    typeButtons.forEach(button => {
      const value = button.dataset.iprFilterType;
      setPressed(button, value === typeValue);
      if (value !== 'all') setCount(button, countWith({ types: [value] }));
    });

    const scope = statusScope(state.statuses);
    statusButtons.forEach(button => {
      const value = button.dataset.iprFilterStatus;
      setPressed(button, value === scope);
      setCount(button, countWith({ statuses: statusesForScope(value) }));
    });

    flagButtons.forEach(button => {
      const flag = button.dataset.iprFilterFlag;
      const on = flag === 'missing' ? state.evidence === 'Missing' : state.linkage === 'Unassigned';
      setPressed(button, on);
      setCount(button, countWith(flag === 'missing'
        ? { evidence: 'Missing' }
        : { linkage: 'Unassigned', projectId: '' }));
      button.disabled = flag === 'unassigned' && Boolean(state.projectId);
    });

    if (yearSelect) {
      if (state.year && !Array.from(yearSelect.options).some(option => option.value === state.year)) {
        yearSelect.add(new Option(state.year, state.year));
      }
      yearSelect.value = state.year;
    }
    if (yearLabel) yearLabel.textContent = state.dateBasis === 'Protected' ? 'Granted in' : 'Filed in';
    if (groupSelect) groupSelect.value = state.group;
    const { key: sortKey, descending } = sortParts();
    sortButtons.forEach(button => {
      const on = button.dataset.iprSort === sortKey;
      button.classList.toggle('is-on', on);
      button.querySelector('i').className = `bi ${on ? (descending ? 'bi-arrow-down' : 'bi-arrow-up') : ''}`.trim();
      if (on) button.closest('th').setAttribute('aria-sort', descending ? 'descending' : 'ascending');
      else button.closest('th').removeAttribute('aria-sort');
    });
    if (queryInput && queryInput.value !== state.query) queryInput.value = state.query;

    if (projectChip) {
      const project = rowFacts.find(fact => fact.projectId && fact.projectId === state.projectId);
      projectChip.classList.toggle('d-none', !state.projectId);
      const label = projectChip.querySelector('[data-ipr-project-chip-label]');
      if (label) label.textContent = state.projectId ? `Project: ${project?.project || state.projectId}` : '';
    }

    if (ageChip) {
      const band = ageBands[state.pendingAge];
      ageChip.classList.toggle('d-none', !band);
      const label = ageChip.querySelector('[data-ipr-age-chip-label]');
      if (label) label.textContent = band ? band.label : '';
    }

    if (rangeChip) {
      const on = Boolean(state.from || state.to);
      rangeChip.classList.toggle('d-none', !on);
      const label = rangeChip.querySelector('[data-ipr-range-chip-label]');
      if (label) label.textContent = on ? state.rangeLabel : '';
    }

    if (resultCount) resultCount.textContent = `${visibleCount} ${visibleCount === 1 ? 'record' : 'records'}`;
    if (sortChoice) {
      // An order that only the headings offer (title, last to first) still has to be named.
      if (!Array.from(sortChoice.options).some(option => option.value === state.sort)) {
        const name = sortChoice.querySelector(`option[value="${sortKey}"]`)?.textContent || sortKey;
        sortChoice.add(new Option(`${name}, reversed`, state.sort));
      }
      sortChoice.value = state.sort;
      const label = sortChoice.selectedOptions[0].textContent;
      if (orderNote) {
        orderNote.textContent = / first$/.test(label) ? label.toLowerCase() : `by ${label.toLowerCase()}`;
        orderNote.hidden = false;
      }
    }
    if (filterTotal) {
      const on = filterCount();
      filterTotal.textContent = String(on);
      filterTotal.hidden = on === 0;
    }
    clearButtons.forEach(button => button.classList.toggle('d-none', !hasFilters()));

    if (empty) {
      const none = visibleCount === 0;
      empty.classList.toggle('d-none', !none);
      const hint = empty.querySelector('[data-ipr-empty-hint]');
      const title = empty.querySelector('[data-ipr-empty-title]');
      if (none && rows.length > 0) {
        if (title) title.textContent = 'No records match';
        if (hint) {
          hint.textContent = statusScope(state.statuses) === 'closed'
            ? 'No filing has been marked rejected or withdrawn.'
            : 'Try another search or remove a filter.';
        }
      }
    }
  };

  const filterParams = () => {
    const params = new URLSearchParams();
    if (state.query) params.set('query', state.query);
    state.types.forEach(type => params.append('types', type));
    state.statuses.forEach(status => params.append('statuses', status));
    if (state.year) params.set('year', state.year);
    if (state.from) params.set('from', state.from);
    if (state.to) params.set('to', state.to);
    if ((state.year || state.from || state.to) && state.dateBasis === 'Protected') params.set('dateBasis', 'Protected');
    if (state.projectId) params.set('projectId', state.projectId);
    else if (state.linkage !== 'All') params.set('linkage', state.linkage);
    if (state.evidence !== 'All') params.set('evidence', state.evidence);
    if (state.pendingAge !== 'Any') params.set('pendingAge', state.pendingAge);
    return params;
  };

  const syncUrl = () => {
    const params = filterParams();
    const url = new URL(window.location.href);
    const next = new URLSearchParams();
    next.set('tab', 'records');
    params.forEach((value, key) => next.append(key, value));
    if (state.group) next.set('group', state.group);
    if (state.sort !== '-filed') next.set('sort', state.sort);
    if (state.selectedId) next.set('selectedRecordId', state.selectedId);
    ['mode', 'id'].forEach(key => {
      const value = url.searchParams.get(key);
      if (value) next.set(key, value);
    });
    url.search = next.toString();
    history.replaceState({}, document.title, url.toString());

    exportLinks.forEach(link => {
      const exportUrl = new URL(link.href, window.location.href);
      const exportParams = new URLSearchParams();
      exportParams.set('handler', 'Export');
      params.forEach((value, key) => exportParams.append(key, value));
      if (state.sort !== '-filed') exportParams.set('sort', state.sort);
      exportUrl.search = exportParams.toString();
      link.href = exportUrl.toString();
    });

    // Register and Insights carry the same filters; search and Group by belong to the Register only.
    // The Action list always opens whole, as its badge counts it.
    viewLinks.forEach(link => {
      const view = link.dataset.iprView;
      if (view === 'followup') return;
      const viewUrl = new URL(link.href, window.location.href);
      const viewParams = new URLSearchParams();
      viewParams.set('tab', view);
      params.forEach((value, key) => {
        if (view === 'records' || key !== 'query') viewParams.append(key, value);
      });
      if (view === 'records' && state.group) viewParams.set('group', state.group);
      if (view === 'records' && state.sort !== '-filed') viewParams.set('sort', state.sort);
      viewUrl.search = viewParams.toString();
      link.href = viewUrl.toString();
    });
  };

  let queryTimer = 0;
  queryInput?.addEventListener('input', () => {
    window.clearTimeout(queryTimer);
    queryTimer = window.setTimeout(() => {
      state.query = queryInput.value.trim();
      render();
    }, 120);
  });

  typeButtons.forEach(button => button.addEventListener('click', () => {
    const value = button.dataset.iprFilterType;
    state.types = value === 'all' ? [] : [value];
    render();
  }));

  statusButtons.forEach(button => button.addEventListener('click', () => {
    state.statuses = statusesForScope(button.dataset.iprFilterStatus);
    render();
  }));

  flagButtons.forEach(button => button.addEventListener('click', () => {
    if (button.dataset.iprFilterFlag === 'missing') {
      state.evidence = state.evidence === 'Missing' ? 'All' : 'Missing';
    } else {
      state.linkage = state.linkage === 'Unassigned' ? 'All' : 'Unassigned';
    }
    render();
  }));

  yearSelect?.addEventListener('change', () => {
    state.year = yearSelect.value;
    if (!state.year && !state.from && !state.to) state.dateBasis = 'Filed';
    render();
  });

  root.querySelector('[data-ipr-range-chip-clear]')?.addEventListener('click', () => {
    state.from = '';
    state.to = '';
    if (!state.year) state.dateBasis = 'Filed';
    render();
  });

  sortChoice?.addEventListener('change', () => {
    state.sort = sortChoice.value;
    render();
  });

  groupSelect?.addEventListener('change', () => {
    state.group = groupSelect.value;
    render();
  });

  // Dates start with the newest, words with A. A second click turns the order around.
  sortButtons.forEach(button => button.addEventListener('click', () => {
    const key = button.dataset.iprSort;
    const isDate = key === 'filed' || key === 'granted';
    const current = sortParts();
    const descending = current.key === key ? !current.descending : isDate;
    state.sort = `${descending ? '-' : ''}${key}`;
    render();
  }));

  root.querySelector('[data-ipr-age-chip-clear]')?.addEventListener('click', () => {
    state.pendingAge = 'Any';
    render();
  });

  root.querySelector('[data-ipr-project-chip-clear]')?.addEventListener('click', () => {
    state.projectId = '';
    render();
  });

  clearButtons.forEach(button => button.addEventListener('click', () => {
    Object.assign(state, { query: '', types: [], statuses: [], year: '', dateBasis: 'Filed', from: '', to: '', linkage: 'All', evidence: 'All', projectId: '', pendingAge: 'Any' });
    render();
    queryInput?.focus();
  }));

  // ---- Record panel ------------------------------------------------------------------------

  const set = (selector, value) => {
    const element = panel?.querySelector(selector);
    if (element) element.textContent = value ?? '';
  };

  // Same "dd MMM yyyy" shape as the server-rendered table (Intl's en-GB writes "Sept").
  const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
  const formatDate = value => {
    const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value || '');
    if (!match) return '—';
    return `${match[3]} ${MONTHS[Number(match[2]) - 1]} ${match[1]}`;
  };

  const editHref = (id, hash) => {
    const url = new URL(window.location.href);
    url.searchParams.set('selectedRecordId', id);
    url.searchParams.set('mode', 'edit');
    url.searchParams.set('id', id);
    url.hash = hash || '';
    return url.toString();
  };

  let lastFocus = null;

  const openPanel = (id, { focus = true } = {}) => {
    const record = recordsById.get(String(id));
    const fact = rowFacts.find(item => item.id === String(id));
    if (!panel || !record || !fact) return;

    const isCopyright = fact.type === 'Copyright';
    const status = record.Status || '';
    const statusModifier = fact.status === 'Granted' ? 'granted' : fact.closed ? 'closed' : 'filed';

    panel.querySelector('[data-ipr-panel-dot]').className = `ipr-type-dot ipr-type-dot--${fact.type.toLowerCase()}`;
    set('[data-ipr-panel-eyebrow]', `${record.IprType} · ${record.ApplicationNumber}`);
    set('[data-ipr-panel-title]', record.Title);
    const badge = panel.querySelector('[data-ipr-panel-status]');
    badge.className = `ipr-status-badge ipr-status-badge--${statusModifier}`;
    badge.textContent = status;

    set('[data-ipr-panel-number]', record.ApplicationNumber);
    set('[data-ipr-panel-type]', record.IprType);
    set('[data-ipr-panel-filed]', formatDate(record.FiledOn));
    set('[data-ipr-panel-granted-label]', isCopyright ? 'Registered on' : 'Granted on');
    set('[data-ipr-panel-granted]', formatDate(record.GrantedOn));
    set('[data-ipr-panel-by]', record.FiledBy || 'Not recorded');

    const projectCell = panel.querySelector('[data-ipr-panel-project]');
    projectCell.replaceChildren();
    if (record.ProjectId) {
      const link = document.createElement('a');
      const base = root.dataset.iprProjectBaseUrl || '/Projects/Overview';
      link.href = `${base}${base.includes('?') ? '&' : '?'}id=${encodeURIComponent(record.ProjectId)}`;
      link.textContent = record.ProjectName;
      projectCell.append(link);
      projectCell.classList.remove('is-muted');
    } else {
      projectCell.textContent = 'Not linked';
      projectCell.classList.add('is-muted');
    }

    set('[data-ipr-panel-progress-filed]', formatDate(record.FiledOn));
    const outcome = panel.querySelector('[data-ipr-panel-progress-outcome]');
    outcome.classList.toggle('is-done', fact.status === 'Granted');
    outcome.classList.toggle('is-closed', fact.closed);
    if (fact.status === 'Granted') {
      set('[data-ipr-panel-outcome-title]', isCopyright ? 'Registered' : 'Granted');
      set('[data-ipr-panel-outcome-text]', formatDate(record.GrantedOn));
    } else if (fact.closed) {
      set('[data-ipr-panel-outcome-title]', fact.status);
      set('[data-ipr-panel-outcome-text]', 'Kept as history; not counted as filed.');
    } else {
      set('[data-ipr-panel-outcome-title]', 'Awaiting outcome');
      set('[data-ipr-panel-outcome-text]', record.PendingAge ? `Pending for ${record.PendingAge}` : 'Pending');
    }

    const files = panel.querySelector('[data-ipr-panel-files]');
    files.replaceChildren();
    const attachments = record.Attachments || [];
    if (attachments.length === 0) {
      const missing = document.createElement('p');
      missing.className = 'ipr-record-panel__missing';
      missing.textContent = 'No filing receipt or grant certificate uploaded yet.';
      files.append(missing);
    } else {
      const downloadBase = root.dataset.iprDownloadUrl || `${window.location.pathname.replace(/\/$/, '')}/Download`;
      attachments.forEach(attachment => {
        const link = document.createElement('a');
        link.className = 'ipr-record-panel__file';
        link.href = `${downloadBase}${downloadBase.includes('?') ? '&' : '?'}iprRecordId=${encodeURIComponent(record.Id)}&attachmentId=${encodeURIComponent(attachment.Id)}`;
        link.target = '_blank';
        link.rel = 'noopener';
        const icon = document.createElement('i');
        icon.className = 'bi bi-file-earmark-pdf';
        icon.setAttribute('aria-hidden', 'true');
        const text = document.createElement('span');
        const name = document.createElement('strong');
        name.textContent = attachment.FileName || 'Attachment';
        const meta = document.createElement('small');
        meta.textContent = [attachment.FileSize, attachment.UploadedBy, attachment.UploadedAt].filter(Boolean).join(' · ');
        text.append(name, meta);
        link.append(icon, text);
        files.append(link);
      });
    }

    const notes = panel.querySelector('[data-ipr-panel-notes]');
    notes.textContent = record.ExternalRemark || 'No notes yet.';
    notes.classList.toggle('is-muted', !record.ExternalRemark);

    const edit = panel.querySelector('[data-ipr-panel-edit]');
    const grant = panel.querySelector('[data-ipr-panel-grant]');
    const evidence = panel.querySelector('[data-ipr-panel-evidence]');
    if (edit) edit.href = editHref(record.Id);
    if (grant) {
      grant.href = editHref(record.Id);
      grant.textContent = isCopyright ? 'Record registration' : 'Record grant';
      grant.classList.toggle('d-none', fact.status !== 'Filed');
    }
    if (evidence) evidence.href = editHref(record.Id, 'iprEvidenceHeading');

    state.selectedId = String(record.Id);
    rowFacts.forEach(item => item.row.classList.toggle('is-selected', item.id === state.selectedId));
    if (panel.hidden) lastFocus = document.activeElement;
    panel.hidden = false;
    if (scrim) scrim.hidden = false;
    document.body.classList.add('ipr-panel-open');
    syncUrl();
    if (focus) panel.focus({ preventScroll: true });
  };

  const closePanel = () => {
    if (!panel || panel.hidden) return;
    panel.hidden = true;
    if (scrim) scrim.hidden = true;
    document.body.classList.remove('ipr-panel-open');
    state.selectedId = '';
    rowFacts.forEach(item => item.row.classList.remove('is-selected'));
    syncUrl();
    if (lastFocus && typeof lastFocus.focus === 'function') lastFocus.focus({ preventScroll: true });
  };

  rowFacts.forEach(fact => {
    fact.row.addEventListener('click', event => {
      if (event.target.closest('a, input, select, textarea, [data-ipr-pdf-menu]')) return;
      openPanel(fact.id);
    });
  });

  panel?.querySelector('[data-ipr-panel-close]')?.addEventListener('click', closePanel);
  scrim?.addEventListener('click', closePanel);

  // ---- Record grant dialog -----------------------------------------------------------------

  // Without Bootstrap, or in a new tab, the button is a plain link to the editor.
  const grantModal = document.querySelector('[data-ipr-grant-modal]');
  const grantButton = panel?.querySelector('[data-ipr-panel-grant]');
  if (grantModal && grantButton && window.bootstrap?.Modal) {
    const part = name => grantModal.querySelector(`[data-ipr-grant-${name}]`);
    const form = part('form');
    const date = part('date');
    const file = part('file');
    const fileError = part('file-error');
    const save = part('save');

    const checkFile = () => {
      const chosen = file.files?.[0];
      let message = '';
      if (chosen && !/\.pdf$/i.test(chosen.name)) message = 'Choose a PDF file.';
      else if (chosen && chosen.size === 0) message = 'This file is empty. Choose another PDF.';
      else if (chosen && chosen.size > Number(grantModal.dataset.maxBytes)) message = `This file is larger than ${grantModal.dataset.maxLabel}. Choose a smaller PDF.`;
      fileError.textContent = message;
      fileError.hidden = !message;
      return !message;
    };

    grantButton.addEventListener('click', event => {
      const record = recordsById.get(state.selectedId);
      if (!record || event.ctrlKey || event.metaKey || event.shiftKey || event.button) return;
      // A grant needs a filing date first: the link goes on to the editor, which asks for both.
      if (!record.FiledOn) return;
      event.preventDefault();
      const isCopyright = rowFacts.find(item => item.id === state.selectedId)?.type === 'Copyright';
      form.reset();
      checkFile();
      save.disabled = false;
      part('id').value = record.Id;
      // Saving returns to the list as it stands now, not as the page was first loaded.
      const view = filterParams();
      if (state.group) view.set('group', state.group);
      if (state.sort !== '-filed') view.set('sort', state.sort);
      part('state').replaceChildren(...Array.from(view, ([name, value]) => {
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = name;
        input.value = value;
        return input;
      }));
      part('title').textContent = isCopyright ? 'Record registration' : 'Record grant';
      part('record').textContent = `${record.Title} · ${record.ApplicationNumber}`;
      part('date-label').textContent = isCopyright ? 'Registered on' : 'Granted on';
      part('file-label').textContent = isCopyright ? 'Registration certificate' : 'Grant certificate';
      part('status').textContent = isCopyright ? 'Registered' : 'Granted';
      save.textContent = isCopyright ? 'Save registration' : 'Save grant';
      date.min = (record.FiledOn || '').slice(0, 10);
      window.bootstrap.Modal.getOrCreateInstance(grantModal).show();
    });
    grantModal.addEventListener('shown.bs.modal', () => date.focus());
    grantModal.addEventListener('hidden.bs.modal', () => grantButton.focus());
    file.addEventListener('change', checkFile);
    form.addEventListener('submit', event => {
      if (!checkFile()) {
        event.preventDefault();
        file.focus();
        return;
      }
      save.disabled = true;
    });
    // Coming back with the browser's Back button must not leave the button dead.
    window.addEventListener('pageshow', () => { save.disabled = false; });
  }

  document.addEventListener('keydown', event => {
    if (!panel || panel.hidden) return;
    // Bootstrap keeps this class until its dialog has closed, so one Escape closes one thing.
    if (document.body.classList.contains('modal-open')) return;
    if (event.key === 'Tab') window.iprTrapFocus?.(panel, event);
    if (event.key === 'Escape' && !document.querySelector('.offcanvas.show, .modal.show, dialog[open]')) {
      closePanel();
    }
  });

  render();
  // The editor stands in the panel's place. It also comes back after a refused save, when the address
  // has no mode, so look for the editor itself.
  const editingOpen = document.getElementById('iprRecordEditor');
  if (state.selectedId && recordsById.has(state.selectedId) && !editingOpen) {
    openPanel(state.selectedId, { focus: false });
  }
})();
