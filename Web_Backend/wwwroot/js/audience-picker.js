// 0131: "Who takes it" picker (Views/Shared/Audience/_AudiencePicker.cshtml).
// Everything is filtered in the page -- no server round trips. The current
// choice is kept as JSON in the hidden .aud-value field:
//   { mode: "batches"|"students", batches: [{id, moduleId}], narrow, students: [ids] }
(function () {
    if (window.__audiencePicker) return;
    window.__audiencePicker = true;

    const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
    const norm = s => String(s ?? '').toLowerCase().normalize('NFKD').replace(/[̀-ͯ]/g, '');
    const icons = () => { if (window.lucide) window.lucide.createIcons(); };

    // ---------- searchable dropdown ----------
    // Type to filter, arrows + Enter to choose, Esc to close.
    function Combo(host, placeholder, onChange) {
        host.classList.add('relative');
        host.innerHTML =
            '<div class="relative">' +
            '<i data-lucide="filter" class="w-4 h-4 absolute left-3 top-1/2 -translate-y-1/2 text-slate-400 pointer-events-none"></i>' +
            '<input type="text" autocomplete="off" role="combobox" aria-expanded="false" class="w-full pl-9 pr-8 py-2 rounded-xl border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900 text-sm text-slate-800 dark:text-slate-100 placeholder:text-slate-500 dark:placeholder:text-slate-400 focus:outline-none focus:ring-2 focus:ring-[#7c3aed]/40 focus:border-[#7c3aed]" />' +
            '<button type="button" tabindex="-1" aria-label="Clear" class="cb-clear hidden absolute right-2 top-1/2 -translate-y-1/2 p-1 rounded-md text-slate-400 hover:text-slate-700 dark:hover:text-slate-200"><i data-lucide="x" class="w-3.5 h-3.5"></i></button>' +
            '</div>' +
            '<div class="cb-list hidden absolute z-30 mt-1 w-full max-h-64 overflow-y-auto rounded-xl border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900 shadow-lg py-1" role="listbox"></div>';
        const input = host.querySelector('input'), list = host.querySelector('.cb-list'), clear = host.querySelector('.cb-clear');
        input.placeholder = placeholder;
        input.setAttribute('aria-label', placeholder);
        let options = [], value = '', active = -1, shown = [];

        function label() {
            const o = options.find(x => x.value === value);
            input.value = o ? o.label : '';
            clear.classList.toggle('hidden', !value);
            host.querySelector('input').classList.toggle('text-[#7c3aed]', !!value);
        }
        function open() {
            const q = norm(input.value === (options.find(x => x.value === value) || {}).label ? '' : input.value).trim();
            shown = options.filter(o => !q || norm(o.label + ' ' + (o.sub || '')).includes(q));
            active = shown.findIndex(o => o.value === value);
            list.innerHTML = shown.length
                ? shown.map((o, i) => `<button type="button" role="option" data-i="${i}" aria-selected="${o.value === value}" class="cb-opt w-full text-left px-3 py-2 text-sm flex flex-col hover:bg-purple-50 dark:hover:bg-slate-800 ${o.value === value ? 'text-[#7c3aed] dark:text-purple-300 font-medium' : 'text-slate-700 dark:text-slate-200'}">${esc(o.label)}${o.sub ? `<span class="text-xs text-slate-400">${esc(o.sub)}</span>` : ''}</button>`).join('')
                : '<p class="px-3 py-2 text-sm text-slate-400">No matches</p>';
            list.classList.remove('hidden');
            input.setAttribute('aria-expanded', 'true');
            mark();
        }
        function close() { list.classList.add('hidden'); input.setAttribute('aria-expanded', 'false'); label(); }
        function mark() {
            list.querySelectorAll('.cb-opt').forEach((b, i) => b.classList.toggle('bg-purple-50', i === active));
            const a = list.querySelector(`.cb-opt[data-i="${active}"]`);
            if (a) a.scrollIntoView({ block: 'nearest' });
        }
        function choose(o) { value = o ? o.value : ''; close(); onChange(value); }

        input.addEventListener('focus', () => { input.select(); open(); });
        input.addEventListener('input', open);
        input.addEventListener('keydown', e => {
            if (e.key === 'ArrowDown') { e.preventDefault(); if (list.classList.contains('hidden')) open(); active = Math.min(active + 1, shown.length - 1); mark(); }
            else if (e.key === 'ArrowUp') { e.preventDefault(); active = Math.max(active - 1, 0); mark(); }
            else if (e.key === 'Enter') { e.preventDefault(); if (shown[active]) choose(shown[active]); }
            else if (e.key === 'Escape') { close(); input.blur(); }
        });
        list.addEventListener('mousedown', e => e.preventDefault());
        list.addEventListener('click', e => { const b = e.target.closest('.cb-opt'); if (b) choose(shown[+b.dataset.i]); });
        clear.addEventListener('mousedown', e => e.preventDefault());
        clear.addEventListener('click', () => choose(null));
        input.addEventListener('blur', () => setTimeout(close, 120));

        return {
            setOptions(o) { options = o; if (value && !o.some(x => x.value === value)) value = ''; label(); },
            get value() { return value; },
            set value(v) { value = v || ''; label(); }
        };
    }

    function init(root) {
        const data = JSON.parse(root.querySelector('.aud-data').textContent);
        const field = root.querySelector('.aud-value');
        const sel = Object.assign({ mode: 'batches', batches: [], narrow: false, students: [] }, data.selection || {});
        sel.batches = (sel.batches || []).map(b => ({ id: b.id, moduleId: b.moduleId || '' }));
        sel.students = sel.students || [];
        const ro = !!data.readOnly;
        const noun = data.noun || 'exam';

        const batchById = Object.fromEntries(data.batches.map(b => [b.id, b]));
        const courses = [...new Map(data.batches.map(b => [b.courseId, b.course || 'Other'])).entries()]
            .map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name));
        const modulesOf = id => data.modules.filter(m => m.batch === id);
        const picked = () => new Set(sel.batches.map(b => b.id));
        const chosen = new Set(sel.students);

        // A new form with a home classroom starts with that batch ticked.
        if (data.home && sel.mode === 'batches' && sel.batches.length === 0 && !field.dataset.touched && batchById[data.home])
            sel.batches.push({ id: data.home, moduleId: '' });

        const $ = s => root.querySelector(s);
        const paneB = $('.aud-pane-batches'), paneS = $('.aud-pane-students');

        // ----- batches pane -----
        const bCourse = Combo($('[data-role="b-course"]'), 'Filter by course — type to search', renderBatches);
        bCourse.setOptions(courses.map(c => ({ value: c.id, label: c.name, sub: data.batches.filter(b => b.courseId === c.id).length + ' batches' })));

        function renderBatches() {
            const q = norm($('.aud-b-search').value).trim();
            const groups = courses.filter(c => !bCourse.value || c.id === bCourse.value).map(c => ({
                c, items: data.batches.filter(b => b.courseId === c.id && (!q || norm(b.name + ' ' + b.course).includes(q)))
            })).filter(g => g.items.length);
            $('.aud-b-list').innerHTML = groups.length ? groups.map(g => `
                <div class="px-4 pt-3 pb-1 text-[11px] font-semibold uppercase tracking-wide text-slate-400 bg-white dark:bg-slate-900 sticky top-0">${esc(g.c.name)}</div>
                ${g.items.map(b => {
                    const pick = sel.batches.find(x => x.id === b.id);
                    const mods = data.showModules ? modulesOf(b.id) : [];
                    const n = data.students.filter(s => s.batches.includes(b.id)).length;
                    return `<div class="flex flex-col sm:flex-row sm:items-center gap-2 px-4 py-2.5 border-t border-slate-100 dark:border-slate-800 ${pick ? 'bg-purple-50/60 dark:bg-purple-950/30' : 'hover:bg-slate-50 dark:hover:bg-slate-800/60'}">
                        <label class="flex items-center gap-3 flex-1 min-w-0 cursor-pointer">
                            <input type="checkbox" class="aud-b-check w-4 h-4 accent-[#7c3aed]" value="${esc(b.id)}" ${pick ? 'checked' : ''} ${ro ? 'disabled' : ''} />
                            <span class="min-w-0">
                                <span class="block text-sm text-slate-800 dark:text-slate-100 truncate">${esc(b.name)}${b.id === data.home ? ' <span class="ml-1 px-1.5 py-0.5 rounded-md text-[10px] font-semibold bg-purple-100 dark:bg-purple-900 text-[#7c3aed] dark:text-purple-300 align-middle">This classroom</span>' : ''}</span>
                                <span class="block text-xs text-slate-400">${n} student${n === 1 ? '' : 's'}</span>
                            </span>
                        </label>
                        ${pick && data.showModules ? `<select class="aud-b-module sm:w-56 w-full px-3 py-1.5 rounded-lg border border-slate-200 dark:border-slate-700 bg-white dark:bg-slate-900 text-sm text-slate-700 dark:text-slate-200 focus:outline-none focus:ring-2 focus:ring-[#7c3aed]/40" data-id="${esc(b.id)}" aria-label="Module in ${esc(b.name)}" ${ro ? 'disabled' : ''}>
                            <option value="">General (no module)</option>
                            ${mods.map(m => `<option value="${esc(m.id)}" ${m.id === pick.moduleId ? 'selected' : ''}>${esc(m.name)}</option>`).join('')}
                        </select>` : ''}
                    </div>`;
                }).join('')}`).join('')
                : '<p class="p-4 text-sm text-slate-400">No batches match.</p>';
            const c = sel.batches.length;
            $('.aud-b-count').textContent = c ? `${c} batch${c === 1 ? '' : 'es'} selected` : 'No batch selected yet';
            renderRoster();
            save();
        }

        $('.aud-b-list').addEventListener('change', e => {
            if (e.target.classList.contains('aud-b-check')) {
                const id = e.target.value;
                if (e.target.checked) { if (!picked().has(id)) sel.batches.push({ id, moduleId: '' }); }
                else sel.batches = sel.batches.filter(b => b.id !== id);
                field.dataset.touched = '1';
                renderBatches();
            } else if (e.target.classList.contains('aud-b-module')) {
                const b = sel.batches.find(x => x.id === e.target.dataset.id);
                if (b) b.moduleId = e.target.value;
                save();
            }
        });
        $('.aud-b-search').addEventListener('input', renderBatches);
        $('.aud-b-clear').addEventListener('click', () => { if (ro) return; sel.batches = []; field.dataset.touched = '1'; renderBatches(); });

        // ----- roster (only selected students of the chosen batches) -----
        function renderRoster() {
            const wrap = $('.aud-narrow-wrap');
            wrap.classList.toggle('hidden', sel.batches.length === 0);
            root.querySelectorAll('.aud-narrow').forEach(r => { r.checked = (r.value === 'some') === !!sel.narrow; r.disabled = ro; });
            $('.aud-roster').classList.toggle('hidden', !sel.narrow);
            if (!sel.narrow) return;
            const q = norm($('.aud-r-search').value).trim();
            const html = sel.batches.map(p => {
                const b = batchById[p.id]; if (!b) return '';
                const all = data.students.filter(s => s.batches.includes(p.id));
                const list = all.filter(s => !q || norm(s.name + ' ' + s.email).includes(q));
                const allOn = all.length > 0 && all.every(s => chosen.has(s.id));
                return `<div>
                    <div class="flex items-center justify-between gap-2 px-4 py-2 bg-slate-50 dark:bg-slate-800/60 border-t border-slate-100 dark:border-slate-700 sticky top-0">
                        <span class="text-xs font-semibold text-slate-600 dark:text-slate-300 truncate">${esc(b.name)} <span class="font-normal text-slate-400">· ${esc(b.course)}</span></span>
                        ${all.length && !ro ? `<button type="button" class="aud-r-batchall text-xs font-medium text-[#7c3aed] dark:text-purple-300 hover:underline flex-shrink-0" data-id="${esc(p.id)}">${allOn ? 'Clear this batch' : 'Select all in this batch'}</button>` : ''}
                    </div>
                    ${list.length ? list.map(s => `<label class="flex items-center gap-3 px-4 py-2 cursor-pointer hover:bg-slate-50 dark:hover:bg-slate-800/60">
                        <input type="checkbox" class="aud-r-check w-4 h-4 accent-[#7c3aed]" value="${esc(s.id)}" ${chosen.has(s.id) ? 'checked' : ''} ${ro ? 'disabled' : ''} />
                        <span class="min-w-0"><span class="block text-sm text-slate-800 dark:text-slate-100 truncate">${esc(s.name)}</span><span class="block text-xs text-slate-400 truncate">${esc(s.email)}</span></span>
                    </label>`).join('') : `<p class="px-4 py-2 text-xs text-slate-400">${all.length ? 'No students match.' : 'No students registered in this batch.'}</p>`}
                </div>`;
            }).join('');
            $('.aud-r-list').innerHTML = html;
            $('.aud-r-count').textContent = rosterChosen().length;
        }
        const rosterIds = () => new Set(data.students.filter(s => s.batches.some(b => picked().has(b))).map(s => s.id));
        const rosterChosen = () => { const r = rosterIds(); return [...chosen].filter(id => r.has(id)); };

        root.querySelectorAll('.aud-narrow').forEach(r => r.addEventListener('change', () => { sel.narrow = r.value === 'some' && r.checked; renderRoster(); save(); }));
        $('.aud-r-search').addEventListener('input', renderRoster);
        $('.aud-r-list').addEventListener('change', e => {
            if (!e.target.classList.contains('aud-r-check')) return;
            // the same student may show under two batches -- keep them in step
            e.target.checked ? chosen.add(e.target.value) : chosen.delete(e.target.value);
            renderRoster(); save();
        });
        $('.aud-r-list').addEventListener('click', e => {
            const b = e.target.closest('.aud-r-batchall'); if (!b) return;
            const ids = data.students.filter(s => s.batches.includes(b.dataset.id)).map(s => s.id);
            const allOn = ids.every(id => chosen.has(id));
            ids.forEach(id => allOn ? chosen.delete(id) : chosen.add(id));
            renderRoster(); save();
        });

        // ----- specific students pane -----
        const sCourse = Combo($('[data-role="s-course"]'), 'Course — type to search', () => { refreshBatchFilter(); renderStudents(); });
        const sBatch = Combo($('[data-role="s-batch"]'), 'Batch — type to search', renderStudents);
        sCourse.setOptions(courses.map(c => ({ value: c.id, label: c.name })));
        function refreshBatchFilter() {
            sBatch.setOptions(data.batches.filter(b => !sCourse.value || b.courseId === sCourse.value)
                .map(b => ({ value: b.id, label: b.name, sub: b.course })));
        }
        refreshBatchFilter();
        let shownStudents = [];
        function renderStudents() {
            const q = norm($('.aud-s-search').value).trim();
            const courseBatches = sCourse.value ? new Set(data.batches.filter(b => b.courseId === sCourse.value).map(b => b.id)) : null;
            shownStudents = data.students.filter(s =>
                (!courseBatches || s.batches.some(b => courseBatches.has(b))) &&
                (!sBatch.value || s.batches.includes(sBatch.value)) &&
                (!q || norm(s.name + ' ' + s.email).includes(q)));
            const batchNames = s => s.batches.map(id => batchById[id]?.name).filter(Boolean);
            $('.aud-s-list').innerHTML = shownStudents.length ? shownStudents.slice(0, 400).map(s => {
                const bn = batchNames(s);
                return `<label class="flex items-center gap-3 px-4 py-2 cursor-pointer hover:bg-slate-50 dark:hover:bg-slate-800/60">
                    <input type="checkbox" class="aud-s-check w-4 h-4 accent-[#7c3aed]" value="${esc(s.id)}" ${chosen.has(s.id) ? 'checked' : ''} ${ro ? 'disabled' : ''} />
                    <span class="w-7 h-7 rounded-full bg-purple-50 dark:bg-purple-950 text-[#7c3aed] dark:text-purple-300 text-xs font-semibold flex items-center justify-center flex-shrink-0">${esc((s.name || '?')[0].toUpperCase())}</span>
                    <span class="min-w-0 flex-1"><span class="block text-sm text-slate-800 dark:text-slate-100 truncate">${esc(s.name)}</span><span class="block text-xs text-slate-400 truncate">${esc(s.email)}${bn.length ? ' · ' + esc(bn.join(', ')) : ' · no batch'}</span></span>
                </label>`;
            }).join('') + (shownStudents.length > 400 ? `<p class="px-4 py-2 text-xs text-slate-400">Showing the first 400 — search or filter to narrow.</p>` : '')
                : '<p class="p-4 text-sm text-slate-400">No students match these filters.</p>';
            $('.aud-s-shown').textContent = `${shownStudents.length} student${shownStudents.length === 1 ? '' : 's'} shown`;
            renderChips();
        }
        function renderChips() {
            $('.aud-s-count').textContent = chosen.size;
            const byId = Object.fromEntries(data.students.map(s => [s.id, s]));
            $('.aud-s-chips').innerHTML = [...chosen].filter(id => byId[id]).slice(0, 60).map(id =>
                `<button type="button" class="aud-chip inline-flex items-center gap-1 px-2.5 py-1 rounded-full text-xs font-medium bg-purple-50 dark:bg-purple-950 text-[#7c3aed] dark:text-purple-300 hover:bg-purple-100 dark:hover:bg-purple-900" data-id="${esc(id)}" title="Remove" ${ro ? 'disabled' : ''}>${esc(byId[id].name)} <span aria-hidden="true">×</span></button>`).join('')
                + (chosen.size > 60 ? `<span class="text-xs text-slate-400 self-center">+${chosen.size - 60} more</span>` : '');
        }
        $('.aud-s-search').addEventListener('input', renderStudents);
        $('.aud-s-list').addEventListener('change', e => {
            if (!e.target.classList.contains('aud-s-check')) return;
            e.target.checked ? chosen.add(e.target.value) : chosen.delete(e.target.value);
            renderChips(); save();
        });
        $('.aud-s-chips').addEventListener('click', e => {
            const c = e.target.closest('.aud-chip'); if (!c || ro) return;
            chosen.delete(c.dataset.id); renderStudents(); save();
        });
        $('.aud-s-all').addEventListener('click', () => { if (ro) return; shownStudents.forEach(s => chosen.add(s.id)); renderStudents(); save(); });
        $('.aud-s-none').addEventListener('click', () => { if (ro) return; chosen.clear(); renderStudents(); save(); });

        // ----- mode + value -----
        function setMode(m) {
            sel.mode = m === 'students' ? 'students' : 'batches';
            root.querySelectorAll('.aud-mode').forEach(r => { r.checked = r.value === sel.mode; r.disabled = ro; });
            paneB.classList.toggle('hidden', sel.mode !== 'batches');
            paneS.classList.toggle('hidden', sel.mode !== 'students');
            if (sel.mode === 'students') renderStudents(); else renderBatches();
            save();
        }
        root.querySelectorAll('.aud-mode').forEach(r => r.addEventListener('change', () => r.checked && setMode(r.value)));

        function summary() {
            if (sel.mode === 'students') {
                const n = chosen.size;
                return n ? `${n} student${n === 1 ? '' : 's'} will get this ${noun}.` : `Pick the students who should get this ${noun}.`;
            }
            const b = sel.batches.length;
            if (!b) return `Choose at least one batch.`;
            const people = sel.narrow ? rosterChosen().length : rosterIds().size;
            return `${people} student${people === 1 ? '' : 's'} in ${b} batch${b === 1 ? '' : 'es'} will get this ${noun}.`;
        }
        function save() {
            const out = {
                mode: sel.mode,
                batches: sel.mode === 'batches' ? sel.batches : [],
                narrow: sel.mode === 'batches' && !!sel.narrow,
                students: sel.mode === 'students' ? [...chosen] : (sel.narrow ? rosterChosen() : [])
            };
            field.value = JSON.stringify(out);
            $('.aud-summary').innerHTML = '<i data-lucide="info" class="w-3.5 h-3.5"></i> ' + esc(summary());
            icons();
        }

        // Block submit with a clear message instead of a server round trip.
        const form = root.closest('form');
        if (form && !ro) form.addEventListener('submit', e => {
            const v = JSON.parse(field.value);
            const msg = v.mode === 'students' ? (v.students.length ? '' : 'Pick at least one student.')
                : !v.batches.length ? 'Choose at least one batch.'
                : v.narrow && !v.students.length ? 'Tick at least one student, or choose “Everyone in these batches”.' : '';
            if (msg) {
                e.preventDefault(); e.stopImmediatePropagation();
                if (window.showToast) window.showToast(msg, 'error'); else alert(msg);
                root.scrollIntoView({ behavior: 'smooth', block: 'center' });
            }
        }, true);

        // For modal forms that are refilled per edit: load another selection.
        root.audienceSet = s => {
            s = s || {};
            sel.mode = s.mode === 'students' ? 'students' : 'batches';
            sel.batches = (s.batches || []).map(b => ({ id: b.id, moduleId: b.moduleId || '' })).filter(b => batchById[b.id]);
            sel.narrow = !!s.narrow;
            chosen.clear(); (s.students || []).forEach(id => chosen.add(id));
            root.querySelectorAll('input[type=search]').forEach(i => i.value = '');
            bCourse.value = ''; sCourse.value = ''; sBatch.value = ''; refreshBatchFilter();
            renderBatches();   // redraw the (maybe hidden) batch list too
            setMode(sel.mode);
        };

        setMode(sel.mode);
        icons();
    }

    function boot() { document.querySelectorAll('.aud-picker:not([data-ready])').forEach(r => { r.dataset.ready = '1'; init(r); }); }
    window.initAudiencePickers = boot;
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', boot); else boot();
})();
