const { test } = require('node:test');
const assert = require('node:assert/strict');
const { JSDOM } = require('jsdom');
const fs = require('node:fs');
const path = require('node:path');

const scriptPath = path.resolve(__dirname, 'calendar.js');
const scriptContent = fs.readFileSync(scriptPath, 'utf8');

class FakeCalendar {
    constructor(el, opts = {}) {
        this.el = el;
        this.opts = opts;
        this.view = { title: '', type: 'dayGridMonth' };
        this._handlers = new Map();
        this._events = [];
        this._sources = [];
        FakeCalendar.lastInstance = this;
    }

    on(name, handler) {
        if (!this._handlers.has(name)) {
            this._handlers.set(name, []);
        }
        this._handlers.get(name).push(handler);
    }

    addEventSource(config) {
        this._sources.push(config);
        return { remove() {}, refetch() {} };
    }

    getEvents() {
        return this._events;
    }

    setOption(name, value) {
        this.opts[name] = value;
    }

    refetchEvents() {}
    prev() {}
    next() {}
    today() {}

    changeView(view, date) {
        this.view.type = view;
        this.lastChangeViewDate = date;
        this._emit('datesSet', {
            startStr: '2024-12-01T00:00:00.000Z',
            endStr: '2024-12-31T23:59:59.999Z',
            view: this.view
        });
    }

    render() {
        this.view = {
            title: 'December 2024',
            type: 'dayGridMonth',
            currentStart: new Date('2024-12-01T00:00:00Z'),
            currentEnd: new Date('2024-12-31T23:59:59Z')
        };
        const info = {
            startStr: '2024-12-01T00:00:00.000Z',
            endStr: '2024-12-31T23:59:59.999Z',
            view: this.view
        };
        this._emit('datesSet', info);
        this._emit('eventsSet', this._events);
    }

    _emit(name, payload) {
        const handlers = this._handlers.get(name) || [];
        for (const handler of handlers) {
            try {
                const result = handler(payload);
                if (result && typeof result.then === 'function') {
                    result.catch(() => {});
                }
            } catch (err) {
                console.error('FakeCalendar handler error', err);
            }
        }
        const optionHandler = this.opts?.[name];
        if (typeof optionHandler === 'function') {
            try {
                const result = optionHandler(payload);
                if (result && typeof result.then === 'function') {
                    result.catch(() => {});
                }
            } catch (err) {
                console.error('FakeCalendar option error', err);
            }
        }
    }
}

test('calendar uses compact month rows and official 24-hour time labels', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false"></div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };
    window.fetch = async () => ({ ok: true, status: 200, json: async () => [] });

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 25));

    const options = FakeCalendar.lastInstance.opts;
    assert.equal(options.fixedWeekCount, false);
    assert.equal(options.dayMaxEvents, 2, 'a chip may take two title lines, so two a day');
    assert.equal(options.allDayText, 'All day');
    assert.equal(options.eventShortHeight, 44, 'half an hour is a one-line event');
    assert.equal(options.slotEventOverlap, false, 'events in one hour sit side by side');
    assert.equal(options.eventTimeFormat.hour, '2-digit');
    assert.equal(options.eventTimeFormat.minute, '2-digit');
    assert.equal(options.eventTimeFormat.hour12, false);
    assert.equal(options.slotLabelFormat.hour, '2-digit');
    assert.equal(options.slotLabelFormat.minute, '2-digit');
    assert.equal(options.slotLabelFormat.hour12, false);
});

test('calendar highlights admin holidays during initial load', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false">
            <div class="fc-daygrid-day" data-date="2024-12-25">
                <div class="fc-daygrid-day-number" title="25"></div>
            </div>
            <div class="fc-daygrid-day" data-date="2024-12-26">
                <div class="fc-daygrid-day-number" title="26"></div>
            </div>
            <div class="fc-col-header-cell" data-date="2024-12-25">
                <div class="fc-col-header-cell-cushion"></div>
            </div>
            <div class="fc-timegrid-col" data-date="2024-12-25">
                <div class="fc-timegrid-col-frame"></div>
            </div>
            <div class="fc-list-day" data-date="2024-12-25">
                <div class="fc-list-day-cushion">
                    <div class="fc-list-day-text"></div>
                </div>
            </div>
        </div>
    </body></html>`, { url: 'https://example.test/', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const requests = [];
    window.fetch = async (url) => {
        requests.push(url.toString());
        return {
            ok: true,
            status: 200,
            json: async () => ([{
                date: '2024-12-25',
                isOfficeClosed: true,
                closureType: 'Gazetted',
                entries: [{
                    id: 1,
                    name: 'Founders Day',
                    type: 'Gazetted',
                    isObservedAsOfficeHoliday: true,
                    affectsSchedule: true
                }]
            }])
        };
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);

    await new Promise(resolve => setTimeout(resolve, 25));

    assert.ok(requests.length > 0, 'holiday endpoint should be queried');
    const calendarEl = window.document.getElementById('calendar');
    const holidayCell = calendarEl.querySelector('.fc-daygrid-day[data-date="2024-12-25"]');
    assert.ok(holidayCell.classList.contains('pm-holiday'));
    assert.ok(holidayCell.classList.contains('pm-holiday--gazetted'));
    const holidayBadge = holidayCell.querySelector('.pm-holiday-badge');
    assert.ok(holidayBadge, 'holiday cell should receive badge');
    assert.equal(holidayBadge.querySelector('.pm-holiday-badge__primary')?.textContent, 'Gazetted holiday');
    assert.equal(holidayBadge.querySelector('.pm-holiday-badge__secondary')?.textContent, 'Founders Day');

    const nonHolidayCell = calendarEl.querySelector('.fc-daygrid-day[data-date="2024-12-26"]');
    assert.ok(!nonHolidayCell.classList.contains('pm-holiday'));
    assert.equal(nonHolidayCell.querySelector('.pm-holiday-badge'), null);

    const numberEl = holidayCell.querySelector('.fc-daygrid-day-number');
    assert.ok((numberEl.getAttribute('title') || '').includes('Gazetted Holiday: Founders Day'));
    assert.ok((numberEl.getAttribute('aria-label') || '').includes('Office closed'));
    assert.ok((numberEl.getAttribute('aria-label') || '').includes('Affects project schedules'));

    const headerCell = calendarEl.querySelector('.fc-col-header-cell');
    assert.ok(headerCell.classList.contains('pm-holiday'));

    const timeGridFrame = calendarEl.querySelector('.fc-timegrid-col-frame');
    assert.ok(timeGridFrame.classList.contains('pm-holiday'));
});


test('informational RH remains subtle and is always visible', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false">
            <div class="fc-daygrid-day" data-date="2024-12-26">
                <div class="fc-daygrid-day-top"><div class="fc-daygrid-day-number" title="26"></div></div>
            </div>
        </div>
    </body></html>`, { url: 'https://example.test/', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };
    window.fetch = async () => ({
        ok: true,
        status: 200,
        json: async () => ([{
            date: '2024-12-26',
            isOfficeClosed: false,
            closureType: null,
            entries: [{
                id: 2,
                name: 'Optional Day',
                type: 'Restricted',
                isObservedAsOfficeHoliday: false,
                affectsSchedule: false
            }]
        }])
    });

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 25));

    const cell = window.document.querySelector('.fc-daygrid-day[data-date="2024-12-26"]');
    assert.ok(cell.classList.contains('pm-holiday--rh-info'));
    assert.equal(
        cell.querySelector('.pm-holiday-badge__primary')?.textContent,
        'RH · Optional Day');
    const number = cell.querySelector('.fc-daygrid-day-number');
    assert.ok((number.getAttribute('title') || '').includes('Office open'));
    assert.ok((number.getAttribute('title') || '').includes('No effect on project schedules'));
    assert.equal(window.document.getElementById('showInformationalRhToggle'), null);
});

