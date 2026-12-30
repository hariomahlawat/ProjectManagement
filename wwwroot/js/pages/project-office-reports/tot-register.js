// ToT register: live search. Typing refreshes the register (status buttons, filters in use, count
// and table) in place, from the page's ?handler=Register, and keeps the address current. Without
// this script the search form still submits normally.
(() => {
    'use strict';

    const form = document.querySelector('[data-tot-search]');
    const input = form?.querySelector('[data-tot-live-search]');
    if (!(form instanceof HTMLFormElement) || !(input instanceof HTMLInputElement)) return;

    // On a phone the status buttons are one scrolling row: bring the chosen one into it.
    function showChosenStatus() {
        const chosen = document.querySelector('.tot-status-button[aria-current]');
        const row = chosen?.parentElement;
        if (row && row.scrollWidth > row.clientWidth) row.scrollLeft = chosen.offsetLeft - row.offsetLeft - 16;
    }
    showChosenStatus();

    // The workbook downloads in place, so the dialog has nothing more to say.
    document.querySelector('[data-tot-export-form]')?.addEventListener('submit', (event) => {
        const dialog = event.target.closest('.modal');
        if (dialog) window.setTimeout(() => window.bootstrap?.Modal.getInstance(dialog)?.hide(), 0);
    });

    let timer = 0;
    let sequence = 0;

    function query() {
        const params = new URLSearchParams();
        new FormData(form).forEach((value, key) => {
            if (typeof value === 'string' && value.trim() !== '') params.set(key, value.trim());
        });
        return params;
    }

    // The More filters and Export dialogs sit outside the register; keep their search in step.
    function carrySearch(term) {
        document.querySelectorAll('form[data-tot-carries-search]').forEach((other) => {
            let field = other.querySelector('input[type="hidden"][name="SearchTerm"]');
            if (!term) {
                if (field && other.method.toLowerCase() === 'get') field.remove();
                else if (field) field.value = '';
                return;
            }
            if (!field) {
                field = document.createElement('input');
                field.type = 'hidden';
                field.name = 'SearchTerm';
                other.prepend(field);
            }
            field.value = term;
        });
    }

    async function refresh() {
        const params = query();
        const current = ++sequence;
        const handlerParams = new URLSearchParams(params);
        handlerParams.set('handler', 'Register');
        try {
            const response = await fetch(`${window.location.pathname}?${handlerParams}`, {
                credentials: 'same-origin',
                headers: { Accept: 'text/html', 'X-Requested-With': 'XMLHttpRequest' }
            });
            if (!response.ok) throw new Error(String(response.status));
            const html = await response.text();
            // A newer search has started; this answer is out of date.
            if (current !== sequence) return;
            const template = document.createElement('template');
            template.innerHTML = html.trim();
            const next = template.content.querySelector('[data-tot-register]');
            const existing = document.querySelector('[data-tot-register]');
            if (!next || !existing) throw new Error('No register in the response.');
            existing.replaceWith(next);
            showChosenStatus();
            carrySearch(params.get('SearchTerm') ?? '');
            const exportButton = document.querySelector('[data-tot-export-button]');
            if (exportButton) exportButton.disabled = next.dataset.totCount === '0';
            const search = params.toString();
            window.history.replaceState(window.history.state, '', search ? `${window.location.pathname}?${search}` : window.location.pathname);
        } catch {
            // Fall back to a normal search.
            if (current === sequence) form.submit();
        }
    }

    input.addEventListener('input', () => {
        window.clearTimeout(timer);
        timer = window.setTimeout(refresh, 300);
    });
    form.addEventListener('submit', (event) => {
        event.preventDefault();
        window.clearTimeout(timer);
        refresh();
    });
})();
