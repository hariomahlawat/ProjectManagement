import { initAsyncMultiselect } from '../../widgets/async-multiselect.js';

(() => {
  initAsyncMultiselect();
  initScheduleToggle();
  initRosterModule();
  initLegacyToggle();
  initLength();
  initUnsavedWarning();
  document.querySelector('[data-training-refused]')?.focus();
})();

function initLegacyToggle() {
  const toggle = document.querySelector('input[name="Input.IsLegacyRecord"]');
  if (!toggle) {
    return;
  }

  const legacyFields = document.querySelector('[data-legacy-fields]');
  const rosterCard = document.querySelector('[data-legacy-roster]');
  const hint = document.querySelector('[data-legacy-hint]');
  const loses = document.querySelector('[data-legacy-loses]');
  const form = toggle.closest('form');
  // The roster module keeps these counts up to date, whichever way the page is showing.
  const listed = (field) => Number(form?.querySelector(`input[name="Input.Counter${field}"]`)?.value) || 0;
  const people = (count) => (count === 1 ? '1 person' : `${count} people`);

  function startFromRoster() {
    const totals = [['LegacyOfficerCount', 'Officers'], ['LegacyJcoCount', 'Jcos'], ['LegacyOrCount', 'Ors']]
      .map(([name, field]) => [form?.querySelector(`input[name="Input.${name}"]`), listed(field)]);
    if (listed('Total') > 0 && totals.every(([box]) => !Number(box?.value))) {
      totals.forEach(([box, count]) => { if (box) box.value = String(count); });
    }
  }

  function updateState() {
    const isLegacy = toggle.checked;

    if (legacyFields) {
      legacyFields.classList.toggle('d-none', !isLegacy);
    }

    if (rosterCard) {
      rosterCard.classList.toggle('d-none', isLegacy);
    }

    if (hint) {
      hint.classList.toggle('d-none', !isLegacy);
    }

    if (loses) {
      const count = isLegacy ? listed('Total') : 0;
      loses.classList.toggle('d-none', count === 0);
      loses.textContent = count === 0 ? '' : `Saving will remove the ${people(count)} listed.`;
    }
  }

  let confirmed = false;
  toggle.addEventListener('change', () => {
    confirmed = false;
    if (toggle.checked) startFromRoster();
    updateState();
  });
  updateState();

  form?.addEventListener('submit', (event) => {
    const count = listed('Total');
    if (event.defaultPrevented || confirmed || !toggle.checked || count === 0 || !window.PrismConfirm) return;
    event.preventDefault();
    window.PrismConfirm.show({
      title: 'Remove the names?',
      message: `Totals only keeps no names. The ${people(count)} listed will be removed from this training.`,
      confirmText: 'Save totals only',
      cancelText: 'Keep the names',
      tone: 'danger',
      irreversible: true
    }).then((answer) => {
      if (!answer) return;
      confirmed = true;
      form.requestSubmit();
    });
  });
}

// How long the training lasts, under the dates. More than a month is unusual enough to say so, and
// more than half a year (nearly always a wrong year) asks before saving.
function initLength() {
  const start = document.querySelector('input[name="Input.StartDate"]');
  const end = document.querySelector('input[name="Input.EndDate"]');
  const line = document.querySelector('[data-training-length]');
  const form = start?.closest('form');
  if (!start || !end || !line || !form) return;

  const days = () => {
    if (start.closest('.d-none') || !start.value || !end.value) return 0;
    return Math.round((Date.parse(end.value) - Date.parse(start.value)) / 86400000) + 1;
  };

  const show = () => {
    const count = days();
    line.hidden = count < 1;
    line.classList.toggle('text-danger', count > 31);
    line.textContent = count < 1 ? '' : `${count.toLocaleString('en-IN')} ${count === 1 ? 'day' : 'days'}${count > 31 ? '. Please check the month and year.' : ''}`;
  };
  [start, end].forEach((box) => ['input', 'change'].forEach((name) => box.addEventListener(name, show)));
  show();

  // Dates already stored are not questioned again.
  const stored = `${start.defaultValue}|${end.defaultValue}`;
  const isStored = document.querySelector('input[name="Input.Id"]')?.value && !document.querySelector('[data-training-refused]');
  let confirmed = false;
  form.addEventListener('submit', (event) => {
    if (event.defaultPrevented || confirmed || days() <= 183 || !window.PrismConfirm) return;
    if (isStored && stored === `${start.value}|${end.value}`) return;
    event.preventDefault();
    window.PrismConfirm.show({
      title: 'Is the year right?',
      message: `This training would last ${days().toLocaleString('en-IN')} days.`,
      confirmText: 'Dates are right',
      cancelText: 'Check the dates',
      tone: 'warning',
      focus: 'cancel'
    }).then((answer) => {
      if (!answer) { end.focus(); return; }
      confirmed = true;
      form.requestSubmit();
    });
  });
}