test('calendar celebration source uses the supported events endpoint and filters celebrations', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <form id="calendarPreferences" data-preference-endpoint="/calendar/events/preferences/show-celebrations">
            <input name="__RequestVerificationToken" value="token" />
            <input id="showCelebrationsToggle" type="checkbox" checked />
        </form>
        <div id="calendar" data-show-celebrations="true"></div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const requests = [];
    window.fetch = async (url) => {
        const requestUrl = url.toString();
        requests.push(requestUrl);
        if (requestUrl.includes('/calendar/events/holidays')) {
            return { ok: true, status: 200, json: async () => [] };
        }
        return {
            ok: true,
            status: 200,
            json: async () => ([
                { id: 'regular', title: 'Meeting', isCelebration: false },
                { id: 'birthday', title: 'Birthday: Hariom Ahlawat', isCelebration: true }
            ])
        };
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 10));

    const source = FakeCalendar.lastInstance._sources.find(item => item.id === 'celebrations');
    assert.ok(source, 'celebration source should be registered');

    const events = await new Promise((resolve, reject) => {
        source.events({
            startStr: '2026-09-01T00:00:00.000Z',
            endStr: '2026-10-01T00:00:00.000Z'
        }, resolve, reject);
    });

    assert.equal(events.length, 1);
    assert.equal(events[0].id, 'birthday');
    const celebrationRequest = requests.find(url => url.includes('includeCelebrations=true'));
    assert.ok(celebrationRequest, 'supported combined events endpoint should be used');
    assert.ok(!requests.some(url => url.includes('/calendar/events/celebrations')),
        'missing celebrations endpoint must not be probed');
});

test('ordinary event renderer preserves time, title and recurrence content', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false"></div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.fetch = async () => ({ ok: true, status: 200, json: async () => [] });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 10));

    const props = {
        category: 'Conference',
        isCelebration: false,
        isRecurring: true,
        location: 'Conference Hall'
    };
    const event = {
        title: 'Project review conference',
        extendedProps: props,
        setExtendedProp(name, value) { this.extendedProps[name] = value; }
    };

    const rendered = FakeCalendar.lastInstance.opts.eventContent({
        event,
        timeText: '09:30',
        view: { type: 'dayGridMonth' }
    });

    assert.ok(rendered, 'ordinary events must always return visible content');
    assert.equal(rendered.domNodes.length, 1);
    const content = rendered.domNodes[0];
    assert.equal(content.querySelector('.pm-calendar-event__time').textContent, '09:30');
    assert.equal(content.querySelector('.pm-calendar-event__title').textContent, 'Project review conference');
    assert.ok(content.querySelector('.pm-calendar-event__recurrence .bi-arrow-repeat'));

    const eventEl = window.document.createElement('a');
    eventEl.className = 'fc-event fc-daygrid-event';
    eventEl.appendChild(content);
    FakeCalendar.lastInstance.opts.eventDidMount({ event, el: eventEl, timeText: '09:30' });

    assert.ok(eventEl.classList.contains('pm-standard-event'));
    assert.ok(eventEl.classList.contains('pm-cat-conference'));
    assert.ok(eventEl.classList.contains('pm-recurring'));
    assert.equal(
        eventEl.getAttribute('aria-label'),
        '09:30 — Project review conference — Conference Hall — Recurring event');

    // Month has no room for the place; Week and Day show it under the title of a timed event.
    assert.equal(content.querySelector('.pm-calendar-event__place'), null);
    const inWeek = FakeCalendar.lastInstance.opts.eventContent({
        event, timeText: '09:30 - 10:30', view: { type: 'timeGridWeek' }
    }).domNodes[0];
    assert.equal(inWeek.querySelector('.pm-calendar-event__place').textContent.trim(), 'Conference Hall');
    const allDayInWeek = FakeCalendar.lastInstance.opts.eventContent({
        event: { ...event, allDay: true }, timeText: '', view: { type: 'timeGridWeek' }
    }).domNodes[0];
    assert.equal(allDayInWeek.querySelector('.pm-calendar-event__place'), null);

    // FullCalendar rewrites the class list of a short event, so it must be told the classes
    // itself; a half-hour event otherwise lost its category colour.
    assert.deepEqual(
        Array.from(FakeCalendar.lastInstance.opts.eventClassNames({ event })),
        ['pm-cat-conference', 'pm-standard-event', 'pm-recurring']);
    assert.deepEqual(
        Array.from(FakeCalendar.lastInstance.opts.eventClassNames({
            event: { title: ' ', extendedProps: { category: 'Other' } }
        })),
        ['pm-cat-other', 'pm-standard-event', 'pm-event--untitled']);
    assert.deepEqual(
        Array.from(FakeCalendar.lastInstance.opts.eventClassNames({
            event: { title: 'Founders Day', extendedProps: { isHoliday: true } }
        })),
        []);
});

