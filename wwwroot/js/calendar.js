(function () {

  // Asks in the shared PRISM dialog (docs/ux/confirm-dialogs.md); the browser box only if it is missing.
  const askConfirm = options => (window.PrismConfirm?.show
      ? window.PrismConfirm.show(options)
      : Promise.resolve(window.confirm([options.title, options.message].filter(Boolean).join(' '))));

  // FullCalendar globals from index.global.min.js (bundle or individual files)
  const FC = window.FullCalendar;
  const Calendar = FC && FC.Calendar;
  if (!Calendar) { console.error('FullCalendar global bundle missing'); return; }

  // Build a plugin list that only includes plugins that actually exist
  const pluginList = [];
  // Prefer FullCalendar 6 global bundle plugin names; fall back to legacy globals
  const dg = (FC && (FC.dayGridPlugin || FC.dayGrid)) || window.FullCalendarDayGrid;
  const tg = (FC && (FC.timeGridPlugin || FC.timeGrid)) || window.FullCalendarTimeGrid;
  const ls = (FC && (FC.listPlugin || FC.list)) || window.FullCalendarList;
  const ia = (FC && (FC.interactionPlugin || FC.interaction)) || window.FullCalendarInteraction;
  if (dg) pluginList.push(dg);
  if (tg) pluginList.push(tg);
  if (ls) pluginList.push(ls);
  if (ia) pluginList.push(ia);

  const calendarEl = document.getElementById('calendar');
  if (!calendarEl) return;

  const canEdit = (calendarEl.dataset.canEdit || '').toLowerCase() === 'true';
  let showCelebrations = (calendarEl.dataset.showCelebrations || 'true').toLowerCase() === 'true';

  const preferencesForm = document.getElementById('calendarPreferences');
  const showCelebrationsToggle = document.getElementById('showCelebrationsToggle');
  const pageShell = document.querySelector('.calendar-page-shell');
  const antiforgeryInput = preferencesForm?.querySelector('input[name="__RequestVerificationToken"]');
  const preferenceEndpoint = preferencesForm?.dataset.preferenceEndpoint || '/calendar/events/preferences/show-celebrations';

  const canonMap = {
    visit: 'Visit',
    insp: 'Insp',
    inspection: 'Insp',
    conference: 'Conference',
    other: 'Other',
    celebration: 'Celebration',
    birthday: 'Birthday',
    anniversary: 'Anniversary'
  };
  const canon = (raw) => {
    const str = (raw || '').toString();
    return canonMap[str.toLowerCase()] || (str || 'Other');
  };

  const getCelebrationPresentation = (event) => {
    const title = (event?.title || '').trim();
    const explicitType = event?.extendedProps?.celebrationType;
    const titlePrefix = title.match(/^([^:]+):/i)?.[1];
    const type = canon(explicitType || titlePrefix || 'Celebration');
    const name = title
      .replace(/^(Birthday|Anniversary|Celebration)\s*:\s*/i, '')
      .trim() || title || 'Celebration';

    return {
      type,
      name,
      iconClass: type === 'Anniversary' ? 'bi-hearts' : 'bi-gift'
    };
  };

  const getStandardEventTitle = (event) => {
    const title = (event?.title || '').toString().trim();
    return title || 'Untitled event';
  };

  const isListView = (view) => (view?.type || '').toString().startsWith('list');

  const isTimeGridView = (view) => (view?.type || '').toString().startsWith('timeGrid');

  // Turns web addresses written as plain text into links, inside an element whose content is
  // already safe to show. Only http and https addresses; text already inside a link is left.
  // The address becomes the link's text and href as typed, never as HTML.
  const URL_IN_TEXT = /https?:\/\/[^\s<>"']+/g;
  // A full stop that ends the sentence is not part of the address. A closing bracket is left
  // out only when the address has no opening one for it: "(see https://x.test/a)" loses it,
  // "https://x.test/Planning_(draft)" and "http://[::1]" keep theirs.
  function trimAddress(raw) {
    const count = (text, ch) => text.split(ch).length - 1;
    let address = raw;
    for (;;) {
      const before = address;
      address = address.replace(/[.,;:!?]+$/, '');
      if (address.endsWith(')') && count(address, ')') > count(address, '(')) address = address.slice(0, -1);
      if (address.endsWith(']') && count(address, ']') > count(address, '[')) address = address.slice(0, -1);
      if (address === before) return address;
    }
  }

  function linkifyText(root) {
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
    const texts = [];
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      if (!node.parentElement?.closest('a') && /https?:\/\//.test(node.nodeValue)) texts.push(node);
    }
    texts.forEach(node => {
      const text = node.nodeValue;
      const parts = document.createDocumentFragment();
      let last = 0;
      for (const match of text.matchAll(URL_IN_TEXT)) {
        const address = trimAddress(match[0]);
        let url;
        try { url = new URL(address); } catch { continue; }
        if (url.protocol !== 'http:' && url.protocol !== 'https:') continue;
        parts.append(text.slice(last, match.index));
        const link = document.createElement('a');
        link.className = 'calendar-details-link';
        link.href = url.href;
        link.target = '_blank';
        link.rel = 'noopener noreferrer';
        link.textContent = address;
        parts.append(link);
        last = match.index + address.length;
      }
      if (!last) return;
      parts.append(text.slice(last));
      node.replaceWith(parts);
    });
  }

  const createEventTextElement = (tagName, className, text) => {
    const element = document.createElement(tagName);
    element.className = className;
    element.textContent = text;
    return element;
  };

  const buildPlaceElement = (place) => {
    const placeElement = document.createElement('div');
    placeElement.className = 'pm-calendar-event__place';
    const placeIcon = document.createElement('i');
    placeIcon.className = 'bi bi-geo-alt';
    placeIcon.setAttribute('aria-hidden', 'true');
    placeElement.append(placeIcon, document.createTextNode(' ' + place));
    return placeElement;
  };

  const categoryLabel = (raw) => {
    const key = canon(raw);
    return key === 'Insp' ? 'Inspection' : key;
  };

  const buildStandardEventContent = (info) => {
    const title = getStandardEventTitle(info?.event);
    const timeText = (info?.timeText || '').toString().trim();
    const showTime = !!timeText && !isListView(info?.view);
    const isRecurring = !!info?.event?.extendedProps?.isRecurring;

    // Mirror FullCalendar's native inner structure so the same renderer remains stable in
    // month, week, day and list views. All text is assigned through textContent.
    const frame = document.createElement('div');
    frame.className = 'fc-event-main-frame pm-calendar-event__content';

    if (showTime) {
      const timeElement = createEventTextElement('div', 'fc-event-time pm-calendar-event__time', '');
      // "10:00 - 12:00" in two parts, so a narrow box in Week can keep the start and drop the
      // end (calendar.css) instead of cutting the time to "10:00 - …".
      const dash = timeText.indexOf(' - ');
      if (dash > 0) {
        timeElement.append(
          createEventTextElement('span', 'pm-calendar-event__time-start', timeText.slice(0, dash)),
          createEventTextElement('span', 'pm-calendar-event__time-end', timeText.slice(dash)));
      } else {
        timeElement.textContent = timeText;
      }
      frame.appendChild(timeElement);
    }

    const titleContainer = document.createElement('div');
    titleContainer.className = 'fc-event-title-container pm-calendar-event__title-container';

    const titleElement = createEventTextElement(
      'div',
      'fc-event-title fc-sticky pm-calendar-event__title',
      title);
    titleContainer.appendChild(titleElement);
    frame.appendChild(titleContainer);

    const place = (info?.event?.extendedProps?.location || '').toString().trim();
    const inList = isListView(info?.view);
    // List: the place sits under the title, in the same column.
    if (place && inList) titleContainer.appendChild(buildPlaceElement(place));

    if (isRecurring) {
      const recurrence = document.createElement('span');
      recurrence.className = 'pm-calendar-event__recurrence';
      recurrence.setAttribute('aria-hidden', 'true');
      recurrence.setAttribute('title', 'Recurring event');

      const recurrenceIcon = document.createElement('i');
      recurrenceIcon.className = 'bi bi-arrow-repeat';
      recurrence.appendChild(recurrenceIcon);
      frame.appendChild(recurrence);
    }

    // Week and Day have room under the title for the place; Month does not show it.
    if (place && isTimeGridView(info?.view) && !info?.event?.allDay) {
      frame.appendChild(buildPlaceElement(place));
    }

    // List: the category is named at the right, in the category's colour.
    if (inList) {
      frame.appendChild(createEventTextElement(
        'span',
        'pm-calendar-event__category',
        categoryLabel(info?.event?.extendedProps?.category)));
    }

    return { domNodes: [frame] };
  };

  // What List shows for a month with nothing in it.
  const buildEmptyListContent = () => {
    const wrap = document.createElement('div');
    wrap.className = 'calendar-list-empty';
    const icon = document.createElement('i');
    icon.className = 'bi bi-calendar2-week calendar-list-empty__icon';
    icon.setAttribute('aria-hidden', 'true');
    // The month is not named: FullCalendar keeps this content when moving between two empty
    // months, so a name written here went stale. The title above the list names the month.
    const heading = createEventTextElement(
      'p',
      'calendar-list-empty__title',
      ({ listWeek: 'Nothing this week yet', listSevenDays: 'Nothing in these seven days yet' })[calendar?.view?.type] || 'Nothing this month yet');
    const text = createEventTextElement(
      'p',
      'calendar-list-empty__text',
      'Events, holidays and celebrations appear here.');
    wrap.append(icon, heading, text);
    const newEventButton = document.getElementById('btnNewEvent');
    if (canEdit && newEventButton) {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'btn btn-primary calendar-list-empty__action';
      const plus = document.createElement('i');
      plus.className = 'bi bi-plus-lg';
      plus.setAttribute('aria-hidden', 'true');
      button.append(plus, document.createTextNode(' New event'));
      button.addEventListener('click', () => newEventButton.click());
      wrap.appendChild(button);
    }
    return wrap;
  };

  const buildCelebrationEventContent = (event) => {
    const presentation = getCelebrationPresentation(event);
    const content = document.createElement('span');
    content.className = 'pm-celebration-event__content';

    const icon = document.createElement('span');
    icon.className = 'pm-celebration-event__icon';
    icon.setAttribute('aria-hidden', 'true');

    const iconGlyph = document.createElement('i');
    iconGlyph.className = `bi ${presentation.iconClass}`;
    icon.appendChild(iconGlyph);

    const name = createEventTextElement(
      'span',
      'pm-celebration-event__name',
      presentation.name);

    content.append(icon, name);
    return { domNodes: [content] };
  };

  let activeCategory = "";

  const holidayMap = new Map();
  let holidayRangeKey = '';
  let holidayFetchController = null;
  let holidayErrorShown = false;
  let calendar = null;

  const getIsoDate = (value) => {
    if (!value) return '';
    if (typeof value === 'string') {
      return value.slice(0, 10);
    }
    const d = value instanceof Date ? value : new Date(value);
    return `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}`;
  };

  // SECTION: Times are IST. The server records and repeats events in IST (IstClock), so the
  // calendar shows and edits IST whatever time zone the browser is set to. FullCalendar runs in
  // UTC and every date this script handles is an IST "wall clock": its UTC fields (getUTCHours,
  // getUTCDate…) read the IST time. Dates become real UTC instants only at the server boundary.
  // IST has had no daylight saving since 1945, so the fixed offset is exact.
  const IST_OFFSET_MS = (5 * 60 + 30) * 60 * 1000;
  const fromUtc = (value) => new Date(new Date(value).getTime() + IST_OFFSET_MS);
  const toUtc = (wall) => new Date(new Date(wall).getTime() - IST_OFFSET_MS);
  const nowWall = () => fromUtc(Date.now());

  // A server event (UTC instants) as the calendar shows it (IST wall clock).
  const toWallEvent = (event) => ({
    ...event,
    start: event?.start ? fromUtc(event.start) : event?.start,
    end: event?.end ? fromUtc(event.end) : event?.end
  });

  // The visible range as the server reads it: real UTC instants.
  const wallParamToUtc = (value) => {
    const d = new Date(value);
    return Number.isNaN(d.getTime()) ? value : toUtc(d).toISOString();
  };
  const rangeParams = (info, extra = {}) => new URLSearchParams({
    start: wallParamToUtc(info.startStr),
    end: wallParamToUtc(info.endStr),
    ...extra
  });

  // helpers
  const pad = (n) => String(n).padStart(2,'0');
  const toLocalDateInputValue = (d) => {
    const dt = new Date(d);
    return `${dt.getUTCFullYear()}-${pad(dt.getUTCMonth()+1)}-${pad(dt.getUTCDate())}`;
  };

  const toLocalTimeInputValue = (d) => {
    const dt = new Date(d);
    return `${pad(dt.getUTCHours())}:${pad(dt.getUTCMinutes())}`;
  };

  const combineLocalDateTime = (datePart, timePart) => {
    if (!datePart || !timePart) return null;
    return new Date(`${datePart}T${timePart}Z`);
  };

  const roundUpToInterval = (date, minutes = 15) => {
    const dt = new Date(date);
    dt.setSeconds(0, 0);
    const ms = minutes * 60 * 1000;
    const rounded = new Date(Math.ceil(dt.getTime() / ms) * ms);
    if (rounded.getTime() === dt.getTime()) {
      return rounded;
    }
    rounded.setSeconds(0, 0);
    return rounded;
  };

  const isValidDate = (value) => value instanceof Date && !Number.isNaN(value.getTime());

  const isSameLocalDate = (left, right) =>
    left.getUTCFullYear() === right.getUTCFullYear()
    && left.getUTCMonth() === right.getUTCMonth()
    && left.getUTCDate() === right.getUTCDate();

  const atLocalTime = (date, hours, minutes = 0) => {
    const value = new Date(date);
    value.setUTCHours(hours, minutes, 0, 0);
    return value;
  };

  const getDefaultTimedStart = (selectedDate = null) => {
    const now = nowWall();
    const selected = selectedDate ? new Date(selectedDate) : null;

    if (selected && !isSameLocalDate(selected, now)) {
      return atLocalTime(selected, 9, 0);
    }

    let candidate = roundUpToInterval(now, 15);
    if (candidate.getUTCHours() < 8) {
      candidate = atLocalTime(candidate, 8, 0);
    } else if (candidate.getUTCHours() >= 18) {
      candidate.setUTCDate(candidate.getUTCDate() + 1);
      candidate = atLocalTime(candidate, 9, 0);
    }

    if (selected) {
      candidate.setUTCFullYear(selected.getUTCFullYear(), selected.getUTCMonth(), selected.getUTCDate());
    }

    return candidate;
  };

  const monthFormatter = new Intl.DateTimeFormat('en-US', { month: 'short', timeZone: 'UTC' });
  const longDateFormatter = new Intl.DateTimeFormat('en-GB', {
    day: '2-digit',
    month: 'long',
    year: 'numeric',
    timeZone: 'UTC'
  });
  const formatDisplayDate = (date) => {
    const d = date instanceof Date ? date : new Date(date);
    return `${pad(d.getUTCDate())} ${monthFormatter.format(d)} ${d.getUTCFullYear()}`;
  };
  const formatLongDisplayDate = (date) => {
    const d = date instanceof Date ? date : new Date(date);
    return longDateFormatter.format(d);
  };
  const formatClockTime = (date) => `${pad(date.getUTCHours())}:${pad(date.getUTCMinutes())}`;
  const formatDisplayDateTime = (date) => {
    const d = date instanceof Date ? date : new Date(date);
    return `${formatDisplayDate(d)} ${formatClockTime(d)}`;
  };
  // "23 Oct 2026, 10:00–11:30 IST", or both dates when the event runs past midnight.
  const formatTimedRange = (start, end) => isSameLocalDate(start, end)
    ? `${formatDisplayDate(start)}, ${formatClockTime(start)}–${formatClockTime(end)} IST`
    : `${formatDisplayDateTime(start)} – ${formatDisplayDateTime(end)} IST`;

  // One reading of a stored RRULE, for the editor and the details panel.
  const parseRRule = (rrule) => Object.fromEntries((rrule || '').split(';').filter(Boolean).map(part => {
    const separator = part.indexOf('=');
    return separator > 0
      ? [part.slice(0, separator).trim().toUpperCase(), part.slice(separator + 1).trim()]
      : [part.trim().toUpperCase(), ''];
  }));

  const WEEKDAY_SHORT = { MO: 'Mon', TU: 'Tue', WE: 'Wed', TH: 'Thu', FR: 'Fri', SA: 'Sat', SU: 'Sun' };

  // "Repeats weekly on Mon, Thu until 30 Nov 2026"; empty for a one-off event.
  function describeRecurrence(rrule, recurrenceUntilUtc) {
    if (!rrule) return '';
    const m = parseRRule(rrule);
    const frequency = (m.FREQ || '').toUpperCase();
    const interval = parseInt(m.INTERVAL, 10) > 1 ? parseInt(m.INTERVAL, 10) : 1;
    let text;
    if (frequency === 'WEEKLY') {
      text = interval > 1 ? `Repeats every ${interval} weeks` : 'Repeats weekly';
      const days = (m.BYDAY || '').toUpperCase().split(',').map(code => WEEKDAY_SHORT[code.trim()]).filter(Boolean);
      if (days.length) text += ` on ${days.join(', ')}`;
    } else if (frequency === 'MONTHLY') {
      text = interval > 1 ? `Repeats every ${interval} months` : 'Repeats monthly';
      if (m.BYMONTHDAY) text += ` on day ${m.BYMONTHDAY}`;
    } else {
      text = 'Repeats';
    }
    const until = m.UNTIL && /^\d{8}/.test(m.UNTIL)
      ? new Date(`${m.UNTIL.slice(0, 4)}-${m.UNTIL.slice(4, 6)}-${m.UNTIL.slice(6, 8)}T00:00:00Z`)
      : recurrenceUntilUtc ? fromUtc(recurrenceUntilUtc) : null;
    if (isValidDate(until)) text += ` until ${formatDisplayDate(until)}`;
    return text;
  }

  const normaliseHolidayEntry = (entry) => ({
    id: entry?.id ?? entry?.Id ?? null,
    name: entry?.name ?? entry?.Name ?? '',
    type: entry?.type ?? entry?.Type ?? 'Gazetted',
    isObservedAsOfficeHoliday: entry?.isObservedAsOfficeHoliday ?? entry?.IsObservedAsOfficeHoliday ?? false,
    affectsSchedule: entry?.affectsSchedule ?? entry?.AffectsSchedule ?? false,
    authorityReference: entry?.authorityReference ?? entry?.AuthorityReference ?? null
  });

  // One reading of a holiday-feed item for every holiday renderer (day tints and badges, List
  // rows). A pre-classification server returns only date and name; that is read as a gazetted,
  // office-closed holiday, so rolling deployments keep showing it.
  const holidayMetaFromItem = (item) => {
    const iso = getIsoDate(item?.date || item?.Date);
    if (!iso) return null;
    const entries = (item?.entries || item?.Entries || []).map(normaliseHolidayEntry);
    if (entries.length === 0 && (item?.name || item?.Name)) {
      entries.push(normaliseHolidayEntry({
        name: item?.name || item?.Name,
        type: 'Gazetted',
        isObservedAsOfficeHoliday: true,
        affectsSchedule: true
      }));
    }
    if (entries.length === 0) return null;
    return {
      date: iso,
      isOfficeClosed: item?.isOfficeClosed ?? item?.IsOfficeClosed ?? entries.some(entry => entry.affectsSchedule),
      closureType: item?.closureType ?? item?.ClosureType ?? (entries.some(entry => entry.type === 'Gazetted') ? 'Gazetted' : null),
      entries
    };
  };

  const holidayVisualState = (meta) => {
    if (!meta) return null;
    if (meta.closureType === 'Gazetted' || meta.entries?.some(entry => entry.type === 'Gazetted')) return 'gazetted';
    if (meta.isOfficeClosed || meta.entries?.some(entry => entry.isObservedAsOfficeHoliday)) return 'rh-observed';
    return 'rh-info';
  };

  // Informational restricted holidays are always visible, but use a deliberately
  // subdued presentation so they never compete with office-closure holidays.
  const shouldDisplayHoliday = (meta) => !!meta;

  const getVisibleHolidayMeta = (iso) => {
    const meta = iso ? holidayMap.get(iso) : null;
    return shouldDisplayHoliday(meta) ? meta : null;
  };

  const buildHolidayTooltip = (meta) => {
    if (!meta) return '';
    const entries = Array.isArray(meta.entries) ? meta.entries : [];
    return entries.map(entry => {
      if (entry.type === 'Gazetted') {
        return `Gazetted Holiday: ${entry.name}\nOffice closed\nAffects project schedules`;
      }
      if (entry.isObservedAsOfficeHoliday) {
        return `Restricted Holiday: ${entry.name}\nOffice closed\nAffects project schedules`;
      }
      return `Restricted Holiday: ${entry.name}\nOffice open\nNo effect on project schedules`;
    }).join('\n\n');
  };

  const holidayBadgePresentation = (meta) => {
    const entries = Array.isArray(meta?.entries) ? meta.entries : [];
    if (entries.length === 0) return { primary: '', secondary: '' };

    const gazetted = entries.find(entry => entry.type === 'Gazetted');
    const observed = entries.find(entry => entry.isObservedAsOfficeHoliday);
    const primary = gazetted || observed || entries[0];

    if (!gazetted && entries.every(entry => entry.type !== 'Gazetted') && entries.length > 1) {
      return { primary: `RH · ${entries.length}`, secondary: '' };
    }

    if (entries.length > 1) {
      return {
        primary: gazetted ? `Gazetted holiday · ${entries.length}` : `RH · ${entries.length}`,
        secondary: ''
      };
    }

    if (primary.type === 'Gazetted') {
      return { primary: 'Gazetted holiday', secondary: primary.name };
    }

    if (primary.isObservedAsOfficeHoliday) {
      return { primary: 'RH · Office holiday', secondary: primary.name };
    }

    return { primary: `RH · ${primary.name}`, secondary: '' };
  };

  const buildHolidayAria = (iso, meta) => {
    const labelDate = formatDisplayDate(`${iso}T00:00:00`);
    const tooltip = buildHolidayTooltip(meta).replace(/\n/g, '. ');
    return `${labelDate} — ${tooltip}`;
  };

  const holidayClasses = ['pm-holiday', 'pm-holiday--gazetted', 'pm-holiday--rh-observed', 'pm-holiday--rh-info'];

  const decorateHolidayCell = (el, iso) => {
    if (!el) return;
    holidayClasses.forEach(className => el.classList.remove(className));
    const meta = getVisibleHolidayMeta(iso);
    const state = holidayVisualState(meta);
    if (meta && state) {
      el.classList.add('pm-holiday', `pm-holiday--${state}`);
      el.setAttribute('data-pm-holiday-active', '1');
      el.setAttribute('data-pm-holiday-state', state);
    } else {
      el.removeAttribute('data-pm-holiday-active');
      el.removeAttribute('data-pm-holiday-state');
    }
  };

  const decorateHolidayLabelElement = (el, iso) => {
    if (!el) return;
    const meta = getVisibleHolidayMeta(iso);
    if (meta) {
      if (!el.hasAttribute('data-pm-holiday-orig-title') && el.hasAttribute('title')) {
        el.setAttribute('data-pm-holiday-orig-title', el.getAttribute('title'));
      }
      if (!el.hasAttribute('data-pm-holiday-orig-aria') && el.hasAttribute('aria-label')) {
        el.setAttribute('data-pm-holiday-orig-aria', el.getAttribute('aria-label'));
      }
      const tooltip = buildHolidayTooltip(meta);
      const baseAria = el.getAttribute('data-pm-holiday-orig-aria');
      const aria = baseAria ? `${baseAria}. ${tooltip.replace(/\n/g, '. ')}` : buildHolidayAria(iso, meta);
      el.setAttribute('title', tooltip);
      el.setAttribute('aria-label', aria);
      el.setAttribute('data-pm-holiday-label', '1');
    } else if (el.getAttribute('data-pm-holiday-label')) {
      const origTitle = el.getAttribute('data-pm-holiday-orig-title');
      if (origTitle !== null) el.setAttribute('title', origTitle);
      else el.removeAttribute('title');
      const origAria = el.getAttribute('data-pm-holiday-orig-aria');
      if (origAria !== null) el.setAttribute('aria-label', origAria);
      else el.removeAttribute('aria-label');
      el.removeAttribute('data-pm-holiday-label');
    }
  };

  const syncHolidayBadge = (targetEl, iso, options = {}) => {
    if (!targetEl) return;
    const meta = getVisibleHolidayMeta(iso);
    const predicate = typeof options.shouldDisplay === 'function' ? options.shouldDisplay : null;
    const shouldShow = !!(meta && (!predicate || predicate(meta, iso)));
    const badge = targetEl.querySelector('.pm-holiday-badge');
    if (shouldShow) {
      let node = badge;
      if (!node) {
        node = document.createElement('span');
        node.className = 'pm-holiday-badge';
        targetEl.appendChild(node);
      }
      node.classList.remove('pm-holiday-badge--gazetted', 'pm-holiday-badge--rh-observed', 'pm-holiday-badge--rh-info');
      const state = holidayVisualState(meta);
      if (state) node.classList.add(`pm-holiday-badge--${state}`);
      const presentation = holidayBadgePresentation(meta);
      node.replaceChildren();
      const primary = document.createElement('span');
      primary.className = 'pm-holiday-badge__primary';
      primary.textContent = presentation.primary;
      node.appendChild(primary);
      if (presentation.secondary) {
        const secondary = document.createElement('span');
        secondary.className = 'pm-holiday-badge__secondary';
        secondary.textContent = presentation.secondary;
        node.appendChild(secondary);
      }
      decorateHolidayLabelElement(node, iso);
    } else if (badge) {
      decorateHolidayLabelElement(badge, null);
      badge.remove();
    }
  };

  const decorateDayCellElement = (el, iso) => {
    if (!el || !iso) return;
    decorateHolidayCell(el, iso);
    // FullCalendar also mounts Week and Day time columns as day cells: those are tinted only,
    // and the badge stays in the all-day row above them.
    if (el.classList?.contains('fc-timegrid-col')) return;
    decorateHolidayLabelElement(el, iso);
    const numberEl = el.querySelector?.('.fc-daygrid-day-number');
    if (numberEl) decorateHolidayLabelElement(numberEl, iso);
    const frameEl = el.querySelector?.('.fc-daygrid-day-frame');
    if (frameEl) decorateHolidayCell(frameEl, iso);
    const topEl = frameEl?.querySelector?.('.fc-daygrid-day-top') || el.querySelector?.('.fc-daygrid-day-top');
    const badgeTarget = topEl || frameEl || el;
    if (badgeTarget) syncHolidayBadge(badgeTarget, iso);
  };

  const decorateHeaderCellElement = (el, iso) => {
    if (!el || !iso) return;
    decorateHolidayCell(el, iso);
    const cushion = el.querySelector?.('.fc-col-header-cell-cushion');
    if (cushion) decorateHolidayLabelElement(cushion, iso);
    else decorateHolidayLabelElement(el, iso);
  };

  const renderHolidayListBadges = () => {
    const isListView = (calendar?.view?.type || '').startsWith('list');
    calendarEl.querySelectorAll('.fc-list-day').forEach(row => {
      const iso = getIsoDate(row.getAttribute('data-date'));
      const meta = getVisibleHolidayMeta(iso);
      decorateHolidayCell(row, iso);
      const cushion = row.querySelector('.fc-list-day-cushion');
      if (cushion) {
        decorateHolidayCell(cushion, iso);
        decorateHolidayLabelElement(cushion, iso);
        const textEl = cushion.querySelector('.fc-list-day-text');
        if (textEl) decorateHolidayLabelElement(textEl, iso);
        // Holidays are rows of their own in List view (holiday list source), so the day
        // header carries no badge.
        syncHolidayBadge(cushion, iso, {
          shouldDisplay: () => false
        });
      }
    });
  };

  const refreshHolidayHighlights = () => {
    calendarEl.querySelectorAll('.fc-daygrid-day').forEach(cell => {
      const iso = getIsoDate(cell.getAttribute('data-date'));
      decorateDayCellElement(cell, iso);
    });
    calendarEl.querySelectorAll('.fc-timegrid-col[data-date]').forEach(col => {
      const iso = getIsoDate(col.getAttribute('data-date'));
      decorateHolidayCell(col, iso);
      const frame = col.querySelector('.fc-timegrid-col-frame');
      if (frame) decorateHolidayCell(frame, iso);
      // The column is tinted; the badge itself sits in the all-day row (a day-grid cell) only,
      // so a holiday is not named twice in Week and Day views.
    });
    calendarEl.querySelectorAll('.fc-col-header-cell[data-date]').forEach(cell => {
      const iso = getIsoDate(cell.getAttribute('data-date'));
      decorateHeaderCellElement(cell, iso);
    });
    renderHolidayListBadges();
  };

  // Cache event-editor elements. These are absent for read-only users.
  const form = document.getElementById('eventForm');
  const titleBox = form ? form.querySelector('[name="title"]') : null;
  const idBox = form ? form.querySelector('[name="id"]') : null;
  const catBox = form ? form.querySelector('[name="category"]') : null;
  const locBox = form ? form.querySelector('[name="location"]') : null;
  const descBox = form ? form.querySelector('[name="description"]') : null;
  const isAllDayBox = document.getElementById('toggleAllDay');
  const timedDateTimeFields = document.getElementById('timedDateTimeFields');
  const allDayDateFields = document.getElementById('allDayDateFields');
  const startDateTimedBox = document.getElementById('eventStartDateTimed');
  const startTimeTimedBox = document.getElementById('eventStartTimeTimed');
  const endDateTimedBox = document.getElementById('eventEndDateTimed');
  const endTimeTimedBox = document.getElementById('eventEndTimeTimed');
  const startDateAllDayBox = document.getElementById('eventStartDateAllDay');
  const endDateAllDayBox = document.getElementById('eventEndDateAllDay');
  const advancedOptions = document.getElementById('eventAdvancedOptions');
  const btnDelete = document.getElementById('btnDeleteEvent');
  const btnSave = document.getElementById('btnSaveEvent');
  const saveSpinner = document.getElementById('eventSaveSpinner');
  const saveIcon = document.getElementById('eventSaveIcon');
  const saveText = document.getElementById('eventSaveText');
  const formHint = document.getElementById('eventFormHint');
  const editorFormBody = form?.querySelector('.calendar-event-form-body');
  const formAlert = document.getElementById('eventFormAlert');
  const dateRangeError = document.getElementById('eventDateRangeError');
  const durationHint = document.getElementById('eventDurationHint');

  // ----- repeat UI wiring -----
  const repeatFreq = document.getElementById('repeatFreq');
  const repeatOptions = document.getElementById('repeatOptions');
  const repeatWeekly = document.getElementById('repeatWeekly');
  const repeatMonthly = document.getElementById('repeatMonthly');
  const repeatMonthDay = document.getElementById('repeatMonthDay');
  const repeatUntil = document.getElementById('repeatUntil');
  const repeatUntilFeedback = repeatUntil?.parentElement?.querySelector('.invalid-feedback');
  const repeatEndNever = document.getElementById('repeatEndNever');
  const repeatEndOn = document.getElementById('repeatEndOn');

  let linkedDurationMinutes = 60;
  let endWasManuallyEdited = false;
  let suppressEndDirtyTracking = false;

  function getTimedStart() {
    return combineLocalDateTime(startDateTimedBox?.value, startTimeTimedBox?.value);
  }

  function getTimedEnd() {
    return combineLocalDateTime(endDateTimedBox?.value, endTimeTimedBox?.value);
  }

  function setTimedValues(start, end, preserveDuration = true) {
    if (!isValidDate(start) || !isValidDate(end)) return;
    suppressEndDirtyTracking = true;
    if (startDateTimedBox) startDateTimedBox.value = toLocalDateInputValue(start);
    if (startTimeTimedBox) startTimeTimedBox.value = toLocalTimeInputValue(start);
    if (endDateTimedBox) endDateTimedBox.value = toLocalDateInputValue(end);
    if (endTimeTimedBox) endTimeTimedBox.value = toLocalTimeInputValue(end);
    suppressEndDirtyTracking = false;

    if (preserveDuration) {
      const minutes = Math.round((end - start) / 60000);
      linkedDurationMinutes = minutes > 0 ? minutes : 60;
      endWasManuallyEdited = false;
    }
  }

  function setAllDayValues(start, endInclusive) {
    if (!isValidDate(start) || !isValidDate(endInclusive)) return;
    if (startDateAllDayBox) startDateAllDayBox.value = toLocalDateInputValue(start);
    if (endDateAllDayBox) endDateAllDayBox.value = toLocalDateInputValue(endInclusive);
  }

  function syncEndToStartIfLinked() {
    if (endWasManuallyEdited) return;
    const start = getTimedStart();
    if (!isValidDate(start)) return;
    const duration = Math.max(1, linkedDurationMinutes || 60);
    const end = new Date(start.getTime() + duration * 60000);
    suppressEndDirtyTracking = true;
    if (endDateTimedBox) endDateTimedBox.value = toLocalDateInputValue(end);
    if (endTimeTimedBox) endTimeTimedBox.value = toLocalTimeInputValue(end);
    suppressEndDirtyTracking = false;
  }

  function syncModeValues(nextAllDay) {
    if (nextAllDay) {
      const start = getTimedStart();
      const end = getTimedEnd();
      if (isValidDate(start)) {
        const safeEnd = isValidDate(end) && end >= start ? end : start;
        setAllDayValues(start, safeEnd);
      }
      return;
    }

    const startDate = startDateAllDayBox?.value;
    const endDate = endDateAllDayBox?.value || startDate;
    if (!startDate) return;

    const existingStartTime = startTimeTimedBox?.value || '09:00';
    const existingEndTime = endTimeTimedBox?.value || '10:00';
    const start = combineLocalDateTime(startDate, existingStartTime);
    let end = combineLocalDateTime(endDate, existingEndTime);
    if (!isValidDate(start)) return;
    if (!isValidDate(end) || end <= start) {
      end = new Date(start.getTime() + Math.max(1, linkedDurationMinutes || 60) * 60000);
    }
    setTimedValues(start, end, true);
  }

  function activeSeriesStartDateValue() {
    return isAllDayBox?.checked
      ? startDateAllDayBox?.value || ''
      : startDateTimedBox?.value || '';
  }

  function validateRepeatEnd() {
    if (!repeatUntil) return true;
    const defaultMessage = 'Select the repeat end date.';
    repeatUntil.setCustomValidity('');
    if (repeatUntilFeedback) repeatUntilFeedback.textContent = defaultMessage;

    if (!repeatFreq?.value || !repeatEndOn?.checked) return true;
    if (!repeatUntil.value) {
      const message = 'Select when the recurring event ends.';
      repeatUntil.setCustomValidity(message);
      if (repeatUntilFeedback) repeatUntilFeedback.textContent = message;
      return false;
    }

    const startDate = activeSeriesStartDateValue();
    if (startDate && repeatUntil.value < startDate) {
      const message = 'The repeat end date cannot be before the event start date.';
      repeatUntil.setCustomValidity(message);
      if (repeatUntilFeedback) repeatUntilFeedback.textContent = message;
      return false;
    }

    return true;
  }

  function revealInvalidField(input) {
    if (!input) return;
    if (advancedOptions?.contains(input)) {
      advancedOptions.open = true;
    }
    window.requestAnimationFrame(() => {
      input.scrollIntoView({ block: 'center', behavior: 'smooth' });
      input.focus({ preventScroll: true });
    });
  }

  async function readErrorMessage(response) {
    const raw = await response.text();
    if (!raw) return `Error ${response.status}`;

    try {
      const problem = JSON.parse(raw);
      if (typeof problem === 'string') return problem;
      if (problem.detail) return problem.detail;
      if (problem.message) return problem.message;
      if (problem.errors && typeof problem.errors === 'object') {
        const messages = Object.values(problem.errors)
          .flatMap(value => Array.isArray(value) ? value : [value])
          .filter(Boolean);
        if (messages.length) return messages.join(' ');
      }
      if (problem.title) return problem.title;
    } catch { }

    return raw;
  }

  function clearFormAlert() {
    if (!formAlert) return;
    formAlert.textContent = '';
    formAlert.classList.add('d-none');
  }

  function showFormAlert(message) {
    if (!formAlert) {
      alert(message);
      return;
    }
    formAlert.textContent = message;
    formAlert.classList.remove('d-none');
    formAlert.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  }

  function setSaving(isSaving) {
    if (!btnSave) return;
    btnSave.disabled = isSaving;
    btnSave.setAttribute('aria-busy', isSaving ? 'true' : 'false');
    saveSpinner?.classList.toggle('d-none', !isSaving);
    saveIcon?.classList.toggle('d-none', isSaving);
  }

  function resetEditorScroll() {
    if (editorFormBody) editorFormBody.scrollTop = 0;
  }

  // A repeating event is edited as a whole series, and the editor says so: the dates it shows
  // are the first occurrence's, whichever one was opened.
  function setEditorMode(isEditing, repeats = false) {
    const label = document.getElementById('eventFormLabel');
    if (label) label.textContent = !isEditing ? 'New event' : (repeats ? 'Edit series' : 'Edit event');
    if (formHint) {
      formHint.textContent = !isEditing
        ? 'Add the essential details now; optional fields can be completed later.'
        : (repeats
          ? 'This event repeats. Changes apply to every occurrence; the dates shown are the first one.'
          : 'Review the details and save only the changes that are required.');
    }
    if (saveText) saveText.textContent = isEditing ? 'Save changes' : 'Create event';
  }

  // The field's own message ("Select a valid end time.") is for a field left empty. Under an end
  // that is only before the start it is wrong, and a second message besides.
  const ownFeedback = (input) => input?.parentElement?.querySelector('.invalid-feedback');

  function clearDateRangeError() {
    endTimeTimedBox?.setCustomValidity('');
    endDateTimedBox?.setCustomValidity('');
    endDateAllDayBox?.setCustomValidity('');
    [endTimeTimedBox, endDateAllDayBox].forEach(input => ownFeedback(input)?.classList.remove('d-none'));
    if (dateRangeError) {
      dateRangeError.textContent = '';
      dateRangeError.classList.add('d-none');
    }
  }

  function showDateRangeError(message, input) {
    clearDateRangeError();
    input?.setCustomValidity(message);
    if (dateRangeError) {
      ownFeedback(input)?.classList.add('d-none');
      dateRangeError.textContent = message;
      dateRangeError.classList.remove('d-none');
    }
  }

  function validateDateRange() {
    clearDateRangeError();
    if (!form || !isAllDayBox) return true;

    if (isAllDayBox.checked) {
      if (!startDateAllDayBox?.value || !endDateAllDayBox?.value) return true;
      const start = new Date(`${startDateAllDayBox.value}T00:00:00Z`);
      const end = new Date(`${endDateAllDayBox.value}T00:00:00Z`);
      if (!isValidDate(start) || !isValidDate(end)) return true;
      if (end < start) {
        showDateRangeError('End date cannot be before the start date.', endDateAllDayBox);
        return false;
      }
      return true;
    }

    if (!startDateTimedBox?.value || !startTimeTimedBox?.value || !endDateTimedBox?.value || !endTimeTimedBox?.value) return true;
    const start = combineLocalDateTime(startDateTimedBox.value, startTimeTimedBox.value);
    const end = combineLocalDateTime(endDateTimedBox.value, endTimeTimedBox.value);
    if (!isValidDate(start) || !isValidDate(end)) return true;
    if (end <= start) {
      showDateRangeError('End time must be after the start time.', endTimeTimedBox);
      return false;
    }
    return true;
  }

  function updateDurationHint() {
    if (!durationHint || !isAllDayBox) return;
    durationHint.textContent = '';

    if (isAllDayBox.checked) {
      if (!startDateAllDayBox?.value || !endDateAllDayBox?.value) return;
      const start = new Date(`${startDateAllDayBox.value}T00:00:00Z`);
      const end = new Date(`${endDateAllDayBox.value}T00:00:00Z`);
      if (!isValidDate(start) || !isValidDate(end) || end < start) return;
      const days = Math.round((end - start) / 86400000) + 1;
      durationHint.textContent = days === 1 ? '1 all-day event' : `${days} calendar days`;
      return;
    }

    if (!startDateTimedBox?.value || !startTimeTimedBox?.value || !endDateTimedBox?.value || !endTimeTimedBox?.value) return;
    const start = combineLocalDateTime(startDateTimedBox.value, startTimeTimedBox.value);
    const end = combineLocalDateTime(endDateTimedBox.value, endTimeTimedBox.value);
    if (!isValidDate(start) || !isValidDate(end)) return;
    const minutes = Math.round((end - start) / 60000);
    if (minutes <= 0) return;

    if (minutes < 60) {
      durationHint.textContent = `${minutes} minutes`;
    } else if (minutes % 60 === 0) {
      const hours = minutes / 60;
      durationHint.textContent = hours === 1 ? '1 hour' : `${hours} hours`;
    } else {
      const hours = Math.floor(minutes / 60);
      const remainder = minutes % 60;
      durationHint.textContent = `${hours} hr ${remainder} min`;
    }
  }

  function syncRepeatEndUI() {
    if (!repeatUntil) return;
    const enabled = !!repeatFreq?.value && !!repeatEndOn?.checked;
    repeatUntil.disabled = !enabled;
    repeatUntil.required = enabled;
    if (!enabled) repeatUntil.setCustomValidity('');
  }

  function syncRepeatUI() {
    if (!repeatFreq) return;
    const frequency = repeatFreq.value;
    const isWeekly = frequency === 'WEEKLY';
    const isMonthly = frequency === 'MONTHLY';

    repeatOptions?.classList.toggle('d-none', !frequency);
    repeatWeekly?.classList.toggle('d-none', !isWeekly);
    repeatMonthly?.classList.toggle('d-none', !isMonthly);
    repeatWeekly?.querySelectorAll('input').forEach(input => { input.disabled = !isWeekly; });
    if (repeatMonthDay) repeatMonthDay.disabled = !isMonthly;
    syncRepeatEndUI();
  }

  repeatFreq?.addEventListener('change', () => {
    syncRepeatUI();
    validateRepeatEnd();
    clearFormAlert();
  });
  repeatEndNever?.addEventListener('change', () => {
    syncRepeatEndUI();
    validateRepeatEnd();
  });
  repeatEndOn?.addEventListener('change', () => {
    syncRepeatEndUI();
    validateRepeatEnd();
    if (repeatEndOn.checked) repeatUntil?.focus();
  });
  titleBox?.addEventListener('input', () => {
    titleBox.setCustomValidity(titleBox.value.trim() ? '' : 'Enter a title for the event.');
    clearFormAlert();
  });
  repeatUntil?.addEventListener('input', () => {
    validateRepeatEnd();
    clearFormAlert();
  });

  function buildRRule(startLocalIso) {
    const f = repeatFreq?.value || '';
    if (!f) return null;
    const parts = [`FREQ=${f}`, 'INTERVAL=1'];

    if (f === 'WEEKLY') {
      const days = Array.from(repeatWeekly?.querySelectorAll('input:checked') || []).map(x => x.value);
      if (!days.length) {
        const map = ['SU','MO','TU','WE','TH','FR','SA'];
        days.push(map[new Date(startLocalIso).getDay()]);
      }
      parts.push(`BYDAY=${days.join(',')}`);
    }
    if (f === 'MONTHLY') {
      const d = parseInt(repeatMonthDay?.value, 10) || new Date(startLocalIso).getDate();
      parts.push(`BYMONTHDAY=${d}`);
    }
    // The end date is stored separately in RecurrenceUntilUtc. Keeping it out of
    // the RRULE avoids conflicting UTC/local interpretations of UNTIL.
    return parts.join(';');
  }

  function hydrateRepeatUI(rrule, recurrenceUntilUtc = null) {
    if (!repeatFreq) return;
    repeatFreq.value = '';
    repeatWeekly?.querySelectorAll('input').forEach(i => { i.checked = false; });
    if (repeatMonthDay) repeatMonthDay.value = '';
    if (repeatUntil) repeatUntil.value = '';
    if (repeatEndNever) repeatEndNever.checked = true;
    if (repeatEndOn) repeatEndOn.checked = false;

    let ruleUntil = null;
    if (rrule) {
      const m = parseRRule(rrule);
      const frequency = (m.FREQ || '').toUpperCase();
      if (frequency === 'WEEKLY') {
        repeatFreq.value = 'WEEKLY';
        (m.BYDAY || '').toUpperCase().split(',').forEach(code => {
          const box = repeatWeekly?.querySelector(`input[value="${code}"]`);
          if (box) box.checked = true;
        });
      } else if (frequency === 'MONTHLY') {
        repeatFreq.value = 'MONTHLY';
        if (m.BYMONTHDAY && repeatMonthDay) repeatMonthDay.value = m.BYMONTHDAY;
      }
      if (m.UNTIL && /^\d{8}/.test(m.UNTIL)) {
        ruleUntil = `${m.UNTIL.slice(0, 4)}-${m.UNTIL.slice(4, 6)}-${m.UNTIL.slice(6, 8)}`;
      }
    }

    if (repeatUntil) {
      if (ruleUntil) {
        repeatUntil.value = ruleUntil;
      } else if (recurrenceUntilUtc) {
        const until = fromUtc(recurrenceUntilUtc);
        if (isValidDate(until)) repeatUntil.value = toLocalDateInputValue(until);
      }
    }

    if (repeatUntil?.value) {
      if (repeatEndOn) repeatEndOn.checked = true;
      if (repeatEndNever) repeatEndNever.checked = false;
    }

    syncRepeatUI();
    validateRepeatEnd();
  }

  function setAllDayUI(on) {
    if (!timedDateTimeFields || !allDayDateFields) return;
    timedDateTimeFields.classList.toggle('d-none', on);
    allDayDateFields.classList.toggle('d-none', !on);

    [startDateTimedBox, startTimeTimedBox, endDateTimedBox, endTimeTimedBox].forEach(input => {
      if (input) input.disabled = on;
    });
    [startDateAllDayBox, endDateAllDayBox].forEach(input => {
      if (input) input.disabled = !on;
    });

    clearDateRangeError();
    updateDurationHint();
  }

  function resetEditorValidation() {
    if (!form) return;
    form.classList.remove('was-validated');
    titleBox?.setCustomValidity('');
    repeatUntil?.setCustomValidity('');
    clearDateRangeError();
    clearFormAlert();
    setSaving(false);
    linkedDurationMinutes = 60;
    endWasManuallyEdited = false;
    suppressEndDirtyTracking = false;
  }

  function setAdvancedOptionsOpen(isOpen) {
    if (!advancedOptions) return;
    advancedOptions.open = !!isOpen;
  }

  isAllDayBox?.addEventListener('change', () => {
    syncModeValues(isAllDayBox.checked);
    setAllDayUI(isAllDayBox.checked);
    validateDateRange();
    validateRepeatEnd();
    updateDurationHint();
  });

  [startDateTimedBox, startTimeTimedBox].forEach(input => {
    input?.addEventListener('input', () => {
      syncEndToStartIfLinked();
      validateDateRange();
      validateRepeatEnd();
      updateDurationHint();
    });
    input?.addEventListener('change', () => {
      syncEndToStartIfLinked();
      validateDateRange();
      validateRepeatEnd();
      updateDurationHint();
    });
  });

  [endDateTimedBox, endTimeTimedBox].forEach(input => {
    input?.addEventListener('input', () => {
      if (!suppressEndDirtyTracking) endWasManuallyEdited = true;
      validateDateRange();
      updateDurationHint();
    });
    input?.addEventListener('change', () => {
      if (!suppressEndDirtyTracking) endWasManuallyEdited = true;
      validateDateRange();
      updateDurationHint();
    });
  });

  [startDateAllDayBox, endDateAllDayBox].forEach(input => {
    input?.addEventListener('input', () => {
      validateDateRange();
      validateRepeatEnd();
      updateDurationHint();
    });
    input?.addEventListener('change', () => {
      validateDateRange();
      validateRepeatEnd();
      updateDurationHint();
    });
  });

  if (form) {
    setAllDayUI(!!isAllDayBox?.checked);
    syncRepeatUI();

    const eventFormCanvasEl = document.getElementById('eventFormCanvas');
    // Typing starts in Title. Bootstrap puts focus on the panel itself once it has slid in,
    // so this waits for that moment.
    eventFormCanvasEl?.addEventListener('shown.bs.offcanvas', () => titleBox?.focus());
    eventFormCanvasEl?.addEventListener('hidden.bs.offcanvas', () => {
      form.reset();
      setAllDayUI(false);
      hydrateRepeatUI(null);
      setAdvancedOptionsOpen(false);
      resetEditorValidation();
      resetEditorScroll();
      btnDelete?.classList.add('d-none');
    });
  }

  // undo toast
  const undoToastEl = document.getElementById('undoToast');
  const undoMessageEl = document.getElementById('undoMessage');
  const undoBtn = document.getElementById('btnUndo');
  const undoToast = undoToastEl ? new bootstrap.Toast(undoToastEl, { autohide: true, delay: 5000 }) : null;
  let undoHandler = null;
  undoBtn && undoBtn.addEventListener('click', async () => {
    if (undoHandler) await undoHandler();
    undoToast && undoToast.hide();
    calendar && calendar.refetchEvents();
  });
  let calendarUndo = null;
  function showUndo(msg, handler) {
    // The shared glass toast with a real Undo (docs/ux/toasts.md); the Bootstrap toast is the fallback.
    // One Undo at a time, as before: a newer change replaces the older offer, so an already
    // undone move can never be written back by a stale handler.
    if (window.PrismToast) {
      calendarUndo?.dismiss();
      calendarUndo = window.PrismToast.show({
        tone: 'success',
        text: msg,
        action: {
          label: 'Undo',
          run: async () => {
            if (handler) await handler();
            calendar && calendar.refetchEvents();
          }
        }
      });
      return;
    }
    if (!undoToast || !undoMessageEl) return;
    undoHandler = handler;
    undoMessageEl.textContent = msg;
    undoToast.show();
  }

  const CHANGED_ELSEWHERE = 'Someone else changed this event in the meantime. Nothing was saved; the calendar now shows their version.';

  function reportFailure(message) {
    if (window.PrismToast) window.PrismToast.show({ tone: 'danger', text: message });
    else alert(message);
  }

  // Every change sends the version of the event it was made from (updatedAt, as the server
  // wrote it), and the server refuses it when someone else saved in between.
  // Moves of one event are sent one after the other, and a move made before the calendar has
  // read the event again counts as made from the version this page's own last move left.
  const ownMoves = new Map(); // `${id}|${version}` -> the version this page's move made of it
  const moveQueue = new Map(); // id -> the move still being sent
  function latestOwnVersion(id, version) {
    let current = version || null;
    while (current && ownMoves.has(`${id}|${current}`)) current = ownMoves.get(`${id}|${current}`);
    return current;
  }
  async function putEvent(id, payload, version) {
    const response = await fetch(`/calendar/events/${id}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...payload, expectedUpdatedAt: version || null })
    });
    const saved = response.ok ? await response.json().catch(() => null) : null;
    return { response, version: saved?.updatedAt || null };
  }
  // Undo writes the old values back over this page's own change, and over nobody else's.
  async function undoChange(id, payload, version) {
    const undone = await putEvent(id, payload, version).catch(() => null);
    if (undone?.response.ok) return undone;
    reportFailure(undone?.response.status === 409
      ? 'Not undone: someone else changed this event in the meantime. The calendar now shows their version.'
      : 'The change could not be undone. Please try again.');
    return null;
  }

  // FullCalendar gives no end to an event dropped from the all-day row on a time, or the other
  // way round, and draws it one hour or one day long; that is what is saved.
  function endOf(event) {
    if (event.end) return event.end;
    return new Date(event.start.getTime() + (event.allDay ? 24 : 1) * 60 * 60 * 1000);
  }

  function saveMoveResize(info) {
    const id = info.event.extendedProps.seriesId || info.event.id;
    const turn = (moveQueue.get(id) || Promise.resolve()).then(() => sendMove(id, info));
    moveQueue.set(id, turn);
    return turn.finally(() => { if (moveQueue.get(id) === turn) moveQueue.delete(id); });
  }

  async function sendMove(id, info) {
    // do not send description here to avoid wiping it
    const payloadOf = (event) => ({
      title: event.title,
      category: event.extendedProps.category,
      location: event.extendedProps.location || null,
      isAllDay: event.allDay,
      startUtc: toUtc(event.start).toISOString(),
      endUtc: toUtc(endOf(event)).toISOString()
    });
    const madeFrom = latestOwnVersion(id, info.event.extendedProps.updatedAt);
    let moved;
    try {
      moved = await putEvent(id, payloadOf(info.event), madeFrom);
    } catch (error) {
      console.error(error);
      info.revert();
      reportFailure('The event could not be moved because the server could not be reached.');
      return;
    }
    if (!moved.response.ok) {
      info.revert();
      if (moved.response.status === 409 || moved.response.status === 404) {
        reportFailure(moved.response.status === 409
          ? CHANGED_ELSEWHERE
          : 'This event has been deleted by someone else.');
        calendar.refetchEvents();
        return;
      }
      reportFailure(`Update failed: ${await readErrorMessage(moved.response)}`);
      return;
    }
    if (madeFrom && moved.version) ownMoves.set(`${id}|${madeFrom}`, moved.version);
    showUndo('Event updated.', async () => {
      const undone = await undoChange(id, payloadOf(info.oldEvent), moved.version);
      if (moved.version && undone?.version) ownMoves.set(`${id}|${moved.version}`, undone.version);
    });
  }

  const opts = {
    initialView: 'dayGridMonth',
    headerToolbar: false,
    // Dates read as elsewhere in PRISM ("19 Oct 2026", "Mon 19 Oct"), not US month/day.
    locale: 'en-GB',
    // IST wall clock (see "Times are IST"): FullCalendar in UTC, with "now" in IST.
    timeZone: 'UTC',
    now: () => nowWall(),
    views: {
      timeGridWeek: {
        titleFormat: { day: 'numeric', month: 'short', year: 'numeric' },
        dayHeaderFormat: { weekday: 'short', day: 'numeric', month: 'short' }
      },
      timeGridDay: {
        titleFormat: { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' },
        dayHeaderFormat: { weekday: 'long', day: 'numeric', month: 'long' }
      },
      listMonth: {
        // "Monday 28 December": the weekday first, and the year is in the title above.
        listDayFormat: { weekday: 'long', day: 'numeric', month: 'long' },
        listDaySideFormat: false
      },
      // "N more" on the Dashboard, on a phone: the same seven days, from today.
      listSevenDays: {
        type: 'list',
        duration: { days: 7 },
        dateAlignment: 'day',
        titleFormat: { day: 'numeric', month: 'short' },
        listDayFormat: { weekday: 'long', day: 'numeric', month: 'long' },
        listDaySideFormat: false
      },
      // Week on a phone: seven columns cannot hold a title, so the week is a list by day.
      listWeek: {
        // No year: "28 Dec – 3 Jan" fits beside the arrows on one line.
        titleFormat: { day: 'numeric', month: 'short' },
        listDayFormat: { weekday: 'long', day: 'numeric', month: 'long' },
        listDaySideFormat: false
      }
    },
    noEventsContent: () => ({ domNodes: [buildEmptyListContent()] }),
    firstDay: 1,
    height: 'auto',
    fixedWeekCount: false,
    // Two chips a day: each may take two lines for its title, so a third would stretch the row.
    dayMaxEvents: 2,
    allDayText: 'All day',
    // Half an hour is one line of text: time and title side by side.
    eventShortHeight: 44,
    eventTimeFormat: {
      hour: '2-digit',
      minute: '2-digit',
      hour12: false
    },
    slotLabelFormat: {
      hour: '2-digit',
      minute: '2-digit',
      hour12: false
    },
    nowIndicator: true,
    navLinks: false,
    slotMinTime: '08:00:00',
    slotMaxTime: '18:00:00',
    scrollTime: '08:00:00',
    // Events in the same hour sit side by side; one never covers another's title.
    slotEventOverlap: false,
    editable: canEdit,
    selectable: canEdit,
    businessHours: {
      daysOfWeek: [1, 2, 3, 4, 5, 6], // Mon–Sat
      startTime: '08:00',
      endTime: '18:00'
    },
    dayCellDidMount(info) {
      const iso = getIsoDate(info.dateStr || info.date);
      if (iso) decorateDayCellElement(info.el, iso);
    },
    dayHeaderDidMount(info) {
      const iso = getIsoDate(info.date);
      if (iso) decorateHeaderCellElement(info.el, iso);
    },
    eventSources: [{
      id: 'primary',
      events(info, successCallback, failureCallback) {
        fetch(`/calendar/events?${rangeParams(info, { includeCelebrations: 'false' })}`)
          .then(res => {
            if (!res.ok) throw new Error(`Events feed failed: ${res.status}`);
            return res.json();
          })
          .then(data => successCallback((Array.isArray(data) ? data : []).map(toWallEvent)))
          .catch(e => {
            console.error('Events feed failed', e);
            failureCallback?.(e);
            alert('Couldn\u2019t load events. See console/Network.');
          });
      }
    }],
    eventContent(info) {
      if (info.event.extendedProps?.isHoliday) {
        return buildHolidayListContent(info.event);
      }
      return info.event.extendedProps?.isCelebration
        ? buildCelebrationEventContent(info.event)
        : buildStandardEventContent(info);
    },
    // FullCalendar owns the element's class list and writes it again when an event turns out
    // to be short, so the category and kind classes are given here; classes added by hand in
    // eventDidMount alone were lost on a short event, which then showed in the default blue.
    eventClassNames(info) {
      const props = info.event.extendedProps || {};
      if (props.isHoliday) return [];
      const celebration = props.isCelebration ? getCelebrationPresentation(info.event) : null;
      const names = ['pm-cat-' + canon(celebration?.type || props.category).toLowerCase()];
      if (celebration) {
        names.push('pm-celebration-event');
      } else {
        names.push('pm-standard-event');
        if (!(info.event.title || '').toString().trim()) names.push('pm-event--untitled');
        if (props.isRecurring) names.push('pm-recurring');
      }
      return names;
    },
    eventDidMount(info) {
      // So keyboard focus can find this event again after the calendar redraws it.
      if (info.event.id) {
        info.el.setAttribute('data-pm-event-id', info.event.id);
        info.el.setAttribute('data-pm-event-key', `${info.event.id}|${info.event.startStr}`);
      }
      if (info.event.extendedProps.isHoliday) {
        const tooltip = info.event.extendedProps.tooltip || info.event.title;
        info.el.setAttribute('title', tooltip);
        info.el.setAttribute('aria-label', tooltip.replace(/\n/g, '. '));
        return;
      }
      const isCelebration = !!info.event.extendedProps.isCelebration;
      const celebrationPresentation = isCelebration
        ? getCelebrationPresentation(info.event)
        : null;
      const categorySource = celebrationPresentation?.type
        || info.event.extendedProps.category;
      const key = canon(categorySource);

      info.event.setExtendedProp('category', key);
      info.el.classList.add('pm-cat-' + key.toLowerCase());

      if (celebrationPresentation) {
        info.el.classList.add('pm-celebration-event');
        info.el.dataset.celebrationType = celebrationPresentation.type.toLowerCase();
      } else {
        info.el.classList.add('pm-standard-event');
        if (!(info.event.title || '').toString().trim()) {
          info.el.classList.add('pm-event--untitled');
        }
      }

      const loc = (info.event.extendedProps.location || '').toString().trim();
      const accessibleTitle = celebrationPresentation
        ? `${celebrationPresentation.type}: ${celebrationPresentation.name}`
        : getStandardEventTitle(info.event);
      const accessibleParts = [];
      const timeText = (info.timeText || '').toString().trim();
      if (timeText) accessibleParts.push(timeText);
      accessibleParts.push(accessibleTitle);
      if (loc) accessibleParts.push(loc);
      if (info.event.extendedProps.isRecurring && !isCelebration) {
        accessibleParts.push('Recurring event');
      }

      const accessibleLabel = accessibleParts.join(' — ');
      info.el.setAttribute('title', accessibleLabel);
      info.el.setAttribute('aria-label', accessibleLabel);

      if (activeCategory && key !== activeCategory) {
        info.el.style.display = 'none';
      }
      if (info.event.extendedProps.isRecurring) {
        // Birthdays and anniversaries are inherently annual; a recurrence glyph adds noise
        // and can wrap onto a second line in compact month cells.
        if (!isCelebration) {
          info.el.classList.add('pm-recurring');
        }
        info.el.querySelectorAll('.fc-event-resizer').forEach(r => r.style.display = 'none');
      }
    },
    eventAllow: (dropInfo, draggedEvent) => {
      return !draggedEvent.extendedProps?.isRecurring;
    }
  };

  if (canEdit) {
    opts.eventDrop = (info) => saveMoveResize(info);
    opts.eventResize = (info) => saveMoveResize(info);
  }

  // Only add `plugins` if we actually detected any.
  if (pluginList.length) opts.plugins = pluginList;

  calendar = new Calendar(calendarEl, opts);

  const HOLIDAYS_ENDPOINT = '/calendar/events/holidays';
  let celebrationSource = null;

  async function loadCelebrationEvents(info) {
    const params = rangeParams(info, { includeCelebrations: 'true' });

    const res = await fetch(`/calendar/events?${params}`);
    if (!res.ok) {
      const error = new Error(`Celebrations feed failed: ${res.status}`);
      error.status = res.status;
      throw error;
    }

    const data = await res.json().catch(() => []);
    return Array.isArray(data) ? data.filter(event => event?.isCelebration).map(toWallEvent) : [];
  }

  async function loadHolidayEvents(info, signal) {
    const params = rangeParams(info);
    const res = await fetch(`${HOLIDAYS_ENDPOINT}?${params}`, { signal });
    if (!res.ok) {
      const error = new Error(`Holidays feed failed: ${res.status}`);
      error.status = res.status;
      throw error;
    }
    const data = await res.json().catch(() => []);
    return Array.isArray(data) ? data : [];
  }

  function createCelebrationsSourceConfig() {
    return {
      id: 'celebrations',
      events(info, successCallback, failureCallback) {
        loadCelebrationEvents(info)
          .then(events => successCallback(events))
          .catch(err => {
            console.error('Celebrations feed failed', err);
            failureCallback?.(err);
            alert('Couldn\u2019t load celebrations. See console/Network.');
          });
      }
    };
  }

  function setCelebrationsStateLocal(value) {
    const bool = !!value;
    showCelebrations = bool;
    calendarEl.dataset.showCelebrations = bool ? 'true' : 'false';
    if (showCelebrationsToggle && showCelebrationsToggle.checked !== bool) {
      showCelebrationsToggle.checked = bool;
    }

    if (bool) {
      if (!celebrationSource) {
        celebrationSource = calendar.addEventSource(createCelebrationsSourceConfig());
      } else {
        celebrationSource.refetch();
      }
    } else if (celebrationSource) {
      celebrationSource.remove();
      celebrationSource = null;
    }
  }

  async function refreshHolidayEvents(info) {
    const key = `${info.startStr}|${info.endStr}`;
    if (key === holidayRangeKey) {
      refreshHolidayHighlights();
      return;
    }

    if (holidayFetchController) {
      holidayFetchController.abort();
    }
    const controller = new AbortController();
    holidayFetchController = controller;

    try {
      const items = await loadHolidayEvents(info, controller.signal);
      if (controller.signal.aborted) return;
      holidayMap.clear();
      items.forEach(item => {
        const meta = holidayMetaFromItem(item);
        if (meta) holidayMap.set(meta.date, meta);
      });
      holidayRangeKey = key;
      refreshHolidayHighlights();
      // The phone month's day list names the holiday too.
      setTimeout(() => renderPhoneMonth(), 0);
      updateCounts();
    } catch (err) {
      if (controller.signal.aborted) return;
      console.error('Holidays feed failed', err);
      if (!holidayErrorShown) {
        alert('Couldn\u2019t load holidays. See console/Network.');
        holidayErrorShown = true;
      }
      holidayRangeKey = '';
    } finally {
      if (holidayFetchController === controller) {
        holidayFetchController = null;
      }
    }
  }

  async function persistCelebrationPreference(value, previous) {
    if (!preferencesForm || !showCelebrationsToggle) return;
    showCelebrationsToggle.disabled = true;
    try {
      const response = await fetch(preferenceEndpoint, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          ...(antiforgeryInput?.value ? { 'X-CSRF-TOKEN': antiforgeryInput.value } : {})
        },
        body: JSON.stringify({ showCelebrations: value })
      });

      if (!response.ok) {
        throw new Error(`Failed to update preference: ${response.status}`);
      }

      let payload = null;
      try { payload = await response.json(); } catch { payload = null; }
      if (payload && typeof payload.showCelebrations !== 'undefined') {
        setCelebrationsStateLocal(!!payload.showCelebrations);
      }
    } catch (err) {
      console.error(err);
      alert('Couldn\u2019t update preference. Please try again.');
      setCelebrationsStateLocal(previous);
    } finally {
      showCelebrationsToggle.disabled = false;
    }
  }

  if (showCelebrationsToggle) {
    showCelebrationsToggle.addEventListener('change', () => {
      const desired = !!showCelebrationsToggle.checked;
      const previous = showCelebrations;
      setCelebrationsStateLocal(desired);
      persistCelebrationPreference(desired, previous);
    });
  }

  setCelebrationsStateLocal(showCelebrations);

  // SECTION: Holidays as rows in List view. List view shows only days that have events, so a
  // holiday on an otherwise empty day (often a gazetted, office-closed one) would not appear.
  // Other views keep showing holidays as tinted cells with a badge.
  const holidayLabel = (state) => state === 'gazetted'
    ? 'Gazetted holiday'
    : state === 'rh-observed' ? 'RH · office holiday' : 'RH';

  function toHolidayListEvent(item) {
    const meta = holidayMetaFromItem(item);
    if (!meta) return null;
    const state = holidayVisualState(meta) || 'rh-info';
    return {
      id: `holiday-${meta.date}`,
      title: meta.entries.map(entry => entry.name).join(' · '),
      start: meta.date,
      allDay: true,
      editable: false,
      startEditable: false,
      durationEditable: false,
      classNames: ['pm-list-holiday', `pm-list-holiday--${state}`],
      extendedProps: { isHoliday: true, holidayLabel: holidayLabel(state), tooltip: buildHolidayTooltip(meta) }
    };
  }

  function buildHolidayListContent(event) {
    const wrap = document.createElement('span');
    wrap.className = 'pm-list-holiday__content';
    const label = document.createElement('span');
    label.className = 'pm-list-holiday__label';
    label.textContent = event.extendedProps.holidayLabel || 'Holiday';
    const name = document.createElement('span');
    name.className = 'pm-list-holiday__name';
    name.textContent = event.title;
    wrap.append(label, name);
    return { domNodes: [wrap] };
  }

  const holidayListSource = calendar.addEventSource({
    id: 'holidays-list',
    events(info, successCallback) {
      if (!(calendar.view?.type || '').startsWith('list')) {
        successCallback([]);
        return;
      }
      loadHolidayEvents(info)
        .then(items => successCallback(items.map(toHolidayListEvent).filter(Boolean)))
        .catch(err => {
          // The day tints and badges still show holidays; the list simply lacks the rows.
          console.error('Holiday list rows failed', err);
          successCallback([]);
        });
    }
  });

  // Switching between List and another view keeps the same dates, so FullCalendar does not
  // fetch again; refetch the holiday rows whenever the kind of view changes.
  let holidayListViewKind = null;
  calendar.on('datesSet', (info) => {
    const kind = (info.view?.type || '').startsWith('list') ? 'list' : 'grid';
    if (kind !== holidayListViewKind) {
      holidayListViewKind = kind;
      holidayListSource.refetch();
    }
  });

  // title handling
  const lblTitle = document.getElementById('calTitle');
  function updateTitle() {
    if (lblTitle) lblTitle.textContent = calendar.view?.title || '';
  }
  calendar.on('datesSet', updateTitle);
  calendar.on('datesSet', refreshHolidayEvents);

  // empty state handling
  const emptyEl = document.createElement('div');
  emptyEl.className = 'calendar-empty-state';
  emptyEl.style.display = 'none';
  emptyEl.textContent = canEdit
    ? 'No events scheduled in this period. Select a date or choose New event to add one.'
    : 'No events scheduled in this period.';
  calendarEl.appendChild(emptyEl);
  function updateEmptyState() {
    const has = calendar.getEvents().some(e => {
      const el = e.el; return el && el.offsetParent !== null;
    });
    emptyEl.style.display = has ? 'none' : '';
  }
  calendar.on('eventsSet', updateEmptyState);
  calendar.on('datesSet', () => setTimeout(updateEmptyState, 0));
  calendar.on('eventsSet', () => setTimeout(refreshHolidayHighlights, 0));

  // render calendar
  calendar.render();
  updateTitle();

  // prev/next
  const btnPrev = document.getElementById('btnPrev');
  const btnNext = document.getElementById('btnNext');
  btnPrev && btnPrev.addEventListener('click', () => calendar.prev(), { passive: true });
  btnNext && btnNext.addEventListener('click', () => calendar.next(), { passive: true });

  // view switches
  const viewButtons = document.querySelectorAll('[data-view]');
  viewButtons.forEach(b => {
    b.addEventListener('click', () => {
      const target = viewForButton(b.getAttribute('data-view'));
      // From the phone month, Week and Day open on the day that was chosen there.
      const chosen = phoneMonthSelectedDate();
      if (chosen && target !== 'dayGridMonth' && target !== 'listMonth') calendar.changeView(target, chosen);
      else calendar.changeView(target);
    }, { passive: true });
  });
  const btnToday = document.getElementById('btnToday');
  btnToday && btnToday.addEventListener('click', () => calendar.today(), { passive: true });
  function markActiveView() {
    const v = calendar.view?.type || 'dayGridMonth';
    // The phone's week list is still "Week" to the reader.
    const shown = { listWeek: 'timeGridWeek', listSevenDays: 'listMonth' }[v] || v;
    viewButtons.forEach(b => {
      const isActive = b.getAttribute('data-view') === shown;
      b.classList.toggle('active', isActive);
      b.setAttribute('aria-pressed', isActive ? 'true' : 'false');
    });
    if (pageShell && pageShell.dataset.calendarView !== v) {
      pageShell.dataset.calendarView = v;
      // Day and List are narrower than Month and Week (calendar.css). FullCalendar measured
      // the old width while drawing the view, so it measures again once the new one applies.
      window.requestAnimationFrame?.(() => calendar.updateSize?.());
    }
  }
  calendar.on('datesSet', markActiveView);
  markActiveView();

  // SECTION: Phones. A phone opens on List. Week is a list by day there (seven columns cannot
  // hold a title) and Month shows a dot per event with the chosen day's events listed below.
  // Only a real change of width moves the view: someone reading List on a desktop stays in it.
  const phoneQuery = window.matchMedia('(max-width: 575.98px)');
  const isPhone = () => !!phoneQuery.matches;
  function viewForButton(view) {
    return view === 'timeGridWeek' && isPhone() ? 'listWeek' : view;
  }
  function setResponsiveView(e, initial = false) {
    const t = calendar.view?.type;
    if (e.matches) {
      if (initial && t !== 'listMonth') calendar.changeView('listMonth');
      else if (t === 'timeGridWeek') calendar.changeView('listWeek');
    } else if (t === 'listWeek') {
      calendar.changeView('timeGridWeek');
    }
    renderPhoneMonth();
  }

  const isoDay = (date) => new Date(date).toISOString().slice(0, 10);
  const DAY_MS = 86400000;
  const agendaDayFormat = new Intl.DateTimeFormat('en-GB', { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' });
  const clockText = (date) => new Date(date).toISOString().slice(11, 16);

  // The days the grid shows, leading and trailing days of the neighbouring months included.
  function phoneGridRange() {
    const view = calendar.view || {};
    const from = view.activeStart || view.currentStart;
    const to = view.activeEnd || view.currentEnd;
    return (from && to) ? { from: Date.parse(isoDay(from)), to: to.getTime() } : null;
  }

  // Every shown day an event touches. It is cut to the grid's days, so an event that began
  // months ago still marks the days of this month. Times are IST wall clock in UTC fields.
  function eventDayKeys(event, range) {
    if (!event?.start || !range) return [];
    let last = event.end ? event.end.getTime() - 1 : event.start.getTime();
    if (last < event.start.getTime()) last = event.start.getTime();
    const first = Math.max(Date.parse(isoDay(event.start)), range.from);
    last = Math.min(last, range.to - 1);
    const keys = [];
    for (let t = first; t <= last; t += DAY_MS) keys.push(isoDay(t));
    return keys;
  }

  function phoneEventsByDay() {
    const byDay = new Map();
    const range = phoneGridRange();
    calendar.getEvents().forEach(event => {
      if (event.extendedProps?.isHoliday) return;
      eventDayKeys(event, range).forEach(key => {
        if (!byDay.has(key)) byDay.set(key, []);
        byDay.get(key).push(event);
      });
    });
    byDay.forEach(list => list.sort((a, b) =>
      (a.allDay === b.allDay ? 0 : a.allDay ? -1 : 1) || (a.start - b.start)));
    return byDay;
  }

  // "All day", "10:00 - 12:30", or for an event that runs over several days the part of it
  // that falls on this day.
  function agendaTimeText(event, key) {
    if (event.allDay) return 'All day';
    const startKey = isoDay(event.start);
    const end = event.end || event.start;
    const endKey = isoDay(end.getTime() > event.start.getTime() ? end.getTime() - 1 : end);
    if (startKey === endKey) return `${clockText(event.start)} - ${clockText(end)}`;
    if (key === startKey) return `From ${clockText(event.start)}`;
    if (key === endKey) return `Until ${clockText(end)}`;
    return 'All day';
  }

  const agendaEl = document.createElement('section');
  agendaEl.className = 'calendar-day-agenda';
  agendaEl.hidden = true;
  agendaEl.setAttribute('aria-live', 'polite');
  agendaEl.setAttribute('aria-label', 'Events on the chosen day');
  calendarEl.insertAdjacentElement('afterend', agendaEl);
  // (The "later hours" line is added after this and so sits between the grid and this list.)
  let phoneSelectedDay = null;
  // The month the day was chosen in. A grey day of the next month may be chosen, but the choice
  // does not follow to another month, where it would sit as a grey day above someone else's list.
  let phoneSelectedMonth = '';
  const shownMonthKey = () => (calendar.view?.currentStart ? isoDay(calendar.view.currentStart) : '');

  const isPhoneMonth = () => isPhone() && calendar.view?.type === 'dayGridMonth';
  const phoneMonthSelectedDate = () =>
    (isPhoneMonth() && phoneSelectedDay) ? new Date(`${phoneSelectedDay}T00:00:00Z`) : null;

  function selectPhoneDay(date) {
    if (!isPhoneMonth()) return false;
    phoneSelectedDay = isoDay(date);
    phoneSelectedMonth = shownMonthKey();
    renderPhoneMonth();
    return true;
  }

  function buildAgendaRow(event, key) {
    const celebration = event.extendedProps?.isCelebration ? getCelebrationPresentation(event) : null;
    const row = document.createElement('button');
    row.type = 'button';
    row.className = 'calendar-day-agenda__row';
    // The same marks an event in the grid carries, so focus finds this row again after a save
    // redraws the list.
    if (event.id) {
      row.setAttribute('data-pm-event-id', event.id);
      row.setAttribute('data-pm-event-key', `${event.id}|${event.startStr}`);
    }
    const dot = document.createElement('span');
    dot.className = `legend-dot pm-cat-${canon(celebration?.type || event.extendedProps?.category).toLowerCase()}`;
    dot.setAttribute('aria-hidden', 'true');
    const text = document.createElement('span');
    text.className = 'calendar-day-agenda__text';
    text.appendChild(createEventTextElement(
      'span',
      'calendar-day-agenda__title',
      celebration ? `${celebration.type}: ${celebration.name}` : getStandardEventTitle(event)));
    const place = (event.extendedProps?.location || '').toString().trim();
    if (place && !celebration) {
      text.appendChild(createEventTextElement('span', 'calendar-day-agenda__place', place));
    }
    row.append(
      createEventTextElement('span', 'calendar-day-agenda__time', celebration ? 'All day' : agendaTimeText(event, key)),
      dot,
      text);
    row.addEventListener('click', (jsEvent) => {
      calendar.getOption?.('eventClick')?.({ event, jsEvent, el: row, view: calendar.view });
    });
    return row;
  }

  function renderPhoneMonth() {
    const active = isPhoneMonth();
    calendarEl.querySelectorAll('.pm-day-dots').forEach(node => node.remove());
    calendarEl.querySelectorAll('.pm-day-selected').forEach(node => node.classList.remove('pm-day-selected'));
    agendaEl.hidden = !active;
    if (!active) {
      calendarEl.querySelectorAll('.fc-daygrid-day-number[data-pm-day-button]').forEach(node => {
        ['data-pm-day-button', 'tabindex', 'role', 'aria-pressed'].forEach(name => node.removeAttribute(name));
      });
      agendaEl.replaceChildren();
      return;
    }

    // Any day the grid shows may be chosen, the grey days of the next and last month too:
    // they carry dots, and the list is the only place their events can be read.
    const range = phoneGridRange();
    const shown = (key) => {
      const time = key ? Date.parse(key) : NaN;
      return !!range && time >= range.from && time < range.to;
    };
    if (phoneSelectedDay && phoneSelectedMonth && phoneSelectedMonth !== shownMonthKey()) phoneSelectedDay = null;
    if (!shown(phoneSelectedDay)) {
      // Today is chosen for the reader only in its own month, not as a grey day of the next.
      const today = isoDay(nowWall());
      const view = calendar.view || {};
      const inMonth = view.currentStart && view.currentEnd
        && today >= isoDay(view.currentStart) && Date.parse(today) < view.currentEnd.getTime();
      phoneSelectedDay = inMonth ? today : null;
      phoneSelectedMonth = shownMonthKey();
    }

    const byDay = phoneEventsByDay();
    calendarEl.querySelectorAll('.fc-daygrid-day[data-date]').forEach(cell => {
      const key = cell.getAttribute('data-date');
      const events = byDay.get(key) || [];
      cell.classList.toggle('pm-day-selected', key === phoneSelectedDay);
      // The day number is the keyboard's way in: Tab reaches it, Enter or Space chooses it.
      const number = cell.querySelector('.fc-daygrid-day-number');
      if (number) {
        number.setAttribute('data-pm-day-button', '');
        number.setAttribute('tabindex', '0');
        number.setAttribute('role', 'button');
        number.setAttribute('aria-pressed', key === phoneSelectedDay ? 'true' : 'false');
      }
      const frame = cell.querySelector('.fc-daygrid-day-frame');
      if (!frame || !events.length) return;
      const dots = document.createElement('div');
      dots.className = 'pm-day-dots';
      events.slice(0, 3).forEach(event => {
        const celebration = event.extendedProps?.isCelebration ? getCelebrationPresentation(event) : null;
        const dot = document.createElement('span');
        dot.className = `legend-dot pm-cat-${canon(celebration?.type || event.extendedProps?.category).toLowerCase()}`;
        dot.setAttribute('aria-hidden', 'true');
        dots.appendChild(dot);
      });
      if (events.length > 3) {
        const more = document.createElement('span');
        more.className = 'pm-day-dots__more';
        more.setAttribute('aria-hidden', 'true');
        dots.appendChild(more);
      }
      dots.appendChild(createEventTextElement(
        'span', 'visually-hidden', `${events.length} ${events.length === 1 ? 'event' : 'events'}`));
      frame.appendChild(dots);
    });

    const nodes = [];
    if (!phoneSelectedDay) {
      nodes.push(createEventTextElement('p', 'calendar-day-agenda__hint', 'Tap a day to see its events.'));
    } else {
      const events = byDay.get(phoneSelectedDay) || [];
      const heading = document.createElement('h2');
      heading.className = 'calendar-day-agenda__heading';
      heading.append(
        document.createTextNode(agendaDayFormat.format(new Date(`${phoneSelectedDay}T00:00:00Z`))),
        createEventTextElement(
          'span',
          'calendar-day-agenda__count',
          events.length ? ` \u00b7 ${events.length} ${events.length === 1 ? 'event' : 'events'}` : ''));
      nodes.push(heading);

      const holiday = getVisibleHolidayMeta(phoneSelectedDay);
      if (holiday) {
        const state = holidayVisualState(holiday) || 'rh-info';
        const line = document.createElement('p');
        line.className = `calendar-day-agenda__holiday pm-list-holiday--${state}`;
        line.append(
          createEventTextElement('span', 'pm-list-holiday__label', holidayLabel(state)),
          createEventTextElement('span', 'pm-list-holiday__name', holiday.entries.map(entry => entry.name).join(' \u00b7 ')));
        nodes.push(line);
      }

      events.forEach(event => nodes.push(buildAgendaRow(event, phoneSelectedDay)));
      if (!events.length && !holiday) {
        nodes.push(createEventTextElement('p', 'calendar-day-agenda__hint', 'Nothing on this day.'));
      }
    }
    // The list is rebuilt whenever events load. A row that had focus keeps it in its new copy,
    // so a keyboard user is not dropped to the top of the page after a save.
    const focused = agendaEl.contains(document.activeElement) ? document.activeElement : null;
    const focusedKey = focused?.getAttribute('data-pm-event-key') || '';
    const focusedId = focused?.getAttribute('data-pm-event-id') || '';
    agendaEl.replaceChildren(...nodes);
    if (focused) {
      const rows = [...agendaEl.querySelectorAll('.calendar-day-agenda__row')];
      (rows.find(row => focusedKey && row.getAttribute('data-pm-event-key') === focusedKey)
        || rows.find(row => focusedId && row.getAttribute('data-pm-event-id') === focusedId))
        ?.focus({ preventScroll: true });
    }
  }

  calendarEl.addEventListener('keydown', (e) => {
    if (e.key !== 'Enter' && e.key !== ' ') return;
    const number = e.target?.closest?.('.fc-daygrid-day-number[data-pm-day-button]');
    const key = number?.closest('.fc-daygrid-day[data-date]')?.getAttribute('data-date');
    if (!key || !isPhoneMonth()) return;
    e.preventDefault();
    selectPhoneDay(new Date(`${key}T00:00:00Z`));
  });

  // A reader has no other use for a tap on a day; an editor's own handler asks here first.
  calendar.setOption?.('dateClick', (info) => { selectPhoneDay(info.date); });
  calendar.on('eventsSet', () => setTimeout(renderPhoneMonth, 0));
  calendar.on('datesSet', () => setTimeout(renderPhoneMonth, 0));
  phoneQuery.addEventListener?.('change', (e) => setResponsiveView(e));
  setResponsiveView(phoneQuery, true);

  // SECTION: Hours outside the working day. Week and Day show 08:00 to 18:00. An event
  // before or after that was simply missing from them, so a line above or below the grid
  // now says how many there are and opens those hours.
  const WORK_START_HOUR = 8;
  const WORK_END_HOUR = 18;
  const hourText = (hour) => `${String(hour).padStart(2, '0')}:00:00`;
  let showEarlierHours = false;
  let showLaterHours = false;

  function buildHoursBar(position) {
    const bar = document.createElement('button');
    bar.type = 'button';
    bar.className = `calendar-hours-bar calendar-hours-bar--${position}`;
    bar.hidden = true;
    const icon = document.createElement('i');
    icon.setAttribute('aria-hidden', 'true');
    const label = document.createElement('span');
    bar.append(icon, label);
    return bar;
  }
  const earlierBar = buildHoursBar('earlier');
  const laterBar = buildHoursBar('later');
  const hoursRow = document.createElement('div');
  hoursRow.className = 'calendar-hours-row';
  hoursRow.append(earlierBar, laterBar);
  calendarEl.insertAdjacentElement('beforebegin', hoursRow);

  // SECTION: Phone list, the days gone by. A phone opens on the month as a list, which starts
  // at the 1st: late in the month today would be screens down. The days before today are
  // folded behind one line above the list, so the page opens at its top with today first.
  const pastBar = buildHoursBar('past');
  pastBar.classList.add('calendar-past-bar');
  pastBar.querySelector('i').className = 'bi bi-chevron-up';
  hoursRow.insertAdjacentElement('beforebegin', pastBar);
  let showPastDays = false;
  function foldPastDays() {
    const rows = [...calendarEl.querySelectorAll('.fc-list-table tbody > tr')];
    const today = isoDay(nowWall());
    let past = false;
    let earlier = 0;
    let kept = 0;
    const marks = rows.map(row => {
      if (row.classList.contains('fc-list-day')) past = (row.getAttribute('data-date') || today) < today;
      if (row.classList.contains('fc-list-event')) { if (past) earlier += 1; else kept += 1; }
      return past;
    });
    // Only when it helps: something is left to show, and something is folded away.
    const fold = isPhone() && calendar.view?.type === 'listMonth' && !showPastDays && earlier > 0 && kept > 0;
    rows.forEach((row, index) => row.classList.toggle('pm-list-past', fold && marks[index]));
    pastBar.hidden = !fold;
    if (fold) pastBar.querySelector('span').textContent = `${earlier} earlier ${earlier === 1 ? 'event' : 'events'} this month · Show`;
  }
  pastBar.addEventListener('click', () => {
    showPastDays = true;
    foldPastDays();
    calendarEl.querySelector('.fc-list-event')?.scrollIntoView?.({ block: 'nearest' });
  });
  calendar.on('eventsSet', () => setTimeout(foldPastDays, 0));
  calendar.on('datesSet', () => setTimeout(foldPastDays, 0));
  phoneQuery.addEventListener?.('change', () => setTimeout(foldPastDays, 0));

  // Counts the timed events of the shown days that start before 08:00 or end after 18:00,
  // and how far the grid must open to show them whole.
  function outsideWorkingHours() {
    const result = { early: 0, late: 0, firstHour: WORK_START_HOUR, lastHour: WORK_END_HOUR };
    const from = calendar.view?.activeStart || calendar.view?.currentStart;
    const to = calendar.view?.activeEnd || calendar.view?.currentEnd;
    if (!from || !to) return result;
    const rangeFrom = Date.parse(isoDay(from));
    const rangeTo = to.getTime();
    calendar.getEvents().forEach(event => {
      const props = event.extendedProps || {};
      if (event.allDay || props.isHoliday || props.isCelebration || !event.start) return;
      const startTime = event.start.getTime();
      const endTime = Math.max((event.end || event.start).getTime(), startTime);
      if (endTime <= rangeFrom || startTime >= rangeTo) return;
      // Each shown day is judged by the part of the event that falls on it, so an event that
      // ends at midnight reaches hour 24, and an overnight one opens only the side it is on.
      let early = false;
      let late = false;
      for (let day = Math.max(Date.parse(isoDay(startTime)), rangeFrom); day < rangeTo && day <= endTime; day += DAY_MS) {
        const partStart = Math.max(startTime, day);
        const partEnd = Math.min(endTime, day + DAY_MS);
        if (partEnd < partStart || (partEnd === day && endTime > startTime)) continue;
        const startHour = (partStart - day) / 3600000;
        const endHour = (partEnd - day) / 3600000;
        if (startHour < WORK_START_HOUR) {
          early = true;
          result.firstHour = Math.min(result.firstHour, Math.floor(startHour));
        }
        if (endHour > WORK_END_HOUR) {
          late = true;
          result.lastHour = Math.max(result.lastHour, Math.ceil(endHour));
        }
      }
      if (early) result.early += 1;
      if (late) result.late += 1;
    });
    return result;
  }

  function setHoursBar(bar, count, open, closedText, openText, closedIcon, openIcon) {
    bar.hidden = count === 0;
    if (!count) return;
    bar.setAttribute('aria-expanded', open ? 'true' : 'false');
    bar.querySelector('i').className = `bi ${open ? openIcon : closedIcon}`;
    bar.querySelector('span').textContent = open ? openText : closedText;
  }

  function refreshWorkingHours() {
    const inTimeGrid = isTimeGridView(calendar.view);
    const outside = inTimeGrid ? outsideWorkingHours() : { early: 0, late: 0 };
    const events = (n) => `${n} ${n === 1 ? 'event' : 'events'}`;
    setHoursBar(earlierBar, outside.early, showEarlierHours,
      `${events(outside.early)} before 08:00 \u00b7 Show earlier hours`, 'Hide the hours before 08:00',
      'bi-chevron-up', 'bi-chevron-down');
    setHoursBar(laterBar, outside.late, showLaterHours,
      `${events(outside.late)} after 18:00 \u00b7 Show later hours`, 'Hide the hours after 18:00',
      'bi-chevron-down', 'bi-chevron-up');
    if (!inTimeGrid) return;
    const min = hourText(showEarlierHours && outside.early ? outside.firstHour : WORK_START_HOUR);
    const max = hourText(showLaterHours && outside.late ? outside.lastHour : WORK_END_HOUR);
    // Only a real change is written: setting an option draws the grid again.
    if (calendar.getOption?.('slotMinTime') !== min) calendar.setOption('slotMinTime', min);
    if (calendar.getOption?.('slotMaxTime') !== max) calendar.setOption('slotMaxTime', max);
  }

  earlierBar.addEventListener('click', () => { showEarlierHours = !showEarlierHours; refreshWorkingHours(); });
  laterBar.addEventListener('click', () => { showLaterHours = !showLaterHours; refreshWorkingHours(); });
  calendar.on('eventsSet', () => setTimeout(refreshWorkingHours, 0));
  calendar.on('datesSet', () => setTimeout(refreshWorkingHours, 0));

  // Week and Day: how many events may sit side by side in one hour depends on how wide a
  // day's column is. Beyond that the rest go behind a "+2" link, so no box is squeezed to a
  // few letters. About 88px is the least a box needs for its time and a word of its title;
  // the link's own strip (calendar.css) is taken off the column first.
  const MIN_EVENT_BOX_WIDTH = 88;
  const MORE_LINK_STRIP = 34;
  function refreshEventStack() {
    if (!isTimeGridView(calendar.view)) return;
    const width = calendarEl.querySelector('.fc-timegrid-col[data-date]')?.getBoundingClientRect().width || 0;
    if (!width) return;
    const stack = Math.max(1, Math.floor((width * 0.975 - MORE_LINK_STRIP) / MIN_EVENT_BOX_WIDTH));
    if (calendar.getOption?.('eventMaxStack') !== stack) calendar.setOption('eventMaxStack', stack);
  }
  calendar.on('datesSet', () => setTimeout(refreshEventStack, 0));
  let stackTimer = 0;
  window.addEventListener('resize', () => {
    window.clearTimeout(stackTimer);
    stackTimer = window.setTimeout(refreshEventStack, 150);
  });

  // category filter
  const catFilters = document.getElementById('categoryFilters');
  if (catFilters) {
    catFilters.addEventListener('click', (e) => {
      const btn = e.target.closest('button[data-cat]');
      if (!btn) return;
      catFilters.querySelectorAll('button').forEach(b => b.classList.remove('active'));
      btn.classList.add('active');
      activeCategory = btn.getAttribute('data-cat') || "";
      calendar.getEvents().forEach(ev => {
        const key = canon(ev.extendedProps.category);
        const el = ev.el; if (!el) return;
        el.style.display = (!activeCategory || key === activeCategory) ? '' : 'none';
      });
      updateCounts();
      updateEmptyState();
    });
  }

  // The legend counts what the view shows: this month, this week or this day. (The calendar
  // keeps a wider stretch of events loaded than the one on screen.)
  function isInShownPeriod(ev) {
    const from = calendar.view?.currentStart?.getTime?.();
    const to = calendar.view?.currentEnd?.getTime?.();
    if (!Number.isFinite(from) || !Number.isFinite(to) || !ev.start) return true;
    const start = ev.start.getTime();
    const end = Math.max((ev.end || ev.start).getTime(), start + 1);
    return start < to && end > from;
  }

  function updateCounts() {
    const baseCategories = ['Visit', 'Insp', 'Conference', 'Other', 'Birthday', 'Anniversary'];
    const counts = Object.fromEntries(baseCategories.map(cat => [cat, 0]));
    calendar.getEvents().forEach(ev => {
      if (ev.extendedProps.isHoliday || !isInShownPeriod(ev)) return;
      const key = canon(ev.extendedProps.category);
      counts[key] = (counts[key] || 0) + 1;
    });
    if (catFilters) {
      catFilters.querySelectorAll('button[data-cat]').forEach(btn => {
        const cat = btn.getAttribute('data-cat') || "";
        const count = cat ? counts[cat] || 0 : Object.values(counts).reduce((a,b)=>a+b,0);
        btn.textContent = `${cat || 'All'} (${count})`;
      });
    }
    const legend = document.getElementById('categoryLegend');
    if (legend) {
      const legendCats = [...baseCategories, ...Object.keys(counts).filter(cat => !baseCategories.includes(cat))];
      const visibleCats = legendCats.filter(cat => (counts[cat] || 0) > 0);
      let html = visibleCats.map(cat => {
        const n = counts[cat] || 0;
        const label = cat === 'Insp' ? 'Inspection' : cat;
        return `<span><span class="legend-dot pm-cat-${cat.toLowerCase()}"></span>${label} (${n})</span>`;
      }).join('');
      legend.innerHTML = html;
    }
  }
  calendar.on('eventsSet', updateCounts);
  calendar.on('datesSet', () => setTimeout(updateCounts, 0));

  const viewCanvas = document.getElementById('eventDetailsCanvas');

  // Keyboard focus goes back where it came from when a panel closes: to the event that was
  // opened, or to New event when that event is gone. Without this it fell to the page top.
  const formCanvas = document.getElementById('eventFormCanvas');
  let focusOrigin = null;
  let panelHandOver = false;
  let refocusUntil = 0;
  // A click or tap does not put focus on an event, so a panel opened that way has nowhere to
  // return to: focus is then left alone, and the page does not jump.
  let lastPointerAt = 0;
  let lastPointerTarget = null;
  document.addEventListener('pointerdown', (e) => {
    lastPointerAt = Date.now();
    lastPointerTarget = e.target;
  }, true);
  document.addEventListener('keydown', () => { lastPointerAt = 0; }, true);
  function rememberFocusOrigin() {
    const active = document.activeElement;
    const byPointer = Date.now() - lastPointerAt < 5000
      && !(active && active !== document.body && active.contains(lastPointerTarget));
    if (byPointer || !active || active === document.body) {
      focusOrigin = null;
      return;
    }
    const eventEl = active.closest?.('[data-pm-event-key]');
    focusOrigin = {
      el: active,
      key: eventEl?.getAttribute('data-pm-event-key') || '',
      id: eventEl?.getAttribute('data-pm-event-id') || ''
    };
  }
  // Not every copy of an event can take focus: FullCalendar keeps a hidden one for an event
  // behind "+2 more", and the phone month hides the grid's chips and lists the day instead.
  const canTakeFocus = (node) => {
    if (!node || !node.isConnected || window.getComputedStyle(node).visibility === 'hidden') return false;
    for (let el = node; el && el !== document.body; el = el.parentElement) {
      if (el.hidden || window.getComputedStyle(el).display === 'none') return false;
    }
    return true;
  };
  function focusOriginTarget(origin) {
    if (canTakeFocus(origin.el)) return origin.el;
    const find = (name, value) => value
      ? [calendarEl, agendaEl].flatMap(root => [...root.querySelectorAll(`[${name}]`)]).find(node => node.getAttribute(name) === value && canTakeFocus(node))
      : null;
    return find('data-pm-event-key', origin.key)
      || find('data-pm-event-id', origin.id)
      || document.getElementById('btnNewEvent')
      || document.getElementById('btnToday');
  }
  let lastOrigin = null;
  const panelOpen = () => [viewCanvas, formCanvas]
    .some(canvas => canvas?.classList.contains('show') || canvas?.classList.contains('showing'));
  function returnFocus() {
    // Edit event closes the details and opens the editor: focus waits for the editor to close.
    if (panelHandOver || panelOpen() || !focusOrigin) return;
    lastOrigin = focusOrigin;
    focusOrigin = null;
    focusOriginTarget(lastOrigin)?.focus({ preventScroll: true });
    // A save or delete redraws the events a moment later and takes the focused one away.
    refocusUntil = Date.now() + 3000;
  }
  // The details panel always starts afresh. The editor keeps the origin when it follows the
  // details panel (Edit event), and starts afresh when opened on its own.
  viewCanvas?.addEventListener('show.bs.offcanvas', () => { panelHandOver = false; rememberFocusOrigin(); });
  formCanvas?.addEventListener('show.bs.offcanvas', () => {
    if (panelHandOver) panelHandOver = false;
    else rememberFocusOrigin();
  });
  [viewCanvas, formCanvas].forEach(canvas => {
    canvas?.addEventListener('hidden.bs.offcanvas', () => setTimeout(returnFocus, 0));
  });
  calendar.on('eventsSet', () => setTimeout(() => {
    if (!lastOrigin || Date.now() > refocusUntil) return;
    const active = document.activeElement;
    if (active && active !== document.body && active.isConnected) return;
    focusOriginTarget(lastOrigin)?.focus({ preventScroll: true });
  }, 0));
  const viewTitle = document.getElementById('eventDetailsLabel');
  const viewEyebrow = document.getElementById('eventDetailsEyebrow');
  const viewIcon = document.getElementById('eventDetailsIcon');
  const viewTime = document.getElementById('eventDetailsTime');
  const viewRepeat = document.getElementById('eventDetailsRepeat');
  const viewRepeatText = document.getElementById('eventDetailsRepeatText') || viewRepeat?.querySelector('span');
  const btnEditEvent = document.getElementById('btnEditEvent');
  let currentEditHandler = null;
  const viewCategoryRow = document.getElementById('eventDetailsCategoryRow');
  const viewCategory = document.getElementById('eventDetailsCategory');
  const viewLocationRow = document.getElementById('eventDetailsLocationRow');
  const viewLocation = document.getElementById('eventDetailsLocation');
  const viewDescriptionRow = document.getElementById('eventDetailsDescriptionRow');
  const viewDescription = document.getElementById('eventDetailsDescription');
  const btnAddToTasks = document.getElementById('btnAddToTasks');
  let currentTaskUrl = null;

  const toDate = (value) => {
    if (!value) return null;
    return value instanceof Date ? value : new Date(value);
  };

  function showEventDetails(payload) {
    if (!viewCanvas) return;

    const category = canon(payload.category);
    const isCelebration = !!payload.isCelebration
      || category === 'Birthday'
      || category === 'Anniversary'
      || category === 'Celebration';
    const presentation = isCelebration
      ? getCelebrationPresentation({
          title: payload.title,
          extendedProps: { celebrationType: category }
        })
      : null;
    const start = toDate(payload.start) || nowWall();
    const endRaw = toDate(payload.end);
    const end = endRaw || start;

    viewCanvas.classList.toggle('is-celebration', isCelebration);
    viewCanvas.dataset.eventType = isCelebration
      ? presentation.type.toLowerCase()
      : category.toLowerCase();

    if (viewTitle) {
      viewTitle.textContent = presentation?.name || payload.title || '';
    }
    if (viewEyebrow) {
      viewEyebrow.textContent = presentation?.type || category || 'Calendar event';
    }
    if (viewIcon) {
      viewIcon.className = 'calendar-details-icon';
      viewIcon.classList.add(
        presentation?.type === 'Anniversary'
          ? 'is-anniversary'
          : presentation
            ? 'is-birthday'
            : 'is-event'
      );
      const glyph = viewIcon.querySelector('i');
      if (glyph) {
        glyph.className = `bi ${
          presentation?.type === 'Anniversary'
            ? 'bi-hearts'
            : presentation
              ? 'bi-gift'
              : 'bi-calendar-event'
        }`;
      }
    }

    if (viewCategory) {
      viewCategory.textContent = category;
      viewCategory.className = 'calendar-details-category';
      viewCategory.classList.add(`is-${category.toLowerCase()}`);
    }
    viewCategoryRow?.classList.toggle('d-none', isCelebration);

    const location = (payload.location || '').trim();
    if (viewLocation) {
      viewLocation.textContent = location;
      linkifyText(viewLocation);
    }
    viewLocationRow?.classList.toggle('d-none', !location);

    const hasDescription = !!(payload.descriptionHtml || (payload.description || '').trim());
    if (viewDescription) {
      if (payload.descriptionHtml) {
        viewDescription.innerHTML = payload.descriptionHtml;
      } else {
        viewDescription.textContent = payload.description || '';
      }
    }
    if (viewDescription) linkifyText(viewDescription);
    viewDescriptionRow?.classList.toggle('d-none', !hasDescription);

    if (viewTime) {
      if (payload.allDay) {
        const endInclusive = new Date(end);
        if (payload.end) {
          endInclusive.setUTCDate(endInclusive.getUTCDate() - 1);
        }
        const isSingleDay = isSameLocalDate(start, endInclusive);

        if (isCelebration || isSingleDay) {
          viewTime.textContent = isCelebration
            ? formatLongDisplayDate(start)
            : formatDisplayDate(start);
        } else {
          viewTime.textContent = `${formatDisplayDate(start)} – ${formatDisplayDate(endInclusive)}`;
        }
      } else {
        viewTime.textContent = formatTimedRange(start, end);
      }
    }

    const repeatText = isCelebration
      ? 'Repeats annually'
      : describeRecurrence(payload.recurrenceRule, payload.recurrenceUntilUtc);
    if (viewRepeatText && repeatText) viewRepeatText.textContent = repeatText;
    viewRepeat?.classList.toggle('d-none', !repeatText);

    // Editors read the event first and choose to edit it; the editor changes the whole series.
    currentEditHandler = typeof payload.onEdit === 'function' ? payload.onEdit : null;
    if (btnEditEvent) {
      btnEditEvent.classList.toggle('d-none', !currentEditHandler);
      const editLabel = btnEditEvent.querySelector('[data-edit-label]') || btnEditEvent;
      editLabel.textContent = payload.recurrenceRule ? 'Edit series' : 'Edit event';
    }

    currentTaskUrl = isCelebration ? null : payload.taskUrl || null;
    if (btnAddToTasks) {
      const hasTaskUrl = !!currentTaskUrl;
      btnAddToTasks.disabled = !hasTaskUrl;
      btnAddToTasks.classList.toggle('d-none', !hasTaskUrl);
    }

    bootstrap.Offcanvas.getOrCreateInstance(viewCanvas).show();
  }

  btnEditEvent?.addEventListener('click', () => {
    const handler = currentEditHandler;
    if (!handler) return;
    // Open the editor once the details panel has closed, so only one panel is ever open.
    if (viewCanvas?.classList.contains('show')) {
      panelHandOver = true;
      viewCanvas.addEventListener('hidden.bs.offcanvas', () => handler(), { once: true });
      bootstrap.Offcanvas.getOrCreateInstance(viewCanvas).hide();
    } else {
      handler();
    }
  });

  // The details shown for a stored event: the clicked occurrence's own times, the series' text.
  const detailsFromStoredEvent = (ev, data, seriesId) => ({
    title: data.title,
    start: ev.start || fromUtc(data.start),
    end: ev.end || fromUtc(data.end),
    allDay: data.allDay,
    category: data.category,
    location: data.location || '',
    descriptionHtml: data.description || '',
    recurrenceRule: data.recurrenceRule || null,
    recurrenceUntilUtc: data.recurrenceUntilUtc || null,
    taskUrl: ev.extendedProps?.taskUrl || `/calendar/events/${seriesId}/task`
  });

  btnAddToTasks && btnAddToTasks.addEventListener('click', async () => {
    if (!currentTaskUrl) return;
    btnAddToTasks.disabled = true;
    try {
      const response = await fetch(currentTaskUrl, { method: 'POST' });
      if (!response.ok) {
        alert('Failed to add to tasks');
        return;
      }
      bootstrap.Offcanvas.getOrCreateInstance(viewCanvas).hide();
    } catch (err) {
      console.error(err);
      alert('Failed to add to tasks');
    } finally {
      btnAddToTasks.disabled = false;
    }
  });

  // Offcanvas form handling (create/edit) — only if editors
  if (canEdit) {
    let editingOriginal = null;

    // What the editor held when it opened. Closing it with anything different asks first; null
    // means there is nothing to lose (closed, saved or deleted).
    let openedWith = null;
    // Every control counts: the weekday boxes of a weekly event have neither a name nor an id.
    const editorState = () => JSON.stringify([...form.elements]
      .map(field => (field.type === 'checkbox' || field.type === 'radio' ? field.checked : field.value)));
    const editorOpened = () => { openedWith = editorState(); };

    calendar.setOption('eventClick', async (arg) => {
      if (arg.event.extendedProps?.isHoliday) return;
      if (!form) return;
      const ev = arg.event;

      if (ev.extendedProps.isCelebration) {
        showEventDetails({
          title: ev.title,
          start: ev.start,
          end: ev.end,
          allDay: ev.allDay,
          category: canon(ev.extendedProps.category),
          location: ev.extendedProps.location || '',
          description: ev.extendedProps.description || '',
          taskUrl: ev.extendedProps.taskUrl || null,
          isCelebration: true
        });
        return;
      }

      const seriesId = ev.extendedProps.seriesId || ev.id;
      const res = await fetch(`/calendar/events/${seriesId}`);
      if (!res.ok) {
        console.error('Failed to load event');
        alert('The event could not be loaded. Please try again.');
        return;
      }

      const data = await res.json();
      showEventDetails({
        ...detailsFromStoredEvent(ev, data, seriesId),
        onEdit: () => openEventEditor(data)
      });
    });

    // A one-off event saved for dates that are not on screen would vanish from view with only
    // a toast to say it exists: the calendar moves to its start. An event any part of which is
    // on screen (a grey day of the neighbouring month counts) leaves the calendar where it is,
    // and so does a repeating one, since its first date may be long past. Returns a function
    // that goes back, for Undo, or null when the calendar did not move.
    function showSavedDate(startUtc, endUtc, repeats) {
      if (repeats || !startUtc) return null;
      const start = fromUtc(startUtc);
      const end = endUtc ? fromUtc(endUtc) : start;
      const view = calendar.view || {};
      const from = view.activeStart || view.currentStart;
      const to = view.activeEnd || view.currentEnd;
      if (!isValidDate(start) || !from || !to) return null;
      const lastMoment = isValidDate(end) && end > start ? end : new Date(start.getTime() + 1);
      if (start < to && lastMoment > from) return null;
      const cameFrom = calendar.getDate?.();
      calendar.gotoDate?.(start);
      // Phone month: the saved day is chosen, so its list shows the event, not only a dot.
      selectPhoneDay(start);
      return cameFrom ? () => calendar.gotoDate?.(cameFrom) : null;
    }

    function openEventEditor(data) {
      form.reset();
      resetEditorValidation();
      setEditorMode(true, !!data.recurrenceRule);
      editingOriginal = data;

      idBox.value = data.id;
      titleBox.value = data.title || '';
      catBox.value = data.category || 'Other';
      locBox.value = data.location || '';
      descBox.value = data.rawDescription || '';
      isAllDayBox.checked = !!data.allDay;
      setAllDayUI(isAllDayBox.checked);
      hydrateRepeatUI(data.recurrenceRule, data.recurrenceUntilUtc);
      setAdvancedOptionsOpen(!!(data.recurrenceRule || data.recurrenceUntilUtc || data.rawDescription));

      const start = fromUtc(data.start);
      const end = fromUtc(data.end);
      if (!isValidDate(start) || !isValidDate(end)) {
        alert('The stored event contains an invalid date range and cannot be edited safely.');
        return;
      }

      if (isAllDayBox.checked) {
        const endInclusive = new Date(end);
        endInclusive.setUTCDate(endInclusive.getUTCDate() - 1);
        setAllDayValues(start, endInclusive);
        const timedStart = atLocalTime(start, 9, 0);
        setTimedValues(timedStart, new Date(timedStart.getTime() + 60 * 60 * 1000));
      } else {
        setTimedValues(start, end);
        setAllDayValues(start, end);
      }

      validateRepeatEnd();
      updateDurationHint();
      resetEditorScroll();
      btnDelete?.classList.remove('d-none');
      editorOpened();
      bootstrap.Offcanvas.getOrCreateInstance(document.getElementById('eventFormCanvas')).show();
    }

    // Someone else saved this event while it was open here. What was typed stays until the
    // person asks for the other version.
    function offerLatestVersion(id) {
      showFormAlert('Someone else changed this event while you had it open. Nothing was saved, and your changes are still here.');
      if (!formAlert) return;
      const load = document.createElement('button');
      load.type = 'button';
      load.className = 'btn btn-sm btn-outline-danger calendar-latest-version';
      load.textContent = 'Discard mine and show their version';
      load.addEventListener('click', async () => {
        load.disabled = true;
        const response = await fetch(`/calendar/events/${id}`).catch(() => null);
        if (idBox.value !== id) return;
        if (!response?.ok) {
          load.disabled = false;
          reportFailure('The event could not be loaded. Please try again.');
          return;
        }
        openEventEditor(await response.json());
        titleBox.focus();
      });
      formAlert.append(load);
    }

    const btnNew = document.getElementById('btnNewEvent');

    function openNewEvent(start = null, end = null, allDay = false) {
      if (!form) return;
      form.reset();
      resetEditorValidation();
      setEditorMode(false);
      editingOriginal = null;
      idBox.value = '';
      hydrateRepeatUI(null);
      setAdvancedOptionsOpen(false);
      isAllDayBox.checked = !!allDay;
      setAllDayUI(!!allDay);
      btnDelete?.classList.add('d-none');

      if (allDay) {
        const startValue = start ? new Date(start) : nowWall();
        const endExclusive = end ? new Date(end) : new Date(startValue.getTime() + 24 * 60 * 60 * 1000);
        const inclusiveEnd = new Date(endExclusive);
        inclusiveEnd.setUTCDate(inclusiveEnd.getUTCDate() - 1);
        setAllDayValues(startValue, inclusiveEnd);
        const timedStart = atLocalTime(startValue, 9, 0);
        setTimedValues(timedStart, new Date(timedStart.getTime() + 60 * 60 * 1000));
      } else {
        const suppliedStart = start ? new Date(start) : null;
        const startValue = isValidDate(suppliedStart)
          ? suppliedStart
          : getDefaultTimedStart();
        const endValueCandidate = end ? new Date(end) : null;
        const endValue = isValidDate(endValueCandidate) && endValueCandidate > startValue
          ? endValueCandidate
          : new Date(startValue.getTime() + 60 * 60 * 1000);
        setTimedValues(startValue, endValue);
        setAllDayValues(startValue, endValue);
      }

      validateRepeatEnd();
      updateDurationHint();
      resetEditorScroll();
      editorOpened();
      bootstrap.Offcanvas.getOrCreateInstance(document.getElementById('eventFormCanvas')).show();
    }

    btnNew?.addEventListener('click', () => {
      const chosenDay = phoneMonthSelectedDate();
      if (chosenDay) openNewEvent(getDefaultTimedStart(chosenDay), null, false);
      else openNewEvent();
    });

    calendar.setOption('dateClick', (info) => {
      // Phone month: a tap chooses the day and lists its events; New event starts from it.
      if (selectPhoneDay(info.date)) return;
      if ((calendar.view?.type || '').startsWith('dayGrid')) {
        openNewEvent(getDefaultTimedStart(info.date), null, false);
      } else {
        openNewEvent(info.date, null, info.allDay);
      }
    });

    calendar.setOption('select', (info) => {
      if (isPhoneMonth()) {
        calendar.unselect();
        return;
      }
      openNewEvent(info.start, info.end, info.allDay);
      calendar.unselect();
    });

    form.addEventListener('submit', async (ev) => {
      ev.preventDefault();
      clearFormAlert();

      const trimmedTitle = titleBox.value.trim();
      titleBox.setCustomValidity(trimmedTitle ? '' : 'Enter a title for the event.');

      validateDateRange();
      validateRepeatEnd();
      form.classList.add('was-validated');

      if (!form.checkValidity()) {
        revealInvalidField(form.querySelector(':invalid'));
        return;
      }

      const fd = new FormData(form);
      const isAllDay = !!isAllDayBox.checked;
      let startUtc;
      let endUtc;
      let startLocalIso;

      if (isAllDay) {
        const start = new Date(`${startDateAllDayBox.value}T00:00:00Z`);
        const end = new Date(`${endDateAllDayBox.value}T00:00:00Z`);
        if (!isValidDate(start) || !isValidDate(end)) {
          showFormAlert('Select a valid all-day date range.');
          return;
        }
        end.setUTCDate(end.getUTCDate() + 1); // API uses an exclusive all-day end.
        startUtc = toUtc(start).toISOString();
        endUtc = toUtc(end).toISOString();
        startLocalIso = `${startDateAllDayBox.value}T00:00`;
      } else {
        const start = getTimedStart();
        const end = getTimedEnd();
        if (!isValidDate(start) || !isValidDate(end)) {
          showFormAlert('Select a valid start and end date/time.');
          return;
        }
        startUtc = toUtc(start).toISOString();
        endUtc = toUtc(end).toISOString();
        startLocalIso = `${startDateTimedBox.value}T${startTimeTimedBox.value}`;
      }
      const rrule = buildRRule(startLocalIso);
      const recurrenceUntilUtc = rrule && repeatEndOn?.checked && repeatUntil?.value
        ? toUtc(new Date(`${repeatUntil.value}T23:59:59Z`)).toISOString()
        : null;

      const dto = {
        title: trimmedTitle,
        description: (fd.get('description') || '').toString().trim(),
        category: (fd.get('category') || 'Other').toString(),
        location: (fd.get('location') || '').toString().trim() || null,
        isAllDay,
        startUtc,
        endUtc,
        recurrenceRule: rrule,
        recurrenceUntilUtc
      };

      const id = fd.get('id');
      const url = id ? `/calendar/events/${id}` : '/calendar/events';
      const method = id ? 'PUT' : 'POST';

      let undoPayload = null;
      if (id && editingOriginal) {
        undoPayload = {
          title: editingOriginal.title,
          // An empty text clears it; null would leave the new description in place.
          description: editingOriginal.rawDescription || '',
          category: editingOriginal.category,
          location: editingOriginal.location,
          isAllDay: editingOriginal.allDay,
          startUtc: new Date(editingOriginal.start).toISOString(),
          endUtc: new Date(editingOriginal.end).toISOString(),
          recurrenceRule: editingOriginal.recurrenceRule || null,
          recurrenceUntilUtc: editingOriginal.recurrenceUntilUtc
            ? new Date(editingOriginal.recurrenceUntilUtc).toISOString()
            : null
        };
      }

      setSaving(true);
      try {
        const response = await fetch(url, {
          method,
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(id ? { ...dto, expectedUpdatedAt: editingOriginal?.updatedAt || null } : dto)
        });

        if (id && response.status === 409) {
          offerLatestVersion(id);
          calendar.refetchEvents();
          return;
        }
        if (id && response.status === 404) {
          showFormAlert('This event has been deleted by someone else, so it cannot be saved.');
          calendar.refetchEvents();
          return;
        }
        if (!response.ok) {
          const message = await readErrorMessage(response);
          showFormAlert(`The event could not be saved. ${message}`);
          return;
        }

        const saved = await response.json().catch(() => null);
        const createdId = id ? null : saved?.id || null;
        const savedVersion = saved?.updatedAt || null;

        openedWith = null;
        form.reset();
        setAllDayUI(false);
        hydrateRepeatUI(null);
        setAdvancedOptionsOpen(false);
        resetEditorValidation();
        btnDelete?.classList.add('d-none');

        const canvasEl = document.getElementById('eventFormCanvas');
        const canvas = canvasEl ? bootstrap.Offcanvas.getOrCreateInstance(canvasEl) : null;
        canvas?.hide();
        editingOriginal = null;
        const goBack = showSavedDate(startUtc, endUtc, !!rrule);
        calendar.refetchEvents();

        if (id && undoPayload) {
          showUndo('Event saved.', async () => {
            // Undo also undoes the move: the event is back where the calendar was.
            if (await undoChange(id, undoPayload, savedVersion)) goBack?.();
          });
        } else if (createdId) {
          showUndo('Event created.', async () => {
            await fetch(`/calendar/events/${createdId}`, { method: 'DELETE' });
            goBack?.();
          });
        }
      } catch (error) {
        console.error(error);
        showFormAlert('The event could not be saved because the server could not be reached.');
      } finally {
        setSaving(false);
      }
    });

    let confirmingDelete = false;
    let confirmingDiscard = false;
    formCanvas?.addEventListener('hide.bs.offcanvas', async (event) => {
      if (confirmingDelete || confirmingDiscard) {
        event.preventDefault();
        return;
      }
      if (openedWith === null || editorState() === openedWith) return;
      // The close button, Cancel, Escape and a click beside the panel all come through here.
      event.preventDefault();
      const editing = !!idBox.value;
      confirmingDiscard = true;
      let discard = false;
      try {
        // After this key press or click is over: the Escape that closes the editor would
        // otherwise also close the question it opened.
        await new Promise(resolve => setTimeout(resolve, 0));
        discard = await askConfirm({
          tone: 'warning',
          title: editing ? 'Discard your changes?' : 'Discard this new event?',
          message: editing ? 'The event stays as it was.' : 'What you entered is not saved.',
          confirmText: 'Discard',
          cancelText: 'Keep editing',
          focus: 'cancel' // Enter keeps the text
        });
      } finally {
        confirmingDiscard = false;
      }
      if (!discard) return;
      openedWith = null;
      bootstrap.Offcanvas.getOrCreateInstance(formCanvas).hide();
    });
    formCanvas?.addEventListener('hidden.bs.offcanvas', () => { openedWith = null; });

    btnDelete?.addEventListener('click', async () => {
      const id = idBox.value;
      if (!id) return;
      // A repeating event goes as a whole, and the question says so.
      const series = !!editingOriginal?.recurrenceRule;
      // Escape answers the question only: the editor behind it, and what was typed there, stay.
      confirmingDelete = true;
      let accepted = false;
      try {
        accepted = await askConfirm({
          tone: 'danger',
          title: series ? 'Delete this series?' : 'Delete this event?',
          message: series
            ? 'Every occurrence is removed from the calendar for everyone.'
            : 'It is removed from the calendar for everyone.',
          confirmText: series ? 'Delete series' : 'Delete event',
          cancelText: series ? 'Keep series' : 'Keep event'
        });
      } finally {
        confirmingDelete = false;
      }
      if (!accepted || idBox.value !== id) return;

      clearFormAlert();
      btnDelete.disabled = true;
      try {
        const response = await fetch(`/calendar/events/${id}`, { method: 'DELETE' });
        if (!response.ok) {
          showFormAlert('The event could not be deleted. Please try again.');
          return;
        }

        openedWith = null;
        bootstrap.Offcanvas.getOrCreateInstance(document.getElementById('eventFormCanvas')).hide();
        form.reset();
        setAllDayUI(false);
        hydrateRepeatUI(null);
        setAdvancedOptionsOpen(false);
        resetEditorValidation();
        btnDelete.classList.add('d-none');
        editingOriginal = null;
        calendar.refetchEvents();
        showUndo(series ? 'Series deleted.' : 'Event deleted.', async () => {
          const restored = await fetch(`/calendar/events/${id}/restore`, { method: 'POST' }).catch(() => null);
          if (!restored?.ok) {
            window.PrismToast?.show({ tone: 'danger', text: 'The event could not be brought back. An administrator can restore it from Recovery.' });
          }
        });
      } catch (error) {
        console.error(error);
        showFormAlert('The event could not be deleted because the server could not be reached.');
      } finally {
        btnDelete.disabled = false;
      }
    });
  } else {
    // Read-only event details for non-editors
    calendar.setOption('eventClick', async (arg) => {
      if (arg.event.extendedProps?.isHoliday) return;
      const ev = arg.event;

      if (ev.extendedProps.isCelebration) {
        showEventDetails({
          title: ev.title,
          start: ev.start,
          end: ev.end,
          allDay: ev.allDay,
          category: canon(ev.extendedProps.category),
          location: ev.extendedProps.location || '',
          description: ev.extendedProps.description || '',
          taskUrl: ev.extendedProps.taskUrl || null,
          isCelebration: true
        });
        return;
      }

      const seriesId = ev.extendedProps.seriesId || ev.id;
      const res = await fetch(`/calendar/events/${seriesId}`);
      if (!res.ok) { console.error('Failed to load event'); return; }
      const data = await res.json();
      showEventDetails(detailsFromStoredEvent(ev, data, seriesId));
    });
  }

  // SECTION: A link to one event. The Dashboard's "coming up" line and the event notices open the
  // Calendar as /Calendar?date=2026-12-29&event=<id>: on that day, with the event's details.
  (() => {
    const asked = new URLSearchParams(window.location.search);
    // "N more" there. The month's list on a phone would miss the days in the next month.
    if (asked.get('days') === '7') {
      window.history?.replaceState?.(null, '', window.location.pathname);
      if (isPhone()) calendar.changeView('listSevenDays', isoDay(nowWall()));
      return;
    }
    const date = asked.get('date') || '';
    const eventId = asked.get('event');
    if (!/^\d{4}-\d{2}-\d{2}$/.test(date) || Number.isNaN(Date.parse(date))) return;
    // The address goes back to plain /Calendar, so a refresh or a bookmark does not open it again.
    window.history?.replaceState?.(null, '', window.location.pathname);
    calendar.gotoDate?.(date);
    selectPhoneDay(new Date(`${date}T00:00:00Z`));
    if (!eventId) return;

    // Events and celebrations load apart, so look at each load until it is there. Someone who has
    // started on something else is not interrupted.
    let waiting = true;
    const stop = () => { waiting = false; };
    ['pointerdown', 'keydown'].forEach(name => document.addEventListener(name, stop, { once: true, capture: true }));
    const show = (event) => {
      stop();
      setTimeout(() => calendar.getOption?.('eventClick')?.({ event, jsEvent: null, el: null, view: calendar.view }), 0);
    };
    let wanted = eventId;
    calendar.on('eventsSet', () => {
      const event = waiting && calendar.getEvents().find(item => item.id === wanted);
      if (event) show(event);
    });

    // An older notice: the event may have moved to another day since, or be gone. Then it opens
    // where it is now, and a line says so.
    const storedId = eventId.split('_')[0];
    let asking = false;
    calendar.on('loading', async (busy) => {
      if (busy || !waiting || asking || !/^[0-9a-f-]{32,36}$/i.test(storedId)) return;
      asking = true;
      const said = (day) => agendaDayFormat.format(new Date(`${day}T00:00:00Z`));
      const say = (text) => window.PrismToast?.show({ tone: 'info', text });
      const response = await fetch(`/calendar/events/${storedId}`).catch(() => null);
      const data = response?.ok ? await response.json().catch(() => null) : null;
      if (!waiting) return;
      if (!data) {
        stop();
        if (response?.status === 404) say('That event has been deleted.');
        return;
      }
      if (!data.recurrenceRule) {
        const day = isoDay(fromUtc(data.start));
        if (day !== date) say(`That event is now on ${said(day)}.`);
        wanted = storedId;
        calendar.gotoDate?.(day);
        selectPhoneDay(new Date(`${day}T00:00:00Z`));
        const here = calendar.getEvents().find(item => item.id === wanted);
        if (here && waiting) show(here);
        return;
      }
      // A repeating event with another time that day, or else its next day on screen.
      const days = calendar.getEvents()
        .filter(item => item.id.split('_')[0] === storedId && isoDay(item.start) >= date)
        .sort((a, b) => a.start - b.start);
      if (!days[0] || isoDay(days[0].start) !== date) say(`That event is no longer on ${said(date)}.`);
      if (days[0]) show(days[0]);
      else stop();
    });
  })();
})();
