// Document Repository: add one or several PDFs, one on screen at a time. The PDF itself is shown on
// the left and its details on the right, with a title and date read from the PDF for the person to
// check; a strip of small covers switches between several. Then each is sent on its own to Upload?handler=Json, which applies every rule of the ordinary upload. The
// single-file form (upload.js) stays for browsers without script and for posts that came back
// with errors.
(() => {
    "use strict";

    const app = document.querySelector("[data-upload-app]");
    const form = document.querySelector("[data-upload-form]");
    if (!app || !window.fetch || !window.FormData || !("content" in document.createElement("template"))) return;
    if (app.dataset.keepForm === "true") return;

    app.hidden = false;
    if (form) form.hidden = true;

    const input = app.querySelector("[data-queue-input]");
    const drop = app.querySelector("[data-queue-drop]");
    const workspace = app.querySelector("[data-queue-workspace]");
    const page = app.closest("[data-upload-page]") || app;
    const pick = app.querySelector("[data-queue-pick]");
    const list = app.querySelector("[data-queue-list]");
    const total = app.querySelector("[data-queue-total]");
    // The changing percentage or countdown stands beside the total, outside what is read out.
    const progressText = app.querySelector("[data-queue-progress]");
    const uploadButton = app.querySelector("[data-queue-upload]");
    const addButton = page.querySelector("[data-queue-add]");
    const doneLink = app.querySelector("[data-queue-done]");
    const details = app.querySelector("[data-queue-details]");
    const preview = app.querySelector("[data-queue-preview]");
    const showButton = app.querySelector("[data-queue-show]");
    const previousButton = app.querySelector("[data-queue-previous]");
    const nextButton = app.querySelector("[data-queue-next]");
    const sharedBox = app.querySelector("[data-queue-shared]");
    const sharedText = app.querySelector("[data-queue-shared-text]");
    const template = document.getElementById("queueItemTemplate");
    const tabTemplate = document.getElementById("queueTabTemplate");
    const previewTemplate = document.getElementById("queuePreviewTemplate");
    // Preview and details side by side; below this width the PDF is behind "Show PDF".
    const wide = window.matchMedia("(min-width: 992px)");
    const token = app.querySelector('input[name="__RequestVerificationToken"]')?.value || "";
    const maxSize = parseInt(app.dataset.maxSize || "0", 10) || Number.POSITIVE_INFINITY;
    const maxFiles = parseInt(app.dataset.maxFiles || "20", 10);
    const items = [];
    let uploading = false;
    // What the bar says while PDFs are checked and sent; empty otherwise.
    let busy = "";
    let viewerModule = null;
    let current = null;

    // SECTION: Choosing files (drop zone, file picker, "Add more")
    ["dragenter", "dragover"].forEach(type => drop.addEventListener(type, event => {
        event.preventDefault();
        drop.classList.add("is-over");
    }));
    ["dragleave", "dragend", "drop"].forEach(type => drop.addEventListener(type, () => drop.classList.remove("is-over")));
    drop.addEventListener("drop", event => {
        event.preventDefault();
        addFiles([...(event.dataTransfer?.files || [])]);
    });
    input.addEventListener("change", () => {
        addFiles([...(input.files || [])]);
        input.value = "";
    });
    addButton.addEventListener("click", () => input.click());

    // Dropping anywhere on the page while the queue is open adds the files too.
    document.addEventListener("dragover", event => { if (!workspace.hidden) event.preventDefault(); });
    document.addEventListener("drop", event => {
        if (workspace.hidden || drop.contains(event.target)) return;
        event.preventDefault();
        addFiles([...(event.dataTransfer?.files || [])]);
    });

    function addFiles(files) {
        if (uploading) return;
        // PDFs already in the library stay listed but no longer count towards the limit.
        const room = maxFiles - items.filter(item => item.state !== "removed" && item.state !== "done").length;
        const accepted = files.slice(0, Math.max(0, room));
        if (files.length > accepted.length) {
            notify(`Up to ${maxFiles} PDFs at a time. Add the rest once these are in the library.`);
        }
        const added = [];
        const first = !current;
        accepted.forEach(file => {
            if (items.some(item => item.state !== "removed" && item.file.name === file.name && item.file.size === file.size)) return;
            added.push(createItem(file));
        });
        layout();
        // The PDF being filled in stays on screen; otherwise the first new one is shown.
        if (added.length && (!current || current.state === "done")) select(added.find(stillEditable) || added[0], first);
        else updateTotal();
    }

    function live() {
        return items.filter(item => item.state !== "removed");
    }

    /** The drop area until something is chosen; then the PDF and its details, with the strip for several. */
    function layout() {
        const count = live().length;
        const open = count > 0;
        workspace.hidden = !open;
        drop.hidden = open;
        addButton.hidden = !open;
        page.classList.toggle("is-adding", open);
        pick.hidden = count < 2;
        previousButton.hidden = nextButton.hidden = count < 2;
        if (count < 2) sharedBox.open = false;
    }

    // SECTION: Showing one PDF at a time
    function select(item, focusDetails = false) {
        const changed = current !== item;
        // Focus never stays on a field that is about to be hidden.
        const active = document.activeElement;
        if (item && details.contains(active) && !item.element.contains(active)) focusDetails = true;
        current = item;
        live().forEach(candidate => {
            candidate.element.hidden = candidate !== item;
            if (candidate === item) candidate.tab.setAttribute("aria-current", "true");
            else candidate.tab.removeAttribute("aria-current");
        });
        updateTotal();
        if (!item) {
            closePreview();
            return;
        }
        if (changed) details.scrollTop = 0;
        // Only the strip scrolls, never the page.
        const box = item.tab.parentElement;
        if (box.offsetLeft < list.scrollLeft) list.scrollLeft = box.offsetLeft;
        else if (box.offsetLeft + box.offsetWidth > list.scrollLeft + list.clientWidth) list.scrollLeft = box.offsetLeft + box.offsetWidth - list.clientWidth;
        showPreview();
        if (focusDetails) item.element.querySelector("[data-item-name]").focus({ preventScroll: true });
    }

    function step(direction) {
        const all = live();
        const next = all[all.indexOf(current) + direction];
        if (!next) return;
        select(next);
        // At either end the button just used is off; the keyboard stays on the other one.
        if (previousButton.disabled && direction < 0) nextButton.focus();
        if (nextButton.disabled && direction > 0) previousButton.focus();
    }
    previousButton.addEventListener("click", () => step(-1));
    nextButton.addEventListener("click", () => step(1));

    // SECTION: The PDF itself, shown from the chosen file before anything is sent
    let shown = null;
    let shownAt = 0;

    function closePreview() {
        shown?.viewer?.destroy();
        shown = null;
        preview.replaceChildren();
    }

    async function showPreview() {
        const visible = wide.matches || app.classList.contains("is-preview-open");
        if (!current || !visible) return closePreview();
        if (shown?.item === current) return;
        closePreview();
        const item = current;
        // The viewer's buttons belong to one PDF, so each PDF starts from a fresh copy.
        const root = previewTemplate.content.firstElementChild.cloneNode(true);
        const mine = { item, viewer: null };
        shown = mine;
        preview.append(root);
        const message = root.querySelector("[data-viewer-status]");
        if (item.notPdf || item.tooLarge) {
            root.classList.add("is-failed");
            message.textContent = item.notPdf ? "Only PDFs can be shown here." : "This PDF is over the size limit, so it is not opened here.";
            return;
        }
        // Stepping quickly through the list reads only the PDF it stops at, not every one passed.
        const hurried = Date.now() - shownAt < 400;
        shownAt = Date.now();
        try {
            if (hurried) {
                await new Promise(done => window.setTimeout(done, 150));
                if (shown !== mine) return;
            }
            viewerModule ??= await import(app.dataset.viewerModule);
            const data = new Uint8Array(await item.file.arrayBuffer());
            if (shown !== mine) return;
            const viewer = await viewerModule.mountViewer(root, { data, libraryBase: app.dataset.pdfjsBase, compact: true });
            // Another PDF was chosen while this one was opening.
            if (shown === mine) mine.viewer = viewer;
            else viewer.destroy();
        } catch (error) {
            if (shown !== mine) return;
            root.classList.add("is-failed");
            message.textContent = error?.name === "PasswordException"
                ? "This PDF is protected by a password, so it cannot be shown here."
                : "This PDF could not be shown here. Check that it is the right file before adding it.";
        }
    }

    showButton.addEventListener("click", () => {
        const open = app.classList.toggle("is-preview-open");
        showButton.setAttribute("aria-expanded", open ? "true" : "false");
        showButton.querySelector("span").textContent = open ? "Hide PDF" : "Show PDF";
        showPreview();
    });
    wide.addEventListener("change", showPreview);

    // SECTION: Each PDF: its details, and its place in the strip
    function createItem(file) {
        const element = template.content.firstElementChild.cloneNode(true);
        const place = tabTemplate.content.firstElementChild.cloneNode(true);
        const tab = place.querySelector("[data-tab]");
        const item = { file, element, tab, state: "checking", touched: new Set(), id: `queue${items.length}` };
        items.push(item);

        element.querySelector("[data-item-name]").textContent = file.name;
        element.querySelector("[data-item-size]").textContent = formatSize(file.size);
        element.querySelectorAll("[data-field]").forEach(field => {
            const name = field.dataset.field;
            field.id = `${item.id}${name}`;
            element.querySelector(`[data-for="${name}"]`)?.setAttribute("for", field.id);
            field.addEventListener("input", () => {
                item.touched.add(name);
                element.querySelector(`[data-suggest="${name}"]`)?.setAttribute("hidden", "");
                if (name === "Subject") element.querySelector("[data-item-scan]").hidden = true;
                setError(item, name, "");
                updateTotal();
            });
            field.addEventListener("change", () => { item.touched.add(name); updateTotal(); });
        });
        element.querySelector("[data-item-remove]").addEventListener("click", () => removeItem(item));
        tab.addEventListener("click", () => select(item));
        applyShared(item);
        element.hidden = true;
        details.append(element);
        list.append(place);

        const isPdf = file.type === "application/pdf" || /\.pdf$/i.test(file.name);
        if (!isPdf) {
            item.notPdf = true;
            fail(item, "This is not a PDF, so it cannot be added.", { short: "Not a PDF" });
            return item;
        }
        if (file.size > maxSize) {
            item.tooLarge = true;
            fail(item, `This PDF is ${formatSize(file.size)}; the limit is ${formatSize(maxSize)}.`, { short: "Too large" });
            return item;
        }

        setField(item, "Subject", titleFromFileName(file.name), false);
        item.state = "ready";
        updateTotal();
        item.prepared = limit(() => prepare(item));
        return item;
    }

    // SECTION: Reading each PDF once (two at a time, so twenty large files never fill the memory)
    const preparing = [];
    let activePreparations = 0;

    function limit(task) {
        return new Promise(resolve => {
            preparing.push(async () => {
                activePreparations++;
                try { await task(); } catch { /* each step reports its own problems */ }
                activePreparations--;
                resolve();
                preparing.shift()?.();
            });
            if (activePreparations < 2) preparing.shift()?.();
        });
    }

    async function prepare(item) {
        if (item.state === "removed") return;
        const bytes = await item.file.arrayBuffer();
        // The hash is taken first: pdf.js takes over the buffer when it reads the file.
        await checkDuplicate(item, bytes);
        await readFacts(item, bytes);
    }

    // A late answer must not touch a PDF that is being sent, was added, or was removed.
    function stillEditable(item) {
        return item.state === "ready" || item.state === "error";
    }

    function removeItem(item) {
        if (item.state === "uploading") return;
        const position = live().indexOf(item);
        item.state = "removed";
        item.element.remove();
        item.tab.parentElement.remove();
        layout();
        const rest = live();
        select(rest[Math.min(position, rest.length - 1)] || null, true);
        if (!rest.length) input.focus();
    }

    function field(item, name) {
        return item.element.querySelector(`[data-field="${name}"]`);
    }

    function setField(item, name, value, suggested) {
        const element = field(item, name);
        if (!element || item.touched.has(name) || !value) return;
        if (element.type === "checkbox") element.checked = Boolean(value);
        else element.value = value;
        updateTotal();
        item.element.querySelector(`[data-suggest="${name}"]`)?.toggleAttribute("hidden", !suggested);
    }

    // SECTION: Details shared by every PDF
    app.querySelectorAll("[data-shared]").forEach(shared => {
        shared.addEventListener(shared.type === "checkbox" ? "change" : "input", () => {
            items.filter(item => item.state === "ready" || item.state === "checking" || item.state === "error").forEach(applyShared);
            describeShared();
            updateTotal();
        });
    });

    /** What is set for every PDF, on the closed box. */
    function describeShared() {
        const parts = [...app.querySelectorAll("[data-shared]")].map(shared => {
            if (shared.type === "checkbox") return shared.checked ? "AOTS" : "";
            if (!shared.value.trim()) return "";
            if (shared.tagName === "SELECT") return shared.selectedOptions[0].textContent.trim();
            return shared.dataset.shared === "ReceivedFrom" ? `from ${shared.value.trim()}` : shared.value.trim();
        }).filter(Boolean);
        sharedText.textContent = parts.join(" · ") || "Set type, office, sender or tags once";
    }

    document.addEventListener("pointerdown", event => {
        if (sharedBox.open && !sharedBox.contains(event.target)) sharedBox.open = false;
    });
    sharedBox.addEventListener("keydown", event => {
        if (event.key !== "Escape" || !sharedBox.open) return;
        sharedBox.open = false;
        sharedBox.querySelector("summary").focus();
    });
    sharedBox.addEventListener("focusout", event => {
        if (event.relatedTarget && !sharedBox.contains(event.relatedTarget)) sharedBox.open = false;
    });

    function applyShared(item) {
        app.querySelectorAll("[data-shared]").forEach(shared => {
            const name = shared.dataset.shared;
            const target = field(item, name);
            if (!target || item.touched.has(name)) return;
            if (target.type === "checkbox") target.checked = shared.checked;
            else target.value = shared.value;
        });
    }

    // SECTION: Cover, title and date read from the PDF in the browser
    async function readFacts(item, bytes) {
        if (item.state === "removed") return;
        try {
            viewerModule ??= await import(app.dataset.viewerModule);
            const facts = await viewerModule.readPdfFacts(app.dataset.pdfjsBase, new Uint8Array(bytes), { coverWidth: 96 });
            if (item.state === "removed") return;
            item.tab.querySelector("[data-tab-cover]").replaceChildren(facts.cover);
            item.element.querySelector("[data-item-size]").textContent =
                `${formatSize(item.file.size)} · ${facts.pages} ${facts.pages === 1 ? "page" : "pages"}`;
            if (!stillEditable(item)) return;
            if (facts.scanned && !item.touched.has("Subject")) {
                item.element.querySelector("[data-item-scan]").hidden = false;
            }
            if (facts.title && facts.title.length >= 6) setField(item, "Subject", tidyTitle(facts.title), true);
            if (facts.date) setField(item, "DocumentDate", facts.date, true);
        } catch (error) {
            if (error?.name === "PasswordException" && stillEditable(item)) status(item, "This PDF is protected by a password. It can be added, but its text cannot be read or searched.", "info");
            // Otherwise the file name stays as the title; the server decides whether the file is a valid PDF.
        }
    }

    // SECTION: Duplicate check before sending (the server checks again)
    async function checkDuplicate(item, bytes) {
        if (!window.crypto?.subtle || !app.dataset.checkUrl) return;
        try {
            const digest = await window.crypto.subtle.digest("SHA-256", bytes);
            const hex = [...new Uint8Array(digest)].map(byte => byte.toString(16).padStart(2, "0")).join("");
            if (!stillEditable(item)) return;
            const duplicateInQueue = items.find(other => other !== item && other.state !== "removed" && other.hash === hex);
            item.hash = hex;
            if (duplicateInQueue) return fail(item, `This is the same PDF as “${duplicateInQueue.file.name}”, which is also chosen.`, { short: "Chosen twice" });
            const url = new URL(app.dataset.checkUrl, window.location.origin);
            url.searchParams.set("sha256", hex);
            const response = await fetch(url, { credentials: "same-origin" });
            if (!response.ok) return;
            const result = await response.json();
            if (!stillEditable(item)) return;
            if (result.duplicate) {
                const parts = [document.createTextNode(result.external
                    ? "Already in the library: it was added from another module"
                    : "Already in the library")];
                if (result.subject) {
                    const title = document.createElement("strong");
                    title.textContent = result.subject;
                    parts.push(document.createTextNode(" as "), title);
                }
                parts.push(document.createTextNode(". It will not be added again. "));
                if (result.url) {
                    const open = document.createElement("a");
                    open.href = result.url;
                    open.textContent = "Open it";
                    parts.push(open);
                }
                fail(item, parts, { short: "Already in the library" });
            } else if (result.restoresTrashed) {
                status(item, "This PDF was deleted from the library before; adding it restores that document with the details here.", "info");
            }
        } catch {
            // The server checks again when the PDF is sent.
        }
    }

    // SECTION: Sending, one PDF after another
    uploadButton.addEventListener("click", async () => {
        if (uploading) return;
        let pending = items.filter(item => item.state === "ready" || item.state === "error");
        if (!pending.length) return;
        if (!validate(pending)) return;
        uploading = true;
        uploadButton.disabled = true;
        addButton.disabled = true;
        // Duplicates found by checks still running are left out rather than sent.
        if (pending.some(item => item.prepared)) {
            busy = "Checking the PDFs…";
            updateTotal();
            await Promise.all(pending.map(item => item.prepared));
            pending = pending.filter(stillEditable);
        }
        app.querySelectorAll("[data-shared]").forEach(shared => { shared.disabled = true; });
        for (const [index, item] of pending.entries()) {
            if (item.state === "removed") continue;
            item.sending = pending.length > 1 ? `Sending ${index + 1} of ${pending.length}` : "Sending";
            await send(item);
        }
        uploading = false;
        busy = "";
        progressText.textContent = "";
        const failed = pending.find(item => item.state === "error");
        if (failed) select(failed, document.activeElement === document.body);
        addButton.disabled = false;
        app.querySelectorAll("[data-shared]").forEach(shared => { shared.disabled = false; });
        updateTotal();
    });

    function validate(pending) {
        let firstInvalid = null;
        let firstItem = null;
        pending.forEach(item => {
            ["Subject", "DocumentCategoryId", "OfficeCategoryId"].forEach(name => {
                const element = field(item, name);
                if (element && !element.value.trim()) {
                    setError(item, name, name === "Subject" ? "Give this PDF a title." : name === "DocumentCategoryId" ? "Choose a type." : "Choose an office.");
                    firstInvalid ??= element;
                    firstItem ??= item;
                }
            });
        });
        if (firstInvalid) {
            select(firstItem);
            firstInvalid.focus();
            notify("Some details are still needed. They are marked in red.");
        }
        return !firstInvalid;
    }

    function send(item, attempt = 0) {
        return new Promise(resolve => {
            item.state = "uploading";
            item.waiting = false;
            busy = item.sending;
            progressText.textContent = "";
            item.element.classList.remove("is-error");
            updateTotal();
            setDisabled(item, true);
            const progress = status(item, "Sending… 0%", "progress");

            const data = new FormData();
            data.append("Input.File", item.file, item.file.name);
            item.element.querySelectorAll("[data-field]").forEach(element => {
                const name = element.dataset.field;
                if (element.type === "checkbox") data.append(`Input.${name}`, element.checked ? "true" : "false");
                else data.append(`Input.${name}`, element.value.trim());
            });
            data.append("__RequestVerificationToken", token);

            const request = new XMLHttpRequest();
            request.open("POST", app.dataset.jsonUrl);
            request.setRequestHeader("X-CSRF-TOKEN", token);
            request.upload.addEventListener("progress", event => {
                if (!event.lengthComputable) return;
                const percent = `${Math.round(100 * event.loaded / event.total)}%`;
                if (progress) progress.textContent = `Sending… ${percent}`;
                progressText.textContent = percent;
            });
            request.addEventListener("load", () => {
                // A session that ran out is sent to the sign-in page.
                if (/\/Identity\/Account\/Login/i.test(request.responseURL || "")) {
                    return finish(fail(item, "Your session has ended. Sign in again in another tab, then add this PDF again.", { retry: true }));
                }
                // A throttled upload is redirected back to the upload page: wait and send again.
                if (/[?&]throttled=true/i.test(request.responseURL || "")) {
                    if (attempt >= 3) return finish(fail(item, "Too many uploads in a short time. Try this one again in a minute.", { retry: true }));
                    return waitThenRetry(item, attempt).then(resolve);
                }
                let result = null;
                try { result = JSON.parse(request.responseText); } catch { result = null; }
                if (request.status >= 200 && request.status < 300 && result?.ok) {
                    item.state = "done";
                    item.element.classList.add("is-done");
                    item.element.querySelector("[data-item-scan]").hidden = true;
                    const link = document.createElement("a");
                    link.href = result.url;
                    link.textContent = "Open it";
                    status(item, [document.createTextNode(result.restored ? "Restored to the library. " : "Added to the library. "), link], "done");
                    return finish();
                }
                if (result?.errors) {
                    const messages = [];
                    Object.entries(result.errors).forEach(([key, list]) => {
                        const text = (list || []).join(" ");
                        if (field(item, key) && key !== "File") setError(item, key, text);
                        else messages.push(text);
                    });
                    return finish(fail(item, messages.join(" ") || "Some details need fixing.", { retry: true }));
                }
                finish(fail(item, "The server did not accept this PDF. Try again.", { retry: true }));
            });
            request.addEventListener("error", () => finish(fail(item, "The connection failed while sending. Try again.", { retry: true })));
            request.send(data);

            function finish() {
                setDisabled(item, item.state === "done");
                updateTotal();
                resolve();
            }
        });
    }

    async function waitThenRetry(item, attempt) {
        item.waiting = true;
        busy = "Too many uploads in a minute. Sending again in";
        updateTotal();
        for (let seconds = 60; seconds > 0; seconds--) {
            status(item, `Waiting ${seconds}s: too many uploads in a minute.`, "progress");
            progressText.textContent = `${seconds}s`;
            await new Promise(done => window.setTimeout(done, 1000));
        }
        return send(item, attempt + 1);
    }

    // SECTION: Item state and messages
    // "blocked" cannot be added (not a PDF, too large, a duplicate); "error" can be sent again.
    // "short" says why in the strip.
    function fail(item, message, { retry = false, short = "Cannot be added" } = {}) {
        item.state = retry ? "error" : "blocked";
        item.short = short;
        item.element.classList.add("is-error");
        item.element.classList.toggle("is-blocked", !retry);
        status(item, message, "error");
        updateTotal();
    }

    function status(item, content, tone) {
        const line = item.element.querySelector("[data-item-status]");
        // The percentage changes many times a second; only the outcome is read out.
        line.setAttribute("aria-live", tone === "progress" ? "off" : "polite");
        line.className = `library-queue__status${tone === "done" ? " is-done" : tone === "error" ? " is-error" : ""}`;
        const icon = document.createElement("i");
        icon.setAttribute("aria-hidden", "true");
        icon.className = `bi ${tone === "done" ? "bi-check-circle-fill" : tone === "error" ? "bi-exclamation-circle" : tone === "progress" ? "bi-arrow-up-circle" : "bi-info-circle"}`;
        const text = document.createElement("span");
        text.append(...(Array.isArray(content) ? content : [document.createTextNode(content)]));
        line.replaceChildren(icon, text);
        line.hidden = false;
        return text;
    }

    function setError(item, name, message) {
        const error = item.element.querySelector(`[data-error="${name}"]`);
        if (error) error.textContent = message;
        field(item, name)?.classList.toggle("is-invalid", Boolean(message));
    }

    function setDisabled(item, disabled) {
        item.element.querySelectorAll("[data-field]").forEach(element => { element.disabled = disabled; });
        item.element.querySelector("[data-item-remove]").disabled = disabled;
    }

    function missesDetails(item) {
        return ["Subject", "DocumentCategoryId", "OfficeCategoryId"].some(name => !field(item, name)?.value.trim());
    }

    // SECTION: The strip and the bar
    function describeTab(item) {
        const [tone, icon, text] =
            item.state === "done" ? ["ready", "bi-check-circle-fill", "Added"]
            : item.state === "blocked" ? ["error", "bi-exclamation-circle", item.short]
            : item.state === "error" ? ["error", "bi-exclamation-circle", "Not added: see why"]
            : item.waiting ? ["", "bi-hourglass-split", "Waiting to send"]
            : item.state === "uploading" ? ["", "bi-arrow-up-circle", "Sending…"]
            : missesDetails(item) ? ["needs", "bi-pencil", "Needs details"]
            : ["ready", "bi-check-circle-fill", "Ready"];
        const title = field(item, "Subject")?.value.trim() || item.file.name;
        item.tab.querySelector("[data-tab-title]").textContent = title;
        item.tab.title = title;
        const state = item.tab.querySelector("[data-tab-state]");
        const key = `${icon}${text}`;
        if (state.dataset.key === key) return;
        state.dataset.key = key;
        state.className = `library-queue__state${tone ? ` is-${tone}` : ""}`;
        const mark = document.createElement("i");
        mark.className = `bi ${icon}`;
        mark.setAttribute("aria-hidden", "true");
        state.replaceChildren(mark, document.createTextNode(` ${text}`));
    }

    function updateTotal() {
        const all = live();
        all.forEach(describeTab);
        const waiting = all.filter(item => item.state === "ready" || item.state === "error");
        const complete = waiting.filter(item => !missesDetails(item)).length;
        const done = all.filter(item => item.state === "done").length;
        const blocked = all.filter(item => item.state === "blocked").length;
        const position = all.indexOf(current);
        const parts = [];
        if (all.length > 1 && position >= 0) parts.push(`PDF ${position + 1} of ${all.length}`);
        if (waiting.length === 1 && all.length === 1) parts.push(complete ? "Ready to add" : "Fill in the title, type and office");
        else if (waiting.length) parts.push(`${complete} of ${waiting.length} ready`);
        if (done) parts.push(`${done} added`);
        if (blocked) parts.push(`${blocked} cannot be added`);
        const text = busy || parts.join(" · ") || "No PDFs chosen";
        if (total.textContent !== text) total.textContent = text;
        previousButton.disabled = position <= 0;
        nextButton.disabled = position < 0 || position >= all.length - 1;
        uploadButton.disabled = uploading || waiting.length === 0;
        uploadButton.querySelector("[data-queue-upload-label]").textContent = waiting.length > 1 ? `Add ${waiting.length} PDFs` : "Add";
        doneLink.hidden = done === 0 || uploading;
    }

    function notify(message) {
        if (window.PrismToast) window.PrismToast.show({ tone: "info", text: message });
        else total.textContent = message;
    }

    // SECTION: Titles
    // "TEC_minutes-radar_v2.pdf" → "TEC minutes - radar v2"
    function titleFromFileName(name) {
        const title = name.replace(/\.pdf$/i, "").replace(/[_]+/g, " ").replace(/\s*-\s*/g, " - ").replace(/\s+/g, " ").trim();
        return title ? title.charAt(0).toUpperCase() + title.slice(1) : "";
    }

    // A title read in capitals ("MINUTES OF THE TEC MEETING") reads better in sentence case.
    function tidyTitle(text) {
        const title = text.replace(/\s+/g, " ").trim();
        const letters = title.replace(/[^A-Za-z]/g, "");
        if (letters.length > 8 && letters === letters.toUpperCase()) {
            return title.charAt(0) + title.slice(1).toLowerCase().replace(/\b(tec|ifa|drdo|sow|hq|cpds|it|ai)\b/g, word => word.toUpperCase());
        }
        return title;
    }

    function formatSize(bytes) {
        if (!Number.isFinite(bytes)) return "";
        if (bytes < 1024) return `${bytes} bytes`;
        if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
        const mb = bytes / (1024 * 1024);
        return `${mb < 10 ? mb.toFixed(1) : Math.round(mb)} MB`;
    }

    describeShared();
    updateTotal();
})();