test('list renderer avoids duplicate time and gives untitled legacy events a visible fallback', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false"></div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.fetch = async () => ({ ok: true, status: 200, json: async () => [] });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 10));

    const props = {
        category: 'Other',
        isCelebration: false,
        isRecurring: false,
        location: null
    };
    const event = {
        title: '   ',
        extendedProps: props,
        setExtendedProp(name, value) { this.extendedProps[name] = value; }
    };

    const rendered = FakeCalendar.lastInstance.opts.eventContent({
        event,
        timeText: '09:30',
        view: { type: 'listWeek' }
    });
    const content = rendered.domNodes[0];

    assert.equal(content.querySelector('.pm-calendar-event__time'), null,
        'list view already owns a dedicated time column');
    assert.equal(content.querySelector('.pm-calendar-event__title').textContent, 'Untitled event');

    const eventEl = window.document.createElement('tr');
    eventEl.className = 'fc-list-event';
    eventEl.appendChild(content);
    FakeCalendar.lastInstance.opts.eventDidMount({ event, el: eventEl, timeText: '09:30' });

    assert.ok(eventEl.classList.contains('pm-standard-event'));
    assert.ok(eventEl.classList.contains('pm-event--untitled'));
    assert.equal(eventEl.getAttribute('aria-label'), '09:30 — Untitled event');

    // List names the category at the right and puts the place under the title.
    assert.equal(content.querySelector('.pm-calendar-event__category').textContent, 'Other');
    assert.equal(content.querySelector('.pm-calendar-event__place'), null, 'no place, no line');
    const inspection = FakeCalendar.lastInstance.opts.eventContent({
        event: { title: 'Annual inspection', extendedProps: { category: 'Insp', location: 'Workshop' } },
        timeText: '09:00',
        view: { type: 'listMonth' }
    }).domNodes[0];
    assert.equal(inspection.querySelector('.pm-calendar-event__category').textContent, 'Inspection');
    assert.equal(
        inspection.querySelector('.pm-calendar-event__title-container .pm-calendar-event__place').textContent.trim(),
        'Workshop');
    const inMonth = FakeCalendar.lastInstance.opts.eventContent({
        event: { title: 'Annual inspection', extendedProps: { category: 'Insp', location: 'Workshop' } },
        timeText: '09:00',
        view: { type: 'dayGridMonth' }
    }).domNodes[0];
    assert.equal(inMonth.querySelector('.pm-calendar-event__category'), null, 'the tag is for List only');

    // An empty month says so; only a reader gets no New event button there.
    const empty = FakeCalendar.lastInstance.opts.noEventsContent().domNodes[0];
    assert.equal(empty.querySelector('.calendar-list-empty__title').textContent, 'Nothing this month yet');
    assert.equal(empty.querySelector('.calendar-list-empty__action'), null);
});

test('birthday event uses a single compact custom content node without duplicating its title', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false"></div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.fetch = async () => ({ ok: true, status: 200, json: async () => [] });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 10));

    const props = {
        category: 'Celebration',
        isCelebration: true,
        isRecurring: true,
        location: null
    };
    const event = {
        title: 'Birthday: Hariom Ahlawat',
        extendedProps: props,
        setExtendedProp(name, value) { this.extendedProps[name] = value; }
    };

    const rendered = FakeCalendar.lastInstance.opts.eventContent({ event });
    assert.ok(rendered);
    assert.equal(rendered.domNodes.length, 1);
    const content = rendered.domNodes[0];
    assert.equal(content.querySelector('.pm-celebration-event__name').textContent, 'Hariom Ahlawat');
    assert.ok(content.querySelector('.pm-celebration-event__icon .bi-gift'));
    assert.equal(content.textContent.trim(), 'Hariom Ahlawat');

    const eventEl = window.document.createElement('a');
    eventEl.className = 'fc-event';
    eventEl.appendChild(content);
    FakeCalendar.lastInstance.opts.eventDidMount({ event, el: eventEl });

    assert.ok(eventEl.classList.contains('pm-cat-birthday'));
    assert.ok(eventEl.classList.contains('pm-celebration-event'));
    assert.ok(!eventEl.classList.contains('pm-recurring'));
    assert.equal(eventEl.querySelectorAll('.pm-celebration-event__name').length, 1);
    assert.equal(eventEl.textContent.trim(), 'Hariom Ahlawat');
    assert.equal(eventEl.getAttribute('aria-label'), 'Birthday: Hariom Ahlawat');
});

test('celebration details show one date, annual recurrence, and no task action', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false"></div>
        <div id="eventDetailsCanvas" class="offcanvas">
            <span id="eventDetailsIcon"><i></i></span>
            <div id="eventDetailsEyebrow"></div>
            <h5 id="eventDetailsLabel"></h5>
            <div id="eventDetailsTime"></div>
            <div id="eventDetailsRepeat" class="d-none"><span>Repeats annually</span></div>
            <div id="eventDetailsCategoryRow"><span id="eventDetailsCategory"></span></div>
            <div id="eventDetailsLocationRow"><span id="eventDetailsLocation"></span></div>
            <div id="eventDetailsDescriptionRow"><span id="eventDetailsDescription"></span></div>
            <button id="btnAddToTasks"></button>
        </div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    let shown = false;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.fetch = async () => ({ ok: true, status: 200, json: async () => [] });
    window.bootstrap = {
        Offcanvas: {
            getOrCreateInstance: () => ({ show: () => { shown = true; }, hide() {} })
        }
    };
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 10));

    const event = {
        id: 'birthday-1',
        title: 'Birthday: Hariom Ahlawat',
        start: new Date('2026-09-21T00:00:00Z'),
        end: new Date('2026-09-22T00:00:00Z'),
        allDay: true,
        extendedProps: {
            category: 'Birthday',
            isCelebration: true,
            isRecurring: true,
            taskUrl: '/calendar/events/birthday-1/task'
        }
    };

    await FakeCalendar.lastInstance.opts.eventClick({ event });

    assert.equal(window.document.getElementById('eventDetailsEyebrow').textContent, 'Birthday');
    assert.equal(window.document.getElementById('eventDetailsLabel').textContent, 'Hariom Ahlawat');
    assert.equal(window.document.getElementById('eventDetailsTime').textContent, '21 September 2026');
    assert.ok(!window.document.getElementById('eventDetailsRepeat').classList.contains('d-none'));
    assert.ok(window.document.getElementById('eventDetailsCategoryRow').classList.contains('d-none'));
    assert.ok(window.document.getElementById('btnAddToTasks').classList.contains('d-none'));
    assert.ok(window.document.getElementById('eventDetailsIcon').classList.contains('is-birthday'));
    assert.ok(shown, 'details offcanvas should open');
});

function loadCalendar(bodyHtml, holidays) {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false">${bodyHtml}</div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });
    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };
    window.fetch = async (url) => ({
        ok: true,
        status: 200,
        json: async () => (url.toString().includes('/holidays') ? holidays : [])
    });
    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    return window;
}

const gazettedHoliday = [{
    date: '2024-12-25',
    isOfficeClosed: true,
    closureType: 'Gazetted',
    entries: [{ id: 1, name: 'Founders Day', type: 'Gazetted', isObservedAsOfficeHoliday: true, affectsSchedule: true }]
}];