// Leaving with something typed asks first (the browser shows its own question).
function initUnsavedWarning() {
  const form = document.querySelector('.training-editor__form');
  if (!form) return;

  const read = () => JSON.stringify([...new FormData(form)].filter(([name]) => name.startsWith('Input.')));
  const opened = document.querySelector('[data-training-refused]') ? null : read();
  let leaving = false;

  // At the document, after validation and the question above have had their say.
  document.addEventListener('submit', (event) => { leaving = !event.defaultPrevented; });
  window.addEventListener('pageshow', () => { leaving = false; });
  window.addEventListener('beforeunload', (event) => {
    if (leaving || read() === opened) return;
    event.preventDefault();
    event.returnValue = '';
  });
}

function initScheduleToggle() {
  const scheduleInputs = document.querySelectorAll('input[name="Input.ScheduleMode"]');
  const dateRangeSection = document.querySelector('[data-training-schedule="date-range"]');
  const monthYearSection = document.querySelector('[data-training-schedule="month-year"]');

  function updateVisibility() {
    const selected = document.querySelector('input[name="Input.ScheduleMode"]:checked');
    const mode = selected ? selected.value : null;
    const isDateRange = mode === 'DateRange' || mode === '0';

    if (dateRangeSection) {
      dateRangeSection.classList.toggle('d-none', !isDateRange);
    }

    if (monthYearSection) {
      monthYearSection.classList.toggle('d-none', isDateRange);
    }
  }

  scheduleInputs.forEach((input) => {
    input.addEventListener('change', updateVisibility);
  });

  updateVisibility();
}

