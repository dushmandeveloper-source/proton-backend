// Schedule time pickers with a 12-hour / 24-hour switch.
// The browser's own <input type="time"> always follows the computer's
// locale, so each one inside a schedule form (one that has the
// "Times are in" picker) is replaced on screen by hour / minute (/ AM-PM)
// dropdowns. The original input stays in the form (hidden) and keeps the
// HH:mm value, so saving, editing and every existing listener work as before:
// picking in the dropdowns writes the input and fires input + change, and code
// that sets input.value updates the dropdowns.
// The choice is remembered in this browser (localStorage "timeFormat24").
(function () {
    if (window.ScheduleTimePicker) return;

    const KEY = 'timeFormat24';
    let use24 = false;
    try { use24 = localStorage.getItem(KEY) === '1'; } catch (_) { }

    const SEL = 'appearance-none rounded-lg border border-slate-200 dark:border-slate-600 bg-white dark:bg-slate-800 text-sm text-slate-800 dark:text-slate-100 pl-2 pr-1 py-2 text-center focus:outline-none focus:ring-2 focus:ring-[#7c3aed]/40 focus:border-[#7c3aed] hover:border-purple-300 dark:hover:border-purple-700 transition-colors cursor-pointer disabled:opacity-50';
    const pad = n => String(n).padStart(2, '0');
    const nativeValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');

    function parse(v) {
        const m = /^(\d{1,2}):(\d{2})/.exec(v || '');
        return m ? { h: +m[1], m: +m[2] } : null;
    }

    function enhance(input) {
        if (input.dataset.tpReady) return;
        input.dataset.tpReady = '1';

        const wrap = document.createElement('div');
        wrap.className = 'tp-wrap flex items-center gap-1';
        wrap.setAttribute('role', 'group');
        wrap.setAttribute('aria-label', input.getAttribute('aria-label') || input.title || 'Time');
        const hour = document.createElement('select');
        const min = document.createElement('select');
        const ampm = document.createElement('select');
        hour.className = SEL + ' tp-hour min-w-[3.5rem] flex-1';
        min.className = SEL + ' tp-min min-w-[3.5rem] flex-1';
        ampm.className = SEL + ' tp-ampm min-w-[3.75rem]';
        hour.setAttribute('aria-label', 'Hour');
        min.setAttribute('aria-label', 'Minutes');
        ampm.setAttribute('aria-label', 'AM or PM');
        const colon = document.createElement('span');
        colon.className = 'text-slate-400 font-semibold';
        colon.textContent = ':';
        wrap.append(hour, colon, min, ampm);
        input.insertAdjacentElement('afterend', wrap);
        input.classList.add('hidden');
        input.tabIndex = -1;

        function fillHours() {
            const keep = hour.value;
            hour.innerHTML = '<option value="">--</option>' + (use24
                ? Array.from({ length: 24 }, (_, h) => `<option value="${h}">${pad(h)}</option>`).join('')
                : Array.from({ length: 12 }, (_, i) => { const h = i === 0 ? 12 : i; return `<option value="${h}">${h}</option>`; }).join(''));
            hour.value = keep;
        }
        function fillMinutes(extra) {
            const list = Array.from({ length: 12 }, (_, i) => i * 5);
            if (extra != null && !list.includes(extra)) { list.push(extra); list.sort((a, b) => a - b); }
            min.innerHTML = '<option value="">--</option>' + list.map(m => `<option value="${m}">${pad(m)}</option>`).join('');
        }
        ampm.innerHTML = '<option value="AM">AM</option><option value="PM">PM</option>';

        // value -> dropdowns
        function show() {
            const t = parse(nativeValue.get.call(input));
            fillMinutes(t ? t.m : null);
            fillHours();
            ampm.classList.toggle('hidden', use24);
            if (!t) { hour.value = ''; min.value = ''; ampm.value = 'AM'; return; }
            if (use24) hour.value = String(t.h);
            else { hour.value = String((t.h % 12) || 12); ampm.value = t.h < 12 ? 'AM' : 'PM'; }
            min.value = String(t.m);
        }
        // dropdowns -> value (+ events, so labels/previews update)
        function write() {
            let v = '';
            if (hour.value !== '') {
                let h = +hour.value;
                if (!use24) h = (h % 12) + (ampm.value === 'PM' ? 12 : 0);
                const m = min.value === '' ? 0 : +min.value;
                if (min.value === '') min.value = '0';
                v = pad(h) + ':' + pad(m);
            } else if (min.value !== '') {
                min.value = '';
            }
            nativeValue.set.call(input, v);
            input.dispatchEvent(new Event('input', { bubbles: true }));
            input.dispatchEvent(new Event('change', { bubbles: true }));
        }
        [hour, min, ampm].forEach(s => s.addEventListener('change', write));

        // code that sets input.value (edit buttons, resets) updates the dropdowns
        Object.defineProperty(input, 'value', {
            configurable: true,
            get() { return nativeValue.get.call(this); },
            set(v) { nativeValue.set.call(this, v); show(); }
        });
        // required / disabled follow the original input
        const sync = () => { [hour, min, ampm].forEach(s => s.disabled = input.disabled); hour.required = input.required; };
        new MutationObserver(sync).observe(input, { attributes: true, attributeFilter: ['disabled', 'required'] });
        sync();

        input._tpShow = show;
        show();
    }

    function scan(root) {
        (root || document).querySelectorAll('form input[type="time"]').forEach(i => {
            if (i.closest('form').querySelector('.tz-picker')) enhance(i);
        });
    }

    function set24(on) {
        use24 = !!on;
        try { localStorage.setItem(KEY, use24 ? '1' : '0'); } catch (_) { }
        document.querySelectorAll('input[data-tp-ready]').forEach(i => i._tpShow && i._tpShow());
        document.querySelectorAll('.tp-24-toggle').forEach(c => c.checked = use24);
        document.dispatchEvent(new CustomEvent('timeformatchange', { detail: { use24 } }));
    }

    window.ScheduleTimePicker = {
        get use24() { return use24; },
        set24,
        scan,
        // "21:05" -> "9:05 PM" or "21:05" in the chosen format
        format(mins) {
            mins = ((mins % 1440) + 1440) % 1440;
            const h = Math.floor(mins / 60), m = mins % 60;
            return use24 ? pad(h) + ':' + pad(m) : ((h % 12) || 12) + ':' + pad(m) + ' ' + (h < 12 ? 'AM' : 'PM');
        }
    };

    function boot() {
        document.querySelectorAll('.tp-24-toggle').forEach(c => {
            c.checked = use24;
            c.addEventListener('change', () => set24(c.checked));
        });
        scan();
        // period rows are added and removed by the forms' own code
        new MutationObserver(muts => {
            if (muts.some(m => m.addedNodes.length)) scan();
        }).observe(document.body, { childList: true, subtree: true });
    }
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot); else boot();
})();