test('dates read as elsewhere in PRISM, not US month/day', async () => {
    loadCalendar('', []);
    await new Promise(resolve => setTimeout(resolve, 25));

    const options = FakeCalendar.lastInstance.opts;
    assert.equal(options.locale, 'en-GB');
    assert.equal(JSON.stringify(options.views.timeGridWeek.dayHeaderFormat), JSON.stringify({ weekday: 'short', day: 'numeric', month: 'short' }));
    assert.equal(JSON.stringify(options.views.listMonth.listDayFormat), JSON.stringify({ weekday: 'long', day: 'numeric', month: 'long' }));
    assert.equal(options.views.listMonth.listDaySideFormat, false, 'the weekday is in the heading itself');
});

test('holidays are rows of their own in List view only, and never open the editor', async () => {
    const window = loadCalendar('', gazettedHoliday);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const source = calendar._sources.find(s => s.id === 'holidays-list');
    assert.ok(source, 'a holiday list source is registered');
    const fetchRows = () => new Promise(resolve => source.events(
        { startStr: '2024-12-01T00:00:00.000Z', endStr: '2024-12-31T23:59:59.999Z' }, resolve, resolve));

    calendar.view.type = 'dayGridMonth';
    assert.equal((await fetchRows()).length, 0, 'grid views keep holidays as tinted cells only');

    calendar.view.type = 'listMonth';
    const rows = await fetchRows();
    assert.equal(rows.length, 1);
    assert.equal(rows[0].title, 'Founders Day');
    assert.equal(rows[0].start, '2024-12-25');
    assert.equal(rows[0].allDay, true);
    assert.equal(rows[0].editable, false);
    assert.equal(rows[0].extendedProps.isHoliday, true);
    assert.equal(rows[0].extendedProps.holidayLabel, 'Gazetted holiday');

    const content = calendar.opts.eventContent({ event: { title: 'Founders Day', extendedProps: rows[0].extendedProps } });
    assert.equal(content.domNodes[0].querySelector('.pm-list-holiday__label').textContent, 'Gazetted holiday');

    // The click handler ignores holiday rows (read-only or editor variant, whichever is set).
    let opened = false;
    window.bootstrap = { Offcanvas: { getOrCreateInstance: () => ({ show: () => { opened = true; } }) } };
    await calendar.opts.eventClick?.({ event: { title: 'Founders Day', extendedProps: { isHoliday: true } }, jsEvent: { preventDefault() {} } });
    assert.equal(opened, false);
});

test('Week and Day time columns are tinted for a holiday but carry no second badge', async () => {
    const window = loadCalendar(`
        <div class="fc-timegrid-col fc-day" data-date="2024-12-25"><div class="fc-timegrid-col-frame"></div></div>`, gazettedHoliday);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const col = window.document.querySelector('.fc-timegrid-col');
    calendar.opts.dayCellDidMount({ el: col, date: new Date('2024-12-25T00:00:00Z'), dateStr: '2024-12-25' });

    assert.ok(col.classList.contains('pm-holiday--gazetted'));
    assert.equal(window.document.querySelectorAll('.pm-holiday-badge').length, 0);
});

test('List holiday rows also read the pre-classification payload (date and name only)', async () => {
    loadCalendar('', [{ date: '2024-12-25', name: 'Founders Day' }]);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const source = calendar._sources.find(s => s.id === 'holidays-list');
    calendar.view.type = 'listMonth';

    const rows = await new Promise(resolve => source.events(
        { startStr: '2024-12-01T00:00:00.000Z', endStr: '2024-12-31T23:59:59.999Z' }, resolve, resolve));

    assert.equal(rows.length, 1);
    assert.equal(rows[0].title, 'Founders Day');
    assert.equal(rows[0].extendedProps.holidayLabel, 'Gazetted holiday');
});

const DETAILS_HTML = `
    <div id="eventDetailsCanvas" class="offcanvas">
        <span id="eventDetailsIcon"><i></i></span>
        <div id="eventDetailsEyebrow"></div>
        <h5 id="eventDetailsLabel"></h5>
        <div id="eventDetailsTime"></div>
        <div id="eventDetailsRepeat" class="d-none"><span id="eventDetailsRepeatText">Repeats annually</span></div>
        <div id="eventDetailsCategoryRow"><span id="eventDetailsCategory"></span></div>
        <div id="eventDetailsLocationRow"><span id="eventDetailsLocation"></span></div>
        <div id="eventDetailsDescriptionRow"><span id="eventDetailsDescription"></span></div>
        <button id="btnEditEvent" class="d-none"><span data-edit-label>Edit event</span></button>
        <button id="btnAddToTasks"></button>
    </div>`;

const EDITOR_HTML = `
    <div id="eventFormCanvas">
        <h5 id="eventFormLabel"></h5><p id="eventFormHint"></p>
        <form id="eventForm">
            <input name="id" /><input name="title" /><input name="category" />
            <input name="location" /><textarea name="description"></textarea>
            <input type="checkbox" id="toggleAllDay" />
            <div id="timedDateTimeFields">
                <input type="date" id="eventStartDateTimed" /><input type="time" id="eventStartTimeTimed" />
                <input type="date" id="eventEndDateTimed" /><input type="time" id="eventEndTimeTimed" />
            </div>
            <div id="allDayDateFields">
                <input type="date" id="eventStartDateAllDay" /><input type="date" id="eventEndDateAllDay" />
            </div>
            <button id="btnDeleteEvent" class="d-none"></button>
        </form>
    </div>`;

function loadEditorCalendar(storedEvent, requests = []) {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false" data-can-edit="true"></div>
        ${DETAILS_HTML}${EDITOR_HTML}
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });
    const { window } = dom;
    const shown = [];
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.bootstrap = {
        Offcanvas: {
            getOrCreateInstance: (el) => ({
                show: () => { shown.push(el?.id); },
                hide: () => {}
            })
        }
    };
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };
    window.fetch = async (url, init) => {
        requests.push({ url: url.toString(), init });
        if (url.toString().includes('/holidays')) return { ok: true, status: 200, json: async () => [] };
        if (/\/calendar\/events\/[\w-]+$/.test(url.toString())) return { ok: true, status: 200, json: async () => storedEvent };
        return { ok: true, status: 200, json: async () => [] };
    };
    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    return { window, shown };
}

// A weekly Monday meeting, 10:00–11:00 IST, stored as UTC instants by the server.
const weeklyMeeting = {
    id: 'series-1',
    title: 'Demo · Weekly review',
    start: '2026-10-05T04:30:00Z',
    end: '2026-10-05T05:30:00Z',
    allDay: false,
    category: 'Meeting',
    location: 'Conference room',
    description: '<p>Agenda</p>',
    rawDescription: 'Agenda',
    recurrenceRule: 'FREQ=WEEKLY;INTERVAL=1;BYDAY=MO',
    recurrenceUntilUtc: '2026-11-30T18:29:59Z'
};

