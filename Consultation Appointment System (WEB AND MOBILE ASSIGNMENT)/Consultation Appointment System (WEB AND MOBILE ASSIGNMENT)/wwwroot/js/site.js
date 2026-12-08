// ===========================================================================
// ExpertLink - global UI helpers (theme, toasts, confirm modal, AJAX POST,
// image preview, keyboard shortcuts, password visibility)
// ===========================================================================
(function () {
    'use strict';
    const app = window.app = window.app || {};

    app.token = () => document.querySelector('#antiForgery input[name="__RequestVerificationToken"]')?.value || '';

    // POST with anti-forgery token
    app.post = async function (url, data) {
        const body = new URLSearchParams(data || {});
        body.append('__RequestVerificationToken', app.token());
        const res = await fetch(url, { method: 'POST', body, headers: { 'X-Requested-With': 'XMLHttpRequest' } });
        if (!res.ok) throw new Error('Request failed (' + res.status + ')');
        return (res.headers.get('content-type') || '').includes('json') ? res.json() : res.text();
    };

    // Escape text for safe HTML insertion
    app.esc = s => { const d = document.createElement('div'); d.textContent = s ?? ''; return d.innerHTML; };
    // **Name** in notification text -> bold name (escaped first, so it is safe)
    app.notifHtml = s => app.esc(s).replace(/\*\*(.+?)\*\*/g, '<b class="notif-name">$1</b>');

    // Bootstrap toast
    app.toast = function (message, opts = {}) {
        const wrap = document.getElementById('toasts');
        if (!wrap) return;
        const el = document.createElement('div');
        el.className = 'toast align-items-center border-0 text-bg-' + (opts.type || 'dark');
        el.setAttribute('role', 'alert');
        el.innerHTML = '<div class="d-flex"><div class="toast-body"></div><button type="button" class="btn-close btn-close-white me-2 m-auto" data-bs-dismiss="toast" aria-label="Close"></button></div>';
        const body = el.querySelector('.toast-body');
        const icon = document.createElement('i');
        icon.className = 'bi ' + (opts.icon || 'bi-bell') + ' me-2';
        const text = document.createElement('span');
        text.innerHTML = app.notifHtml(message);
        body.append(icon, text);
        if (opts.url) { body.style.cursor = 'pointer'; body.addEventListener('click', () => location.href = opts.url); }
        wrap.appendChild(el);
        new bootstrap.Toast(el, { delay: opts.delay || 6000 }).show();
        el.addEventListener('hidden.bs.toast', () => el.remove());
    };

    // Notification sound generated with the Web Audio API (no audio file needed)
    app.beep = function () {
        try {
            const ctx = new (window.AudioContext || window.webkitAudioContext)();
            const o = ctx.createOscillator(), g = ctx.createGain();
            o.type = 'sine';
            o.frequency.setValueAtTime(880, ctx.currentTime);
            o.frequency.setValueAtTime(1320, ctx.currentTime + 0.12);
            g.gain.setValueAtTime(0.0001, ctx.currentTime);
            g.gain.exponentialRampToValueAtTime(0.2, ctx.currentTime + 0.02);
            g.gain.exponentialRampToValueAtTime(0.0001, ctx.currentTime + 0.35);
            o.connect(g).connect(ctx.destination);
            o.start();
            o.stop(ctx.currentTime + 0.36);
        } catch (e) { /* audio not allowed yet */ }
    };

    // ------------------------------------------------------------------ theme
    const toggle = document.getElementById('themeToggle');
    function setTheme(t) {
        document.documentElement.setAttribute('data-bs-theme', t);
        const i = toggle?.querySelector('i');
        if (i) i.className = 'bi ' + (t === 'dark' ? 'bi-sun' : 'bi-moon-stars');
        app.post('/Home/SetTheme', { theme: t }).catch(() => { });
        document.dispatchEvent(new CustomEvent('themechange', { detail: t }));
    }
    app.toggleTheme = () => setTheme(document.documentElement.getAttribute('data-bs-theme') === 'dark' ? 'light' : 'dark');
    toggle?.addEventListener('click', app.toggleTheme);

    // ------------------------------------------------------- confirm dialog
    let pendingForm = null;
    document.addEventListener('submit', e => {
        const f = e.target;
        if (f.matches('form[data-confirm]') && !f.dataset.confirmed) {
            e.preventDefault();
            pendingForm = f;
            document.getElementById('confirmText').textContent = f.dataset.confirm;
            bootstrap.Modal.getOrCreateInstance('#confirmModal').show();
        }
    }, true);
    document.getElementById('confirmOk')?.addEventListener('click', () => {
        if (!pendingForm) return;
        pendingForm.dataset.confirmed = '1';
        bootstrap.Modal.getInstance('#confirmModal')?.hide();
        pendingForm.requestSubmit ? pendingForm.requestSubmit() : pendingForm.submit();
        const f = pendingForm;
        setTimeout(() => delete f.dataset.confirmed, 500);
        pendingForm = null;
    });

    // ------------------------------------------------ prevent double submit
    $(document).on('submit', 'form:not([data-no-lock])', function (e) {
        if (e.isDefaultPrevented()) return;
        const $f = $(this);
        if ($f.data('validator') && !$f.valid()) return;
        setTimeout(() => $f.find('button[type=submit], button:not([type])').prop('disabled', true), 0);
    });
    window.addEventListener('pageshow', () => $('form button').prop('disabled', false));

    // ------------------------------------------------- auto-dismiss alerts
    document.querySelectorAll('.alert.auto-dismiss').forEach(a => {
        if (a.querySelector('a')) return;   // keep alerts with demo links
        setTimeout(() => bootstrap.Alert.getOrCreateInstance(a).close(), 6000);
    });

    // ----------------------------- image preview: <input type=file data-preview="#img">
    document.addEventListener('change', e => {
        const input = e.target;
        if (!input.matches('input[type=file][data-preview]')) return;
        const img = document.querySelector(input.dataset.preview);
        const f = input.files[0];
        if (img && f && f.type.startsWith('image/')) img.src = URL.createObjectURL(f);
    });

    // ------------------------------------------------ show / hide password
    document.addEventListener('click', e => {
        const btn = e.target.closest('.pw-toggle');
        if (!btn) return;
        const input = btn.parentElement.querySelector('input');
        const show = input.type === 'password';
        input.type = show ? 'text' : 'password';
        btn.querySelector('i').className = 'bi ' + (show ? 'bi-eye-slash' : 'bi-eye');
    });

    // ------------------------------------------------ keyboard shortcuts
    //   /        focus the search box on the page
    //   Shift+D  toggle dark mode
    document.addEventListener('keydown', e => {
        const tag = (e.target.tagName || '').toLowerCase();
        if (['input', 'textarea', 'select'].includes(tag) || e.target.isContentEditable) return;
        if (e.key === '/') {
            const s = document.querySelector('[data-search]');
            if (s) { e.preventDefault(); s.focus(); }
        } else if (e.key === 'D' && e.shiftKey) {
            app.toggleTheme();
        }
    });

    // ------------------------------------------------ tooltips
    document.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(el => new bootstrap.Tooltip(el));

    // ------------------------------------------------ date range validation
    // Any form with <input type="date" data-range="from"> and data-range="to":
    //  - the calendar pickers cannot choose an impossible range (min / max)
    //  - typing a wrong range shows an error and blocks the submit
    //  - optional data-range-max-days on the "to" input limits the length
    document.querySelectorAll('form').forEach(form => {
        const from = form.querySelector('input[type=date][data-range=from]');
        const to = form.querySelector('input[type=date][data-range=to]');
        if (!from || !to) return;
        const maxDays = +to.dataset.rangeMaxDays || 0;

        function message(input, text) {
            let fb = input.parentElement.querySelector('.range-feedback');
            if (!fb) {
                fb = document.createElement('div');
                fb.className = 'invalid-feedback range-feedback';
                input.insertAdjacentElement('afterend', fb);
            }
            fb.textContent = text || '';
            input.classList.toggle('is-invalid', !!text);
        }
        // While the year is being typed, the browser reports dates like 0002-12-08, 0020-12-08...
        // so only a 4-digit year from 1900 counts as a finished date.
        const done = v => /^\d{4}-\d{2}-\d{2}$/.test(v) && +v.slice(0, 4) >= 1900;

        // Calendar limits (min / max) are only changed when the user LEAVES a field, and only
        // on the OTHER field: changing min / max of a date box while typing in it makes
        // Chrome clear the day and month.
        function setLimit(el, attr, val) {
            if ((el.getAttribute(attr) || '') === val) return;
            if (val) el.setAttribute(attr, val); else el.removeAttribute(attr);
        }
        function syncLimits() {
            if (document.activeElement !== to) setLimit(to, 'min', done(from.value) ? from.value : '');
            if (document.activeElement !== from) setLimit(from, 'max', done(to.value) ? to.value : '');
        }

        function check() {
            message(from, ''); message(to, '');
            if (!done(from.value) || !done(to.value)) return true;
            if (from.value > to.value) {               // yyyy-mm-dd strings compare correctly
                message(to, '"To" date must be on or after the "From" date.');
                return false;
            }
            if (maxDays) {
                const days = (new Date(to.value) - new Date(from.value)) / 86400000 + 1;
                if (days > maxDays) { message(to, `The range can be at most ${maxDays} days.`); return false; }
            }
            return true;
        }
        [from, to].forEach(el => {
            el.addEventListener('blur', () => { syncLimits(); check(); });   // finished with this field
            el.addEventListener('change', () => { if (done(el.value)) check(); });
        });
        form.addEventListener('submit', e => {
            if (!check()) { e.preventDefault(); e.stopImmediatePropagation(); to.focus(); }
        });
        syncLimits();
        check();
    });

    // ------------------------------------------------ favourite consultants (heart buttons)
    // Every [data-fav=id] button for the same consultant is updated together.
    document.addEventListener('click', async e => {
        const btn = e.target.closest('button[data-fav]');
        if (!btn) return;
        e.preventDefault();
        e.stopPropagation();
        const id = btn.dataset.fav;
        btn.disabled = true;
        try {
            const token = document.querySelector('#antiForgery input[name=__RequestVerificationToken]')?.value || '';
            const r = await fetch('/Favourites/Toggle', {
                method: 'POST',
                headers: { 'Content-Type': 'application/x-www-form-urlencoded', 'X-Requested-With': 'XMLHttpRequest', 'RequestVerificationToken': token },
                body: new URLSearchParams({ id, __RequestVerificationToken: token })
            });
            if (!r.ok) throw new Error();
            const d = await r.json();
            document.querySelectorAll(`button[data-fav="${id}"]`).forEach(b => {
                b.classList.toggle('on', d.saved);
                b.setAttribute('aria-pressed', d.saved);
                b.title = d.saved ? 'Remove from favourites' : 'Save to favourites';
                const i = b.querySelector('i');
                i.className = 'bi ' + (d.saved ? 'bi-heart-fill' : 'bi-heart');
                const label = b.querySelector('.fav-label');
                if (label) label.textContent = d.saved ? 'Saved' : 'Save';
                if (d.saved) { b.classList.remove('pop'); void b.offsetWidth; b.classList.add('pop'); }
            });
            document.querySelectorAll(`[data-fav-count="${id}"]`).forEach(c => c.textContent = d.count);
            app.toast(d.saved ? 'Saved to your favourites.' : 'Removed from your favourites.',
                { type: d.saved ? 'success' : 'dark', icon: d.saved ? 'bi-heart-fill' : 'bi-heart', url: d.saved ? '/Favourites' : null });

            // On the My Favourites page, removing one hides its card
            const col = document.querySelector(`[data-fav-col="${id}"]`);
            if (col && !d.saved) {
                col.remove();
                const left = document.querySelectorAll('[data-fav-col]').length;
                const cnt = document.getElementById('favCount'); if (cnt) cnt.textContent = left;
                if (left === 0) document.getElementById('favEmpty')?.classList.remove('d-none');
            }
        } catch {
            app.toast('Could not update your favourites. Please try again.', { type: 'danger', icon: 'bi-exclamation-triangle' });
        }
        btn.disabled = false;
    });

    // ------------------------------------------------ debounce helper
    app.debounce = (fn, ms = 350) => { let t; return (...args) => { clearTimeout(t); t = setTimeout(() => fn(...args), ms); }; };
})();
