// Several files in one form travel in one request. Past the total the server cannot answer
// with a clear message, so the pages say it before the files are sent.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { JSDOM } = require('jsdom');

const script = (name) => fs.readFileSync(path.resolve(__dirname, name), 'utf8');
const MB = 1024 * 1024;
const file = (name, megabytes) => ({ name, size: megabytes * MB, type: 'application/pdf', lastModified: 1 });

function open(html, source) {
    const { window } = new JSDOM(html, { url: 'http://localhost/', runScripts: 'outside-only' });
    window.eval(source);
    window.document.dispatchEvent(new window.Event('DOMContentLoaded'));
    const choose = (input, files) => {
        Object.defineProperty(input, 'files', { configurable: true, writable: true, value: files });
        input.dispatchEvent(new window.Event('change', { bubbles: true }));
    };
    const submit = (form) => {
        const event = new window.Event('submit', { bubbles: true, cancelable: true });
        form.dispatchEvent(event);
        return !event.defaultPrevented;
    };
    return { window, doc: window.document, choose, submit };
}

test('project documents: a file past the total is left out, by name, and the rest stay', () => {
    const { window, doc, choose } = open(`<form data-document-upload-form data-max-file-size="${100 * MB}" data-max-batch-size="${200 * MB}" data-allowed-extensions=".pdf">
        <div data-document-dropzone tabindex="0"></div><input type="file" multiple data-document-file-input>
        <div data-document-file-error hidden></div>
        <div data-document-selected hidden><strong data-document-selected-count></strong><div data-document-selected-list></div></div>
        <button type="submit" data-document-submit></button></form>`, script('project-document-upload.js'));
    const input = doc.querySelector('[data-document-file-input]');
    const error = doc.querySelector('[data-document-file-error]');
    const count = doc.querySelector('[data-document-selected-count]');

    // jsdom has none; the script writes the kept files back to the input with it.
    window.DataTransfer = class { constructor() { this.files = []; this.items = { add: (item) => this.files.push(item) }; } };
    const sent = () => Array.from(input.files, (chosen) => chosen.name);

    choose(input, [file('a.pdf', 100), file('b.pdf', 100)]);
    assert.equal(error.hidden, true, 'exactly the total is fine');
    assert.equal(count.textContent, '2 files selected · 200 MB');

    choose(input, [file('c.pdf', 1)]);
    assert.equal(error.textContent, 'Not added: c.pdf. One upload can hold 200 MB in all. Submit the files below, then upload the rest.');
    assert.equal(count.textContent, '2 files selected · 200 MB');
    assert.deepEqual(sent(), ['a.pdf', 'b.pdf'], 'the file left out is not sent either');

    doc.querySelector('.project-document-file__remove').click();
    assert.equal(error.hidden, true, 'the message does not outlive the list it describes');
    choose(input, [file('c.pdf', 1)]);
    assert.equal(error.hidden, true);
    assert.equal(count.textContent, '2 files selected · 101 MB');
    assert.deepEqual(sent(), ['b.pdf', 'c.pdf']);

    choose(input, [file('none.pdf', 0)]);
    assert.equal(error.textContent, 'none.pdf is empty.');
    window.close();
});

test('task remarks: too many, too large or too much together is said and not sent', () => {
    const { window, doc, choose, submit } = open(`<form data-at-v2-remark-composer>
        <textarea data-at-v2-remark-body>Done</textarea>
        <input type="file" multiple data-at-v2-file-input data-max-files="10" data-max-file-bytes="${25 * MB}" data-max-total-bytes="${200 * MB}">
        <span data-at-v2-file-summary></span><button type="button" data-at-v2-file-clear hidden>Remove files</button></form>`, script('action-tasks/task-interaction.js'));
    const form = doc.querySelector('form');
    const input = doc.querySelector('input');
    const summary = doc.querySelector('[data-at-v2-file-summary]');
    const files = (count, megabytes) => Array.from({ length: count }, (_, i) => file(`f${i + 1}.pdf`, megabytes));

    const refused = [
        [files(9, 25), 'Together these files exceed 200 MB. Attach fewer and add the rest in another remark.'],
        [files(1, 26), 'f1.pdf is over 25 MB. Choose a smaller file.'],
        [files(11, 1), 'You chose 11 files. One remark can hold 10.']
    ];
    for (const [chosen, message] of refused) {
        choose(input, chosen);
        assert.equal(summary.textContent, message);
        assert.equal(summary.classList.contains('text-danger'), true);
        assert.equal(submit(form), false);
        assert.equal(input.validationMessage, message, 'said at Attach');
        assert.equal(doc.querySelector('textarea').validationMessage, '');
    }

    // A wrong choice can be taken back without losing the remark.
    const clear = doc.querySelector('[data-at-v2-file-clear]');
    assert.equal(clear.hidden, false);
    Object.defineProperty(input, 'files', { configurable: true, value: [] }); // what clearing the value does in a browser
    clear.click();
    assert.equal(summary.textContent, '');
    assert.equal(clear.hidden, true);
    assert.equal(submit(form), true);
    assert.equal(doc.querySelector('textarea').value, 'Done');

    choose(input, files(8, 25));
    assert.equal(summary.textContent, '8 files selected');
    assert.equal(summary.classList.contains('text-danger'), false);
    assert.equal(submit(form), true);
    window.close();
});

