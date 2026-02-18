// Query Profiler client-side functionality

(function () {
    'use strict';

    // Handler search/filter on dashboard
    function initHandlerSearch() {
        const searchBox = document.getElementById('handler-search');
        if (!searchBox) return;

        searchBox.addEventListener('input', function () {
            const filter = this.value.toLowerCase();
            const rows = document.querySelectorAll('.handler-row');
            rows.forEach(function (row) {
                const text = row.textContent.toLowerCase();
                row.style.display = text.includes(filter) ? '' : 'none';
            });
        });
    }

    // Auto-submit profile form with loading state
    function initProfileForm() {
        const form = document.querySelector('.profile-form');
        if (!form) return;

        form.addEventListener('submit', function () {
            var btn = form.querySelector('button[type="submit"]');
            if (btn) {
                btn.disabled = true;
                btn.innerHTML = '<span class="loading"></span> Profiling...';
            }
        });
    }

    // Collapsible sections
    function initCollapsible() {
        document.querySelectorAll('[data-collapsible]').forEach(function (trigger) {
            trigger.addEventListener('click', function () {
                var target = document.getElementById(this.dataset.collapsible);
                if (target) {
                    target.classList.toggle('collapsed');
                    this.classList.toggle('expanded');
                }
            });
        });
    }

    // Copy SQL to clipboard
    function initCopyButtons() {
        document.querySelectorAll('.copy-sql').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var pre = this.closest('.query-card, .section').querySelector('pre.sql');
                if (pre) {
                    navigator.clipboard.writeText(pre.textContent).then(function () {
                        btn.textContent = 'Copied!';
                        setTimeout(function () { btn.textContent = 'Copy'; }, 2000);
                    });
                }
            });
        });
    }

    // Initialize on DOM ready
    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }

    function init() {
        initHandlerSearch();
        initProfileForm();
        initCollapsible();
        initCopyButtons();
    }
})();