function initRosterModule() {
  const context = document.getElementById('trainingRosterContext');
  if (!context) {
    return;
  }

  const rosterBody = document.getElementById('rosterBody');
  const btnAdd = document.getElementById('btnAddRosterRow');
  const officersSpan = document.getElementById('rosterOfficersCount');
  const jcosSpan = document.getElementById('rosterJcosCount');
  const orsSpan = document.getElementById('rosterOrsCount');
  const totalSpan = document.getElementById('rosterTotalCount');
  const sourceLabel = document.getElementById('rosterCounterSource');
  const hasRosterInput = document.querySelector('input[name="Input.HasRoster"]');
  const counterOfficersInput = document.querySelector('input[name="Input.CounterOfficers"]');
  const counterJcosInput = document.querySelector('input[name="Input.CounterJcos"]');
  const counterOrsInput = document.querySelector('input[name="Input.CounterOrs"]');
  const counterTotalInput = document.querySelector('input[name="Input.CounterTotal"]');
  const counterSourceInput = document.querySelector('input[name="Input.CounterSource"]');
  const rosterPayloadInput = document.querySelector('input[name="Input.RosterPayload"]');
  const form = context.closest('form');

  const base64Payload = context.dataset.rows || rosterPayloadInput?.value || '';
  if (base64Payload) {
    try {
      const json = decodeBase64(base64Payload);
      const rows = JSON.parse(json);
      renderRoster(rows);
    } catch {
      // ignore malformed payloads
    }
  } else {
    syncRosterPayload([]);
  }

  recalc();
  markErrors();

  btnAdd?.addEventListener('click', () => {
    const row = addRow();
    recalc();
    row?.querySelector('[data-field="armyNumber"]')?.focus();
  });

  const FIELDS = ['armyNumber', 'rank', 'name', 'unitName'];
  const status = document.getElementById('rosterStatus');
  const ranks = (() => { try { return JSON.parse(context.dataset.ranks || '{}'); } catch { return {}; } })();
  const boxOf = (tr, field) => tr?.querySelector(`[data-field="${field}"]`);
  const placeOf = (target) => {
    const field = target instanceof HTMLInputElement ? FIELDS.indexOf(target.dataset.field) : -1;
    return { field, tr: target instanceof Element ? target.closest('tr') : null };
  };

  // The rank gives the category (TrainingRanks on the server), until someone chooses another.
  // "Sub (AIG)" is a Sub; a rank that is not listed changes nothing.
  function followRank(tr) {
    const select = boxOf(tr, 'category');
    if (!select || tr.dataset.categoryChosen) return;
    const key = rankKey(boxOf(tr, 'rank').value);
    if (Object.hasOwn(ranks, key)) select.value = String(ranks[key]);
  }

  // A recount reads the whole roster, so a paste counts once at its end and not at every box.
  let pasting = false;

  rosterBody?.addEventListener('input', (event) => {
    const { field, tr } = placeOf(event.target);
    if (FIELDS[field] === 'rank') followRank(tr);
    if (!pasting) recalc();
  });
  rosterBody?.addEventListener('change', (event) => {
    if (event.target.dataset?.field === 'category') event.target.closest('tr').dataset.categoryChosen = 'true';
    recalc();
  });

  // Enter goes down the column, as in Excel, and adds a person after the last one.
  rosterBody?.addEventListener('keydown', (event) => {
    if (event.key !== 'Enter' || event.isComposing) return;
    const { field, tr } = placeOf(event.target);
    if (field < 0) return;
    event.preventDefault();
    const last = !tr.nextElementSibling;
    const next = tr.nextElementSibling || addRow();
    recalc();
    boxOf(next, last ? 'armyNumber' : FIELDS[field])?.focus();
  });

  // People on one training often come from one unit: offer the unit above, selected, so typing replaces it.
  rosterBody?.addEventListener('focusin', (event) => {
    const { field, tr } = placeOf(event.target);
    if (FIELDS[field] !== 'unitName' || event.target.value || !boxOf(tr, 'name').value.trim()) return;
    const above = boxOf(tr.previousElementSibling, 'unitName')?.value;
    if (!above) return;
    event.target.value = above;
    event.target.select();
    event.target.dispatchEvent(new Event('input', { bubbles: true }));
  });

  // Rows copied from Excel fill the boxes from the one clicked, adding people as needed.
  rosterBody?.addEventListener('paste', (event) => {
    const { field, tr } = placeOf(event.target);
    const text = event.clipboardData?.getData('text/plain') ?? '';
    if (field < 0 || !/[\t\n]/.test(text.replace(/\r?\n$/, ''))) return;
    event.preventDefault();

    const { columns, rows } = readTable(text, field, (cell) => Object.hasOwn(ranks, rankKey(cell)));
    let current = tr;
    pasting = true;
    rows.forEach((cells, index) => {
      if (index > 0) current = current.nextElementSibling || addRow();
      columns.forEach((name, column) => {
        const value = cells[column];
        if (!name || value === undefined) return;
        if (name === 'category') {
          const category = categoryFromText(value);
          if (category !== null) {
            boxOf(current, 'category').value = String(category);
            current.dataset.categoryChosen = 'true';
          }
          return;
        }
        const box = boxOf(current, name);
        box.value = value;
        box.dispatchEvent(new Event('input', { bubbles: true }));
      });
    });
    pasting = false;
    recalc();
    const filled = rows.filter(hasText).length;
    say(`${filled} ${filled === 1 ? 'row' : 'rows'} pasted. Please check them before saving.`);
    boxOf(current, FIELDS[field])?.focus();
  });

  function say(text, undo) {
    if (!status) return;
    status.hidden = !text;
    status.textContent = text;
    if (!undo) return;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'btn btn-link btn-sm';
    button.textContent = 'Undo';
    button.addEventListener('click', () => { undo(); say(''); });
    status.append(' ', button);
  }
  rosterBody?.addEventListener('click', (event) => {
    const button = event.target instanceof Element ? event.target.closest('[data-action="delete"]') : null;
    if (button) {
      const tr = button.closest('tr');
      const next = tr.nextElementSibling;
      const beside = next || tr.previousElementSibling;
      const who = [boxOf(tr, 'rank').value, boxOf(tr, 'name').value].map((part) => part.trim()).filter(Boolean).join(' ');
      tr.remove();
      recalc();
      (beside?.querySelector('[data-action="delete"]') || btnAdd)?.focus();
      if (who) {
        say(`${who} removed.`, () => {
          rosterBody.insertBefore(tr, next?.isConnected ? next : null);
          recalc();
          boxOf(tr, 'name').focus();
        });
      }
    }
  });

  form?.addEventListener('submit', () => {
    recalc();
  });

  // The server names the row and the box ("Person 2: enter the unit."); show it there too.
  function markErrors() {
    let errors;
    try {
      errors = JSON.parse(context.dataset.errors || '[]');
    } catch {
      return;
    }

    errors.forEach(({ index, field, message }) => {
      const box = rosterBody?.rows[index]?.querySelector(`[data-field="${field}"]`);
      if (!box) return;
      box.classList.add('is-invalid');
      box.setAttribute('aria-invalid', 'true');
      box.title = message;
      box.addEventListener('input', () => {
        box.classList.remove('is-invalid');
        box.removeAttribute('aria-invalid');
        box.removeAttribute('title');
      }, { once: true });
    });
  }

  function addRow(row) {
    if (!rosterBody) {
      return;
    }

    const data = row || {};
    const category = normalizeCategoryValue(data?.category);
    const idValue = typeof data?.id === 'number' && Number.isFinite(data.id)
      ? String(data.id)
      : typeof data?.id === 'string'
        ? data.id
        : '';
    const tr = document.createElement('tr');
    tr.innerHTML = `
      <td class="training-roster-grid__number"><input class="form-control form-control-sm" data-field="armyNumber" aria-label="Army number" placeholder="Army number" autocomplete="off" value="${escapeHtml(data.armyNumber ?? '')}"></td>
      <td class="training-roster-grid__rank"><input class="form-control form-control-sm" data-field="rank" aria-label="Rank" placeholder="Rank" autocomplete="off" value="${escapeHtml(data.rank ?? '')}"></td>
      <td class="training-roster-grid__name"><input class="form-control form-control-sm" data-field="name" aria-label="Name" placeholder="Name" autocomplete="off" value="${escapeHtml(data.name ?? '')}"></td>
      <td class="training-roster-grid__unit"><input class="form-control form-control-sm" data-field="unitName" aria-label="Unit" placeholder="Unit" autocomplete="off" value="${escapeHtml(data.unitName ?? '')}"></td>
      <td class="training-roster-grid__category">
        <select class="form-select form-select-sm" data-field="category" aria-label="Category">
          <option value="0"${category === 0 ? ' selected' : ''}>Officer</option>
          <option value="1"${category === 1 ? ' selected' : ''}>JCO</option>
          <option value="2"${category === 2 ? ' selected' : ''}>OR</option>
        </select>
      </td>
      <td class="training-roster-grid__remove">
        <input type="hidden" data-field="id" value="${escapeHtml(idValue)}">
        <button type="button" class="btn btn-sm btn-outline-danger" data-action="delete" aria-label="Remove this person" title="Remove this person"><i class="bi bi-x-lg" aria-hidden="true"></i></button>
      </td>`;
    rosterBody.appendChild(tr);
    return tr;
  }

  function renderRoster(rows) {
    if (!rosterBody) {
      return;
    }

    const normalized = normalizeRows(rows);
    rosterBody.innerHTML = '';
    normalized.forEach((row) => addRow(row));
    const counts = countRoster(normalized);
    syncRosterPayload(normalized);
    updateCounterSummary(counts.officers, counts.jcos, counts.ors, counts.total);
  }

  function collectRows() {
    if (!rosterBody) {
      return [];
    }

    const rawRows = [];
    rosterBody.querySelectorAll('tr').forEach((tr) => {
      const idValue = tr.querySelector('[data-field="id"]')?.value ?? '';
      const armyNumber = tr.querySelector('[data-field="armyNumber"]')?.value?.trim() ?? '';
      const rank = tr.querySelector('[data-field="rank"]')?.value?.trim() ?? '';
      const name = tr.querySelector('[data-field="name"]')?.value?.trim() ?? '';
      const unitName = tr.querySelector('[data-field="unitName"]')?.value?.trim() ?? '';
      const categoryValue = tr.querySelector('[data-field="category"]')?.value;

      if (!idValue && !armyNumber && !rank && !name && !unitName) {
        return;
      }

      rawRows.push({
        id: idValue,
        armyNumber,
        rank,
        name,
        unitName,
        category: categoryValue
      });
    });

    return normalizeRows(rawRows);
  }

  function syncRosterPayload(rows) {
    const normalized = normalizeRows(rows);
    const payload = encodeBase64(JSON.stringify(normalized));
    context.dataset.rows = payload;
    if (rosterPayloadInput) {
      rosterPayloadInput.value = payload;
    }
    return normalized;
  }

  function recalc() {
    if (!rosterBody) {
      return;
    }

    const normalized = syncRosterPayload(collectRows());
    const counts = countRoster(normalized);
    updateCounterSummary(counts.officers, counts.jcos, counts.ors, counts.total);

    const empty = document.getElementById('rosterEmpty');
    if (empty) {
      empty.hidden = rosterBody.querySelectorAll('tr').length > 0;
    }
  }

  function updateCounterSummary(officers, jcos, ors, total, source) {
    if (officersSpan) officersSpan.textContent = String(officers);
    if (jcosSpan) jcosSpan.textContent = String(jcos);
    if (orsSpan) orsSpan.textContent = String(ors);
    if (totalSpan) totalSpan.textContent = String(total);

    if (sourceLabel) {
      const label = source ? source : total > 0 ? 'Roster' : 'Legacy counts';
      sourceLabel.textContent = `Source: ${label}`;
    }

    if (hasRosterInput) {
      hasRosterInput.value = total > 0 ? 'true' : 'false';
    }

    if (counterOfficersInput) counterOfficersInput.value = String(officers);
    if (counterJcosInput) counterJcosInput.value = String(jcos);
    if (counterOrsInput) counterOrsInput.value = String(ors);
    if (counterTotalInput) counterTotalInput.value = String(total);
    if (counterSourceInput) counterSourceInput.value = source || (total > 0 ? 'Roster' : 'Legacy');
  }

  function normalizeRows(rows) {
    if (!Array.isArray(rows)) {
      return [];
    }

    return rows.map((row) => {
      const idValue = row && Object.prototype.hasOwnProperty.call(row, 'id') ? row.id : null;
      let id = null;
      if (typeof idValue === 'number' && Number.isFinite(idValue)) {
        id = idValue;
      } else if (typeof idValue === 'string') {
        const trimmed = idValue.trim();
        if (trimmed.length > 0 && !Number.isNaN(Number(trimmed))) {
          id = Number(trimmed);
        }
      }

      const armyNumberValue = row?.armyNumber;
      const rankValue = row?.rank;
      const nameValue = row?.name;
      const unitNameValue = row?.unitName;

      return {
        id,
        armyNumber:
          typeof armyNumberValue === 'string'
            ? armyNumberValue
            : armyNumberValue != null
              ? String(armyNumberValue)
              : '',
        rank:
          typeof rankValue === 'string'
            ? rankValue
            : rankValue != null
              ? String(rankValue)
              : '',
        name:
          typeof nameValue === 'string'
            ? nameValue
            : nameValue != null
              ? String(nameValue)
              : '',
        unitName:
          typeof unitNameValue === 'string'
            ? unitNameValue
            : unitNameValue != null
              ? String(unitNameValue)
              : '',
        category: normalizeCategoryValue(row?.category)
      };
    });
  }

  function normalizeCategoryValue(value) {
    const numeric = Number(value);
    if (Number.isNaN(numeric)) {
      return 2;
    }

    if (numeric === 0 || numeric === 1) {
      return numeric;
    }

    return 2;
  }

  function countRoster(rows) {
    const counters = { officers: 0, jcos: 0, ors: 0 };

    rows.forEach((row) => {
      if (row.category === 0) {
        counters.officers += 1;
      } else if (row.category === 1) {
        counters.jcos += 1;
      } else {
        counters.ors += 1;
      }
    });

    counters.total = counters.officers + counters.jcos + counters.ors;
    return counters;
  }
}

