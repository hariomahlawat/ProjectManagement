(() => {
    'use strict';

    const root = document.querySelector('.project-portfolio');
    if (!root) return;

    const prefersReducedMotion = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false;
    const expandedStageStorageKey = 'prism.projectPortfolio.expandedStage';

    function scrollToTarget(selector) {
        if (!selector) return;
        const target = document.querySelector(selector);
        if (!target) return;

        // "Open timeline" and the current-stage card must also show the Timeline panel when
        // Remarks is the visible one, or the jump lands on a hidden element (discovery C2.6).
        const timelineToggle = document.getElementById('project-panel-toggle-timeline');
        const wantsTimeline = selector === '#timeline' || target.matches('[data-timeline-stage]') ||
            target.closest('#project-panel-body-timeline') !== null;
        if (wantsTimeline && timelineToggle && timelineToggle.getAttribute('aria-pressed') !== 'true') {
            timelineToggle.click();
        }

        target.scrollIntoView({
            behavior: prefersReducedMotion ? 'auto' : 'smooth',
            block: 'start'
        });

        if (target.matches('[data-timeline-stage]')) {
            target.classList.remove('is-focus-pulse');
            window.requestAnimationFrame(() => target.classList.add('is-focus-pulse'));
            window.setTimeout(() => target.classList.remove('is-focus-pulse'), 1500);
        }
    }

    function setStageExpanded(stage, expanded, persist = true) {
        if (!stage) return;
        stage.classList.toggle('is-expanded', expanded);

        const toggle = stage.querySelector('[data-timeline-toggle]');
        if (toggle) {
            toggle.setAttribute('aria-expanded', expanded ? 'true' : 'false');
            const stageName = stage.querySelector('[data-stage-name]')?.textContent?.trim() || 'stage';
            toggle.setAttribute('aria-label', `${expanded ? 'Collapse' : 'Expand'} details for ${stageName}`);
        }

        if (!persist) return;
        const stageCode = stage.getAttribute('data-stage-row');
        if (expanded && stageCode) {
            sessionStorage.setItem(expandedStageStorageKey, stageCode);
        } else if (sessionStorage.getItem(expandedStageStorageKey) === stageCode) {
            sessionStorage.removeItem(expandedStageStorageKey);
        }
    }

    function toggleCompletedStage(stage) {
        if (!stage || !stage.classList.contains('is-complete')) return;
        setStageExpanded(stage, !stage.classList.contains('is-expanded'));
    }

    root.addEventListener('click', (event) => {
        // Open the completed group before the browser follows the link, so the jump
        // also works when the hash is unchanged (no hashchange event).
        const stageLink = event.target.closest('[data-timeline-stage-link]');
        if (stageLink) {
            revealStage(stageLink.getAttribute('data-timeline-stage-link'));
            return;
        }

        const scrollButton = event.target.closest('[data-scroll-target]');
        if (scrollButton) {
            event.preventDefault();
            scrollToTarget(scrollButton.getAttribute('data-scroll-target'));
            return;
        }

        const toggle = event.target.closest('[data-timeline-toggle]');
        if (toggle) {
            toggleCompletedStage(toggle.closest('[data-timeline-stage]'));
            return;
        }

        const stageCard = event.target.closest('[data-timeline-stage-card]');
        if (!stageCard) return;
        if (event.target.closest('button, a, input, select, textarea, [role="menu"], .dropdown-menu')) return;
        toggleCompletedStage(stageCard.closest('[data-timeline-stage]'));
    });

    function initializeTimelineDensity() {
        const completed = Array.from(root.querySelectorAll('[data-timeline-stage].is-complete'));
        completed.forEach((item) => setStageExpanded(item, false, false));

        const rememberedCode = sessionStorage.getItem(expandedStageStorageKey);
        const remembered = rememberedCode
            ? completed.find((item) => item.getAttribute('data-stage-row') === rememberedCode)
            : null;

        if (remembered) {
            setStageExpanded(remembered, true, false);
        }
    }

    // SECTION: Completed-stage group (PO Timeline discovery C6.1)
    // Settled stages render inside one collapsed <details>. A deep link or a
    // status-line link to a stage inside it must open the group first, so the
    // stage can be scrolled to and highlighted.
    function stageCodeFromLocation() {
        try {
            const stage = new URLSearchParams(window.location.search || '').get('timeline-stage');
            if (stage && stage.trim()) return stage.trim();
        } catch (error) {
            // Ignore malformed query parameters.
        }

        const match = (window.location.hash || '').trim().match(/^#timeline-stage[-=]?(.+)$/i);
        if (!match) return null;
        try {
            return decodeURIComponent(match[1]).trim() || null;
        } catch (error) {
            return match[1].trim() || null;
        }
    }

    function revealStage(stageCode) {
        if (!stageCode) return null;
        const wanted = stageCode.toLowerCase();
        const stage = Array.from(root.querySelectorAll('[data-stage-row]'))
            .find((element) => (element.getAttribute('data-stage-row') || '').toLowerCase() === wanted);
        // A deep link opens whichever fold holds the stage: completed or later stages.
        const group = stage?.closest('[data-timeline-completed-group], [data-timeline-later-group]');
        if (group && !group.open) {
            group.open = true;
        }
        return stage || null;
    }

    function revealStageFromLocation(scroll) {
        const stage = revealStage(stageCodeFromLocation());
        if (!stage || !scroll) return;
        stage.scrollIntoView({
            behavior: prefersReducedMotion ? 'auto' : 'smooth',
            block: 'center'
        });
        stage.classList.remove('is-focus-pulse');
        window.requestAnimationFrame(() => stage.classList.add('is-focus-pulse'));
        window.setTimeout(() => stage.classList.remove('is-focus-pulse'), 1500);
    }

    window.addEventListener('hashchange', () => revealStageFromLocation(true));

    function openRemarkComposer() {
        const composer = root.querySelector('.remarks-composer');
        const launcher = root.querySelector('[data-project-remark-launcher]');
        if (!composer) return;
        launcher?.setAttribute('hidden', 'hidden');
        composer.classList.remove('is-collapsed');
        composer.querySelector('[data-remarks-body]')?.focus();
    }

    function closeRemarkComposer() {
        const composer = root.querySelector('.remarks-composer');
        const launcher = root.querySelector('[data-project-remark-launcher]');
        if (!composer) return;
        composer.classList.add('is-collapsed');
        launcher?.removeAttribute('hidden');
    }

    function activateRemarksPanel() {
        const toggle = document.querySelector('[data-panel-target="remarks"]');
        toggle?.click();
        window.setTimeout(() => {
            openRemarkComposer();
            scrollToTarget('#remarks');
        }, 80);
    }

    root.querySelectorAll('[data-project-quick-action="remark"]').forEach((button) => {
        button.addEventListener('click', activateRemarksPanel);
    });

    // "All remarks" in the latest-update band shows the Remarks panel without opening the composer.
    // On the page, because the band is replaced when a remark changes.
    root.addEventListener('click', (event) => {
        if (!event.target.closest?.('[data-project-open-remarks]')) return;
        event.preventDefault();
        document.querySelector('[data-panel-target="remarks"]')?.click();
        window.setTimeout(() => scrollToTarget('#remarks'), 80);
    });

    // A remark was added, edited or deleted here: the band shows what the server now says.
    let latestUpdateRequest = 0;
    document.addEventListener('pm:remarks-changed', async () => {
        latestUpdateRequest += 1;
        const request = latestUpdateRequest;
        try {
            const response = await fetch(window.location.pathname, { credentials: 'same-origin' });
            if (!response.ok) return;
            const page = new DOMParser().parseFromString(await response.text(), 'text/html');
            const fresh = page.querySelector('[data-latest-update]');
            // Two quick changes: only the newest answer is shown.
            const band = root.querySelector('[data-latest-update]');
            if (!fresh || !band || request !== latestUpdateRequest) return;
            band.replaceWith(document.importNode(fresh, true));
            initializeLatestUpdate();
        } catch (error) {
            // The remark is saved; the band is right again on the next visit.
        }
    });

    // The latest update is clamped to three lines; "Show more" appears only when it is cut.
    function initializeLatestUpdate() {
        const band = root.querySelector('[data-latest-update]');
        const text = band?.querySelector('[data-latest-update-text]');
        const toggle = band?.querySelector('[data-latest-update-toggle]');
        if (!band || !text || !toggle) return;

        const sync = () => {
            if (band.classList.contains('is-expanded')) return;
            toggle.hidden = text.scrollHeight <= text.clientHeight + 1;
        };

        toggle.addEventListener('click', () => {
            const expanded = !band.classList.contains('is-expanded');
            band.classList.toggle('is-expanded', expanded);
            toggle.setAttribute('aria-expanded', expanded ? 'true' : 'false');
            toggle.textContent = expanded ? 'Show less' : 'Show more';
            sync();
        });

        sync();
        if ('ResizeObserver' in window) {
            new ResizeObserver(sync).observe(text);
        } else {
            window.addEventListener('resize', sync);
        }
    }

    function initializeRemarkComposer() {
        const composer = root.querySelector('.remarks-composer');
        const launcher = root.querySelector('[data-project-remark-launcher]');
        if (!composer || !launcher) return;

        if (composer.dataset.portfolioEnhanced !== 'true') {
            composer.dataset.portfolioEnhanced = 'true';
            composer.classList.add('is-collapsed');
            launcher.removeAttribute('hidden');

            launcher.addEventListener('click', openRemarkComposer);
            composer.querySelector('[data-remarks-reset]')?.addEventListener('click', () => {
                window.setTimeout(closeRemarkComposer, 0);
            });
        }
    }

    function initializeAutoDismissAlerts() {
        root.querySelectorAll('[data-auto-dismiss]').forEach((alertElement) => {
            if (!(alertElement instanceof HTMLElement) || alertElement.dataset.autoDismissReady === 'true') {
                return;
            }

            alertElement.dataset.autoDismissReady = 'true';
            const configuredDelay = Number.parseInt(alertElement.dataset.autoDismiss || '', 10);
            const delay = Number.isFinite(configuredDelay) && configuredDelay >= 1000
                ? configuredDelay
                : 6000;

            window.setTimeout(() => {
                if (!alertElement.isConnected) return;

                const BootstrapAlert = window.bootstrap?.Alert;
                if (BootstrapAlert) {
                    BootstrapAlert.getOrCreateInstance(alertElement).close();
                    return;
                }

                alertElement.remove();
            }, delay);
        });
    }

    initializeTimelineDensity();
    // Before overview.js highlights a deep-linked stage (it waits 200 ms).
    revealStageFromLocation(false);
    initializeRemarkComposer();
    initializeAutoDismissAlerts();
    initializeLatestUpdate();

    document.addEventListener('pm:remarks-rendered', () => {
        initializeRemarkComposer();
        const body = root.querySelector('[data-remarks-body]');
        if (body instanceof HTMLTextAreaElement && body.value.trim().length === 0) {
            closeRemarkComposer();
        }
    });
})();