test('editors see an event before editing it; Edit opens the editor in IST', async () => {
    const { window, shown } = loadEditorCalendar(weeklyMeeting);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const doc = window.document;

    // The clicked occurrence (19 Oct) as FullCalendar hands it over: IST wall clock.
    await calendar.opts.eventClick({
        event: {
            id: 'series-1_20261019T043000Z',
            title: weeklyMeeting.title,
            start: new Date('2026-10-19T10:00:00Z'),
            end: new Date('2026-10-19T11:00:00Z'),
            allDay: false,
            extendedProps: { seriesId: 'series-1', category: 'Meeting', isRecurring: true }
        }
    });

    assert.deepEqual(shown, ['eventDetailsCanvas'], 'details open, not the editor');
    assert.equal(doc.getElementById('eventDetailsTime').textContent, '19 Oct 2026, 10:00–11:00 IST');
    assert.equal(doc.getElementById('eventDetailsRepeatText').textContent, 'Repeats weekly on Mon until 30 Nov 2026');
    assert.ok(!doc.getElementById('eventDetailsRepeat').classList.contains('d-none'));
    const edit = doc.getElementById('btnEditEvent');
    assert.ok(!edit.classList.contains('d-none'), 'editors get an Edit button');
    assert.equal(edit.textContent.trim(), 'Edit series');

    edit.click();
    assert.equal(shown[shown.length - 1], 'eventFormCanvas');
    assert.equal(doc.getElementById('eventStartDateTimed').value, '2026-10-05');
    assert.equal(doc.getElementById('eventStartTimeTimed').value, '10:00');
    assert.equal(doc.getElementById('eventEndTimeTimed').value, '11:00');
    assert.equal(doc.querySelector('[name="title"]').value, weeklyMeeting.title);
    // The editor says it is the whole series, and why the date is not the one that was opened.
    assert.equal(doc.getElementById('eventFormLabel').textContent, 'Edit series');
    assert.match(doc.getElementById('eventFormHint').textContent, /every occurrence; the dates shown are the first one/);
});

test('readers get no Edit button', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div id="calendar" data-show-celebrations="false"></div>${DETAILS_HTML}
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });
    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: false, addEventListener() {}, removeEventListener() {} });
    window.bootstrap = { Offcanvas: { getOrCreateInstance: () => ({ show() {}, hide() {} }) } };
    window.FullCalendar = { Calendar: FakeCalendar, dayGrid: () => ({}), timeGrid: () => ({}), list: () => ({}), interaction: () => ({}) };
    window.fetch = async (url) => ({ ok: true, status: 200, json: async () => (url.toString().includes('/holidays') ? [] : { ...weeklyMeeting, recurrenceRule: null, recurrenceUntilUtc: null }) });
    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 25));

    await FakeCalendar.lastInstance.opts.eventClick({
        event: {
            id: 'series-1', title: weeklyMeeting.title,
            start: new Date('2026-10-05T10:00:00Z'), end: new Date('2026-10-05T11:00:00Z'),
            allDay: false, extendedProps: { category: 'Meeting' }
        }
    });

    assert.ok(window.document.getElementById('btnEditEvent').classList.contains('d-none'));
    assert.ok(window.document.getElementById('eventDetailsRepeat').classList.contains('d-none'), 'a one-off event does not say it repeats');
    assert.equal(window.document.getElementById('eventDetailsTime').textContent, '05 Oct 2026, 10:00–11:00 IST');
});

test('times are IST whatever the browser zone: feed in, range out, moves saved as UTC', async () => {
    const requests = [];
    const { window } = loadEditorCalendar(weeklyMeeting, requests);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;

    assert.equal(calendar.opts.timeZone, 'UTC');
    const now = calendar.opts.now();
    assert.ok(Math.abs(now.getTime() - (Date.now() + 330 * 60000)) < 5000, '"now" is IST wall clock');

    // The month grid starts at IST midnight on 28 Sep; the server is asked from that instant.
    const primary = calendar.opts.eventSources.find(source => source.id === 'primary');
    window.fetch = async (url) => {
        requests.push({ url: url.toString() });
        return { ok: true, status: 200, json: async () => [{ id: 'a', title: 'Demo', start: '2026-10-05T04:30:00Z', end: '2026-10-05T05:30:00Z' }] };
    };
    const events = await new Promise((resolve, reject) => primary.events(
        { startStr: '2026-09-28T00:00:00Z', endStr: '2026-11-09T00:00:00Z' }, resolve, reject));
    const feedUrl = new URL(requests[requests.length - 1].url, 'https://example.test');
    assert.equal(feedUrl.searchParams.get('start'), '2026-09-27T18:30:00.000Z');
    assert.equal(feedUrl.searchParams.get('end'), '2026-11-08T18:30:00.000Z');
    assert.equal(events[0].start.toISOString(), '2026-10-05T10:00:00.000Z', '04:30 UTC shows as 10:00 IST');

    // Dragging the 10:00 IST meeting to 14:00 IST saves 08:30 UTC.
    let body = null;
    window.fetch = async (url, init) => { body = JSON.parse(init.body); return { ok: true, status: 200, json: async () => ({}) }; };
    await calendar.opts.eventDrop({
        event: { id: 'a', title: 'Demo', allDay: false, start: new Date('2026-10-05T14:00:00Z'), end: new Date('2026-10-05T15:00:00Z'), extendedProps: { category: 'Meeting' } },
        oldEvent: { title: 'Demo', allDay: false, start: new Date('2026-10-05T10:00:00Z'), end: new Date('2026-10-05T11:00:00Z'), extendedProps: { category: 'Meeting' } },
        revert() {}
    });
    assert.equal(body.startUtc, '2026-10-05T08:30:00.000Z');
    assert.equal(body.endUtc, '2026-10-05T09:30:00.000Z');
});

