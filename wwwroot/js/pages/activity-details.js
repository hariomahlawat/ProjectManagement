(() => {
    'use strict';

    function isVideoFile(file) {
        const type = (file.type || '').toLowerCase();
        if (type.startsWith('video/')) return true;
        const name = (file.name || '').toLowerCase();
        return name.endsWith('.mp4') || name.endsWith('.mov') || name.endsWith('.webm');
    }

    function formatMegabytes(bytes) {
        return Math.round(bytes / (1024 * 1024));
    }

    function initUploadValidation() {
        document.querySelectorAll('[data-activity-upload-input]').forEach(input => {
            const form = input.closest('form');
            const errorHost = form?.querySelector('[data-activity-upload-error]');
            const maxFiles = Number.parseInt(input.dataset.maxFiles || '0', 10);
            const standardMax = Number.parseInt(input.dataset.standardMax || '0', 10);
            const videoMax = Number.parseInt(input.dataset.videoMax || '0', 10);
            const batchMax = Number.parseInt(input.dataset.batchMax || '0', 10);

            const validate = () => {
                const files = Array.from(input.files || []);
                let message = '';

                if (maxFiles > 0 && files.length > maxFiles) {
                    message = `Select no more than ${maxFiles} additional file${maxFiles === 1 ? '' : 's'}.`;
                } else {
                    const oversized = files.find(file => file.size > (isVideoFile(file) ? videoMax : standardMax));
                    if (oversized) {
                        const limit = isVideoFile(oversized) ? videoMax : standardMax;
                        message = `${oversized.name} exceeds the ${formatMegabytes(limit)} MB limit for this file type.`;
                    } else if (batchMax > 0 && files.reduce((total, file) => total + file.size, 0) > batchMax) {
                        message = `Together these files exceed ${formatMegabytes(batchMax)} MB. Add fewer now and the rest afterwards.`;
                    }
                }

                if (errorHost) {
                    // Files document-requests.js left out are named, but do not stop the save.
                    errorHost.textContent = [input.dataset.leftOut, message].filter(Boolean).join(' ');
                    errorHost.hidden = !errorHost.textContent;
                }

                input.setCustomValidity(message);
                return !message;
            };

            input.addEventListener('change', validate);
            form?.addEventListener('submit', event => {
                if (!validate()) {
                    event.preventDefault();
                    input.reportValidity();
                }
            });
        });
    }

    // Shows that a save or upload is on its way and stops a second click from sending it
    // again. The buttons are locked a moment after the submit event, so the pressed button's
    // own value still goes with the form, and only if nothing stopped the form.
    // A stored photo that cannot be served shows a quiet "Photo unavailable" tile, as on a visit.
    function initPhotoFallbacks() {
        document.querySelectorAll('.activity-photo-card__image img').forEach(img => {
            const mark = () => {
                const frame = img.closest('.activity-photo-card__image');
                if (!frame) return;
                frame.classList.add('is-missing');
                frame.setAttribute('data-missing-label', 'Photo unavailable');
            };
            if (img.complete && img.naturalWidth === 0) {
                mark();
                return;
            }
            img.addEventListener('error', mark, { once: true });
        });
    }

    function initBusyForms() {
        document.querySelectorAll('form[data-activity-busy-form]').forEach(form => {
            form.addEventListener('submit', event => {
                const pressed = event.submitter;
                window.setTimeout(() => {
                    if (event.defaultPrevented) return;
                    form.querySelectorAll('button[type="submit"]').forEach(button => {
                        button.disabled = true;
                    });
                    const label = pressed?.dataset.busyLabel;
                    if (pressed && label) {
                        pressed.dataset.idleHtml = pressed.innerHTML;
                        pressed.textContent = label;
                    }
                }, 0);
            });
        });

        // Coming back with the browser's Back button shows the page as it was left.
        window.addEventListener('pageshow', () => {
            document.querySelectorAll('form[data-activity-busy-form] button[type="submit"]').forEach(button => {
                button.disabled = false;
                if (button.dataset.idleHtml) {
                    button.innerHTML = button.dataset.idleHtml;
                    delete button.dataset.idleHtml;
                }
            });
        });
    }

    document.addEventListener('DOMContentLoaded', () => {
        initBusyForms();
        initPhotoFallbacks();
        initUploadValidation();
    });
})();
