const { test } = require('node:test');
const assert = require('node:assert/strict');
const { JSDOM } = require('jsdom');
const fs = require('node:fs');
const path = require('node:path');

const script = fs.readFileSync(path.resolve(__dirname, 'remarks-panel.js'), 'utf8');

function open(fetchImpl) {
    const dom = new JSDOM(`<!DOCTYPE html><html><body>
        <div data-panel-project-id="1" data-config="{}">
            <div data-remarks-items></div><div data-remarks-empty></div><div data-remarks-pagination></div>
            <form data-remarks-composer>
                <textarea data-remarks-body></textarea>
                <button type="reset" data-remarks-reset>Clear</button>
                <button type="submit" data-remarks-submit>Post remark</button>
                <p data-remarks-feedback></p>
            </form>
        </div></body></html>`, { url: 'https://example.test/', runScripts: 'dangerously' });
    const { window } = dom;
    window.fetch = fetchImpl;
    const element = window.document.createElement('script');
    element.textContent = script;
    window.document.body.appendChild(element);
    const panel = window.ProjectRemarks.createRemarksPanel(window.document.querySelector('[data-panel-project-id]'), () => {});
    panel.fetchPage = async () => {};
    const field = window.document.querySelector('[data-remarks-body]');
    const type = (text) => { field.value = text; field.dispatchEvent(new window.Event('input', { bubbles: true })); };
    const leave = () => { const event = new window.Event('beforeunload', { cancelable: true }); window.dispatchEvent(event); return event.defaultPrevented; };
    return { window, panel, field, type, leave, button: window.document.querySelector('[data-remarks-submit]') };
}

test('a second press of Post while the first is on its way sends nothing', async () => {
    let answer;
    let sent = 0;
    const page = open(() => { sent += 1; return new Promise((resolve) => { answer = resolve; }); });
    let changed = 0;
    page.window.document.addEventListener('pm:remarks-changed', () => { changed += 1; });
    page.type('Trial moved to Monday');

    const first = page.panel.postRemark();
    await page.panel.postRemark();
    assert.equal(sent, 1);
    assert.equal(page.button.disabled, true);

    answer({ ok: true, status: 201, json: async () => ({}) });
    await first;
    assert.equal(page.field.value, '');
    assert.equal(page.field.readOnly, false);
    assert.equal(changed, 1);
});

test('a refused remark keeps its text and can be posted again', async () => {
    const page = open(async () => ({ ok: false, status: 500, json: async () => ({ detail: 'Not now.' }) }));
    page.type('Trial moved to Monday');
    await page.panel.postRemark();

    assert.equal(page.field.value, 'Trial moved to Monday');
    assert.equal(page.button.disabled, false);
    assert.equal(page.window.document.querySelector('[data-remarks-feedback]').textContent, 'Not now.');
});

test('leaving asks only while a remark is half written', () => {
    const page = open(async () => ({ ok: true, status: 200, json: async () => ({}) }));
    assert.equal(page.leave(), false);
    page.type('Trial moved');
    assert.equal(page.leave(), true);
    page.panel.resetComposer();
    assert.equal(page.leave(), false);
});