test('phone: opens on List, Week is a list by day, and Month lists the tapped day', async () => {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div class="calendar-page-shell">
          <div class="calendar-view-switch">
            <button type="button" data-view="dayGridMonth">Month</button>
            <button type="button" data-view="timeGridWeek">Week</button>
          </div>
          <div id="calendar" data-show-celebrations="false">
            <div class="fc-daygrid-day" data-date="2024-12-10"><div class="fc-daygrid-day-frame"><a class="fc-daygrid-day-number">10</a></div></div>
            <div class="fc-daygrid-day" data-date="2024-12-11"><div class="fc-daygrid-day-frame"><a class="fc-daygrid-day-number">11</a></div></div>
          </div>
        </div>
    </body></html>`, { url: 'https://example.test/Calendar', runScripts: 'dangerously' });

    const { window } = dom;
    window.alert = () => {};
    window.matchMedia = () => ({ matches: true, addEventListener() {}, removeEventListener() {} });
    window.fetch = async () => ({ ok: true, status: 200, json: async () => [] });
    window.FullCalendar = {
        Calendar: FakeCalendar,
        dayGrid: () => ({}),
        timeGrid: () => ({}),
        list: () => ({}),
        interaction: () => ({})
    };

    const scriptEl = window.document.createElement('script');
    scriptEl.textContent = scriptContent;
    window.document.body.appendChild(scriptEl);
    await new Promise(resolve => setTimeout(resolve, 25));

    const calendar = FakeCalendar.lastInstance;
    const document = window.document;
    assert.equal(calendar.view.type, 'listMonth', 'a phone opens on List');

    document.querySelector('[data-view="timeGridWeek"]').click();
    assert.equal(calendar.view.type, 'listWeek', 'seven columns cannot hold a title on a phone');
    assert.equal(document.querySelector('[data-view="timeGridWeek"]').getAttribute('aria-pressed'), 'true',
        'the week list is still Week to the reader');
    assert.equal(calendar.opts.views.listWeek.listDaySideFormat, false);

    // Times are IST wall clock carried in UTC fields, as FullCalendar hands them over here.
    const wall = (text) => new Date(`${text}Z`);
    calendar._events = [
        { title: 'Inspection', start: wall('2024-12-10T09:00:00'), end: wall('2024-12-10T11:00:00'), allDay: false,
          extendedProps: { category: 'Insp', location: 'Workshop' } },
        { title: 'Visit', start: wall('2024-12-10T00:00:00'), end: wall('2024-12-12T00:00:00'), allDay: true,
          extendedProps: { category: 'Visit' } },
        { title: 'Founders Day', start: wall('2024-12-10T00:00:00'), allDay: true, extendedProps: { isHoliday: true } }
    ];
    calendar.view.currentStart = new Date('2024-12-01T00:00:00Z');
    calendar.view.currentEnd = new Date('2025-01-01T00:00:00Z');
    document.querySelector('[data-view="dayGridMonth"]').click();
    calendar.opts.dateClick({ date: wall('2024-12-10T00:00:00') });

    const agenda = document.querySelector('.calendar-day-agenda');
    assert.equal(agenda.hidden, false);
    assert.match(agenda.querySelector('.calendar-day-agenda__heading').textContent, /Tuesday,? 10 December · 2 events/);
    const rows = [...agenda.querySelectorAll('.calendar-day-agenda__row')];
    assert.deepEqual(rows.map(row => row.querySelector('.calendar-day-agenda__title').textContent), ['Visit', 'Inspection'],
        'all-day first, holiday rows are not events');
    assert.equal(rows[0].querySelector('.calendar-day-agenda__time').textContent, 'All day');
    rows.forEach(row => assert.equal(row.hasAttribute('data-pm-event-key'), !!row.getAttribute('data-pm-event-id'),
        'a row carries the event marks focus looks for, when the event has an id'));
    assert.equal(rows[1].querySelector('.calendar-day-agenda__time').textContent, '09:00 - 11:00');
    assert.equal(rows[1].querySelector('.calendar-day-agenda__place').textContent, 'Workshop');
    assert.ok(rows[1].querySelector('.legend-dot.pm-cat-insp'));

    const tenth = document.querySelector('[data-date="2024-12-10"]');
    const eleventh = document.querySelector('[data-date="2024-12-11"]');
    assert.ok(tenth.classList.contains('pm-day-selected'));
    assert.equal(tenth.querySelectorAll('.pm-day-dots .legend-dot').length, 2);
    assert.equal(eleventh.querySelectorAll('.pm-day-dots .legend-dot').length, 1, 'the two-day visit reaches the 11th');

    // By keyboard: the day number is a button; Enter or Space chooses the day.
    const eleventhNumber = eleventh.querySelector('.fc-daygrid-day-number');
    assert.equal(eleventhNumber.getAttribute('tabindex'), '0');
    assert.equal(eleventhNumber.getAttribute('role'), 'button');
    assert.equal(eleventhNumber.getAttribute('aria-pressed'), 'false');
    eleventhNumber.dispatchEvent(new window.KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
    assert.match(agenda.querySelector('.calendar-day-agenda__heading').textContent, /Wednesday,? 11 December · 1 event/);
    assert.equal(eleventhNumber.getAttribute('aria-pressed'), 'true');
    assert.equal(tenth.querySelector('.fc-daygrid-day-number').getAttribute('aria-pressed'), 'false');

    // An event that began months ago still marks this month's days (it is cut to the grid,
    // not to a number of days from its start).
    calendar._events = [
        { title: 'Long course', start: wall('2024-09-01T00:00:00'), end: wall('2025-02-01T00:00:00'), allDay: true,
          extendedProps: { category: 'Other' } }
    ];
    calendar.opts.dateClick({ date: wall('2024-12-11T00:00:00') });
    assert.equal(eleventh.querySelectorAll('.pm-day-dots .legend-dot').length, 1);
    assert.deepEqual(
        [...agenda.querySelectorAll('.calendar-day-agenda__title')].map(node => node.textContent), ['Long course']);

    // A grey day of the next month that the grid shows can be chosen too.
    calendar.view.activeStart = new Date('2024-11-25T00:00:00Z');
    calendar.view.activeEnd = new Date('2025-01-06T00:00:00Z');
    calendar.opts.dateClick({ date: wall('2025-01-02T00:00:00') });
    assert.match(agenda.querySelector('.calendar-day-agenda__heading').textContent, /Thursday,? 2 January · 1 event/);
    calendar.opts.dateClick({ date: wall('2025-03-02T00:00:00') });
    assert.equal(agenda.querySelector('.calendar-day-agenda__heading'), null, 'a day the grid does not show is not kept');
    delete calendar.view.activeStart;
    delete calendar.view.activeEnd;

    // Leaving Month clears the dots and hides the day list. Week opens on the chosen day.
    calendar.opts.dateClick({ date: wall('2024-12-10T00:00:00') });
    document.querySelector('[data-view="timeGridWeek"]').click();
    assert.equal(new Date(calendar.lastChangeViewDate).toISOString().slice(0, 10), '2024-12-10',
        'the day chosen in the phone month is carried to Week');
    await new Promise(resolve => setTimeout(resolve, 5));
    assert.equal(agenda.hidden, true);
    assert.equal(document.querySelectorAll('.pm-day-dots').length, 0);
    assert.equal(eleventhNumber.hasAttribute('tabindex'), false, 'outside the phone month a day number is plain again');
});

test('Week and Day tell of events outside 08:00 to 18:00 and open those hours', async () => {
    const window = loadCalendar('', []);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const document = window.document;
    const earlier = document.querySelector('.calendar-hours-bar--earlier');
    const later = document.querySelector('.calendar-hours-bar--later');
    const settle = () => new Promise(resolve => setTimeout(resolve, 5));

    const wall = (text) => new Date(`${text}Z`);
    calendar._events = [
        { title: 'Parade', start: wall('2024-12-10T06:30:00'), end: wall('2024-12-10T07:30:00'), allDay: false, extendedProps: {} },
        { title: 'Review', start: wall('2024-12-10T09:00:00'), end: wall('2024-12-10T10:00:00'), allDay: false, extendedProps: {} },
        { title: 'Function', start: wall('2024-12-11T19:00:00'), end: wall('2024-12-11T20:30:00'), allDay: false, extendedProps: {} },
        { title: 'Visit', start: wall('2024-12-10T00:00:00'), end: wall('2024-12-11T00:00:00'), allDay: true, extendedProps: {} },
        { title: 'Next month', start: wall('2025-01-10T05:00:00'), end: wall('2025-01-10T06:00:00'), allDay: false, extendedProps: {} }
    ];

    // Month has no hours, so no line.
    calendar._emit('eventsSet', calendar._events);
    await settle();
    assert.equal(earlier.hidden, true);
    assert.equal(later.hidden, true);

    calendar.changeView('timeGridWeek');
    await settle();
    assert.equal(earlier.hidden, false);
    assert.equal(earlier.textContent, '1 event before 08:00 · Show earlier hours');
    assert.equal(later.textContent, '1 event after 18:00 · Show later hours');
    assert.equal(calendar.opts.slotMinTime, '08:00:00');
    assert.equal(calendar.opts.slotMaxTime, '18:00:00');

    earlier.click();
    assert.equal(calendar.opts.slotMinTime, '06:00:00', 'opens to the hour the earliest event starts in');
    assert.equal(calendar.opts.slotMaxTime, '18:00:00');
    assert.equal(earlier.getAttribute('aria-expanded'), 'true');
    assert.equal(earlier.textContent, 'Hide the hours before 08:00');

    later.click();
    assert.equal(calendar.opts.slotMaxTime, '21:00:00', 'and to the hour the latest one ends in');

    earlier.click();
    later.click();
    assert.equal(calendar.opts.slotMinTime, '08:00:00');
    assert.equal(calendar.opts.slotMaxTime, '18:00:00');

    // An evening that ends at midnight is after 18:00 and opens the grid to 24:00.
    calendar._events = [
        { title: 'Dinner night', start: wall('2024-12-10T20:00:00'), end: wall('2024-12-11T00:00:00'), allDay: false, extendedProps: {} }
    ];
    calendar._emit('eventsSet', calendar._events);
    await settle();
    assert.equal(earlier.hidden, true);
    assert.equal(later.textContent, '1 event after 18:00 · Show later hours');
    later.click();
    assert.equal(calendar.opts.slotMaxTime, '24:00:00');
    later.click();

    // An overnight event is judged by the part on the shown day: on the day it ends, only
    // the early hours; on the day it starts, only the late ones.
    calendar._events = [
        { title: 'Night duty', start: wall('2024-12-10T22:00:00'), end: wall('2024-12-11T02:00:00'), allDay: false, extendedProps: {} }
    ];
    calendar.view.activeStart = new Date('2024-12-11T00:00:00Z');
    calendar.view.activeEnd = new Date('2024-12-12T00:00:00Z');
    calendar.changeView('timeGridDay');
    await settle();
    assert.equal(earlier.hidden, false);
    assert.equal(later.hidden, true);
    calendar.view.activeStart = new Date('2024-12-10T00:00:00Z');
    calendar.view.activeEnd = new Date('2024-12-11T00:00:00Z');
    calendar._emit('eventsSet', calendar._events);
    await settle();
    assert.equal(earlier.hidden, true);
    assert.equal(later.hidden, false);

    // Both lines sit together above the grid, so the evening one is seen without scrolling.
    assert.equal(earlier.parentElement.className, 'calendar-hours-row');
    assert.equal(later.parentElement, earlier.parentElement);
    assert.equal(earlier.parentElement.nextElementSibling.id, 'calendar');

    // Back in Month the lines go.
    calendar.changeView('dayGridMonth');
    await settle();
    assert.equal(later.hidden, true);
});

test('the legend counts the period on screen, not everything loaded', async () => {
    const window = loadCalendar('', []);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const document = window.document;
    const legend = document.createElement('div');
    legend.id = 'categoryLegend';
    document.body.appendChild(legend);

    const wall = (text) => new Date(`${text}Z`);
    calendar._events = [
        { title: 'In December', start: wall('2024-12-10T09:00:00'), end: wall('2024-12-10T10:00:00'), extendedProps: { category: 'Visit' } },
        { title: 'Also December', start: wall('2024-12-20T09:00:00'), end: wall('2024-12-20T10:00:00'), extendedProps: { category: 'Visit' } },
        { title: 'Began in November', start: wall('2024-11-28T00:00:00'), end: wall('2024-12-02T00:00:00'), allDay: true, extendedProps: { category: 'Other' } },
        { title: 'Grey day of January', start: wall('2025-01-02T09:00:00'), end: wall('2025-01-02T10:00:00'), extendedProps: { category: 'Conference' } }
    ];
    calendar._emit('eventsSet', calendar._events);
    assert.equal(legend.textContent, 'Visit (2)Other (1)');

    // A single day counts that day only.
    calendar.view.currentStart = new Date('2024-12-10T00:00:00Z');
    calendar.view.currentEnd = new Date('2024-12-11T00:00:00Z');
    calendar._emit('eventsSet', calendar._events);
    assert.equal(legend.textContent, 'Visit (1)');
});

test('keyboard focus returns to the opened event when a panel closes, and to New event when it is gone', async () => {
    const window = loadCalendar('<div id="eventDetailsCanvas"></div><div id="eventFormCanvas"></div><button id="btnNewEvent" type="button"></button>', []);
    await new Promise(resolve => setTimeout(resolve, 25));
    const calendar = FakeCalendar.lastInstance;
    const document = window.document;
    const settle = () => new Promise(resolve => setTimeout(resolve, 5));
    const fire = (el, name) => el.dispatchEvent(new window.Event(name));
    const ensure = (id, tag) => {
        let el = document.getElementById(id);
        if (!el) { el = document.createElement(tag); el.id = id; document.body.appendChild(el); }
        return el;
    };
    const details = document.getElementById('eventDetailsCanvas');
    const editor = document.getElementById('eventFormCanvas');
    assert.ok(details && editor, 'the page has both panels');
    const newEvent = ensure('btnNewEvent', 'button');

    const eventEl = document.createElement('a');
    eventEl.tabIndex = 0;
    document.getElementById('calendar').appendChild(eventEl);
    calendar.opts.eventDidMount({
        el: eventEl,
        event: { id: '42', startStr: '2024-12-10T09:00:00Z', title: 'Review', extendedProps: {}, setExtendedProp() {} },
        view: { type: 'dayGridMonth' }
    });
    assert.equal(eventEl.getAttribute('data-pm-event-key'), '42|2024-12-10T09:00:00Z');

    // Details opened from the event, then closed: focus is back on the event.
    eventEl.focus();
    fire(details, 'show.bs.offcanvas');
    document.body.focus();
    fire(details, 'hidden.bs.offcanvas');
    await settle();
    assert.equal(document.activeElement, eventEl);

    // The event was redrawn (a save): focus goes to the new element for the same event.
    eventEl.focus();
    fire(editor, 'show.bs.offcanvas');
    const redrawn = document.createElement('a');
    redrawn.tabIndex = 0;
    redrawn.setAttribute('data-pm-event-id', '42');
    redrawn.setAttribute('data-pm-event-key', '42|2024-12-10T09:00:00Z');
    eventEl.replaceWith(redrawn);
    fire(editor, 'hidden.bs.offcanvas');
    await settle();
    assert.equal(document.activeElement, redrawn);

    // The event was deleted: focus goes to New event.
    redrawn.focus();
    fire(editor, 'show.bs.offcanvas');
    redrawn.remove();
    fire(editor, 'hidden.bs.offcanvas');
    await settle();
    assert.equal(document.activeElement, newEvent);

    // FullCalendar keeps a hidden copy of an event that sits behind "+2 more". It cannot take
    // focus, so it is passed over.
    const hiddenCopy = document.createElement('a');
    hiddenCopy.tabIndex = 0;
    hiddenCopy.style.visibility = 'hidden';
    hiddenCopy.setAttribute('data-pm-event-key', '7|2024-12-12T09:00:00Z');
    const inPopover = document.createElement('a');
    inPopover.tabIndex = 0;
    inPopover.setAttribute('data-pm-event-key', '7|2024-12-12T09:00:00Z');
    document.getElementById('calendar').append(hiddenCopy, inPopover);
    inPopover.focus();
    fire(details, 'show.bs.offcanvas');
    inPopover.remove();
    newEvent.blur();
    fire(details, 'hidden.bs.offcanvas');
    await settle();
    assert.equal(document.activeElement, newEvent);

    // The phone month's day list sits beside the calendar, not inside it, and is rebuilt after
    // a save: focus goes to the new row for the same event.
    const agenda = document.querySelector('.calendar-day-agenda');
    agenda.hidden = false;
    const hiddenChip = document.createElement('a');
    hiddenChip.setAttribute('data-pm-event-key', '9|2024-12-13T09:00:00Z');
    const hiddenBox = document.createElement('div');
    hiddenBox.style.display = 'none';
    hiddenBox.appendChild(hiddenChip);
    document.getElementById('calendar').appendChild(hiddenBox);
    const row = document.createElement('button');
    row.setAttribute('data-pm-event-key', '9|2024-12-13T09:00:00Z');
    agenda.appendChild(row);
    row.focus();
    fire(editor, 'show.bs.offcanvas');
    const rebuilt = document.createElement('button');
    rebuilt.setAttribute('data-pm-event-key', '9|2024-12-13T09:00:00Z');
    row.replaceWith(rebuilt);
    fire(editor, 'hidden.bs.offcanvas');
    await settle();
    assert.equal(document.activeElement, rebuilt);

    // Opened with the mouse: a click does not focus an event, so there is nowhere to go back
    // to. Focus is left alone (and the page does not jump to whatever was focused before).
    const stale = document.createElement('button');
    document.body.appendChild(stale);
    stale.focus();
    hiddenCopy.dispatchEvent(new window.Event('pointerdown', { bubbles: true }));
    fire(details, 'show.bs.offcanvas');
    stale.blur();
    fire(details, 'hidden.bs.offcanvas');
    await settle();
    assert.equal(document.activeElement, document.body);
});

test('web addresses in Location and Details become links; nothing else is turned into markup', async () => {
    const window = loadCalendar(DETAILS_HTML, []);
    await new Promise(resolve => setTimeout(resolve, 25));
    const document = window.document;
    window.bootstrap = { Offcanvas: { getOrCreateInstance: () => ({ show() {}, hide() {} }) } };

    await FakeCalendar.lastInstance.opts.eventClick({
        event: {
            id: 'c-1', title: 'Briefing',
            start: new Date('2026-10-05T00:00:00Z'), end: new Date('2026-10-06T00:00:00Z'), allDay: true,
            extendedProps: {
                isCelebration: true, category: 'Birthday',
                location: 'Hall 2 or https://meet.example.test/room/42.',
                description: 'Agenda at http://files.example.test/a?b=1&c=2 <img src=x onerror=alert(1)> javascript:alert(1) ftp://old.example.test'
            }
        }
    });

    const place = document.getElementById('eventDetailsLocation');
    const placeLinks = [...place.querySelectorAll('a')];
    assert.equal(placeLinks.length, 1);
    assert.equal(placeLinks[0].getAttribute('href'), 'https://meet.example.test/room/42', 'the full stop that ends the sentence is not in the address');
    assert.equal(placeLinks[0].target, '_blank');
    assert.equal(placeLinks[0].rel, 'noopener noreferrer');
    assert.equal(place.textContent, 'Hall 2 or https://meet.example.test/room/42.', 'the words read exactly as typed');

    const details = document.getElementById('eventDetailsDescription');
    assert.deepEqual([...details.querySelectorAll('a')].map(a => a.getAttribute('href')), ['http://files.example.test/a?b=1&c=2']);
    assert.equal(details.querySelector('img'), null, 'typed markup stays text');
    assert.ok(details.textContent.includes('javascript:alert(1)'), 'only http and https addresses become links');

    // A bracket that belongs to the address stays in it; one that closes the sentence does not.
    const typed = 'Minutes (https://lan.example.test/docs/Planning_(draft)). Server http://[::1] or [https://lan.example.test/x].';
    await FakeCalendar.lastInstance.opts.eventClick({
        event: {
            id: 'c-2', title: 'Briefing',
            start: new Date('2026-10-05T00:00:00Z'), end: new Date('2026-10-06T00:00:00Z'), allDay: true,
            extendedProps: { isCelebration: true, category: 'Birthday', description: typed }
        }
    });
    assert.deepEqual([...details.querySelectorAll('a')].map(a => a.textContent),
        ['https://lan.example.test/docs/Planning_(draft)', 'http://[::1]', 'https://lan.example.test/x']);
    assert.equal(details.textContent, typed, 'the words read exactly as typed');
});