function categoryFromText(value) {
  const text = value.trim().toLowerCase().replace(/s$/, '');
  if (text === 'officer' || text === 'offr') return 0;
  if (text === 'jco') return 1;
  return text === 'or' || text === 'other rank' ? 2 : null;
}

const rankKey = (rank) => (rank.split('(')[0].match(/\p{L}/gu) || []).join('').toLowerCase();

const hasText = (cells) => cells.some(Boolean);

// Reads cells copied from Excel. An empty row stays, so the ones after it still reach their own person;
// only the empty rows at the end are dropped. A heading row names the columns; without one they are taken in the
// roster's order from the box that was clicked, after dropping a serial number column.
function readTable(text, firstField, isRank) {
  const table = splitCells(text).map((cells) => cells.map((cell) => cell.replace(/\s+/g, ' ').trim()));
  while (table.length && !hasText(table[table.length - 1])) table.pop();
  const headings = { armyno: 'armyNumber', armynumber: 'armyNumber', no: '', rank: 'rank', name: 'name', unit: 'unitName', unitname: 'unitName', category: 'category' };
  const filled = table.filter(hasText);
  const named = (filled[0] || []).map((cell) => headings[cell.toLowerCase().replace(/[^a-z]/g, '')]);
  if (filled.length > 1 && named.filter(Boolean).length > 1) {
    return { columns: named, rows: table.slice(table.indexOf(filled[0]) + 1) };
  }

  const order = ['armyNumber', 'rank', 'name', 'unitName', 'category'].slice(firstField);
  const counting = filled.every((cells, index) => /^\d+$/.test(cells[0]) && Number(cells[0]) === Number(filled[0][0]) + index);
  // The column that holds the ranks decides: filtered or sorted rows have gaps in their serial numbers,
  // and army numbers can follow each other. Without a known rank, only small numbers that count up in
  // front of all four boxes are taken for serial numbers.
  const ranksIn = (column) => filled.filter((cells) => isRank(cells[column] || '')).length;
  const place = order.indexOf('rank');
  const asIs = place < 0 ? 0 : ranksIn(place);
  const shifted = place < 0 ? 0 : ranksIn(place + 1);
  const width = Math.max(0, ...filled.map((cells) => cells.length));
  const numbered = asIs === shifted ? counting && width > 4 && Number(filled[0][0]) < 1000 : shifted > asIs;
  return { columns: numbered ? ['', ...order] : order, rows: table };
}

