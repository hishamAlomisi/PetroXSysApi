/* Daily pump sales. Baselines come from the API; shared mutations preserve request identity. */
(() => {
    'use strict';
    const SCALE = 10000n, ROW_LIMIT = 9999999999999n * SCALE, MONEY_LIMIT = 9999999999999999999n * SCALE;
    const paymentKinds = [{ kind: 'cash', title: 'النقد', accounts: 'cashAccounts' }, { kind: 'bank', title: 'البنوك والمحافظ', accounts: 'bankAccounts' }, { kind: 'credit', title: 'الآجل', accounts: 'creditAccounts' }];
    const exact = (value, key) => String(value[`${key}Text`] ?? value[key] ?? '0');
    const normalize = value => String(value).trim().replace(/[٠-٩۰-۹]/g, x => String(x.charCodeAt(0) >= 1776 ? x.charCodeAt(0) - 1776 : x.charCodeAt(0) - 1632)).replace(/٫/g, '.').replace(/٬/g, '');
    function decimal(value, limit = MONEY_LIMIT, allowNegative = false) {
        let text = normalize(value);
        if (!text) return null;
        const negative = allowNegative && text.startsWith('-');
        if (negative) text = text.slice(1);
        if (text.includes(',')) {
            if (!/^\d{1,3}(,\d{3})+(\.\d{0,4})?$/.test(text)) throw new Error('اكتب رقماً حتى أربع خانات عشرية.');
            text = text.replace(/,/g, '');
        }
        if (!/^(\d+(\.\d{0,4})?|\.\d{1,4})$/.test(text)) throw new Error('اكتب رقماً غير سالب حتى أربع خانات عشرية.');
        const [whole, fraction = ''] = text.split('.');
        const value4 = BigInt(whole || '0') * SCALE + BigInt(fraction.padEnd(4, '0'));
        if (value4 > limit) throw new Error('الرقم أكبر من الحد المسموح.');
        return negative ? -value4 : value4;
    }
    function text4(value) {
        const negative = value < 0n, absolute = negative ? -value : value;
        const fraction = String(absolute % SCALE).padStart(4, '0').replace(/0+$/, '');
        return `${negative ? '-' : ''}${absolute / SCALE}${fraction ? '.' + fraction : ''}`;
    }
    function display(value) {
        return window.PetroXWorkbench.decimalText(text4(value));
    }
    function roundedDivide(value, divisor) { return (value + divisor / 2n) / divisor; }
    const attr = (node, key, value) => { node.setAttribute(key, value); return node; };
    const accounts = values => (values || []).map(a => ({ ...a, accountName: a.name ?? a.accountName, accountNumber: a.number ?? a.accountNumber }));
    function markInvalid(node, message) { node.setAttribute('aria-invalid', message ? 'true' : 'false'); node.title = message || ''; }
    function locked(screen) { return Boolean(screen.saving || screen.sales.loadingEditor); }
    function demandIdle(screen) { if (locked(screen)) throw new Error('انتظر حسم العملية المعلقة قبل تغيير الفاتورة.'); }
    function permission(screen, operation) { return Boolean(screen.sales.lookups?.permissions?.[operation]); }
    function action(screen, label, icon, name, callback, attrs = {}) {
        const node = ['previous', 'next'].includes(icon)
            ? screen.sales.ctx.element('button', { type: 'button', class: 'action-button', text: label, onclick: () => screen.sales.ctx.guard(callback), ...attrs })
            : screen.sales.ctx.button(label, icon, callback, attrs);
        attr(node, 'data-sales-action', name); return node;
    }
    function change(screen) {
        const s = screen.sales;
        s.dirty = true; s.revision++; s.preview = null;
        if (!s.stale) s.status.textContent = ''; calculate(screen); applyLock(screen);
    }
    function inputAmount(input) {
        return input.value === input.displayedAmount ? input.rawAmount : input.value;
    }
    function numeric(screen, value, attrs = {}) {
        const input = screen.sales.ctx.element('input', { type: 'text', inputMode: 'decimal', dir: 'ltr', autocomplete: 'off', maxlength: 40, ...attrs,
            oninput: () => { input.displayedAmount = null; change(screen); } });
        function present(raw) {
            input.rawAmount = raw;
            input.displayedAmount = raw === '' ? '' : window.PetroXWorkbench.decimalText(raw);
            input.value = input.displayedAmount;
        }
        present(String(value ?? ''));
        input.addEventListener('focus', () => { input.value = inputAmount(input).replace(/,/g, ''); input.displayedAmount = null; });
        input.addEventListener('blur', () => {
            try { const n = decimal(inputAmount(input)); if (n != null) present(text4(n)); }
            catch { /* Keep invalid input available for correction. */ }
        });
        return input;
    }
    function init(screen, ctx) {
        if (screen.sales) return;
        const e = ctx.element;
        screen.sales = { ctx, lookups: null, dirty: false, editing: null, readOnly: false, editorReady: false, needsDraft: false, pending: false, workerFilter: '', revision: 0, listSequence: 0, editorSequence: 0, loadingEditor: false, rows: [], payments: [], page: 1, recordItems: [] };
        const s = screen.sales;
        screen.node.classList.add('daily-sales-screen');
        s.titleText = e('span', { class: 'frame-tab-detail', text: 'إدخال سريع' }); s.title = e('div', { 'aria-label': 'فاتورة البيع اليومي' });
        s.editorTab = action(screen, 'الفاتورة', 'edit', 'editor', () => setTab(screen, 'editor'), { 'aria-label': 'الفاتورة' }); s.editorTab.append(s.titleText);
        s.recordsTab = action(screen, 'عرض الفواتير', 'folder', 'records', () => setTab(screen, 'records'), { 'aria-label': 'عرض الفواتير' });
        s.tabs = e('div', { class: 'report-tabs', role: 'tablist', 'aria-label': 'المبيعات اليومية' }, [s.editorTab, s.recordsTab]);
        s.status = e('p', { class: 'sales-status muted', role: 'status', 'aria-live': 'polite' });
        s.editor = e('div', { class: 'sales-editor', id: 'daily-sales-editor-panel', role: 'tabpanel' });
        s.summary = e('div', { class: 'sales-summary', 'aria-live': 'polite' });
        s.materials = e('div', { class: 'sales-material-totals' });
        s.pumps = e('div', { class: 'sales-pumps' });
        s.paymentsNode = e('div', { class: 'sales-payments' });
        s.header = e('div', { class: 'form-grid sales-header' });
        s.differenceHost = e('div', { class: 'sales-difference' });
        s.save = action(screen, 'حفظ الفاتورة', 'save', 'save', () => save(screen), { class: 'action-button primary' });
        s.previewButton = action(screen, 'مراجعة الحساب', 'chart', 'preview', () => preview(screen));
        s.reload = action(screen, 'تحديث القراءات السابقة', 'refresh', 'reload', () => freshDraft(screen, s.inputs?.date.value || ctx.today()));
        s.newButton = action(screen, 'جديد', 'new', 'new', () => freshDraft(screen, ctx.today(), s.inputs?.worker.value || ''));
        s.printEditor = action(screen, 'طباعة', 'print', 'print', () => print(screen, s.editing.entryId));
        s.actions = e('div', { class: 'screen-actions sales-actions' }, [s.newButton, s.save, s.previewButton, s.reload, s.printEditor]);
        s.commandBar = e('div', { class: 'sales-command-bar' }, [s.actions]);
        s.paymentHost = e('div', { hidden: true }, [s.paymentsNode, s.differenceHost]);
        s.details = e('div', { class: 'sales-invoice-details', hidden: true }, [s.pumps, s.materials, s.paymentHost]);
        s.body = e('div', { class: 'sales-entry-body' }, [s.details]);
        s.frame = e('div', { class: 'sales-input-frame receipt-inline-host' }, [s.title, s.header, s.commandBar]);
        s.title.classList.add('receipt-screen-heading'); window.PetroXWebFields.foldSection(s.frame, s.title, [s.header, s.commandBar]);
        s.editor.append(s.frame, s.status, s.summary, s.body);
        s.records = e('div', { class: 'sales-list', id: 'daily-sales-records-panel', role: 'tabpanel', hidden: true });
        s.editorTab.setAttribute('aria-controls', s.editor.id); s.recordsTab.setAttribute('aria-controls', s.records.id);
        s.filterMode = ctx.select([{ id: 'day', name: 'خلال يوم' }, { id: 'range', name: 'خلال الفترة' }, { id: 'all', name: 'كل الفواتير' }], 'day', { 'data-sales-filter': 'mode', onchange: () => syncFilters(screen) });
        s.from = ctx.dateInput(ctx.today(), { 'data-sales-filter': 'from' }); s.to = ctx.dateInput(ctx.today(), { 'data-sales-filter': 'to' });
        s.fromField = ctx.field('التاريخ', s.from); s.toField = ctx.field('إلى', s.to);
        const mineLabel = ctx.checkbox('فواتيري فقط', false, { 'data-sales-filter': 'mine' }); s.mine = mineLabel.querySelector('input');
        s.filterButton = action(screen, 'عرض', 'search', 'filter', async () => { s.page = 1; await loadList(screen); });
        s.listStatus = e('p', { class: 'muted', role: 'status', 'aria-live': 'polite' });
        s.listBody = e('div', { class: 'table-scroll sales-list-body' });
        s.lastPageNumber = 1;
        s.firstPage = action(screen, 'الأولى', 'previous', 'first-page', async () => { if (s.page > 1) { s.page = 1; await loadList(screen); } });
        s.previousPage = action(screen, 'السابق', 'previous', 'previous-page', async () => { if (s.page > 1) { s.page--; await loadList(screen); } });
        s.nextPage = action(screen, 'التالي', 'next', 'next-page', async () => { if (s.hasMore) { s.page++; await loadList(screen); } });
        s.lastPage = action(screen, 'الأخيرة', 'next', 'last-page', async () => { if (s.page < s.lastPageNumber) { s.page = s.lastPageNumber; await loadList(screen); } });
        s.pageInput = e('input', { type: 'number', min: 1, max: 1, value: 1, 'aria-label': 'رقم الصفحة', onchange: () => s.ctx.guard(async () => {
            const page = Number(s.pageInput.value);
            if (!Number.isSafeInteger(page) || page < 1 || page > s.lastPageNumber) { s.pageInput.value = s.page; return; }
            s.page = page; await loadList(screen);
        }) });
        s.pageLabel = e('span', { class: 'muted' });
        s.recordsHeading = e('div', { class: 'receipt-screen-heading', 'aria-label': 'عرض الفواتير' });
        s.recordPeriod = window.PetroXWebFields.datePeriod(s.filterMode, s.fromField, s.toField);
        const recordsFields = e('div', { class: 'report-filters record-filter-row' }, [s.recordPeriod, mineLabel, s.filterButton]);
        s.recordsFrame = e('div', { class: 'receipt-inline-host' }, [s.recordsHeading, recordsFields]); window.PetroXWebFields.foldSection(s.recordsFrame, s.recordsHeading, [recordsFields]);
        s.records.append(window.PetroXWebFields.recordsHeader(s.recordsFrame, window.PetroXWebFields.recordPager(e('div', { class: 'pager' }), [s.firstPage, s.previousPage, s.pageInput, s.pageLabel, s.nextPage, s.lastPage])), s.listStatus, s.listBody);
        screen.node.append(s.editor, s.records);
        syncFilters(screen); setTab(screen, 'editor'); applyLock(screen);
    }
    function setTab(screen, tab) {
        const s = screen.sales; s.tab = tab;
        const focused = document.activeElement;
        s.editor.hidden = tab !== 'editor'; s.records.hidden = tab !== 'records';
        window.PetroXWebFields.mountTitleTabs(tab === 'editor' ? s.title : s.recordsHeading, s.tabs);
        window.PetroXWebFields.selectTitleTab(s.tabs, tab === 'editor' ? s.editorTab : s.recordsTab);
        s.editor.setAttribute('aria-labelledby', s.editorTab.id); s.records.setAttribute('aria-labelledby', s.recordsTab.id);
        if (focused === s.editorTab || focused === s.recordsTab) focused.focus({ preventScroll: true });
    }
    function syncFilters(screen) {
        const s = screen.sales, mode = s.filterMode.value;
        s.fromField.hidden = mode === 'all'; s.toField.hidden = mode !== 'range';
        s.fromField.input.setAttribute('aria-label', mode === 'range' ? 'تاريخ بداية العرض' : 'تاريخ العرض');
        s.toField.input.setAttribute('aria-label', 'تاريخ نهاية العرض');
    }
    async function load(screen) {
        const s = screen.sales;
        if (!s) throw new Error('شاشة المبيعات غير مهيأة.');
        if (s.loadPromise) return s.loadPromise;
        s.loadPromise = (async () => {
            if (!s.lookups) s.lookups = await s.ctx.api('daily-sales/lookups');
            if (!s.inputs && !s.editorReady) {
                renderEditor(screen, { date: s.ctx.today(), currencyId: s.lookups.currencies[0]?.id, workTimeId: s.lookups.workTimes[0]?.id, notes: '', rows: [], payments: [] });
                s.status.textContent = 'اضغط «جديد» لإظهار جدول جميع المضخات وإدخال قراءاتها الحالية.';
            }
            const tasks = [loadList(screen)];
            if ((s.needsDraft || (s.editorReady && !s.editing && !s.dirty)) && !screen.saving && !s.paymentDialog?.open) {
                const date = s.needsDraft ? s.ctx.today() : (s.inputs?.date.value || s.ctx.today());
                tasks.push(fetchDraft(screen, date));
            }
            const results = await Promise.allSettled(tasks);
            const failure = results.find(r => r.status === 'rejected'); if (failure) throw failure.reason;
            applyLock(screen);
        })();
        try { await s.loadPromise; } finally { s.loadPromise = null; }
    }
    async function fetchDraft(screen, date, workerFilter = screen.sales.workerFilter) {
        const s = screen.sales, sequence = ++s.editorSequence;
        s.loadingEditor = true; applyLock(screen);
        try {
            const draft = await s.ctx.api(`daily-sales/draft?date=${encodeURIComponent(date)}`);
            if (sequence !== s.editorSequence) return;
            s.workerFilter = workerFilter; s.draft = draft; s.editing = null; s.readOnly = !permission(screen, 'canAdd'); s.editorReady = true; s.needsDraft = false; s.stale = false;
            renderEditor(screen, { date: draft.date, currencyId: s.lookups.currencies[0]?.id, workTimeId: s.lookups.workTimes[0]?.id, notes: '', rows: draft.rows, payments: [] });
            s.titleText.textContent = `فاتورة جديدة · الرقم التالي ${draft.nextNumber}`;
            draftStatus(screen);
        } finally { if (sequence === s.editorSequence) { s.loadingEditor = false; applyLock(screen); } }
    }
    async function discard(screen) {
        demandIdle(screen);
        return !screen.sales.dirty || await screen.sales.ctx.confirm('توجد بيانات غير محفوظة. هل تريد تركها وفتح قراءات جديدة؟');
    }
    async function freshDraft(screen, date, workerFilter = screen.sales.workerFilter) {
        const s = screen.sales;
        if (!permission(screen, 'canAdd')) throw new Error('ليس لديك صلاحية إضافة فاتورة.');
        if (!await discard(screen)) return;
        await fetchDraft(screen, date, workerFilter); setTab(screen, 'editor');
        s.body.scrollTop = 0; s.pumps.scrollTop = 0; s.pumps.scrollLeft = 0;
        s.rows[0]?.current.focus({ preventScroll: true });
    }
    function draftStatus(screen) {
        const s = screen.sales;
        s.status.textContent = s.readOnly ? 'ليس لديك صلاحية إضافة فاتورة. يمكنك عرض الفواتير السابقة.' : s.workerFilter ? `ظهرت المضخات المرتبطة بالعامل المحدد (${s.rows.length}). أدخل القراءة الحالية مباشرة في الجدول.` : `ظهرت جميع المضخات (${s.rows.length}). أدخل القراءة الحالية مباشرة في الجدول؛ اترك المضخات التي ليس بها بيع فارغة.`;
    }
    function selectWorker(screen) {
        const s = screen.sales; demandIdle(screen);
        if (!s.editorReady) return;
        if (s.dirty || s.editing) { s.status.textContent = 'سيطبّق اختيار العامل عند النقر على «جديد». ستبقى بيانات الفاتورة الحالية كما هي.'; return; }
        s.workerFilter = s.inputs.worker.value;
        renderPumps(screen, s.draft.rows); calculate(screen); applyLock(screen); draftStatus(screen);
    }
    function renderEditor(screen, data) {
        const s = screen.sales, { element: e, field, select, accountSelect, dateInput } = s.ctx;
        s.dirty = false; s.revision++; s.preview = null; s.rows = []; s.payments = [];
        const date = dateInput(data.date, { 'data-sales-field': 'date', onchange: () => s.ctx.guard(async () => {
            const requested = date.value; date.value = s.baselineDate;
            if (s.editing) { date.value = requested; change(screen); return; }
            if (requested && requested !== s.baselineDate) await freshDraft(screen, requested);
        }) });
        const currency = select([{ id: '', name: 'اختر العملة' }, ...s.lookups.currencies], data.currencyId, { 'data-sales-field': 'currency', onchange: () => change(screen) });
        const shift = select([{ id: '', name: 'اختر الوردية' }, ...s.lookups.workTimes], data.workTimeId, { 'data-sales-field': 'shift', onchange: () => change(screen) });
        const notes = e('textarea', { value: data.notes || '', rows: 2, maxlength: 100000, 'data-sales-field': 'notes', oninput: () => change(screen) });
        const workerOptions = new Map([...s.lookups.workers, ...(s.draft?.rows || []).flatMap(row => row.allowedWorkers || []), ...(data.rows || []).flatMap(row => row.allowedWorkers || [])].map(worker => [String(worker.id), worker]));
        const worker = select([{ id: '', name: 'كافة العمال' }, ...workerOptions.values()], s.editing ? '' : s.workerFilter, { 'data-sales-field': 'worker', onchange: () => s.ctx.guard(() => selectWorker(screen)) });
        s.inputs = { date, currency, shift, worker, notes }; s.baselineDate = data.date;
        s.header.replaceChildren(field('اسم العامل', worker), field('الوردية', shift), field('العملة', currency), field('التاريخ', date), field('ملاحظات الفاتورة', notes, { class: 'field wide' }));
        renderPumps(screen, data.rows || []);
        renderPayments(screen, data);
        calculate(screen); applyLock(screen);
    }
    function renderPumps(screen, rows) {
        const s = screen.sales, { element: e, select } = s.ctx;
        s.rows = [];
        const columns = ['المضخة', 'المادة', 'القراءة السابقة', 'القراءة الحالية', 'الأمانات', 'الكمية المباعة', 'سعر اللتر', 'القيمة', 'العامل', 'المخزون المتاح'];
        const tbody = e('tbody');
        const table = e('table', { class: 'sales-pump-grid', 'aria-label': 'إدخال قراءات المضخات' }, [
            e('thead', {}, e('tr', {}, columns.map(text => e('th', { scope: 'col', text })))), tbody]);
        s.pumps.replaceChildren(table);
        const filtered = !s.editing && s.workerFilter;
        for (const row of rows.filter(row => !filtered || (row.allowedWorkers || []).some(worker => String(worker.id) === s.workerFilter))) {
            const model = { baseline: { ...row }, current: numeric(screen, row.currentRead == null ? '' : exact(row, 'currentRead'), { 'data-sales-current': row.pumpId }),
                price: numeric(screen, exact(row, 'price'), { 'data-sales-price': row.pumpId }),
                worker: select([{ id: '', name: 'اختر العامل' }, ...(row.allowedWorkers || []), ...((row.workerId && !(row.allowedWorkers || []).some(w => w.id === row.workerId)) ? [{ id: row.workerId, name: `${row.workerName || 'العامل المحفوظ'} (لم يعد مرتبطاً بالمضخة)` }] : [])], filtered ? s.workerFilter : row.workerId, { 'data-sales-worker': row.pumpId, onchange: () => change(screen) }) };
            const previous = e('input', { type: 'text', value: display(decimal(exact(row, 'previousRead'), ROW_LIMIT) || 0n), readOnly: true, dir: 'ltr', 'data-sales-previous': row.pumpId });
            const amanat = e('input', { type: 'text', value: display(decimal(exact(row, 'amanat'), ROW_LIMIT) || 0n), readOnly: true, dir: 'ltr', 'data-sales-amanat': row.pumpId });
            model.quantity = e('strong', { text: '—', 'data-sales-quantity': row.pumpId }); model.amount = e('strong', { text: '—', 'data-sales-row-total': row.pumpId });
            model.warning = e('p', { class: 'sales-row-warning', role: 'status' });
            for (const [control, label] of [[previous, columns[2]], [model.current, columns[3]], [amanat, columns[4]], [model.price, columns[6]], [model.worker, columns[8]]]) {
                attr(control, 'aria-label', `${label} · ${row.pumpName}`);
            }
            model.current.setAttribute('aria-describedby', `sales-warning-${row.pumpId}`);
            model.warning.id = `sales-warning-${row.pumpId}`;
            for (const [control, key] of [[model.current, 'current'], [model.price, 'price']]) control.addEventListener('keydown', event => {
                if (event.isComposing || event.ctrlKey || event.altKey || event.metaKey || !['Enter', 'ArrowDown', 'ArrowUp'].includes(event.key)) return;
                const step = event.key === 'ArrowUp' || event.key === 'Enter' && event.shiftKey ? -1 : 1;
                const index = s.rows.indexOf(model), target = s.rows[index + step]?.[key];
                event.preventDefault();
                if (target && !target.disabled) { target.focus(); target.select(); }
            });
            const values = [e('div', {}, [e('strong', { text: row.pumpName }), model.warning]), row.materialName, previous, model.current, amanat, model.quantity, model.price, model.amount, model.worker, display(decimal(exact(row, 'availableStock'), ROW_LIMIT, true) || 0n)];
            model.node = e('tr', { 'data-sales-pump': row.pumpId }, values.map((value, i) => e('td', { class: [3, 6, 8].includes(i) ? 'sales-editable-cell' : 'sales-baseline-cell' }, value)));
            s.rows.push(model); tbody.append(model.node);
        }
        if (!s.rows.length) tbody.append(e('tr', {}, e('td', { colSpan: columns.length, class: 'empty-state', text: filtered ? 'لا توجد مضخات مرتبطة بالعامل المحدد.' : 'لا توجد مضخات مهيأة للبيع. راجع ربط المضخات بالمواد والعمال.' })));
    }
    function renderPayments(screen, data) {
        const s = screen.sales, { element: e, field, accountSelect } = s.ctx;
        s.payments = []; s.paymentsNode.replaceChildren(); s.paymentGroups = new Map();
        for (const config of paymentKinds) {
            const lines = e('tbody', { class: 'sales-payment-lines' }), add = action(screen, 'إضافة مبلغ', 'new', `add-${config.kind}`, () => { demandIdle(screen); addPayment(screen, config, {}); change(screen); });
            const table = e('table', { class: 'distribution-grid payment-distribution-grid' }, [e('thead', {}, e('tr', {}, ['الحساب', 'المبلغ', 'البيان', ''].map(text => e('th', { scope: 'col', text })))), lines]);
            const node = e('section', { class: 'sales-payment-group', 'data-sales-payment-kind': config.kind }, [e('h4', { text: config.title }), table, add]);
            s.paymentGroups.set(config.kind, { ...config, lines, add, node }); s.paymentsNode.append(node);
            const existing = (data.payments || []).filter(p => p.kind === config.kind);
            for (const payment of existing.length ? existing : [{}]) addPayment(screen, config, payment);
        }
        s.inputs.difference = accountSelect(accounts(s.lookups.differenceAccounts), data.differenceAccountId, `sales-difference-${screen.key || 'daily'}`);
        attr(s.inputs.difference, 'data-sales-field', 'difference'); s.inputs.difference.addEventListener('change', () => change(screen));
        s.differenceHelp = e('p', { class: 'muted' });
        s.differenceHost.replaceChildren(field('حساب الزيادة أو العجز', s.inputs.difference), s.differenceHelp);
    }
    function openPayments(screen, saveOnAccept = false) {
        const s = screen.sales, e = s.ctx.element; demandIdle(screen);
        if (!s.editorReady) throw new Error('اضغط جديد أو افتح فاتورة أولاً.');
        if (s.paymentDialog?.open) return;
        const snapshot = { payments: s.payments.map(line => ({ kind: line.kind, accountId: line.account.value, amount: inputAmount(line.amount), notes: line.notes.value })), differenceAccountId: s.inputs.difference.value, dirty: s.dirty, preview: s.preview };
        const tabs = e('div', { class: 'distribution-tabs', role: 'tablist', 'aria-label': 'طرق التدفيع' });
        const selectTab = kind => {
            s.paymentTab = kind;
            for (const group of s.paymentGroups.values()) group.node.hidden = group.kind !== kind;
            window.PetroXWebFields.selectTitleTab(tabs, [...tabs.children].find(node => node.dataset.salesPaymentTab === kind));
        };
        for (const config of paymentKinds) tabs.append(e('button', { type: 'button', role: 'tab', 'data-sales-payment-tab': config.kind, text: config.title, onclick: () => selectTab(config.kind) }));
        s.paymentSummary = e('div', { class: 'sales-summary distribution-totals' });
        s.differenceHost.hidden = saveOnAccept;
        const content = e('div', { class: 'payment-distribution-content' }, [s.paymentSummary, s.paymentsNode, s.differenceHost]);
        s.paymentDialog = window.PetroXWebFields.openEditorDialog({ title: 'توزيع تدفيع فاتورة البيع', titleTabs: tabs, content, owner: screen.node, trigger: s.save, className: 'payment-distribution-dialog', readOnly: s.readOnly,
            onAccept: async () => { paymentValues(screen, false); if (s.totals.remaining !== 0n) throw new Error('وزّع كامل مبلغ الفاتورة دون زيادة قبل حفظ التوزيع.'); s.inputs.difference.value = ''; if (saveOnAccept) await persistInvoice(screen); return true; },
            onClose: ({ accepted }) => {
                if (!accepted && !s.readOnly) { renderPayments(screen, snapshot); s.dirty = snapshot.dirty; s.preview = snapshot.preview; s.revision++; }
                s.paymentHost.append(s.paymentsNode, s.differenceHost); s.paymentDialog = null; s.paymentSummary = null;
                calculate(screen); if (!accepted && snapshot.preview) renderTotals(screen, snapshot.preview); applyLock(screen);
                if (accepted && s.needsDraft) s.ctx.guard(() => load(screen));
            } });
        s.paymentDialog.querySelector('[data-distribution-action="accept"]').textContent = saveOnAccept ? 'حفظ التوزيع والفاتورة' : 'اعتماد التوزيع';
        selectTab('cash'); calculate(screen); applyLock(screen);
    }
    function addPayment(screen, config, data) {
        const s = screen.sales, { element: e, accountSelect } = s.ctx;
        const line = { kind: config.kind, account: accountSelect(accounts(s.lookups[config.accounts]), data.accountId, `sales-payment-${crypto.randomUUID()}`),
            amount: numeric(screen, data.amount == null ? '' : exact(data, 'amount')),
            notes: e('input', { type: 'text', value: data.notes || '', maxlength: 4000, placeholder: 'بيان المبلغ', oninput: () => change(screen) }) };
        attr(line.account, 'data-sales-payment-field', 'account'); attr(line.amount, 'data-sales-payment-field', 'amount'); attr(line.notes, 'data-sales-payment-field', 'notes');
        line.account.input?.setAttribute('aria-label', 'الحساب'); attr(line.amount, 'aria-label', 'المبلغ'); attr(line.notes, 'aria-label', 'البيان');
        line.account.addEventListener('change', () => change(screen));
        line.remove = action(screen, '', 'delete', 'remove-payment', () => { demandIdle(screen); s.payments.splice(s.payments.indexOf(line), 1); line.node.remove(); change(screen); }, { class: 'sales-grid-remove', title: 'إزالة السجل', 'aria-label': 'إزالة السجل' });
        attr(line.remove, 'data-sales-payment-field', 'remove');
        line.suggestions = e('datalist', { id: `sales-notes-${crypto.randomUUID()}` }); line.notes.setAttribute('list', line.suggestions.id);
        line.node = e('tr', { class: 'sales-payment-line' }, [e('td', {}, line.account), e('td', {}, line.amount), e('td', {}, [line.notes, line.suggestions]), e('td', {}, line.remove)]);
        s.payments.push(line); s.paymentGroups.get(config.kind).lines.append(line.node);
    }
    function rowValue(row, validate = false) {
        if (!normalize(inputAmount(row.current))) { markInvalid(row.current, ''); row.warning.textContent = ''; row.quantity.textContent = '—'; row.amount.textContent = '—'; return null; }
        try {
            const current = decimal(inputAmount(row.current), ROW_LIMIT), previous = decimal(exact(row.baseline, 'previousRead'), ROW_LIMIT), amanat = decimal(exact(row.baseline, 'amanat'), ROW_LIMIT), price = decimal(inputAmount(row.price), ROW_LIMIT);
            if (price == null || price <= 0n) throw new Error('سعر اللتر يجب أن يكون أكبر من صفر.');
            const quantity = current - previous - amanat;
            if (quantity <= 0n) throw new Error('يجب أن تتجاوز القراءة الحالية القراءة السابقة والأمانات.');
            const amount = roundedDivide(quantity * price, SCALE);
            if (amount <= 0n || amount > MONEY_LIMIT) throw new Error('قيمة البيع خارج الحد المسموح.');
            markInvalid(row.current, ''); markInvalid(row.price, ''); row.warning.textContent = '';
            row.quantity.textContent = display(quantity); row.amount.textContent = display(amount);
            return { current, previous, amanat, price, quantity, amount, totalQuantity: current - previous };
        } catch (error) {
            markInvalid(row.current, error.message); row.warning.textContent = error.message; row.quantity.textContent = '—'; row.amount.textContent = '—';
            if (validate) { row.current.focus(); throw new Error(`${row.baseline.pumpName}: ${error.message}`); } return null;
        }
    }
    function calculate(screen) {
        const s = screen.sales; if (!s.inputs) return;
        let bill = 0n, pay = 0n, invalidRows = false;
        const materials = new Map(), byKind = new Map(paymentKinds.map(c => [c.kind, 0n]));
        for (const row of s.rows) {
            const value = rowValue(row); if (!value) { if (normalize(inputAmount(row.current))) invalidRows = true; continue; }
            bill += value.amount;
            const key = row.baseline.materialId;
            if (!materials.has(key)) materials.set(key, { name: row.baseline.materialName, quantity: 0n, amanat: 0n, totalQuantity: 0n, amount: 0n });
            const material = materials.get(key); for (const key of ['quantity', 'amanat', 'totalQuantity', 'amount']) material[key] += value[key];
        }
        for (const line of s.payments) {
            try {
                const amount = decimal(inputAmount(line.amount)) || 0n; pay += amount; byKind.set(line.kind, byKind.get(line.kind) + amount); markInvalid(line.amount, ''); updateSuggestions(screen, line, amount, materials);
            } catch (error) { markInvalid(line.amount, error.message); line.suggestions.replaceChildren(); }
        }
        s.totals = { bill, pay, remaining: bill - pay }; s.paymentTotals = byKind; s.materialValues = materials;
        renderTotals(screen, s.preview || null);
        const e = s.ctx.element;
        s.materials.replaceChildren();
        if (materials.size) s.materials.append(e('div', { class: 'table-scroll' }, [e('table', {}, [e('thead', {}, [e('tr', {}, ['المادة', 'المباع / لتر', 'الأمانات / لتر', 'إجمالي القراءة / لتر', 'القيمة'].map(t => e('th', { text: t })))]),
            e('tbody', {}, [...materials.values()].map(m => e('tr', {}, [m.name, display(m.quantity), display(m.amanat), display(m.totalQuantity), display(m.amount)].map(t => e('td', { text: t })))))] )]));
        s.differenceHelp.textContent = s.totals.remaining === 0n ? 'توزيع المبلغ مكتمل.' : s.totals.remaining > 0n ? 'المبلغ غير الموزع عجز؛ اختر الحساب الذي يتحمله.' : 'المبالغ الموزعة تتجاوز الفاتورة؛ اختر حساب الزيادة.';
        s.inputs.difference.required = s.totals.remaining !== 0n;
        if (invalidRows) s.differenceHelp.textContent += ' راجع القراءات غير الصالحة؛ الإجمالي المعروض يشمل الصفوف الصالحة فقط.';
        for (const config of paymentKinds) {
            const group = s.paymentGroups.get(config.kind); group.node.querySelector('h4').textContent = `${config.title} · ${display(byKind.get(config.kind))}`;
        }
    }
    function renderTotals(screen, previewData) {
        const s = screen.sales, e = s.ctx.element;
        const totals = previewData ? [exact(previewData, 'billTotal'), exact(previewData, 'payAmount'), exact(previewData, 'remaining')].map(value => window.PetroXWorkbench.decimalText(value)) : [display(s.totals.bill), display(s.totals.pay), display(s.totals.remaining)];
        s.summary.replaceChildren(...['إجمالي المبيعات', 'المبلغ الموزع', 'المتبقي'].map((label, i) => e('div', { class: 'sales-summary-item' }, [e('span', { text: label }), e('strong', { text: totals[i], dir: 'ltr', 'data-sales-total': ['bill', 'pay', 'remaining'][i] })])));
        if (s.paymentSummary) s.paymentSummary.replaceChildren(...[['الفاتورة', totals[0]], ...paymentKinds.map(config => [config.title, display(s.paymentTotals.get(config.kind))]), ['المتبقي', totals[2]]].map(([label, text]) => e('div', { class: 'sales-summary-item' }, [e('span', { text: label }), e('strong', { text, dir: 'ltr' })])));
    }
    function updateSuggestions(screen, line, amount, materials) {
        const s = screen.sales, currency = s.lookups.currencies.find(c => String(c.id) === s.inputs.currency.value)?.name || '';
        const options = [];
        if (amount > 0n) for (const m of materials.values()) {
            const price = m.quantity > 0n ? roundedDivide(m.amount * SCALE, m.quantity) : 0n;
            if (price <= 0n) continue;
            const quantity = (amount * 100n / price); const quantityText = `${quantity / 100n}${quantity % 100n ? '.' + String(quantity % 100n).padStart(2, '0').replace(/0$/, '') : ''}`;
            options.push(s.ctx.element('option', { value: `مقابل بيع ${quantityText} لتر ${m.name} من سعر ${text4(price)}${currency ? ' ' + currency : ''}` }));
        }
        line.suggestions.replaceChildren(...options);
    }
    function invalid(node, message) { markInvalid(node, message); node.focus(); throw new Error(message); }
    function buildWrite(screen, forSave, skipPayments = false) {
        const s = screen.sales, inputs = s.inputs;
        if (!inputs || s.stale) throw new Error('حدّث القراءات السابقة قبل حفظ الفاتورة.');
        if (!inputs.date.value || !inputs.date.checkValidity()) invalid(inputs.date, 'حدد تاريخاً صحيحاً.');
        if (!s.lookups.currencies.some(c => String(c.id) === inputs.currency.value)) invalid(inputs.currency, 'اختر العملة.');
        if (!s.lookups.workTimes.some(c => String(c.id) === inputs.shift.value)) invalid(inputs.shift, 'اختر الوردية.');
        const rows = [];
        for (const row of s.rows) {
            const value = rowValue(row, true); if (!value) continue;
            if (!(row.baseline.allowedWorkers || []).some(w => String(w.id) === row.worker.value)) invalid(row.worker, `اختر عاملاً مرتبطاً بالمضخة ${row.baseline.pumpName}.`);
            rows.push({ pumpId: row.baseline.pumpId, materialId: row.baseline.materialId, workerId: Number(row.worker.value), previousRead: text4(value.previous), currentRead: text4(value.current), price: text4(value.price), amanat: text4(value.amanat) });
        }
        if (!rows.length) throw new Error('أدخل قراءة بيع في مضخة واحدة على الأقل.');
        if (rows.length > 200) throw new Error('الحد الأعلى 200 صف بيع.');
        const { payments, difference } = skipPayments ? { payments: [], difference: null } : paymentValues(screen, forSave);
        const body = { date: inputs.date.value, currencyId: Number(inputs.currency.value), workTimeId: Number(inputs.shift.value), notes: inputs.notes.value, rows, payments, differenceAccountId: difference ? Number(difference) : null };
        if (s.editing) Object.assign(body, { version: s.editing.version, confirmed: true }); else body.draftVersion = s.draft.version;
        return body;
    }
    function paymentValues(screen, forSave) {
        const s = screen.sales, inputs = s.inputs, payments = [];
        for (const line of s.payments) {
            if (!normalize(inputAmount(line.amount)) && !line.account.value && !line.notes.value.trim()) continue;
            let amount; try { amount = decimal(inputAmount(line.amount)); } catch (error) { invalid(line.amount, error.message); }
            if (amount == null || amount <= 0n) invalid(line.amount, 'كل مبلغ دفع يجب أن يكون أكبر من صفر.');
            const config = paymentKinds.find(c => c.kind === line.kind);
            if (!(s.lookups[config.accounts] || []).some(a => String(a.id) === String(line.account.value))) invalid(line.account, 'اختر حساباً صحيحاً لكل مبلغ من القسم المناسب.');
            if (line.notes.value.length > 4000) invalid(line.notes, 'بيان مبلغ الدفع طويل جداً.');
            payments.push({ accountId: Number(line.account.value), amount: text4(amount), kind: line.kind, notes: line.notes.value });
        }
        if (payments.length > 200) throw new Error('الحد الأعلى 200 مبلغ دفع.');
        calculate(screen);
        if (s.totals.bill > MONEY_LIMIT) throw new Error('إجمالي الفاتورة أكبر من الحد المسموح.');
        const difference = inputs.difference.value;
        if ((difference && !s.lookups.differenceAccounts.some(a => String(a.id) === String(difference))) || (forSave && s.totals.remaining !== 0n && !difference)) invalid(inputs.difference, 'حدد حساب الزيادة أو العجز لأن المبلغ المتبقي ليس صفراً.');
        return { payments, difference };
    }
    async function preview(screen) {
        demandIdle(screen); const s = screen.sales;
        const body = buildWrite(screen, false), revision = s.revision;
        const result = await s.ctx.api(`daily-sales/preview${s.editing ? '?entryId=' + s.editing.entryId : ''}`, { method: 'POST', body });
        if (revision !== s.revision) return;
        s.preview = result; renderTotals(screen, result); s.status.textContent = result.warnings?.length ? result.warnings.join('\n') : 'راجع الخادم القراءات وتوزيع المبالغ. الفاتورة جاهزة للحفظ.';
    }
    function committed(screen, result) {
        const s = screen.sales;
        if (result?.deleted && s.editing?.entryId !== result.entryId) return;
        s.dirty = false; s.editing = null; s.preview = null; s.needsDraft = true; s.stale = false; s.revision++; s.status.textContent = '';
    }
    async function save(screen) {
        if (screen.saving) return; demandIdle(screen);
        const s = screen.sales;
        if (s.readOnly || !permission(screen, s.editing ? 'canEdit' : 'canAdd')) throw new Error('ليس لديك صلاحية حفظ هذه الفاتورة.');
        buildWrite(screen, false, true); openPayments(screen, true);
    }
    async function persistInvoice(screen) {
        const s = screen.sales;
        const body = buildWrite(screen, true), entry = s.editing;
        screen.saving = true; applyLock(screen);
        try {
            await s.ctx.mutate({ path: entry ? `daily-sales/${entry.entryId}` : 'daily-sales', method: entry ? 'PUT' : 'POST', body, kind: 'daily-sales',
                summary: entry ? `تعديل فاتورة المبيعات رقم ${entry.documentNumber}` : `فاتورة مبيعات بتاريخ ${body.date} · ${display(s.totals.bill)}`,
                onSuccess: result => committed(screen, result) });
        } catch (error) {
            if (Number(error.code) === 4094) { s.stale = true; s.status.textContent = error.message + ' استخدم تحديث القراءات السابقة ثم أعد إدخال القراءات الحالية.'; }
            else if (Number(error.code) === 4098 && entry) { s.readOnly = true; s.status.textContent = error.message; }
            throw error;
        } finally { screen.saving = false; applyLock(screen); }
    }
    async function loadList(screen) {
        const s = screen.sales, sequence = ++s.listSequence;
        const query = new URLSearchParams({ page: String(s.page), pageSize: '30', mineOnly: String(s.mine.checked) });
        if (s.filterMode.value !== 'all') {
            if (!s.from.value || !s.from.checkValidity()) invalid(s.from, 'حدد تاريخاً صحيحاً للفواتير.');
            const to = s.filterMode.value === 'range' ? s.to.value : s.from.value;
            if (!to || to < s.from.value || (s.filterMode.value === 'range' && !s.to.checkValidity())) invalid(s.to, 'تاريخ نهاية الفترة يجب أن يكون بعد تاريخ بدايتها.');
            query.set('from', s.from.value); query.set('to', to);
        }
        s.listStatus.textContent = 'جارٍ تحميل الفواتير…';
        try {
            const data = await s.ctx.api(`daily-sales?${query}`); if (sequence !== s.listSequence) return;
            s.recordItems = data.items; s.page = data.page; s.hasMore = data.hasMore;
            s.lastPageNumber = Math.max(1, Math.ceil(data.totalCount / 30)); s.pageInput.max = s.lastPageNumber; s.pageInput.value = s.page;
            renderList(screen); s.listStatus.textContent = `${data.totalCount} فاتورة`; s.pageLabel.textContent = `من ${s.lastPageNumber}`;
        } catch (error) {
            if (sequence === s.listSequence) { s.recordItems = []; s.hasMore = false; s.listBody.replaceChildren(); s.listStatus.textContent = 'تعذر تحميل الفواتير. أعد العرض.'; }
            throw error;
        } finally { applyLock(screen); }
    }
    function renderList(screen) {
        const s = screen.sales, e = s.ctx.element;
        if (!s.recordItems.length) { s.listBody.replaceChildren(e('p', { class: 'empty-state', text: 'لا توجد فواتير ضمن الفترة المحددة.' })); return; }
        const rows = s.recordItems.map(item => {
            const actions = [action(screen, 'عرض', 'folder', 'view', () => openRecord(screen, item.entryId, false))];
            const editable = permission(screen, 'canEdit') && item.canEdit;
            const edit = () => openRecord(screen, item.entryId, true);
            if (editable) actions.push(action(screen, 'تعديل', 'edit', 'edit', edit));
            if (permission(screen, 'canDelete') && item.canDelete) actions.push(action(screen, 'إلغاء', 'delete', 'delete', () => remove(screen, item)));
            if (permission(screen, 'canPrint')) actions.push(action(screen, 'طباعة', 'print', 'print', () => print(screen, item.entryId)));
            actions.forEach(node => attr(node, 'data-entry-id', item.entryId));
            const tr = e('tr', { class: 'daily-sale-record', tabIndex: editable ? 0 : -1 }, [e('td', { text: item.documentNumber }), e('td', { text: item.date }), e('td', { text: item.workTimeName }), e('td', { text: item.currencyName }),
                e('td', { text: window.PetroXWorkbench.decimalText(exact(item, 'billTotal')), dir: 'ltr' }), e('td', { text: window.PetroXWorkbench.decimalText(exact(item, 'payAmount')), dir: 'ltr' }), e('td', { text: window.PetroXWorkbench.decimalText(exact(item, 'remaining')), dir: 'ltr' }), e('td', { text: item.userName }),
                e('td', {}, [e('div', { class: 'row-actions' }, actions), item.blockedReason ? e('small', { class: 'muted', text: item.blockedReason }) : null])]);
            if (s.editing?.entryId === item.entryId) tr.classList.add('record-focused');
            if (editable) {
                tr.addEventListener('click', event => { if (!locked(screen) && !event.target.closest('button,input,a')) s.ctx.guard(edit); });
                tr.addEventListener('keydown', event => {
                    if (event.target === tr && !locked(screen) && ['Enter',' '].includes(event.key)) { event.preventDefault(); s.ctx.guard(edit); }
                });
            }
            return tr;
        });
        s.listBody.replaceChildren(e('table', {}, [e('thead', {}, [e('tr', {}, ['رقم الفاتورة', 'التاريخ', 'الوردية', 'العملة', 'المبيعات', 'الموزع', 'المتبقي', 'المستخدم', 'الإجراءات'].map(text => e('th', { text })))]), e('tbody', {}, rows)]));
    }
    async function openRecord(screen, entryId, editing) {
        const s = screen.sales; if (!await discard(screen)) return;
        const sequence = ++s.editorSequence; s.loadingEditor = true; applyLock(screen);
        try {
            const data = await s.ctx.api(`daily-sales/${entryId}`); if (sequence !== s.editorSequence) return;
            if (editing && (!permission(screen, 'canEdit') || !data.canEdit)) throw new Error(data.blockedReason || 'لا يمكن تعديل هذه الفاتورة.');
            s.editing = data; renderList(screen); s.readOnly = !editing; s.editorReady = true; s.needsDraft = false; s.stale = false;
            renderEditor(screen, data); s.titleText.textContent = `${editing ? 'تعديل' : 'عرض'} فاتورة المبيعات رقم ${data.documentNumber}`;
            s.status.textContent = data.blockedReason || (editing ? 'تستند الفاتورة إلى قراءاتها السابقة المحفوظة.' : 'الفاتورة معروضة للقراءة.'); setTab(screen, 'editor');
        } finally { if (sequence === s.editorSequence) { s.loadingEditor = false; applyLock(screen); } }
    }
    async function remove(screen, item) {
        if (screen.saving) return; demandIdle(screen);
        const s = screen.sales;
        if (!permission(screen, 'canDelete') || !item.canDelete) throw new Error(item.blockedReason || 'لا يمكن إلغاء هذه الفاتورة.');
        screen.saving = true; applyLock(screen);
        try {
            await s.ctx.mutate({ path: `daily-sales/${item.entryId}`, method: 'DELETE', body: { version: item.version, confirmed: true, deleteAmanat: false }, kind: 'daily-sales', summary: `إلغاء فاتورة المبيعات رقم ${item.documentNumber}`,
                onSuccess: result => committed(screen, result) });
        } finally { screen.saving = false; applyLock(screen); }
    }
    async function print(screen, entryId) {
        const s = screen.sales; if (!permission(screen, 'canPrint')) throw new Error('ليس لديك صلاحية الطباعة.');
        s.ctx.showPdf(await s.ctx.api(`daily-sales/${entryId}/print`));
    }
    function applyLock(screen) {
        const s = screen.sales; if (!s) return;
        const busy = locked(screen), readOnly = s.readOnly || !s.lookups || !s.editorReady;
        s.details.hidden = !s.editorReady;
        for (const host of [s.editor, s.paymentDialog].filter(Boolean)) for (const node of host.querySelectorAll('input,select,textarea')) node.disabled = busy || readOnly;
        if (s.inputs?.difference) s.inputs.difference.disabled = busy || readOnly;
        if (s.inputs?.worker) s.inputs.worker.disabled = busy || !permission(screen, 'canAdd') || !!s.paymentDialog?.open;
        for (const line of s.payments) { line.account.disabled = busy || readOnly; line.remove.disabled = busy || readOnly; }
        for (const group of s.paymentGroups?.values() || []) group.add.disabled = busy || readOnly;
        s.save.hidden = s.readOnly; s.save.disabled = busy || readOnly || s.stale || !s.rows.length;
        s.previewButton.hidden = s.readOnly; s.previewButton.disabled = busy || readOnly || s.stale || !s.rows.length;
        s.reload.hidden = Boolean(s.editing) || !s.editorReady; s.reload.disabled = busy || !permission(screen, 'canAdd');
        s.newButton.disabled = busy || !permission(screen, 'canAdd');
        s.editorTab.disabled = s.recordsTab.disabled = busy;
        if (s.paymentDialog?.open) for (const node of s.actions.querySelectorAll('button')) node.disabled = true;
        s.printEditor.hidden = !s.editing || !permission(screen, 'canPrint'); s.printEditor.disabled = false;
        for (const node of s.records.querySelectorAll('input,select,button')) node.disabled = busy && node.getAttribute('data-sales-action') !== 'print';
        s.firstPage.disabled = s.previousPage.disabled = busy || s.page <= 1;
        s.lastPage.disabled = busy || s.page >= s.lastPageNumber; s.nextPage.disabled = busy || !s.hasMore; s.pageInput.disabled = busy;
        s.editor.setAttribute('aria-busy', String(busy));
    }
    function setPending(screen, pending) { if (!screen.sales) return; screen.sales.pending = Boolean(pending); applyLock(screen); }
    function onRecovered(screen, result, pending) {
        if (!screen.sales) return;
        if (pending) {
            try {
                const body = buildWrite(screen, true);
                if (JSON.stringify(window.PetroXPendingOperations.canonical(body)) !== JSON.stringify(window.PetroXPendingOperations.canonical(pending.body))) return;
            } catch { return; }
        }
        committed(screen, result);
    }
    window.PetroXDailySales = { init, load, setPending, onRecovered };
})();
