(() => {
    'use strict';

    const roots = () => Array.from(document.querySelectorAll('[data-at-v2-task-root]'));

    function closeActionPanels(root) {
        root.querySelectorAll('[data-at-v22-panel], [data-at-v2-panel]').forEach((panel) => {
            panel.hidden = true;
        });
    }

    function findActionPanel(root, name) {
        return root.querySelector(`[data-at-v22-panel="${name}"]`)
            || root.querySelector(`[data-at-v2-panel="${name}"]`);
    }

    function openActionPanel(root, name) {
        const panel = findActionPanel(root, name);
        if (!panel) return;

        closeActionPanels(root);
        panel.hidden = false;
        const target = panel.querySelector('textarea, select, input:not([type="hidden"]), button');
        window.setTimeout(() => target?.focus({ preventScroll: true }), 60);
    }

    function initActionPanels() {
        document.addEventListener('click', (event) => {
            const opener = event.target.closest('[data-at-v22-open], [data-at-v2-open]');
            if (opener) {
                const root = opener.closest('[data-at-v2-task-root]');
                if (!root) return;
                event.preventDefault();
                const name = opener.getAttribute('data-at-v22-open') || opener.getAttribute('data-at-v2-open');
                // An action chosen from the More menu closes the menu behind it.
                opener.closest('[data-at-task-action-more]')?.removeAttribute('open');
                openActionPanel(root, name);
                return;
            }

            // A click anywhere else closes an open More menu.
            document.querySelectorAll('[data-at-task-action-more][open]').forEach((menu) => {
                if (!menu.contains(event.target)) menu.removeAttribute('open');
            });

            const cancel = event.target.closest('[data-at-v22-cancel], [data-at-v2-cancel]');
            if (!cancel) return;
            const root = cancel.closest('[data-at-v2-task-root]');
            if (!root) return;
            event.preventDefault();
            closeActionPanels(root);
        });

        document.addEventListener('keydown', (event) => {
            if (event.key !== 'Escape') return;
            document.querySelectorAll('[data-at-task-action-more][open]').forEach((menu) => menu.removeAttribute('open'));
            roots().forEach(closeActionPanels);
        });
    }

    // Kept for compatible legacy controls elsewhere in the Task module. V2.2
    // deliberately avoids automatic page movement so inline actions stay in place.
    function closeInlineEditors(root, exceptName) {
        root.querySelectorAll('[data-at-v2-inline-panel]').forEach((panel) => {
            if (panel.getAttribute('data-at-v2-inline-panel') !== exceptName) {
                panel.hidden = true;
            }
        });
    }

    function openInlineEditor(root, name) {
        const panel = root.querySelector(`[data-at-v2-inline-panel="${name}"]`);
        if (!panel) return;
        closeInlineEditors(root, name);
        panel.hidden = false;
        const target = panel.querySelector('input:not([type="hidden"]), select, textarea, button');
        window.setTimeout(() => target?.focus({ preventScroll: true }), 50);
    }

    function initInlineEditors() {
        document.addEventListener('click', (event) => {
            const opener = event.target.closest('[data-at-v2-inline-toggle]');
            if (opener) {
                const root = opener.closest('[data-at-v2-task-root]');
                if (!root) return;
                event.preventDefault();
                openInlineEditor(root, opener.getAttribute('data-at-v2-inline-toggle'));
                return;
            }

            const cancel = event.target.closest('[data-at-v2-inline-cancel]');
            if (!cancel) return;
            const panel = cancel.closest('[data-at-v2-inline-panel]');
            if (!panel) return;
            event.preventDefault();
            panel.hidden = true;
        });
    }

    // What the server refuses, said before the files travel: past the total it cannot
    // answer with a clear message. Returns '' when the files can be sent.
    function remarkFilesProblem(fileInput) {
        const files = Array.from(fileInput?.files || []);
        const limit = (name) => Number.parseInt(fileInput.dataset[name] || '0', 10);
        const megabytes = (bytes) => Math.round(bytes / (1024 * 1024));
        if (!files.length) return '';

        if (limit('maxFiles') > 0 && files.length > limit('maxFiles')) {
            return `You chose ${files.length} files. One remark can hold ${limit('maxFiles')}.`;
        }
        const large = files.find((file) => limit('maxFileBytes') > 0 && file.size > limit('maxFileBytes'));
        if (large) {
            return `${large.name} is over ${megabytes(limit('maxFileBytes'))} MB. Choose a smaller file.`;
        }
        const total = files.reduce((sum, file) => sum + file.size, 0);
        if (limit('maxTotalBytes') > 0 && total > limit('maxTotalBytes')) {
            return `Together these files exceed ${megabytes(limit('maxTotalBytes'))} MB. Attach fewer and add the rest in another remark.`;
        }
        return '';
    }

    function initRemarkComposers() {
        document.querySelectorAll('[data-at-v2-remark-composer]').forEach((form) => {
            const typeInput = form.querySelector('[data-at-v2-remark-type]');
            const options = Array.from(form.querySelectorAll('[data-at-v2-remark-option]'));
            const body = form.querySelector('[data-at-v2-remark-body]');
            const fileInput = form.querySelector('[data-at-v2-file-input]');
            const fileSummary = form.querySelector('[data-at-v2-file-summary]');
            const fileClear = form.querySelector('[data-at-v2-file-clear]');

            const applyType = (value) => {
                if (!typeInput) return;
                const normalized = value === 'Conference' ? 'Conference' : 'Comment';
                typeInput.value = normalized;
                options.forEach((option) => {
                    const active = option.getAttribute('data-at-v2-remark-option') === normalized;
                    option.classList.toggle('is-active', active);
                    option.setAttribute('aria-pressed', active ? 'true' : 'false');
                });
                form.classList.toggle('is-conference', normalized === 'Conference');
                if (body) {
                    body.placeholder = normalized === 'Conference'
                        ? 'Record the conference direction…'
                        : 'Add a remark…';
                }
            };

            options.forEach((option) => {
                option.addEventListener('click', () => {
                    applyType(option.getAttribute('data-at-v2-remark-option'));
                    clearComposerValidity(); // what one type asks for may not hold for the other
                    body?.focus({ preventScroll: true });
                });
            });

            if (typeInput) {
                applyType(typeInput.value || 'Comment');
            }

            const clearComposerValidity = () => {
                body?.setCustomValidity('');
                fileInput?.setCustomValidity('');
            };
            const validateComposer = () => {
                if (!body) return true;

                clearComposerValidity();
                const text = body.value.trim();
                const fileCount = fileInput?.files?.length || 0;
                const isConference = typeInput?.value === 'Conference';
                const filesProblem = remarkFilesProblem(fileInput);

                if (filesProblem) {
                    // Said at Attach, where the files are changed, not at the text.
                    fileInput.setCustomValidity(filesProblem);
                    fileInput.reportValidity();
                    return false;
                } else if (isConference && !text) {
                    body.setCustomValidity('Enter the conference direction or observation.');
                } else if (!text && fileCount === 0) {
                    body.setCustomValidity('Enter a remark or attach at least one file.');
                }

                if (!body.checkValidity()) {
                    body.reportValidity();
                    body.focus({ preventScroll: false });
                    return false;
                }

                return true;
            };

            body?.addEventListener('input', clearComposerValidity);
            form.addEventListener('submit', (event) => {
                if (!validateComposer()) {
                    event.preventDefault();
                }
            });

            body?.addEventListener('keydown', (event) => {
                if (!(event.ctrlKey || event.metaKey) || event.key !== 'Enter') return;
                event.preventDefault();
                if (validateComposer()) {
                    form.requestSubmit();
                }
            });

            fileClear?.addEventListener('click', () => {
                fileInput.value = '';
                fileInput.dispatchEvent(new Event('change', { bubbles: true }));
                body?.focus({ preventScroll: true });
            });

            fileInput?.addEventListener('change', () => {
                clearComposerValidity();
                if (fileClear) fileClear.hidden = !fileInput.files?.length;
                if (!fileSummary) return;
                const count = fileInput.files?.length || 0;
                const problem = remarkFilesProblem(fileInput);
                fileSummary.classList.toggle('text-danger', Boolean(problem));
                if (problem) {
                    fileSummary.textContent = problem;
                } else if (count === 0) {
                    fileSummary.textContent = '';
                } else if (count === 1) {
                    fileSummary.textContent = fileInput.files[0].name;
                } else {
                    fileSummary.textContent = `${count} files selected`;
                }
            });
        });
    }

    function initRemarkActions() {
        document.addEventListener('click', (event) => {
            const editToggle = event.target.closest('[data-at-update-edit-toggle]');
            if (editToggle) {
                event.preventDefault();
                const card = editToggle.closest('[data-at-update-card]');
                const panel = card?.querySelector('[data-at-update-edit-panel]');
                if (!panel) return;
                const willOpen = panel.hidden;
                document.querySelectorAll('[data-at-update-edit-panel]').forEach((candidate) => {
                    candidate.hidden = true;
                });
                panel.hidden = !willOpen;
                if (willOpen) {
                    window.setTimeout(() => panel.querySelector('textarea')?.focus({ preventScroll: true }), 40);
                }
                return;
            }

            const editCancel = event.target.closest('[data-at-update-edit-cancel]');
            if (editCancel) {
                event.preventDefault();
                const panel = editCancel.closest('[data-at-update-edit-panel]');
                if (panel) panel.hidden = true;
            }
        });

        // Remark deletes ask through their data-confirm attribute (core/declarative-actions.js).
    }


    function initPersonPickers() {
        document.querySelectorAll('[data-at-person-picker]').forEach((picker) => {
            const input = picker.querySelector('[data-at-person-picker-input]');
            const hidden = picker.querySelector('[data-at-person-picker-value]');
            const menu = picker.querySelector('[data-at-person-picker-menu]');
            const empty = picker.querySelector('[data-at-person-picker-empty]');
            const options = Array.from(picker.querySelectorAll('[data-at-person-picker-option]'));
            if (!input || !hidden || !menu) return;

            let activeIndex = -1;

            const visibleOptions = () => options.filter((option) => !option.hidden);

            const clearActiveOption = () => {
                activeIndex = -1;
                input.removeAttribute('aria-activedescendant');
                options.forEach((option) => option.classList.remove('is-active'));
            };

            const clearSelectedOption = () => {
                options.forEach((option) => option.setAttribute('aria-selected', 'false'));
            };

            const positionMenu = () => {
                if (menu.hidden) return;

                picker.classList.remove('is-drop-up', 'is-align-end');
                const pickerRect = picker.getBoundingClientRect();
                const menuRect = menu.getBoundingClientRect();
                const safeEdge = 12;
                const below = window.innerHeight - pickerRect.bottom - safeEdge;
                const above = pickerRect.top - safeEdge;
                const desiredHeight = Math.min(menuRect.height || 256, 256);

                if (below < desiredHeight && above > below) {
                    picker.classList.add('is-drop-up');
                }

                // Keep the wider result list inside the viewport even when the
                // search field sits near the right edge of a Peek drawer.
                const projectedRight = pickerRect.left + Math.max(pickerRect.width, menuRect.width || 304);
                if (projectedRight > window.innerWidth - safeEdge) {
                    picker.classList.add('is-align-end');
                }
            };

            const setExpanded = (expanded) => {
                menu.hidden = !expanded;
                input.setAttribute('aria-expanded', expanded ? 'true' : 'false');
                if (!expanded) {
                    clearActiveOption();
                    picker.classList.remove('is-drop-up', 'is-align-end');
                    return;
                }
                window.requestAnimationFrame(positionMenu);
            };

            const filter = ({ clearSelection = true } = {}) => {
                const query = input.value.trim().toLowerCase();
                if (clearSelection) {
                    hidden.value = '';
                    clearSelectedOption();
                }
                input.setCustomValidity('');

                let count = 0;
                options.forEach((option) => {
                    const haystack = `${option.getAttribute('data-label') || ''} ${option.getAttribute('data-role') || ''}`.toLowerCase();
                    const matches = !query || haystack.includes(query);
                    option.hidden = !matches;
                    option.classList.remove('is-active');
                    if (matches) count += 1;
                });

                if (empty) empty.hidden = count !== 0;
                clearActiveOption();
                setExpanded(true);
            };

            const choose = (option) => {
                if (!option) return;
                hidden.value = option.getAttribute('data-value') || '';
                input.value = option.getAttribute('data-label') || option.textContent.trim();
                input.setCustomValidity('');
                clearSelectedOption();
                option.setAttribute('aria-selected', 'true');
                setExpanded(false);
            };

            const move = (delta) => {
                const visible = visibleOptions();
                if (visible.length === 0) return;

                activeIndex = activeIndex < 0
                    ? (delta > 0 ? 0 : visible.length - 1)
                    : (activeIndex + delta + visible.length) % visible.length;

                options.forEach((option) => option.classList.remove('is-active'));
                const active = visible[activeIndex];
                active.classList.add('is-active');
                if (active.id) input.setAttribute('aria-activedescendant', active.id);
                active.scrollIntoView({ block: 'nearest' });
            };

            input.addEventListener('focus', () => {
                // Reopening an already selected picker must not silently clear
                // the hidden selected user until the user actually edits text.
                filter({ clearSelection: false });
            });
            input.addEventListener('input', () => filter({ clearSelection: true }));
            input.addEventListener('keydown', (event) => {
                if (event.key === 'ArrowDown') {
                    event.preventDefault();
                    if (menu.hidden) setExpanded(true);
                    move(1);
                } else if (event.key === 'ArrowUp') {
                    event.preventDefault();
                    if (menu.hidden) setExpanded(true);
                    move(-1);
                } else if (event.key === 'Enter' && !menu.hidden) {
                    const visible = visibleOptions();
                    const selected = activeIndex >= 0 ? visible[activeIndex] : (visible.length === 1 ? visible[0] : null);
                    if (selected) {
                        event.preventDefault();
                        choose(selected);
                    }
                } else if (event.key === 'Escape') {
                    // First Escape closes only the result list; the action tray
                    // remains open. A subsequent Escape can close the tray.
                    if (!menu.hidden) {
                        event.preventDefault();
                        event.stopPropagation();
                        setExpanded(false);
                    }
                } else if (event.key === 'Tab') {
                    setExpanded(false);
                }
            });

            options.forEach((option) => {
                option.addEventListener('click', () => choose(option));
            });

            const form = picker.closest('[data-at-person-picker-form]');
            form?.addEventListener('submit', (event) => {
                if (hidden.value) return;
                event.preventDefault();
                input.setCustomValidity('Select a responsible person from the list.');
                input.reportValidity();
                input.focus({ preventScroll: false });
                setExpanded(true);
            });

            document.addEventListener('click', (event) => {
                if (!picker.contains(event.target)) setExpanded(false);
            });

            window.addEventListener('resize', () => {
                if (!menu.hidden) positionMenu();
            }, { passive: true });
            window.addEventListener('scroll', () => {
                if (!menu.hidden) positionMenu();
            }, { passive: true, capture: true });
        });
    }


    function initWorkspaceStickyGeometry() {
        const workspaces = Array.from(document.querySelectorAll('.at-task-workspace[data-at-v2-task-root]'));
        if (workspaces.length === 0) return;

        const chromeSelector = '.pm-topbar, .pm-module-subnav-wrap';
        const chromeElements = Array.from(document.querySelectorAll(chromeSelector));
        let frameId = 0;

        const isRendered = (element) => {
            const style = window.getComputedStyle(element);
            if (style.display === 'none' || style.visibility === 'hidden') {
                return false;
            }

            const rect = element.getBoundingClientRect();
            return rect.width > 0.5 && rect.height > 0.5;
        };

        const getStickyChromeBottom = () => {
            let bottom = 0;

            chromeElements.forEach((element) => {
                if (!isRendered(element)) return;

                const style = window.getComputedStyle(element);
                if (style.position !== 'sticky' && style.position !== 'fixed') return;

                const rect = element.getBoundingClientRect();
                if (rect.bottom <= 0 || rect.top >= window.innerHeight) return;

                bottom = Math.max(bottom, rect.bottom);
            });

            // PRISM's desktop global navigation is 52px. Use that only as
            // a fallback; the rendered shell is authoritative so mobile (50px)
            // and pages with a visible module sub-navigation remain exact.
            return bottom > 0 ? Math.ceil(bottom) : 52;
        };

        const sync = () => {
            frameId = 0;
            const stickyTop = getStickyChromeBottom();
            workspaces.forEach((workspace) => {
                workspace.style.setProperty('--at-task-sticky-top', `${stickyTop}px`);
            });
        };

        const scheduleSync = () => {
            if (frameId) return;
            frameId = window.requestAnimationFrame(sync);
        };

        scheduleSync();

        if ('ResizeObserver' in window) {
            const resizeObserver = new ResizeObserver(scheduleSync);
            chromeElements.forEach((element) => resizeObserver.observe(element));
        }

        window.addEventListener('resize', scheduleSync, { passive: true });
        window.addEventListener('pageshow', scheduleSync, { passive: true });
        window.addEventListener('load', scheduleSync, { passive: true, once: true });
    }

    function initTaskIntent() {
        const panelIntents = new Set([
            'submit', 'block', 'return', 'accept-close', 'close-direct', 'change-date',
            'edit-task', 'reassign', 'priority', 'assign-sprint', 'add-sprint', 'remove-sprint', 'backlog'
        ]);

        roots().forEach((root) => {
            const intent = (root.getAttribute('data-at-task-intent') || '').trim().toLowerCase();
            if (!intent) return;

            if (intent === 'remark') {
                const composer = root.querySelector('[data-at-v2-remark-composer]');
                const body = composer?.querySelector('[data-at-v2-remark-body]');
                window.setTimeout(() => body?.focus({ preventScroll: false }), 80);
                return;
            }

            if (panelIntents.has(intent)) {
                window.setTimeout(() => openActionPanel(root, intent), 40);
            }
        });
    }

    document.addEventListener('DOMContentLoaded', () => {
        initActionPanels();
        initInlineEditors();
        initRemarkComposers();
        initRemarkActions();
        initPersonPickers();
        initWorkspaceStickyGeometry();
        initTaskIntent();
    });
})();