test('activities: the total is said under the file field and not sent', () => {
    const { window, doc, choose, submit } = open(`<form><input type="file" multiple data-activity-upload-input
        data-standard-max="${25 * MB}" data-video-max="${200 * MB}" data-batch-max="${200 * MB}" data-max-files="50">
        <span data-activity-upload-error>f.pdf is empty.</span></form>`, script('activity-details.js'));
    const input = doc.querySelector('input');
    const error = doc.querySelector('[data-activity-upload-error]');
    assert.equal(error.hidden, false, 'what the server said stays until other files are chosen');

    choose(input, [file('a.mp4', 150), file('b.mp4', 60)]);
    assert.equal(error.textContent, 'Together these files exceed 200 MB. Add fewer now and the rest afterwards.');
    assert.equal(submit(doc.querySelector('form')), false);

    choose(input, [file('a.mp4', 150)]);
    assert.equal(error.hidden, true);
    assert.equal(submit(doc.querySelector('form')), true);
    window.close();
});

test('the task remark file input can be reached with the keyboard', () => {
    for (const page of ['Details.cshtml', '_TaskDetails.cshtml']) {
        const markup = script(`../../../Pages/ActionTasks/${page}`);
        const input = markup.match(/<input[^>]*data-at-v2-file-input[^>]*>/)[0];
        assert.match(input, /class="visually-hidden"/);
        assert.doesNotMatch(input, /\shidden[\s>]/);
    }
});

test('activity form: refused files are named in red and the good ones stay', () => {
    const { window, doc } = open(`<form><div data-doc-dropzone><div data-doc-drop-target><span data-doc-drop-label></span><span data-doc-drop-filename></span></div>
        <input type="file" multiple data-doc-file data-activity-upload-input data-extensions="pdf" data-max-files="2"
            data-standard-max="${25 * MB}" data-video-max="${200 * MB}" data-batch-max="${200 * MB}">
        <span data-activity-upload-error>What the server said.</span></div></form>`, '');
    window.DataTransfer = class { constructor() { this.files = []; this.items = { add: (item) => this.files.push(item) }; } };
    window.eval(script('../projects/document-requests.js'));
    window.eval(script('activity-details.js'));
    window.document.dispatchEvent(new window.Event('DOMContentLoaded'));
    const input = doc.querySelector('input');
    const error = doc.querySelector('[data-activity-upload-error]');
    const names = () => Array.from(input.files, (chosen) => chosen.name);
    const choose = (files) => {
        Object.defineProperty(input, 'files', { configurable: true, writable: true, value: files });
        input.dispatchEvent(new window.Event('change', { bubbles: true }));
    };
    const drop = (files) => {
        const event = new window.Event('drop', { bubbles: true, cancelable: true });
        event.dataTransfer = { files };
        doc.querySelector('[data-doc-drop-target]').dispatchEvent(event);
    };

    choose([file('good.pdf', 1), file('x.exe', 1), file('none.pdf', 0)]);
    assert.deepEqual(names(), ['good.pdf']);
    assert.equal(error.textContent, 'Not added. x.exe: this kind of file cannot be added. none.pdf is empty.');
    assert.equal(error.hidden, false);
    assert.equal(input.validationMessage, '', 'the good file can be sent');

    drop([file('a.pdf', 1), file('b.pdf', 1), file('c.pdf', 1)]);
    assert.deepEqual(names(), ['a.pdf', 'b.pdf']);
    assert.equal(error.textContent, 'Not added. Only 2 more files can be added; 1 left out.');

    drop([file('large.pdf', 26)]);
    assert.match(error.textContent, /large\.pdf exceeds the 25 MB limit/);
    drop([file('x.exe', 1)]);
    assert.deepEqual(names(), []);
    assert.equal(error.textContent, 'Not added. x.exe: this kind of file cannot be added.', 'no message is left from the files before');

    choose([file('good.pdf', 1)]);
    assert.equal(error.hidden, true);
    window.close();
});

