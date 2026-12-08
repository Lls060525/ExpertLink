// Voucher form: random code generator, show/hide fields by discount type, live preview
(function () {
    'use strict';
    const $id = id => document.getElementById(id);
    const code = $id('Code'), type = $id('Type'), value = $id('Value'), max = $id('MaxDiscount'),
          min = $id('MinSpend'), start = $id('StartDate'), end = $id('EndDate'), limit = $id('UsageLimit'),
          per = $id('PerClientLimit'), preview = $id('voucherPreview');
    const isPercent = () => type.value === '0';   // DiscountType.Percent

    $id('genCode').addEventListener('click', () => {
        const chars = 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';   // no 0/O, 1/I
        let s = 'EXL';
        for (let i = 0; i < 6; i++) s += chars[Math.floor(Math.random() * chars.length)];
        code.value = s;
        $(code).valid?.();
        update();
    });
    code.addEventListener('input', () => { code.value = code.value.toUpperCase().replace(/\s/g, ''); update(); });

    const money = n => 'RM ' + (+n || 0).toFixed(2);
    const date = s => s ? new Date(s + 'T00:00').toLocaleDateString('en-MY', { day: 'numeric', month: 'short', year: 'numeric' }) : '';

    // Uses per client must not be more than the total usage limit (also checked on the server)
    function limitError() {
        const total = parseInt(limit.value, 10), each = parseInt(per.value, 10);
        return !isNaN(total) && !isNaN(each) && each > total
            ? `Uses per client (${each}) cannot be more than the total usage limit (${total}).` : '';
    }
    function showLimitError() {
        const msg = limitError();
        let fb = per.parentElement.querySelector('.limit-feedback');
        if (!fb) {
            fb = document.createElement('div');
            fb.className = 'text-danger small mt-1 limit-feedback';
            per.insertAdjacentElement('afterend', fb);
        }
        fb.textContent = msg;
        per.classList.toggle('is-invalid', !!msg);
        per.max = Math.min(100, parseInt(limit.value, 10) || 100);   // the number spinner stops at the total limit
        return !msg;
    }
    per.form.addEventListener('submit', e => {
        if (!showLimitError()) { e.preventDefault(); per.focus(); }
    });

    function update() {
        showLimitError();
        const pct = isPercent();
        $id('valuePrefix').classList.toggle('d-none', pct);
        $id('valueSuffix').classList.toggle('d-none', !pct);
        $id('maxBox').classList.toggle('d-none', !pct);
        if (!pct) max.value = '';

        const v = +value.value || 0;
        let text = `<i class="bi bi-ticket-perforated"></i> <b>${code.value || 'CODE'}</b>: `;
        text += pct ? `${v}% off` + (max.value ? ` (up to ${money(max.value)})` : '') : `${money(v)} off`;
        text += +min.value > 0 ? ` on bookings of ${money(min.value)} or more` : ' on any booking';
        text += `. Valid ${start.value ? 'from ' + date(start.value) + ' ' : ''}until ${date(end.value) || '...'}`;
        text += `, ${per.value || 1} use(s) per client` + (limit.value ? `, first ${limit.value} redemptions only.` : '.');
        // Example on a RM 150 booking (same rule as the server: at least RM 1 must be paid)
        let d = pct ? Math.round(150 * v) / 100 : v;
        if (pct && max.value) d = Math.min(d, +max.value);
        d = Math.max(0, Math.min(d, 149));
        if (150 >= (+min.value || 0)) text += `<div class="text-muted mt-1">Example: a RM 150.00 booking would cost <b>${money(150 - d)}</b>.</div>`;
        preview.innerHTML = text;
    }
    // Start / end date may not be earlier than today. When editing, a past date that was not changed is allowed.
    const pad = n => String(n).padStart(2, '0');
    const now = new Date(), today = `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
    function dateError(el, label) {
        if (!el.value || el.value >= today || el.value === el.dataset.original) return '';
        return `${label} cannot be earlier than today.`;
    }
    function checkDates() {
        let ok = true;
        [[start, 'Start date'], [end, 'End date']].forEach(([el, label]) => {
            const msg = dateError(el, label);
            const span = document.querySelector(`[data-valmsg-for="${el.name}"]`);
            if (msg) { ok = false; el.classList.add('input-validation-error'); if (span) span.textContent = msg; }
            else if (span && span.textContent.includes('earlier than today')) { span.textContent = ''; el.classList.remove('input-validation-error'); }
        });
        return ok;
    }
    [start, end].forEach(el => el.addEventListener('change', checkDates));
    start.form.addEventListener('submit', e => { if (!checkDates()) e.preventDefault(); });

    [type, value, max, min, start, end, limit, per].forEach(el => el.addEventListener('input', update));
    type.addEventListener('change', update);
    update();
})();