// Tab-separated text as Excel writes it: a cell with a line break or quote inside is quoted.
function splitCells(text) {
  const rows = [[]];
  const pattern = /(?:"((?:[^"]|"")*)"(?=\t|\r?\n|$)|([^\t\r\n]*))(\t|\r?\n|$)/gy;
  while (pattern.lastIndex <= text.length) {
    const at = pattern.lastIndex;
    const match = pattern.exec(text);
    if (!match) break;
    rows[rows.length - 1].push(match[1] !== undefined ? match[1].replace(/""/g, '"') : match[2]);
    if (!match[3]) break;
    if (match[3] !== '\t') rows.push([]);
    if (pattern.lastIndex === at) break;
  }
  return rows;
}

// The roster travels as base64 of UTF-8 JSON (the server decodes it as UTF-8).
// atob/btoa alone only handle Latin-1: a name in Devanagari or with a curly
// apostrophe made btoa throw, and the roster was then sent empty.
function decodeBase64(value) {
  try {
    const binary = atob(value);
    const bytes = Uint8Array.from(binary, (c) => c.charCodeAt(0));
    return new TextDecoder().decode(bytes);
  } catch {
    return '';
  }
}

function encodeBase64(value) {
  try {
    const bytes = new TextEncoder().encode(value);
    let binary = '';
    bytes.forEach((b) => { binary += String.fromCharCode(b); });
    return btoa(binary);
  } catch {
    return '';
  }
}

function escapeHtml(value) {
  return String(value ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}