test('activity form: the page has the places the scripts and the server write to', () => {
    // The form and the activity page share one file chooser; the form hands it the server's reasons.
    assert.match(script('../../../Pages/Activities/Edit.cshtml'), /<partial name="_ActivityFilePicker"[^\n]*fileError/);
    const markup = script('../../../Pages/Activities/_ActivityFilePicker.cshtml');
    assert.match(markup, /role="alert" data-activity-upload-error[^>]*>@Model\.Error</);
    assert.match(markup, /data-doc-file\s+data-activity-upload-input/);
});

test('task remarks: what Conference asks for does not hold back a General remark', () => {
    const { window, doc, choose, submit } = open(`<form data-at-v2-remark-composer>
        <input type="hidden" data-at-v2-remark-type value="Conference">
        <button type="button" data-at-v2-remark-option="Comment"></button><button type="button" data-at-v2-remark-option="Conference"></button>
        <textarea data-at-v2-remark-body></textarea>
        <input type="file" multiple data-at-v2-file-input></form>`, script('action-tasks/task-interaction.js'));
    const form = doc.querySelector('form');
    choose(doc.querySelector('[type="file"]'), [file('a.pdf', 1)]);
    assert.equal(submit(form), false);
    doc.querySelector('[data-at-v2-remark-option="Comment"]').click();
    assert.equal(form.checkValidity(), true, 'the browser lets Post through');
    assert.equal(submit(form), true);
    window.close();
});

test('activity forms: a save in flight locks the buttons and names the pressed one; a refused submit stays usable', async () => {
    const page = `<form data-activity-busy-form>
        <button type="submit" value="save" data-busy-label="Saving…"><i></i> Save activity</button>
        <button type="submit" value="save-add-another" data-busy-label="Saving…">Save and add another</button></form>`;
    const tick = (window) => new Promise((resolve) => window.setTimeout(resolve, 5));
    const send = (window, form, submitter, refuse) => {
        const event = new window.Event('submit', { bubbles: true, cancelable: true });
        Object.defineProperty(event, 'submitter', { value: submitter });
        if (refuse) form.addEventListener('submit', (e) => e.preventDefault(), { once: true });
        form.dispatchEvent(event);
    };

    // Refused by validation: nothing locks.
    let { window, doc } = open(page, script('activity-details.js'));
    let [save, another] = doc.querySelectorAll('button');
    send(window, doc.querySelector('form'), save, true);
    await tick(window);
    assert.equal(save.disabled, false);
    assert.match(save.textContent, /Save activity/);
    window.close();

    // On its way: both lock, only the pressed one changes its words, and Back restores them.
    ({ window, doc } = open(page, script('activity-details.js')));
    [save, another] = doc.querySelectorAll('button');
    send(window, doc.querySelector('form'), save, false);
    await tick(window);
    assert.equal(save.disabled, true);
    assert.equal(another.disabled, true);
    assert.equal(save.textContent, 'Saving…');
    assert.equal(another.textContent, 'Save and add another');
    window.dispatchEvent(new window.Event('pageshow'));
    assert.equal(save.disabled, false);
    assert.match(save.innerHTML, /<i><\/i> Save activity/);
    window.close();
});

test('activity page: a photo that cannot be served becomes a quiet "Photo unavailable" tile', () => {
    const { window } = new JSDOM(`<a class="activity-photo-card__image" href="#"><img alt="Photo 1 of 3"></a>
        <a class="activity-photo-card__image" href="#"><img alt="Photo 2 of 3"></a>
        <a class="activity-photo-card__image" href="#"><img alt="Photo 3 of 3"></a>`, { url: 'http://localhost/', runScripts: 'outside-only' });
    const doc = window.document;
    const [first, second, third] = doc.querySelectorAll('.activity-photo-card__image');
    // jsdom loads no pictures: the first two are still loading, the third has already failed.
    for (const frame of [first, second]) Object.defineProperty(frame.querySelector('img'), 'complete', { value: false });
    window.eval(script('activity-details.js'));
    doc.dispatchEvent(new window.Event('DOMContentLoaded'));
    assert.ok(third.classList.contains('is-missing'), 'a photo that failed before the script ran');
    assert.ok(!first.classList.contains('is-missing'));
    first.querySelector('img').dispatchEvent(new window.Event('error'));
    assert.ok(first.classList.contains('is-missing'));
    assert.equal(first.getAttribute('data-missing-label'), 'Photo unavailable');
    assert.ok(!second.classList.contains('is-missing'), 'a photo that loads is left alone');
    const css = fs.readFileSync(path.resolve(__dirname, '../../css/activities/details.css'), 'utf8');
    assert.match(css, /\.activity-photo-card__image\.is-missing::after \{\s*content: attr\(data-missing-label\);/);
    window.close();
});
