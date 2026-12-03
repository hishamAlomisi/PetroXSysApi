/* Typed backend forms. Business calculations and write authorization stay on the server. */
(() => {
    'use strict';
    const own = (value, name) => value && typeof value === 'object' ? Object.keys(value).find(key => key.toLowerCase() === name.toLowerCase()) : undefined;
    const read = (value, name) => value?.[own(value, name)];
    const copy = value => value == null ? value : JSON.parse(JSON.stringify(value));
    const human = key => ({ id: 'المعرف', entryId: 'رقم القيد', documentId: 'رقم المستند', number: 'الرقم', date: 'التاريخ', name: 'الاسم', notes: 'البيان', version: 'نسخة السجل', posted: 'مرحل', total: 'الإجمالي', debitTotal: 'إجمالي المدين', creditTotal: 'إجمالي الدائن', balance: 'الرصيد', amount: 'المبلغ', targetAmount: 'القيمة', quantity: 'الكمية', price: 'السعر', accountName: 'الحساب', currencyName: 'العملة', userName: 'المستخدم', deleted: 'محذوف', rows: 'التفاصيل', items: 'السجلات', lines: 'بنود القيد', permissions: 'الصلاحيات', allowed: 'مسموح', formLabel: 'الشاشة', controlLabel: 'العملية', title: 'العنوان', description: 'الوصف', displayKind: 'العرض', sourceKind: 'المصدر', showDashboard: 'عرض الإحصائية', showDashboardText: 'عرض الإحصائية', operation: 'العملية', state: 'الحالة', systemAmount: 'الرصيد النظامي', countedAmount: 'الرصيد الفعلي', difference: 'الفارق', materialName: 'المادة', pumpName: 'المضخة', workerName: 'العامل', capacityLiters: 'السعة', availableLiters: 'المتوفر', previousRead: 'القراءة السابقة', currentRead: 'القراءة الحالية', mcAmount: 'المبلغ بالعملة الرئيسية' })[key] || key;
    const sensitive = key => /password|accessToken|secret|connectionString/i.test(key);
    const internal = key => /^system$/i.test(key) || /version/i.test(key) || sensitive(key);
    const identifier = key => /رقم|معرف|هاتف|جوال|كود|رمز/.test(key) || /(?:id|number|phone|mobile|code)$/i.test(key) || /^(?:year|page|pageSize|sortOrder|prints)$/i.test(key);
    const auditTitles = { UpdatedAt: 'وقت آخر تعديل', UpdatedBy: 'مستخدم آخر تعديل', CreatedAt: 'وقت الإنشاء', CreatedBy: 'المستخدم المنشئ', ParentId: 'معرف الأب', UserId: 'معرف المستخدم', AccountId: 'معرف الحساب', AccountNumber: 'رقم الحساب', FatherNumber: 'رقم الحساب الأب', DocumentNumber: 'رقم المستند', EnterTime: 'وقت الإدخال', UserGroupID: 'الفرع' };
    const auditTitle = key => auditTitles[Object.keys(auditTitles).find(name => name.toLowerCase() === key.toLowerCase())] || ({ values: 'البيانات', header: 'بيانات المستند', journal: 'القيد المحاسبي', preferences: 'إعدادات العناصر', tankAllocations: 'توزيع الخزانات', assignments: 'الحسابات المربوطة', accountReference: 'الحساب الختامي', accountType: 'نوع الحساب', sourceDatabase: 'قاعدة المصدر', restoredDatabase: 'القاعدة المستعادة', backupId: 'معرف النسخة', failureCode: 'رمز التعذر', kind: 'النوع' })[key.charAt(0).toLowerCase() + key.slice(1)] || human(key.charAt(0).toLowerCase() + key.slice(1));
    const numeric = value => /^-?\d+(?:\.\d+)?$/.test(String(value));
    let displayPlaces = 3;
    function setDisplayPlaces(value) {
        displayPlaces = Number.isInteger(value) && value >= 0 && value <= 9 ? value : 3;
    }
    function decimalText(value, group = true) {
        if (value == null || value === '') return '—';
        const original = String(value);
        const match = /^(-?)(\d+)(?:\.(\d+))?(?:e([+-]?\d+))?$/i.exec(original.replace(/,(?=\d{3}(?:,|\.|$))/g, ''));
        if (!match) return original;
        const [, sign, integer, fraction = '', exponent = '0'] = match;
        const shift = Number(exponent);
        if (Math.abs(shift) > 308) return original;
        const digits = integer + fraction;
        const cut = integer.length + shift + displayPlaces;
        let scaled = BigInt(cut <= 0 ? '0' : digits.slice(0, cut).padEnd(cut, '0'));
        if (cut >= 0 && (digits[cut] || '0') >= '5') scaled++;
        const rounded = scaled.toString().padStart(displayPlaces + 1, '0');
        const point = rounded.length - displayPlaces;
        const whole = rounded.slice(0, point), part = rounded.slice(point).replace(/0+$/, '');
        return (scaled ? sign : '') + (group ? whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',') : whole) + (part ? '.' + part : '');
    }
    // Preserve decimal tokens and integers outside JavaScript's exact integer range.
    function parseJSON(text) {
        let output = '', quoted = false, escaped = false;
        for (let i = 0; i < text.length;) {
            const char = text[i];
            if (quoted) { output += char; i++; if (escaped) escaped = false; else if (char === '\\') escaped = true; else if (char === '"') quoted = false; continue; }
            if (char === '"') { quoted = true; output += char; i++; continue; }
            if (char === '-' || /[0-9]/.test(char)) {
                const match = text.slice(i).match(/^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?/);
                if (match) { const token = match[0]; output += /[.eE]/.test(token) || !Number.isSafeInteger(Number(token)) ? JSON.stringify(token) : token; i += token.length; continue; }
            }
            output += char; i++;
        }
        return JSON.parse(output);
    }
    const lookupAlias = family => ({ times: 'work-times' })[family] || family;
    const cacheAlias = family => ({ users: 'permissions', 'dashboard-items': 'settings', 'account-parents': 'accounts', 'account-numbers': 'accounts', 'account-tree': 'accounts', 'permission-groups': 'user-groups' })[lookupAlias(family)] || lookupAlias(family);
    const pathOnly = route => route.replace(/^\/api\/v1\//, '').replace(/^\//, '');
    const routeNames = route => [...route.matchAll(/\{([^}]+)\}/g)].map(match => match[1]);
    const stateField = name => /^(?:version|.*Version|expectedRevision)$/i.test(name);
    const confirmationField = name => /^confirm(?:ed|Date|DifferentDate|CreditLimit|Duplicate|InsufficientStock|Difference)?$/i.test(name);
    function normalizeDecimal(value) { return String(value ?? '').replace(/[٠-٩۰-۹]/g, c => String(c.charCodeAt(0) >= 1776 ? c.charCodeAt(0) - 1776 : c.charCodeAt(0) - 1632)).replace(/[,٬]/g, '').replace(/٫/g, '.').trim(); }
    function decimalCompare(left, right) {
        const parts = value => { const text = normalizeDecimal(value), negative = text.startsWith('-'), [whole, fraction = ''] = text.replace(/^[+-]/, '').split('.'); return { negative, whole: whole.replace(/^0+/, '') || '0', fraction }; };
        const a = parts(left), b = parts(right), size = Math.max(a.fraction.length, b.fraction.length);
        const zero = p => p.whole === '0' && !/[1-9]/.test(p.fraction);
        if (zero(a) && zero(b)) return 0;
        if (a.negative !== b.negative) return a.negative ? -1 : 1;
        const sign = a.negative ? -1 : 1;
        if (a.whole.length !== b.whole.length) return Math.sign(a.whole.length - b.whole.length) * sign;
        const x = a.whole + a.fraction.padEnd(size, '0'), y = b.whole + b.fraction.padEnd(size, '0');
        return (x === y ? 0 : x > y ? 1 : -1) * sign;
    }
    function create(ctx) {
        const { element: el, field, button, api, confirm, notify, state, showPdf } = ctx;
        const references = new Map(), refreshers = new Map(), refreshingFamilies = new Map();
        async function reference(family, purpose = 'report') {
            const key = lookupAlias(family) + ':' + purpose;
            if (!references.has(key)) references.set(key, api(`backend/references/${encodeURIComponent(lookupAlias(family))}?purpose=${encodeURIComponent(purpose)}`).catch(error => { references.delete(key); throw error; }));
            const result = await references.get(key);
            return Array.isArray(result) ? result : result.items || result.rows || [];
        }
        function familyFields(fields, families = new Set()) { for (const f of fields || []) { if (f.lookup) families.add(f.lookup); familyFields(f.fields, families); } return families; }
        async function warm(fields, screen) {
            const families = [...familyFields(fields)];
            const results = await Promise.allSettled(families.map(f => reference(f, 'report')));
            screen.references = screen.references || new Map();
            results.forEach((r, i) => { screen.references.set(families[i], r.status === 'fulfilled' ? r.value : []); if (r.status === 'rejected') notify(`تعذر تحميل ${families[i]}: ${r.reason.message}`, true); });
        }
        async function refreshFamily(family, screen) {
            const cache = cacheAlias(family);
            const familyKey = lookupAlias(family);
            if (!refreshingFamilies.has(familyKey)) refreshingFamilies.set(familyKey, (async () => {
                await api('backend/cache/refresh', { method: 'POST', body: { families: [cache] } });
                for (const key of references.keys()) if (cacheAlias(key.split(':')[0]) === cache) references.delete(key);
                for (const key of state.lookups.keys()) if (cacheAlias(key.split('?')[0]) === cache) state.lookups.delete(key);
                return await reference(family, 'report');
            })().finally(() => refreshingFamilies.delete(familyKey)));
            const items = await refreshingFamilies.get(familyKey);
            screen.references.set(family, items);
            for (const refresh of refreshers.get(screen) || []) if (refresh.family === family) refresh.update(items);
            notify('تم تحديث القائمة.', false, false);
            return items;
        }
        function bindLookupRefresh(node, label, f, screen, readonly = false) {
            if (!f.lookup) return;
            let disabledControls = [];
            window.PetroXWebFields.bindRefresh(node, label, {
                refresh: () => refreshFamily(f.lookup, screen), isDisabled: () => readonly || !!screen.running,
                setBusy: busy => {
                    if (busy) { disabledControls = [...node.querySelectorAll('input,select,textarea,button')].map(control => [control, control.disabled]); disabledControls.forEach(([control]) => control.disabled = true); }
                    else { disabledControls.forEach(([control, disabled]) => control.disabled = disabled); disabledControls = []; }
                    const submit = screen.form?.querySelector('[type=submit]'); if (submit) submit.disabled = !!screen.running || !!screen.form.querySelector('.is-refreshing');
                }, onError: error => notify(error.message, true)
            });
        }
        function optionValue(item, family) { return ['account-numbers','account-parents'].includes(family) ? String(read(item, 'number') ?? read(item, 'accountNumber') ?? '') : String(read(item, 'id') ?? read(item, 'value') ?? ''); }
        function optionLabel(item) { const name = read(item, 'name') ?? read(item, 'accountName') ?? read(item, 'label') ?? read(item, 'title') ?? ''; const number = read(item, 'number') ?? read(item, 'accountNumber'); return String(name) + (number ? ' · ' + number : ''); }
        function choiceLabel(f, choice) {
            if (choice.label && choice.label !== String(choice.value)) return choice.label;
            const common = { through: 'حتى يوم', day: 'خلال يوم', range: 'خلال الفترة', month: 'خلال شهر', year: 'خلال سنة', balances: 'الأرصدة', totals: 'الإجماليات', converted: 'بالعملة المختارة', all: 'الكل', debit: 'مدين', credit: 'دائن', total: 'الإجمالي', single: 'عملة واحدة', Card: 'بطاقة', Table: 'جدول', Donut: 'حلقة', Tanks: 'الخزانات', Bars: 'أعمدة', Line: 'خط', Accounts: 'الحسابات', Stock: 'المخزون', Builtin: 'مصدر افتراضي' };
            if (f.name === 'kind' && choice.value === 'credit') return 'آجل';
            return common[choice.value] || choice.label || choice.value;
        }
        function defaultValue(f, screen) {
            const name = f.name.toLowerCase();
            if (name === 'page') return '1'; if (name === 'pagesize') return '100';
            if (name === 'year') return ctx.today().slice(0, 4);
            if (name === 'date' || f.type === 'date' && f.required) return ctx.today();
            if (['hidezero', 'includeunassigned'].includes(name) && screen.descriptor.id.startsWith('report-')) return true;
            if (f.type === 'boolean') return screen.operation?.method === 'GET' && !f.required ? '' : false;
            if (f.type === 'object') return {};
            if (['array', 'ids', 'strings', 'choices'].includes(f.type)) return [];
            if (f.choices?.length) return f.choices[0].value;
            return '';
        }
        function fieldsValue(controls) { return Object.fromEntries(controls.map(([f, control]) => [f.name, control.get()]).filter(([name, value]) => { const f = controls.find(([spec]) => spec.name === name)[0]; return value !== '' || f.required || !['decimal', 'number', 'integer', 'id', 'lookup', 'date', 'datetime'].includes(f.type); })); }
        function filterSignature(value) { return JSON.stringify(Object.fromEntries(Object.entries(value).filter(([key]) => !['page', 'pageSize', 'rowIndexes', 'selectedRowIndexes', 'expectedSnapshotVersion'].includes(key)).sort(([a], [b]) => a.localeCompare(b)))); }
        function operationTitle(screen, operation) {
            const groups = new Set(screen.descriptor.operations.filter(o => !o.id.startsWith('document-print:') && o.id.includes('.')).map(o => o.id.split('.')[0]));
            if (groups.size < 2) return operation.title;
            const group = operation.id.split('.')[0], titles = { materials: 'المواد', pumps: 'المضخات', workers: 'العمال', 'worker-pumps': 'ربط العمال بالمضخات' };
            return titles[group] ? titles[group] + ' · ' + operation.title : operation.title;
        }
        function chooseMany(f, initial, path, screen) {
            let options = f.choices?.map(choice => ({ value: choice.value, label: choice.label })) || (screen.references.get(f.lookup) || []).map(item => ({ value: optionValue(item, f.lookup), label: optionLabel(item) }));
            const chosen = new Set((initial || []).map(String));
            const search = el('input', { type: 'search', placeholder: 'بحث في القائمة', 'aria-label': 'بحث ' + f.label });
            const summary = el('div', { class: 'backend-selection-summary' }), list = el('div', { class: 'backend-choice-list' });
            const node = el('fieldset', { class: 'backend-many wide', 'data-field': path }, [el('legend', { text: f.label }), search, summary, list]);
            function render() {
                const term = search.value.trim().toLowerCase(), matches = options.filter(o => o.label.toLowerCase().includes(term) || o.value.includes(term));
                list.replaceChildren(...matches.slice(0, 120).map(o => {
                    const check = el('input', { type: 'checkbox', checked: chosen.has(o.value), onchange: () => { if (check.checked) chosen.add(o.value); else chosen.delete(o.value); renderSummary(); } });
                    return el('label', { class: 'backend-check-option web-checkbox' }, [check, el('span', { text: o.label })]);
                }));
                if (!matches.length) list.append(el('p', { class: 'muted', text: 'لا توجد نتائج مطابقة.' }));
                if (matches.length > 120) list.append(el('p', { class: 'muted', text: 'اكتب الاسم أو الرقم لتضييق النتائج.' }));
                renderSummary();
            }
            function renderSummary() {
                summary.replaceChildren(el('span', { text: chosen.size + ' محدد' }), button('مسح', 'close', () => { chosen.clear(); render(); }));
                for (const value of [...chosen].slice(0, 12)) summary.append(el('span', { class: 'backend-chip', text: options.find(o => o.value === value)?.label || value }));
            }
            search.addEventListener('input', render); render();
            if (f.lookup) registerRefresh(screen, f.lookup, updated => { options = updated.map(item => ({ value: optionValue(item, f.lookup), label: optionLabel(item) })); render(); });
            bindLookupRefresh(node, node.querySelector('legend'), f, screen, !!f.readOnly);
            return { node, input: search, get: () => [...chosen], set: value => { chosen.clear(); (value || []).forEach(v => chosen.add(String(v))); render(); }, validate: () => !f.required || chosen.size > 0 };
        }
        const reportMenuForms = new Set(['frm_TrialBalance','frm_MonthAmounts','frm_FoundAmounts','frm_ProfessorNoteBook','frm_History','frm_BranchesAccountingReport','frm_CurrenciesExchDeffReport','frm_arbahLock','frm_MoniesCenterMenu']);
        async function desktopReportFields(screen, layout, actions) {
            const key = screen.descriptor.id.slice(7);
            const find = name => screen.controls.find(([f]) => f.name === name)?.[1];
            const omit = (...names) => names.forEach(name => find(name)?.node.remove());
            const toggle = (title, checked, change) => {
                const input = el('input', { type:'checkbox', checked });
                input.addEventListener('change', () => change(input.checked));
                return el('label', {class:'web-checkbox'}, [input, title]);
            };
            const options = (label, names) => field(label, el('select', {'aria-label':label}, names.map(text => el('option', {text}))));
            const shortcut = (title, id) => button(title, null, () => ctx.openScreen('backend:' + id), {disabled:!state.descriptors.has(id)});
            actions.firstChild.textContent = 'تحديث';
            actions.lastChild.textContent = 'خروج';
            if (['profit-loss','financial-position','monthly-balances'].includes(key))
                actions.querySelectorAll('button').forEach(b => { if (b.textContent.includes('طباعة المحدد')) b.remove(); });
            if (key === 'trial-balance') {
                const choices = await api('backend/reports/trial-balance/accounts');
                const branch = el('select', {'aria-label':'الفرع'}, [el('option', {value:0,text:'<كافة الفروع>'}), ...choices.branches.map(b => el('option',{value:b.id,text:b.name}))]);
                const treeHost = el('aside', {class:'desktop-report-tree'}, [branch]);
                screen.node.prepend(treeHost);
                const ids = find('accountIds');
                ids.node.remove();
                let tree;
                const buildTree = () => {
                    const accounts = choices.accounts.filter(a => !Number(branch.value) || !a.isLeaf || Number(a.branchId) === Number(branch.value));
                    tree?.remove();
                    tree = window.PetroXAccountControls.tree(accounts, () => {}, {compact:true});
                    treeHost.append(tree);
                    ids.get = () => {
                        const chosen = tree.getSelectedLeafIds();
                        return !Number(branch.value) && chosen.length === choices.accounts.filter(a => a.isLeaf).length ? [] : chosen;
                    };
                    ids.validate = () => tree.getSelectedLeafIds().length > 0;
                };
                branch.addEventListener('change', buildTree); buildTree();
            }
            if (key === 'monthly-balances') layout.append(options('الفئة',['كافة المستويات','المستوى الأول','المستوى الثاني','المستوى الثالث']));
            if (key === 'profit-loss') {
                actions.prepend(shortcut('فوارق صرف العملات','accounting:exchange-revaluation'),shortcut('قيود الإقفال','accounting:account-closure'));
                const notes = el('div',{class:'profit-notes'},['الرقم باللون الأحمر يعتبر خسارة.','الرقم باللون الأسود يعتبر أرباحاً.','الرقم بين قوسين () يعتبر خسارة.','في حال وجود فوارق غير دقيقة قم بترحيل فوارق صرف العملات.'].map(text=>el('div',{text})));
                layout.append(notes);
            }
            if (key === 'general-ledger') {
                layout.prepend(options('نوع الكشف',['كشف تفصيلي']));
                const account = find('accountId');
                account.node.hidden = true;
                layout.append(toggle('حساب واحد', false, yes => { account.node.hidden = !yes; if (!yes) account.set(''); }));
            }
            if (['cash-movement','operation-history'].includes(key)) {
                const doc = find('documentType');
                const types = await api('backend/reports/'+key+'/document-types');
                const select = el('select', {}, [el('option',{value:'',text:'كافة المستندات'}), ...types.map(text=>el('option',{value:text,text}))]);
                const node = field(key==='cash-movement'?'المستند':'نوع المستند',select);
                doc.node.replaceWith(node); doc.node=node; doc.get=()=>select.value; doc.set=value=>{select.value=value||'';node.field?.syncControl?.();};
            }
            if (key === 'cash-movement') {
                const kind = find('reportKind'); omit('reportKind');
                let byCurrency = false;
                const update = () => kind.set(byCurrency || ['groupByAccount','groupByDocument','groupByDate'].some(n=>find(n).get()) ? '1' : '0');
                layout.append(toggle('تجميع بالعملة', false, value => { byCurrency=value; update(); }));
                for (const name of ['groupByAccount','groupByDocument','groupByDate']) find(name).node.addEventListener('change', update);
            }
            if (key === 'currency-differences') {
                omit('accountId','currencyId','reportKind','accountIds');
                const options = await api('backend/reports/currency-differences/accounts');
                const branch = el('select', {'aria-label':'الفرع', disabled:options.scope>0});
                if (!options.scope) branch.append(el('option',{value:0,text:'<كافة الفروع>'}));
                for (const item of options.branches) branch.append(el('option',{value:item.id,text:item.name}));
                branch.value = String(options.scope);
                const branchField = find('permissionGroupId');
                branchField.node.replaceWith(field('الفرع',branch));
                branchField.get = () => branch.value;
                const list = el('div',{class:'difference-accounts',role:'group','aria-label':'حسابات الفوارق'});
                const updateAccounts = () => {
                    const id = branch.value;
                    list.replaceChildren(...options.accounts.filter(a=>id==='0' || a.branchIds.some(b=>String(b)===id)).map(a=>
                        el('label',{class:'web-checkbox'},[el('input',{type:'checkbox',checked:true,value:a.id}),a.name])));
                };
                branch.addEventListener('change',updateAccounts);
                updateAccounts();
                find('accountIds').get = () => Array.from(list.querySelectorAll('input:checked'),c=>c.value);
                layout.prepend(list);
                screen.balanceDetails = true;
                layout.append(toggle('مع رصيد تفصيلي',true,value=>{
                    screen.balanceDetails=value;
                    if(screen.reportFilter)screen.reportFilter.showBalanceDetails=value;
                    screen.result.querySelectorAll('[data-balance-detail]').forEach(cell=>{cell.hidden=!value;});
                }), toggle('تجميع باليوم',false,value=>find('reportKind').set(value?'1':'0')));
            }
            if (key === 'branch-accounts') {
                omit('accountId','accountIds');
                for (const [name,text,checked] of [['includeUnassigned','إخفاء الحسابات التي لا تنتمي للفروع',false],['mergeProfitLoss','عرض تفاصيل المصروفات والإيرادات والفوارق',true]]) {
                    const original=find(name); original.node.remove();
                    original.set(!checked);
                    layout.append(toggle(text,checked,yes=>original.set(!yes)));
                }
                const activity=el('select',{'aria-label':'حالة حركة الحسابات'},['كافة الحسابات','المتحركة أرصدتهم','الراكدة أرصدتهم'].map((text,i)=>el('option',{value:i,text})));
                const updatePeriod=()=>{const all=activity.value==='0';screen.periodMode.disabled=all;screen.periodMode.value=all?'through':'day';screen.periodMode.dispatchEvent(new Event('change'));};
                activity.addEventListener('change',updatePeriod);layout.prepend(field('الحسابات',activity));updatePeriod();
            }
            if (key === 'operation-history') {
                omit('historyId','reportKind');
                const period=layout.querySelector('.report-options-row.web-date-period') || screen.periodFirst?.node.closest('.report-options-row');
                if (period) period.before(toggle('التاريخ',true,yes=>{
                    screen.ignoreHistoryDate=!yes;
                    period.querySelectorAll('input,select,button').forEach(n=>n.disabled=!yes);
                }));
                for (const [name,label] of [['userId','المستخدم'],['documentType','نوع المستند'],['operationType','نوع العملية']]) {
                    const control=find(name);
                    const enable = yes => { control.node.querySelectorAll('input,select,button').forEach(n=>n.disabled=!yes); if (!yes) control.set(''); };
                    control.node.before(toggle(label,false,enable)); enable(false);
                }
            }
        }
        async function periodEndFields(screen, layout, actions) {
            const closing = screen.descriptor.id.endsWith('account-closure'), kind=closing?'closure':'exchange';
            const find = name => screen.controls.find(([f])=>f.name===name)?.[1];
            const [options, accounts, currencies] = await Promise.all([
                api('accounting/period-end/'+kind+'/options'), reference('account-tree'), reference('currencies')
            ]);
            const branches=options.branches, all=closing && branches.some(b=>b.current && b.head);
            const selector = el('select',{'aria-label':'الفرع'},[
                ...(all?[el('option',{value:'0',text:'<كافة الفروع>'})]:[]),
                ...branches.map(b=>el('option',{value:b.id,text:b.name}))
            ]);
            selector.value=String(all?0:branches.find(b=>b.current)?.id || branches[0]?.id || '');
            const branchField=field('الفرع',selector);
            const inputIds=find('accountIds'), target=find(closing?'closingAccountId':'differenceAccountId');
            if (!inputIds || !target) return;
            const closingAccounts=accounts.filter(a=>a.isLeaf && a.accountName==='حساب الأرباح والخسائر');
            const targetSelect=el('select',{'aria-label':'حساب الإقفال'},closingAccounts.map(a=>el('option',{value:a.id,text:a.accountName})));
            const targetField=field('حساب الإقفال',targetSelect);
            let tree, eligible=[];
            const invalidate=()=>{find('version')?.set('');screen.periodPreview=null;screen.selectedIndexes.clear();screen.result.replaceChildren();};
            const rebuild=()=>{
                const branch=branches.find(b=>String(b.id)===selector.value), id=Number(selector.value);
                const assigned=new Set(options.memberships[id] || []);
                const targetId=closing?Number(targetSelect.value):Number(branch?.differenceAccountId);
                target.set(targetId || '');
                if (!closing) {
                    target.validate=()=>true;
                    target.get=()=>targetId || 0; screen.periodBranch=id;
                    screen.periodHasTarget=targetId>0;
                    const post=actions.querySelector('[data-period-post]');
                    if(post) post.disabled=!screen.periodHasTarget;
                }
                if(closing){
                    eligible=accounts.filter(a=>a.isLeaf && Number(a.id)!==targetId && (!id || assigned.has(Number(a.id))));
                    const visible=new Set(eligible.map(a=>a.id));
                    tree?.remove();
                    tree=window.PetroXAccountControls.tree(accounts.filter(a=>!a.isLeaf || visible.has(a.id)),invalidate,
                        {compact:true,selectedIds:eligible.filter(a=>/^[34]/.test(a.accountNumber)).map(a=>a.id)});
                    screen.periodTree.append(tree);
                }
                invalidate();
            };
            for(const [,c] of screen.controls)c.node.remove();
            screen.periodTree?.remove();
            if(closing){screen.periodTree=el('aside',{class:'desktop-report-tree'});screen.node.prepend(screen.periodTree);}
            inputIds.get=()=>closing?tree.getSelectedLeafIds():[];
            inputIds.validate=()=>closing?inputIds.get().length>0:!!screen.periodBranch;
            const date=find('asOf'), posting=find('postingDate');
            const through=el('select',{'aria-label':'الفترة'},el('option',{text:'حتى يوم'}));
            layout.append(branchField,field('الفترة',through),date.node,posting.node);
            posting.node.querySelector('.web-field-caption').textContent=closing?'تاريخ الإقفال':'تاريخ الترحيل';
            if(closing)layout.append(targetField);
            layout.addEventListener('change',invalidate);
            targetSelect.addEventListener('change',rebuild);selector.addEventListener('change',rebuild);rebuild();
            screen.periodCurrencies=new Map(currencies.map(c=>[Number(c.id),c.name||c.currencyName]));
            screen.nav.hidden=true;screen.form.querySelector('h2')?.remove();actions.replaceChildren();
            for(const op of screen.descriptor.operations){
                if (op.kind==='preview') actions.append(el('button',{type:'submit',class:'action-button primary',text:closing?'تحديث':'عرض'}));
                if (op.kind==='create') actions.append(button(closing?'إقفال':'ترحيل قيد الفوارق','save',()=>execute(screen,op),{'data-period-post':true,disabled:!closing && !screen.periodHasTarget,title:!closing && !screen.periodHasTarget?'لم يُعيّن حساب فوارق لهذا الفرع':''}));
                if (op.kind==='pdf') actions.append(button(op.title,'print',()=>execute(screen,op)));
            }
            if(!actions.querySelector('[type=submit]')) actions.append(el('button',{type:'submit',hidden:true,disabled:true}));
            if(closing)for(const [title,id] of [['حساب الأرباح والخسائر','report-profit-loss'],['فوارق صرف العملات','accounting:exchange-revaluation']])
                actions.append(button(title,null,()=>ctx.openScreen('backend:'+id),{disabled:!state.descriptors.has(id)}));
            actions.append(button('خروج','close',()=>ctx.closeScreen(screen.key)));
        }
        function periodEndGrid(screen, preview, operation) {
            const closing=screen.descriptor.id.endsWith('account-closure');
            const titles=closing?['مدين','دائن','العملة','اسم الحساب','المقابل مدين','المقابل دائن']:
                ['العملة','عـ1 مدين','عـ1 دائن','عـ2 مدين','عـ2 دائن','عـ3 مدين','عـ3 دائن','عـ4 مدين','عـ4 دائن','رقم الحساب','اسم الحساب'];
            const pair=n=>{const v=normalizeDecimal(n);return v.startsWith('-')?[v.slice(1),'']:['',v==='0'?'':v];};
            const make=(cells,tone)=>Object.assign(Object.fromEntries(titles.map((t,i)=>[t,cells[i]])),{rowTone:tone});
            const totals=Array(titles.length).fill(0n);
            const accountBalances=new Map();
            const records=[];
            const indexes=[];
            preview.rows.forEach((r,index)=>{
                const currency=screen.periodCurrencies.get(Number(r.currencyId)) || '';
                if(closing && !stationScaled(r.mcAmount))return;
                const debit=stationScaled(r.mcAmount)<0n, amount=normalizeDecimal(r.amount).replace(/^-/,'');
                const cells=closing?[debit?amount:'',debit?'':amount,currency,r.accountName,...pair(r.mcAmount)]:
                    [currency,...pair(r.foreignAmount),...pair(r.historicalAmount),...pair(r.currentAmount),...pair(r.difference),r.accountId,r.accountName];
                if(closing)accountBalances.set(r.accountId,(accountBalances.get(r.accountId)||0n)+stationScaled(r.mcAmount));
                else for(const i of [7,8])totals[i]+=stationScaled(cells[i])||0n;
                indexes.push(index);records.push(make(cells,'plain'));
            });
            if(closing)for(const net of accountBalances.values())totals[net<0n?4:5]+=net<0n?-net:net;
            const summary=Array(titles.length).fill('');
            summary[closing?3:10]='الإجمالي';
            for(const i of (closing?[4,5]:[7,8]))summary[i]=stationText(totals[i]);
            records.push(make(summary,closing?'black':'sky'));
            const balance=Array(titles.length).fill('');
            balance[closing?3:10]='الرصيد';
            const debitColumn=closing?4:7, creditColumn=debitColumn+1;
            const net=totals[creditColumn]-totals[debitColumn];
            if(net!==0n || !closing)balance[net<0n?debitColumn:creditColumn]=stationText(net<0n?-net:net);
            records.push(make(balance,closing?'sky':'black'));
            screen.periodRowIndexes=[...indexes,preview.rows.length,preview.rows.length+1];
            screen.periodPreview=preview;screen.selectedIndexes.clear();
            desktopGrid(screen,{columns:titles.map(title=>({key:title,title})),rows:records,page:1,pageSize:records.length,totalRows:records.length},operation);
        }
        function registerRefresh(screen, family, update) { if (!refreshers.has(screen)) refreshers.set(screen, []); refreshers.get(screen).push({ family, update }); }
        function scalar(f, initial, path, screen) {
            if (f.name === 'year' && screen.descriptor.id.startsWith('report-')) {
                const node = window.PetroXWebFields.create('date', { label: f.label, value: `${initial || ctx.today().slice(0, 4)}-01-01`, pinnable: false }); node.field.setFormat('year'); node.dataset.field = path;
                return { node, input: node.input, get: () => node.value.slice(0, 4), set: value => node.value = `${value || ctx.today().slice(0, 4)}-01-01`, validate: () => node.checkValidity() };
            }
            const id = 'backend-' + crypto.randomUUID(), readonly = f.readOnly || stateField(f.name);
            let input, get, set, extra;
            const options = () => (screen.references.get(f.lookup) || []);
            if (/Argb$/.test(f.name)) {
                const color = el('input', { type: 'color', id, title: f.label }), alpha = el('input', { type: 'range', min: 0, max: 255, step: 1, 'aria-label': 'شفافية ' + f.label });
                input = el('div', { class: 'backend-color' }, [color, alpha]); input.input = color;
                set = value => { const n = Number(value ?? -1) >>> 0; color.value = '#' + (n & 0xffffff).toString(16).padStart(6, '0'); alpha.value = String(n >>> 24); };
                get = () => (Number(alpha.value) * 0x1000000 + parseInt(color.value.slice(1), 16)) | 0;
                set(initial); color.disabled = alpha.disabled = readonly;
            } else if (f.name === 'FontStyle') {
                const flags = [[1, 'عريض'], [2, 'مائل'], [4, 'تحته خط'], [8, 'يتوسطه خط']];
                const checks = flags.map(([flag, label]) => el('input', { type: 'checkbox', checked: (Number(initial) & flag) > 0, disabled: readonly, 'aria-label': label }));
                input = el('div', { class: 'backend-font-flags', id }, checks.map((check, i) => el('label', { class: 'web-checkbox' }, [check, el('span', { text: flags[i][1] })])));
                input.input = checks[0]; get = () => checks.reduce((value, check, i) => value | (check.checked ? flags[i][0] : 0), 0); set = value => checks.forEach((check, i) => check.checked = (Number(value) & flags[i][0]) > 0);
            } else if (f.type === 'boolean' && screen.operation?.method === 'GET' && !f.required) {
                input = el('select', { id, disabled: readonly }, [el('option', { value: '', text: 'الكل' }), el('option', { value: 'true', text: 'نعم' }), el('option', { value: 'false', text: 'لا' })]);
                input.value = initial === '' ? '' : String(initial); get = () => input.value === '' ? '' : input.value === 'true'; set = value => input.value = value == null || value === '' ? '' : String(value);
            } else if (f.type === 'boolean') {
                input = el('input', { type: 'checkbox', id, checked: initial === true || String(initial).toLowerCase() === 'true', disabled: readonly });
                get = () => input.checked; set = value => input.checked = value === true || String(value).toLowerCase() === 'true';
            } else if (f.lookup && /accounts|account-numbers|account-tree/.test(f.lookup)) {
                const accounts = options().map(item => ({ ...item, id: optionValue(item, f.lookup), accountName: read(item, 'accountName') ?? read(item, 'name') ?? '', accountNumber: read(item, 'accountNumber') ?? read(item, 'number') ?? '', isLeaf: read(item, 'isLeaf') }));
                input = window.PetroXAccountControls.picker(accounts, initial, id); input.input.required = !!f.required; input.disabled = readonly;
                // The optional empty account means all accounts / no override.
                const clearValidity = () => { if (!f.required && !input.value && !input.input.value) input.input.setCustomValidity(''); };
                clearValidity(); input.input.addEventListener('input', clearValidity); input.addEventListener('change', clearValidity);
                get = () => input.value; set = value => { input.value = value || ''; clearValidity(); };
                registerRefresh(screen, f.lookup, updated => { input.setAccounts(updated.map(item => ({ ...item, id: optionValue(item, f.lookup), accountName: read(item, 'accountName') ?? read(item, 'name') ?? '', accountNumber: read(item, 'accountNumber') ?? read(item, 'number') ?? '' }))); clearValidity(); });
            } else if (f.lookup || f.choices?.length || f.name === 'FieldLabelAlignment') {
                let choices = f.choices || (f.name === 'FieldLabelAlignment' ? [{ value: 1, label: 'يسار' }, { value: 2, label: 'وسط' }, { value: 3, label: 'يمين' }] : options().map(item => ({ value: optionValue(item, f.lookup), label: optionLabel(item) })));
                input = el('select', { id, required: !!f.required, disabled: readonly });
                const fill = value => { input.replaceChildren(...(!f.choices && f.name !== 'FieldLabelAlignment' ? [el('option', { value: '', text: f.required ? 'اختر…' : 'الكل / دون تحديد' })] : []), ...choices.map(choice => el('option', { value: String(choice.value), text: choiceLabel(f, choice) }))); if (value != null) input.value = String(value); };
                fill(initial); get = () => input.value; set = value => input.value = String(value ?? '');
                if (f.lookup) registerRefresh(screen, f.lookup, updated => { const value = input.value; choices = updated.map(item => ({ value: optionValue(item, f.lookup), label: optionLabel(item) })); fill(value); });
            } else {
                const numericField = ['decimal', 'number', 'integer', 'id'].includes(f.type);
                const multiline = f.type === 'textarea' || f.maximumLength > 1000;
                input = el(multiline ? 'textarea' : 'input', { id, ...(!multiline ? { type: f.type === 'password' ? 'password' : f.type === 'date' ? 'date' : ['datetime', 'datetime-local'].includes(f.type) ? 'datetime-local' : 'text' } : {}), value: initial ?? '', required: !!f.required, readOnly: readonly, maxLength: f.maximumLength || (numericField ? 80 : 100000), ...(numericField ? { inputMode: ['integer', 'id'].includes(f.type) ? 'numeric' : 'decimal', dir: 'ltr' } : {}), ...(f.type === 'password' ? { autocomplete: /current/i.test(f.name) ? 'current-password' : 'new-password' } : {}) });
                if (f.type === 'date') { input.min = '1753-01-01'; input.max = '9998-12-31'; }
                if (f.name === 'FontFamily') { input.setAttribute('list', id + '-fonts'); extra = el('datalist', { id: id + '-fonts' }, ['Tajawal', 'Segoe UI', 'Arial', 'Tahoma', 'Microsoft Sans Serif'].map(value => el('option', { value }))); }
                get = () => numericField ? normalizeDecimal(input.value) : input.value;
                set = value => input.value = value == null ? '' : f.type === 'date' ? String(value).slice(0, 10) : ['datetime', 'datetime-local'].includes(f.type) ? String(value).slice(0, 16) : String(value);
                if (f.type === 'decimal' || f.type === 'number') {
                    let exact = '', displayed = null;
                    get = () => displayed != null && input.value === displayed ? exact : normalizeDecimal(input.value);
                    set = value => {
                        exact = normalizeDecimal(value ?? ''); displayed = null;
                        input.value = exact;
                        if (document.activeElement !== input && numeric(exact)) {
                            displayed = decimalText(exact); input.value = displayed;
                        }
                    };
                    input.addEventListener('focus', () => { input.value = get(); displayed = null; });
                    input.addEventListener('input', () => { displayed = null; });
                    input.addEventListener('blur', () => set(get()));
                    set(initial);
                }
                input.addEventListener('input', () => input.setCustomValidity(''));
            }
            const node = input.type === 'checkbox' ? window.PetroXWebFields.wrap(f.label, input) : field(f.label + (f.required && !readonly ? ' *' : ''), input, { class: 'field backend-field' + (input.tagName === 'TEXTAREA' ? ' wide' : ''), 'data-field': path });
            if (input.type === 'checkbox') { node.classList.add('backend-field'); node.dataset.field = path; }
            if (extra) node.append(extra);
            if (f.type === 'date' && node.field) { get = () => node.value; set = value => node.setValue(value == null ? '' : String(value).slice(0, 10)); }
            bindLookupRefresh(node, node.querySelector('.web-field-label'), f, screen, readonly);
            if (f.lookup) node.append(button('تحديث القائمة', 'refresh', () => node.refresh(), { class: 'backend-lookup-refresh', title: 'تحديث ' + f.label, 'aria-label': 'تحديث ' + f.label, disabled: readonly }));
            const control = node.field ? node.input : input.input || input;
            return { node, input: control, nativeInput: input.tagName === 'SELECT' ? input : null, get, set: value => { set(value); node.field?.syncControl?.(); }, validate: () => {
                const value = get();
                if (['decimal', 'number', 'integer', 'id'].includes(f.type) && value !== '') {
                    let error = !(/^[+-]?\d+(?:\.\d+)?$/.test(value)) ? 'أدخل رقماً صالحاً.' : ['integer', 'id'].includes(f.type) && !/^[+-]?\d+$/.test(value) ? 'أدخل رقماً صحيحاً.' : f.minimum != null && decimalCompare(value, f.minimum) < 0 ? 'القيمة أقل من الحد المسموح: ' + f.minimum : f.maximum != null && decimalCompare(value, f.maximum) > 0 ? 'القيمة أعلى من الحد المسموح: ' + f.maximum : '';
                    if (error) { control.setCustomValidity?.(error); return false; }
                }
                return node.checkValidity?.() !== false && control.checkValidity?.() !== false;
            } };
        }
        function buildField(f, initial, path, screen) {
            if (initial == null) initial = defaultValue(f, screen);
            if (f.type === 'array' && f.name.toLowerCase() === 'tankallocations') return tankDistribution(f, initial, path, screen);
            if (['ids', 'choices'].includes(f.type) || f.type === 'array' && f.fields?.length === 1 && f.fields[0].lookup) {
                const spec = f.fields?.[0]?.lookup ? { ...f, lookup: f.fields[0].lookup } : f;
                return chooseMany(spec, initial, path, screen);
            }
            if (f.type === 'object') {
                const controls = (f.fields || []).map(child => [child, buildField(child, read(initial, child.name), path + '.' + child.name, screen)]);
                const node = el('fieldset', { class: 'backend-object wide', 'data-field': path }, [el('legend', { text: f.label }), el('div', { class: 'backend-fields' }, controls.map(([, control]) => control.node))]);
                return { node, input: controls[0]?.[1].input, children: controls, get: () => fieldsValue(controls), set: value => controls.forEach(([child, control]) => control.set(read(value, child.name))), validate: () => controls.every(([, control]) => control.validate?.() !== false) };
            }
            if (f.type === 'array' || f.type === 'strings') {
                const primitive = f.type === 'strings' || f.fields?.length === 1 && f.fields[0].name === 'value';
                const fields = f.type === 'strings' ? [{ name: 'value', label: f.label, type: 'text', required: true }] : f.fields || [{ name: 'value', label: 'القيمة', type: 'text', required: true }];
                const rows = [], list = el('div', { class: 'backend-array-rows' });
                const node = el('fieldset', { class: 'backend-array wide', 'data-field': path }, [el('legend', { text: f.label }), list]);
                function add(value = {}) {
                    const index = rows.length, group = el('div', { class: 'backend-array-row' }), controls = fields.map(child => [child, buildField(child, primitive ? value : read(value, child.name), path + '[' + index + '].' + child.name, screen)]);
                    const row = { group, controls }; rows.push(row);
                    const caption = [read(value, 'formLabel'), read(value, 'controlLabel')].filter(Boolean).join(' · ');
                    if (caption) group.append(el('strong', { class: 'backend-array-caption', text: caption }));
                    group.append(el('div', { class: 'backend-fields' }, controls.map(([, control]) => control.node)), button('حذف البند', 'delete', () => { rows.splice(rows.indexOf(row), 1); group.remove(); })); list.append(group);
                }
                node.append(button('إضافة بند', 'new', () => add(primitive ? '' : {})));
                const set = value => { rows.splice(0); list.replaceChildren(); for (const row of Array.isArray(value) ? value : []) add(row); };
                set(initial);
                return { node, input: node.querySelector('input,select,textarea,button'), get: () => rows.map(row => primitive ? row.controls[0][1].get() : fieldsValue(row.controls)), set, validate: () => (!f.required || rows.length > 0) && rows.every(row => row.controls.every(([, control]) => control.validate?.() !== false)) };
            }
            return scalar(f, initial, path, screen);
        }
        function tankDistribution(f, initial, path, screen) {
            let committed = copy(Array.isArray(initial) ? initial : []), dialog, resolveDistribution;
            const summary = el('span', { class: 'tank-distribution-summary' });
            const start = () => {
                if (screen.running || dialog?.open) return;
                const values = currentValues(screen), materials = new Map(), tankOptions = screen.references.get('tanks') || [], materialOptions = screen.references.get('materials') || [];
                const SCALE = 1000000000n;
                const quantity = value => {
                    if (value == null || String(value).trim() === '') return { text: '0', scaled: 0n };
                    const text = window.PetroXWebFields.parseNumber(value, { maximumFractionDigits: 9, signed: false });
                    if (text == null) throw new Error('أدخل كمية غير سالبة حتى تسع خانات عشرية.');
                    const [whole, fraction = ''] = text.split('.'); return { text, scaled: BigInt(whole) * SCALE + BigInt(fraction.padEnd(9, '0')) };
                };
                const textQuantity = value => { const sign = value < 0n ? '-' : '', n = value < 0n ? -value : value, fraction = String(n % SCALE).padStart(9, '0').replace(/0+$/, ''); return sign + n / SCALE + (fraction ? '.' + fraction : ''); };
                const material = (id, required) => {
                    id = String(id || ''); if (!id) return;
                    if (!materials.has(id)) materials.set(id, { id, name: optionLabel(materialOptions.find(item => optionValue(item, 'materials') === id) || { name: 'المادة ' + id }), required: required == null ? null : 0n });
                    const entry = materials.get(id); if (required != null) entry.required = (entry.required || 0n) + quantity(required).scaled;
                };
                for (const row of read(values, 'rows') || []) material(read(row, 'materialId'), read(row, 'quantity'));
                if (!materials.size && read(values, 'materialId')) {
                    let required = read(values, 'quantity');
                    if (read(values, 'currentQuantity') != null) {
                        if (!screen.stockPreview || String(read(screen.stockPreview, 'materialId')) !== String(read(values, 'materialId'))) throw new Error('اقرأ مخزون المادة الحالي قبل توزيع التسوية.');
                        const delta = quantity(read(values, 'currentQuantity')).scaled - quantity(read(screen.stockPreview, 'quantity')).scaled;
                        required = textQuantity(delta > 0n ? delta : 0n);
                    }
                    material(read(values, 'materialId'), required);
                }
                if (!materials.size) for (const row of committed) material(read(row, 'materialId'), null);
                if (!materials.size) throw new Error('أدخل المادة وكميتها في الفاتورة قبل توزيع الخزانات.');
                const working = new Map(committed.map(row => [String(read(row, 'tankId')), String(read(row, 'quantity') ?? '')]));
                for (const m of materials.values()) {
                    const matching = tankOptions.filter(tank => String(read(tank, 'materialId')) === m.id);
                    if (matching.length === 1 && m.required != null && !working.has(optionValue(matching[0], 'tanks')) && m.required <= quantity(read(matching[0], 'capacityLiters')).scaled) working.set(optionValue(matching[0], 'tanks'), textQuantity(m.required));
                }
                const materialBody = el('tbody'), tankBody = el('tbody');
                const table = (headers, body, className) => el('div', { class: 'distribution-table-scroll' }, el('table', { class: 'distribution-grid ' + className }, [el('thead', {}, el('tr', {}, headers.map(text => el('th', { text, scope: 'col' })))), body]));
                const caption = el('h3'), materialRows = new Map(); let selected = materials.keys().next().value;
                const amountFor = id => {
                    let total = 0n;
                    for (const tank of tankOptions.filter(tank => String(read(tank, 'materialId')) === id)) total += quantity(working.get(optionValue(tank, 'tanks'))).scaled;
                    return total;
                };
                function update() {
                    for (const m of materials.values()) {
                        const row = materialRows.get(m.id); row.node.classList.toggle('selected', selected === m.id);
                        try { row.remaining.textContent = m.required == null ? '—' : decimalText(textQuantity(m.required - amountFor(m.id))); }
                        catch { row.remaining.textContent = 'راجع الكميات'; }
                    }
                }
                function renderTanks() {
                    const m = materials.get(selected); caption.textContent = 'خزانات ' + m.name;
                    tankBody.replaceChildren();
                    for (const tank of tankOptions.filter(tank => String(read(tank, 'materialId')) === selected)) {
                        const id = optionValue(tank, 'tanks');
                        const input = el('input', { type: 'text', inputMode: 'decimal', dir: 'ltr', value: working.get(id) || '', 'data-allocation-tank': id, 'aria-label': 'كمية ' + optionLabel(tank), autocomplete: 'off', oninput: () => {
                            working.set(id, input.value);
                            try { quantity(input.value); input.setAttribute('aria-invalid', 'false'); } catch { input.setAttribute('aria-invalid', 'true'); }
                            update();
                        } });
                        tankBody.append(el('tr', {}, [el('td', { text: optionLabel(tank) }), el('td', { text: decimalText(read(tank, 'capacityLiters')), dir: 'ltr' }), el('td', {}, input)]));
                    }
                    if (!tankBody.children.length) tankBody.append(el('tr', {}, el('td', { colSpan: 3, text: 'لا توجد خزانات مهيأة لهذه المادة.' })));
                    update();
                }
                for (const m of materials.values()) {
                    const remaining = el('td', { dir: 'ltr' });
                    const choose = () => { selected = m.id; renderTanks(); };
                    const row = el('tr', { tabIndex: 0, 'data-allocation-material': m.id, onclick: choose, onkeydown: event => { if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); choose(); } } }, [el('td', { text: m.name }), el('td', { text: m.required == null ? '—' : decimalText(textQuantity(m.required)), dir: 'ltr' }), remaining]);
                    materialRows.set(m.id, { node: row, remaining }); materialBody.append(row);
                }
                const content = el('div', { class: 'tank-distribution-content' }, [el('p', { class: 'muted', text: 'اختر المادة ثم أدخل كمياتها في خزاناتها. يُعتمد التوزيع مع حفظ الفاتورة.' }),
                    table(['المادة', 'كمية الفاتورة', 'غير موزع'], materialBody, 'allocation-material-grid'), caption, table(['الخزان', 'السعة باللتر', 'الكمية الموزعة'], tankBody, 'allocation-tank-grid')]);
                renderTanks();
                dialog = window.PetroXWebFields.openEditorDialog({ title: 'توزيع كميات الفاتورة على الخزانات', owner: screen.node, trigger: open, content, className: 'tank-distribution-dialog',
                    onAccept: () => {
                        const plan = [];
                        for (const [tankId, value] of working) {
                            const amount = quantity(value); if (amount.scaled === 0n) continue;
                            const tank = tankOptions.find(t => optionValue(t, 'tanks') === tankId), materialId = String(read(tank, 'materialId') || '');
                            if (!tank || !materials.has(materialId)) throw new Error('يوجد توزيع سابق لخزان أو مادة خارج الفاتورة؛ راجع التوزيع.');
                            if (amount.scaled > quantity(read(tank, 'capacityLiters')).scaled) throw new Error('الكمية الموزعة تتجاوز سعة ' + optionLabel(tank) + '.');
                            plan.push({ tankId, materialId, quantity: amount.text });
                        }
                        for (const m of materials.values()) if (m.required != null && amountFor(m.id) !== m.required) { selected = m.id; renderTanks(); throw new Error('وزّع كامل كمية ' + m.name + ' على خزاناتها دون زيادة.'); }
                        committed = plan; renderSummary(); return true;
                    }, onClose: ({ accepted }) => { dialog = null; resolveDistribution?.(accepted); resolveDistribution = null; } });
            };
            const open = button('توزيع كميات الخزانات', 'fuel', start);
            const node = el('fieldset', { class: 'backend-tank-distribution wide', 'data-field': path }, [el('legend', { text: f.label }), summary, open]);
            function renderSummary() { summary.textContent = committed.length ? `التوزيع المعتمد: ${committed.length} خزان` : 'لم يُعتمد توزيع الخزانات بعد.'; }
            renderSummary();
            return { node, input: open, get: () => copy(committed), set: value => { committed = copy(Array.isArray(value) ? value : []); renderSummary(); }, validate: () => !f.required || committed.length > 0,
                distribute: () => new Promise((resolve, reject) => { resolveDistribution = resolve; try { start(); } catch (error) { resolveDistribution = null; reject(error); } }) };
        }
        function tradeDecimal(value, scale) {
            const text = normalizeDecimal(value);
            if (!/^\+?\d+(?:\.\d*)?$/.test(text)) return null;
            const [whole, rawFraction = ''] = text.replace(/^\+/, '').split('.'), fraction = rawFraction.replace(/0+$/, '');
            if (whole.length > 20 || fraction.length > scale) return null;
            return BigInt(whole) * 10n ** BigInt(scale) + BigInt(fraction.padEnd(scale, '0'));
        }
        function tradeQuotient(numerator, denominator) {
            return (numerator + denominator / 2n) / denominator;
        }
        function tradeText(value, scale) {
            const digits = value.toString().padStart(scale + 1, '0');
            return digits.slice(0, -scale) + ('.' + digits.slice(-scale)).replace(/0+$/, '').replace(/\.$/, '');
        }
        const stationScale = 1000000000n;
        function stationScaled(value) {
            const text = normalizeDecimal(value);
            if (!/^[+-]?\d+(?:\.\d*)?$/.test(text)) return null;
            const negative = text.startsWith('-'), [whole, fraction = ''] = text.replace(/^[+-]/, '').split('.');
            if (whole.length > 20 || fraction.length > 9) return null;
            const scaled = BigInt(whole) * stationScale + BigInt(fraction.padEnd(9, '0'));
            return negative ? -scaled : scaled;
        }
        function stationText(value) {
            const negative = value < 0n, absolute = negative ? -value : value;
            const digits = absolute.toString().padStart(10, '0');
            return (negative ? '-' : '') + digits.slice(0, -9) + ('.' + digits.slice(-9)).replace(/0+$/, '').replace(/\.$/, '');
        }
        function stationRoundedDivision(numerator, denominator) {
            if (denominator === 0n) return null;
            const negative = (numerator < 0n) !== (denominator < 0n), n = numerator < 0n ? -numerator : numerator, d = denominator < 0n ? -denominator : denominator;
            const value = (n + d / 2n) / d;
            return negative ? -value : value;
        }
        function stationMultiply(left, right) { return stationRoundedDivision(left * right, stationScale); }
        function stationDivide(left, right) { return stationRoundedDivision(left * stationScale, right); }
        const stationEventForms = ['frmSettlement', 'frmSpecialBuies', 'frmChangePrices', 'frmFirstAmountMaterials', 'frmIncomMaterials'];
        function stationOutput(name, label) { return { name, label, type: 'number', readOnly: true, clientOnly: true }; }
        function stationOutputs(descriptor) {
            const form = descriptor.permissionForm || descriptor.id;
            const byForm = {
                frmSettlement: { materialId: [stationOutput('systemQuantity', 'الكمية في النظام')], currentQuantity: [stationOutput('difference', 'فارق الكمية')] },
                frmChangePrices: { materialId: [stationOutput('stockQuantity', 'الكمية الحالية'), stationOutput('previousSalePrice', 'السعر السابق')], newPrice: [stationOutput('salePriceDifference', 'فارق الأسعار'), stationOutput('salePriceDifferenceAmount', 'فارق القيمة')], approvedAmount: [stationOutput('remainingAmount', 'الباقي')] },
                frmFirstAmountMaterials: { buyPrice: [{ ...stationOutput('openingAmount', 'القيمة'), readOnly: false }] },
                frmIncomMaterials: { percent: [stationOutput('interestQuantity', 'كمية الفائدة')] },
                frmSpecialBuies: {
                    quantity: [stationOutput('previousQuantity', 'الكمية السابقة'), stationOutput('allQuantity', 'إجمالي الكمية')],
                    materialAmount: [stationOutput('invoiceTotalAmount', 'إجمالي الفاتورة'), stationOutput('buyPrice', 'سعر الشراء'), stationOutput('previousBuyPrice', 'سعر الشراء السابق')],
                    salePrice: [stationOutput('previousSalePrice', 'سعر البيع السابق'), stationOutput('currentSalePrice', 'سعر البيع الحالي'), stationOutput('salePriceDifference', 'فارق سعر البيع'), stationOutput('salePriceDifferenceAmount', 'قيمة فارق سعر البيع')],
                    payAmount: [stationOutput('paidAmount', 'المتبقي من الفاتورة')]
                }
            };
            const after = byForm[form];
            if (!after) return descriptor;
            return { ...descriptor, operations: descriptor.operations.map(operation => {
                if (!['create', 'edit'].includes(operation.kind)) return operation;
                const fields = [];
                for (const field of operation.fields || []) {
                    fields.push(field);
                    for (const output of after[field.name] || []) if (!(operation.fields || []).some(existing => existing.name === output.name)) fields.push(output);
                }
                return { ...operation, fields };
            }) };
        }
        function stationEntryLayout(screen, layout) {
            const orders = {
                frmSettlement: ['materialId','systemQuantity','date','currentQuantity','differenceAccountId','difference','notes'],
                frmSpecialBuies: ['supplierAccountId','materialId','previousQuantity','quantity','materialAmount','allQuantity','currencyId','invoiceTotalAmount','previousSalePrice','salePrice','payAmount','currentSalePrice','buyPrice','paidAmount','salePriceDifference','capitalizeCharges','paymentAccountId','salePriceDifferenceAmount','chargesPaymentAccountId','date','previousBuyPrice','notes','charges','tankAllocations'],
                frmChangePrices: ['supplierAccountId','materialId','stockQuantity','previousSalePrice','newPrice','salePriceDifference','salePriceDifferenceAmount','currencyId','approvedAmount','approvedAccountId','remainingAmount','remainingAccountId','date','notes'],
                frmFirstAmountMaterials: ['materialId','quantity','date','buyPrice','accountId','openingAmount','notes','tankAllocations'],
                frmIncomMaterials: ['materialId','quantity','date','accountId','percent','interestQuantity','notes'],
                frmSpendMaterial: ['accountId','pumpId','workerId','materialId','quantity','date','targetName','carType','carNumber','driverName','phone','spendNumber','notes'],
                frmBuies: ['date','supplierAccountId','currencyId','driverName','payAmount','truckNumber','paymentMethod','accountId','supplierNotes','notes','receiverName','rows','tankAllocations'],
                frmImportMaterials: ['date','supplierAccountId','currencyId','driverName','payAmount','truckNumber','paymentMethod','accountId','supplierNotes','notes','receiverName','rows','tankAllocations'],
                frmReturnsMaterials: ['date','currencyId','payAmount','paymentMethod','accountId','notes','differenceAccountId','separateReturnStorage','rows','tankAllocations'],
                frmDailySalse2: ['date','workTimeId','currencyId','payAmount','paymentMethod','accountId','notes','differenceAccountId','rows']
            };
            const form = stationForm(screen);
            const pumpOrders = {
                materials: ['name','price','storageAccountId','notes'], pumps: ['name','materialId','currentRead','portsCount','notes'],
                workers: ['name','phone','workTimeId','notes'], 'worker-pumps': ['workerId','pumpId','notes']
            };
            const order = form === 'frmPumps' ? pumpOrders[screen.operation.id.split('.')[0]] : orders[form];
            if (!order || !['create', 'edit'].includes(screen.operation?.kind)) return;
            layout.dataset.desktopForm = form;
            layout.classList.add('station-desktop-fields'); layout.dataset.desktopColumns = ['frmSpecialBuies','frmSpendMaterial','frmBuies','frmImportMaterials'].includes(form) ? '3' : '2';
            const nodes = new Map(screen.controls.map(([field, control]) => [field.name, control.node]));
            for (const name of order) { const node = nodes.get(name); if (node) { layout.append(node); nodes.delete(name); } }
            for (const node of nodes.values()) layout.append(node);
            if (['frmBuies','frmImportMaterials','frmReturnsMaterials','frmDailySalse2','frmSpecialBuies'].includes(form)) {
                layout.classList.add('station-invoice-fields');
            }
        }
        function accountingEntryLayout(screen, layout) {
            if (!['create','edit'].includes(screen.operation.kind)) return;
            const orders = {
                frm_currencies: ['CurrencyName','ExchangePrice','BuyPrice','ArabicCode','MinPrice','SellPrice','EnglishCode','MaxPrice'],
                frm_AccountsGroups: ['AccountsGroupName','Notes','AccountsList'],
                frm_AccountsCeiling: ['AccountsGroupID','Amount','AccountID','Notes'],
                frm_UsersGroups: ['groupName','Notes'],
                frm_BranchesGroups: ['UserGroupName','Notes'],
                frm_Users: ['UserName','PermissionGroupId','UserGroupID','Notes','UserState','InitialPassword'],
                frm_DocumentFound: ['DocumentType','Notes','AccountID','TheUserID'],
                frm_ProtectedAccountException: ['AuthUserid','Notes','AccountsGroupID','pername'],
                frm_PersonalInfo: ['TheType','Nationality','Country','TheName','Resident','Mobile','Phone','Address','Fax','Email','Identifier','CardNumber','CardType','CardSource','CardDate','Notes'],
                frm_Emploies: ['AccountID','Jop','Salary','Notes'],
                frm_LockProsesses: ['LockDate','Notes'],
                frm_Document_inventory: ['date','fundAccountId','currencyId','countedAmount','systemAmount','difference','counterpartAccountId','notes']
            };
            const form = stationForm(screen), order = orders[form];
            if (!order) return;
            const object = screen.controls.find(([f]) => f.name === 'values')?.[1];
            const grid = object?.node.querySelector('.backend-fields') || layout;
            grid.classList.add('accounting-desktop-fields');
            grid.dataset.desktopColumns = form === 'frm_currencies' ? '3' : '2';
            const rank = name => order.includes(name) ? order.indexOf(name) : order.length;
            const fields = Array.from(grid.children);
            fields.sort((a,b) => rank(a.dataset.field?.split('.').pop()) - rank(b.dataset.field?.split('.').pop()));
            grid.append(...fields);
        }
        function pumpLinks(screen, layout, actions) {
            const find=name=>screen.controls.find(([f])=>f.name===name)[1];
            const tank=find('tankId'), rows=find('rows'), version=find('version');
            rows.node.remove();
            const all=el('input',{type:'checkbox','aria-label':'تحديد جميع المضخات'});
            const body=el('tbody'), table=el('table',{class:'backend-result-table'},[
                el('thead',{},el('tr',{},[el('th',{},all),...['المضخة','القراءة السابقة','القراءة الحالية','الكمية'].map(text=>el('th',{text}))])),body]);
            let entries=[], loadedTank='', dirty=false;
            const drafts=new Map();
            const sync=()=>{all.checked=entries.length>0 && entries.every(x=>x.check.checked);all.indeterminate=!all.checked && entries.some(x=>x.check.checked);};
            all.onchange=()=>{dirty=true;for(const x of entries)x.check.checked=all.checked;sync();};
            rows.get=()=>entries.map(x=>({pumpId:x.row.pumpId,selected:x.check.checked,previousRead:x.row.previousRead,currentRead:x.input.value||null}));
            rows.validate=()=>entries.length>0 && entries.every(x=>!x.check.checked || x.input.value!=='' && decimalCompare(x.input.value,x.row.previousRead)>=0);
            const load=async(savedTank)=>{
                if (savedTank) drafts.delete(savedTank);
                if (dirty && loadedTank && loadedTank !== savedTank)
                    drafts.set(loadedTank,new Map(rows.get().map(item=>[item.pumpId,item])));
                loadedTank='';dirty=false;
                const id=tank.get(), seq=screen.pumpSequence=(screen.pumpSequence||0)+1;
                entries=[];version.set('');body.replaceChildren();sync();all.disabled=true;
                if(!id)return;
                const data=await api('station/tanks/'+encodeURIComponent(id)+'/pumps');
                if(seq!==screen.pumpSequence||!layout.isConnected)return;
                loadedTank=id;
                dirty=drafts.has(id);
                version.set(data.version);
                entries=data.rows.map(row=>{
                    const draft=drafts.get(id)?.get(row.pumpId);
                    const reading=draft ? (decimalCompare(draft.previousRead,row.previousRead)===0 ? draft.currentRead : '') : row.currentRead;
                    const check=el('input',{type:'checkbox',checked:draft?.selected??row.selected,'aria-label':row.pumpName,onchange:()=>{dirty=true;sync();}});
                    const input=el('input',{type:'number',step:'0.001',min:row.previousRead,value:reading??'', 'aria-label':'القراءة الحالية '+row.pumpName});
                    const qty=el('td',{});const calc=()=>{qty.textContent=input.value===''?'':decimalText(stationText(stationScaled(input.value)-stationScaled(row.previousRead)));};
                    input.addEventListener('input',()=>{dirty=true;if(stationScaled(input.value)!=null)calc();else qty.textContent='';});calc();
                    body.append(el('tr',{},[el('td',{},check),el('td',{text:row.pumpName}),el('td',{text:String(row.previousRead)}),el('td',{},input),qty]));
                    return {row,check,input};
                });
                all.disabled=!entries.length;sync();
            };
            screen.result.replaceChildren(el('div',{class:'backend-table-wrap'},table));
            const submit=actions.firstChild;
            actions.replaceChildren(submit,button('تحديث','refresh',()=>load()),button('إغلاق','close',()=>ctx.closeScreen(screen.key)));
            if(state.descriptors.has('frm_TankConsumptionHistory')){
                const history=button('سجل الربط','report',async()=>{
                    const key='backend:frm_TankConsumptionHistory', selectedTank=tank.get();
                    await ctx.openScreen(key);
                    const historyScreen=state.screens.get(key);
                    const filter=(historyScreen.recordControls || historyScreen.controls).find(([f])=>f.name==='tankId')?.[1];
                    if(!filter || historyScreen.running)return;
                    filter.set(selectedTank);
                    if(historyScreen.inlineEntry){
                        historyScreen.openSequence=(historyScreen.openSequence || 0)+1;
                        historyScreen.record=null;historyScreen.values={};historyScreen.controls=null;
                        historyScreen.selectedIndexes.clear();historyScreen.listValues.page='1';
                        await selectOperation(historyScreen,relatedOperation(historyScreen,'edit',historyScreen.listOperation),{keep:true});
                        await loadRecords(historyScreen);
                    } else await execute(historyScreen,historyScreen.listOperation);
                });
                history.title='سجل الربط';history.setAttribute('aria-label',history.title);history.className='icon-button';history.replaceChildren(el('img',{src:'/assets/icons/clock.png',alt:''}));layout.append(history);
            }
            screen.nav.hidden=true;tank.node.addEventListener('change',()=>ctx.guard(load));
            screen.reloadPumpLinks=savedTank=>load(String(savedTank));
            if(tank.get())ctx.guard(load);
        }

        function inlineRecordActions(screen, operation, layout, actions) {
            const form = stationForm(screen);
            const setup = form === 'frm_TanksSetup', transfer = form === 'frm_TankTransfer';
            const list = screen.listOperation;
            if (!screen.inlineEntry || screen.currencyTrade || !['create','edit'].includes(operation.kind)) return;
            const add = relatedOperation(screen,'create',list), edit = relatedOperation(screen,'edit',list), remove = relatedOperation(screen,'delete',list);

            const find = name => screen.controls.find(([spec])=>spec.name===name)?.[1];
            const reset = async () => {
                if(screen.running || screen.distributing || screen.recordsLoading)return;
                screen.openSequence = (screen.openSequence||0)+1;
                screen.record=null;screen.controls=null;screen.values={};screen.selectedIndexes.clear();
                await selectOperation(screen,add || edit,{keep:true});await loadRecords(screen);
            };
            const submit = actions.querySelector('[type=submit]');
            const submitAction = op => {
                const active=op.id===operation.id;
                const b=active?submit:button(op.title,op.kind==='edit'?'edit':'save',()=>{}, {disabled:true});
                b.textContent=op.kind==='edit'?'تعديل':transfer?'تفريغ':'إضافة';
                b.disabled=!active || (op.kind==='edit' && (!screen.record || read(screen.record,'canEdit')===false));
                return b;
            };
            const controls=[];
            if(add)controls.push(submitAction(add));
            const deleteButton = remove && button('حذف','delete',()=>execute(screen,remove),{
                disabled:!screen.record || read(screen.record,'canDelete') === false || (screen.stationEntry && read(screen.record,'canEdit') === false && read(screen.record,'canDelete') == null)
            });
            if (deleteButton) deleteButton.dataset.command = 'delete';
            if (deleteButton && screen.stationEntry) controls.push(deleteButton);
            if (edit) controls.push(submitAction(edit));
            if (deleteButton && !screen.stationEntry) controls.push(deleteButton);
            controls.push(button('تحديث','refresh',reset));
            if (screen.stationEntry) {
                const print = screen.descriptor.operations.find(o => o.kind === 'pdf' && routeNames(o.route).some(name => ['id','entryId','documentId'].includes(name)));
                if (print) controls.push(button(print.title, 'print', () => printRecord(print, screen.record), { disabled: !screen.record }));
                else if (form === 'frmSpendMaterial') controls.push(button('طباعة السند', 'print', () => {}, { disabled:true }));
                controls.push(button('خروج','close',()=>ctx.closeScreen(screen.key)));
            } else if(screen.descriptor.domain === 'accounting') controls.push(button('خروج','close',()=>ctx.closeScreen(screen.key)));
            actions.replaceChildren(...controls);
            const id=find('id'); if(id)id.node.hidden=true;
            const refresh=screen.recordFilters?.querySelector(':scope > button:last-child');if(refresh?.textContent.includes('تحديث السجلات'))refresh.hidden=true;
            for(const op of screen.descriptor.operations.filter(o=>o.kind==='delete' || (setup||transfer)&&o.kind==='preview')) {
                const b=screen.nav.querySelector('[data-operation="'+op.id+'"]');if(b)b.hidden=true;
            }
            if(![...screen.nav.children].some(b=>!b.hidden))screen.nav.hidden=true;
            if(form==='frm_TankConsumptionHistory'){
                const refresh=button('تحديث','refresh',reset);
                const start=button('تعديل','edit',()=>setEditing(true));
                const cancel=button('إلغاء','close',()=>{
                    for(const [f,c] of screen.controls)c.set(read(screen.record,f.name)??defaultValue(f,screen));
                    setEditing(false);
                });
                const del=remove && button('حذف الربط','delete',()=>execute(screen,remove));
                const close=button('إغلاق','close',()=>ctx.closeScreen(screen.key));
                submit.textContent='حفظ';
                actions.replaceChildren(refresh,start,submit,cancel,...(del?[del]:[]),close);
                function setEditing(editing){
                    screen.historyEditing=editing;
                    const allowed=!!screen.record && read(screen.record,'canEdit')!==false;
                    layout.inert=!editing;
                    screen.result.inert=screen.recordFilters.inert=editing;
                    refresh.disabled=editing;
                    start.disabled=editing || !allowed;
                    submit.disabled=cancel.disabled=!editing;
                    if(del)del.disabled=editing || !allowed;
                }
                if(!screen.historyFilterBound){
                    screen.recordFilters.addEventListener('change',()=>ctx.guard(reset));
                    screen.historyFilterBound=true;
                }
                setEditing(false);
            }
            if(setup && screen.descriptor.operations.some(o=>o.id==='tanks.material-stock')) {
                const stock=button('جلب الكمية المتوفرة','refresh',async()=>{
                    const material=find('materialId').get();if(!material)throw new Error('اختر المادة أولاً.');
                    const value=await api('station/tanks/material-stock/'+encodeURIComponent(material));
                    if(find('materialId').get()===material && layout.isConnected)find('availableLiters').set(value);
                });
                stock.title=stock.textContent;stock.setAttribute('aria-label',stock.title);stock.className='icon-button';stock.replaceChildren(el('img',{src:'/assets/icons/refresh.png',alt:''}));
                find('availableLiters').node.querySelector('.web-field-editor').append(stock);
            }
            if(transfer && operation.kind==='create'){
                const notes=find('notes');
                if(notes)notes.node.hidden=true;
                const source=find('sourceTankId'), target=find('targetTankId');
                const refreshDraft=async()=>{
                    const s=source.get(),t=target.get();
                    find('sourceVersion').set('');find('targetVersion').set('');
                    if(!s||!t||s===t)return;
                    const draft=await api('station/tanks/transfer-draft?'+new URLSearchParams({sourceTankId:s,targetTankId:t}));
                    if(layout.isConnected&&source.get()===s&&target.get()===t){
                        find('sourceVersion').set(draft.sourceVersion);find('targetVersion').set(draft.targetVersion);
                        screen.entryStatus.textContent='المتوفر في المصدر '+draft.sourceBalance+' لتر، والكمية الممكن تفريغها '+draft.maximumQuantityLiters+' لتر';
                    }
                };
                for(const c of [source,target])c.node.addEventListener('change',()=>ctx.guard(refreshDraft));
                if(source.get()&&target.get())ctx.guard(refreshDraft);
            }
        }

        function stationForm(screen) { return screen.descriptor.permissionForm || screen.descriptor.id; }
        function stationValue(screen, name) { return screen.controls?.find(([field]) => field.name === name)?.[1]?.get() ?? read(screen.values, name) ?? ''; }
        function stationSet(screen, name, value) {
            const control = screen.controls?.find(([field]) => field.name === name)?.[1];
            if (control) control.set(value == null ? '' : stationText(value));
        }
        function stationDecorateControls(screen) {
            for (const [field, control] of screen.controls || []) if (field.clientOnly) {
                control.node.classList.add('backend-calculated-field');
                if (['difference', 'salePriceDifference', 'salePriceDifferenceAmount'].includes(field.name)) control.node.dataset.calculatedKind = 'difference';
                if (control.input) control.input.readOnly = field.readOnly !== false;
            }
        }
        function stationSetDifferenceTone(screen, name, value) {
            const control = screen.controls?.find(([field]) => field.name === name)?.[1];
            if (!control) return;
            const scaled = value == null ? null : BigInt(value);
            control.node.dataset.differenceTone = scaled == null || scaled === 0n ? 'zero' : scaled < 0n ? 'negative' : 'positive';
        }
        function stationCalculate(screen) {
            const form = stationForm(screen), materialId = String(stationValue(screen, 'materialId') || '');
            const stock = screen.stockPreview && String(read(screen.stockPreview, 'materialId')) === materialId ? screen.stockPreview : null;
            if (form === 'frmFirstAmountMaterials') {
                stationSet(screen, 'openingAmount', stationMultiply(stationScaled(stationValue(screen, 'quantity')) ?? 0n, stationScaled(stationValue(screen, 'buyPrice')) ?? 0n));
                return;
            }
            if (form === 'frmIncomMaterials') {
                const quantity = stationScaled(stationValue(screen, 'quantity')) ?? 0n, percent = stationScaled(stationValue(screen, 'percent')) ?? 0n;
                stationSet(screen, 'interestQuantity', stationRoundedDivision(quantity * percent, 100n * stationScale));
                return;
            }
            if (form === 'frmChangePrices') {
                const previous = screen.operation?.kind === 'edit' && String(read(screen.record, 'materialId')) === materialId ? stationScaled(read(screen.record, 'currentprice')) : null;
                const price = previous ?? (stock ? stationScaled(read(stock, 'salePrice')) : null), quantity = stock ? stationScaled(read(stock, 'quantity')) : null;
                const next = stationScaled(stationValue(screen, 'newPrice')) ?? 0n, approved = stationScaled(stationValue(screen, 'approvedAmount')) ?? 0n;
                const difference = price == null || next === 0n ? null : next - price;
                const amount = difference == null || quantity == null ? null : stationMultiply(difference, quantity);
                stationSet(screen, 'stockQuantity', quantity); stationSet(screen, 'previousSalePrice', price);
                stationSet(screen, 'salePriceDifference', difference); stationSet(screen, 'salePriceDifferenceAmount', amount);
                stationSet(screen, 'remainingAmount', amount == null ? null : amount - (amount < 0n ? -approved : approved));
                stationSetDifferenceTone(screen, 'salePriceDifference', difference); stationSetDifferenceTone(screen, 'salePriceDifferenceAmount', amount);
                return;
            }
            if (form === 'frmSettlement') {
                const system = stock ? stationScaled(read(stock, 'quantity')) : null;
                const actual = stationScaled(stationValue(screen, 'currentQuantity')) ?? 0n;
                stationSet(screen, 'systemQuantity', system);
                const difference = system == null ? null : actual - system;
                stationSet(screen, 'difference', difference);
                stationSetDifferenceTone(screen, 'difference', difference);
                return;
            }
            if (form !== 'frmSpecialBuies') return;
            const previousQuantity = stock ? stationScaled(read(stock, 'quantity')) : null;
            const previousBuyPrice = stock ? stationScaled(read(stock, 'buyPrice')) : null;
            const savedSalePrice = screen.operation?.kind === 'edit' && String(read(screen.record, 'materialId')) === materialId ? stationScaled(read(screen.record, 'perSalePrice')) : null;
            const previousSalePrice = savedSalePrice ?? (stock ? stationScaled(read(stock, 'salePrice')) : null);
            const quantity = stationScaled(stationValue(screen, 'quantity')) ?? 0n;
            const materialAmount = stationScaled(stationValue(screen, 'materialAmount')) ?? 0n;
            const payAmount = stationScaled(stationValue(screen, 'payAmount')) ?? 0n;
            const charges = screen.controls?.find(([field]) => field.name === 'charges')?.[1]?.get() || [];
            const chargesTotal = charges.reduce((total, charge) => total + (stationScaled(read(charge, 'amount')) ?? 0n), 0n);
            const total = materialAmount + chargesTotal;
            const capitalize = screen.controls?.find(([field]) => field.name === 'capitalizeCharges')?.[1]?.get() === true;
            const buyPrice = quantity === 0n ? 0n : stationDivide(materialAmount + (capitalize ? chargesTotal : 0n), quantity);
            const currentSalePrice = stationScaled(stationValue(screen, 'salePrice'));
            const resolvedSalePrice = currentSalePrice == null || currentSalePrice === 0n ? previousSalePrice : currentSalePrice;
            const priceDifference = resolvedSalePrice == null || previousSalePrice == null || previousSalePrice === 0n ? null : resolvedSalePrice - previousSalePrice;
            const differenceAmount = priceDifference == null || previousQuantity == null ? null : stationMultiply(priceDifference, previousQuantity);
            stationSet(screen, 'previousQuantity', previousQuantity);
            stationSet(screen, 'allQuantity', previousQuantity == null || quantity == null ? null : previousQuantity + quantity);
            stationSet(screen, 'invoiceTotalAmount', total);
            stationSet(screen, 'buyPrice', buyPrice);
            stationSet(screen, 'previousBuyPrice', previousBuyPrice);
            stationSet(screen, 'previousSalePrice', previousSalePrice);
            stationSet(screen, 'currentSalePrice', resolvedSalePrice);
            stationSet(screen, 'salePriceDifference', priceDifference);
            stationSet(screen, 'salePriceDifferenceAmount', differenceAmount);
            stationSet(screen, 'paidAmount', total - payAmount);
            stationSetDifferenceTone(screen, 'salePriceDifference', priceDifference);
            stationSetDifferenceTone(screen, 'salePriceDifferenceAmount', differenceAmount);
        }
        async function refreshStationStock(screen) {
            const form = stationForm(screen);
            if (!['frmSettlement', 'frmSpecialBuies', 'frmChangePrices', 'frmFirstAmountMaterials'].includes(form) || !['create', 'edit'].includes(screen.operation?.kind)) return;
            const materialId = String(stationValue(screen, 'materialId') || ''), entryId = read(screen.values, 'id') || read(screen.values, 'entryId') || '';
            const sequence = screen.stockRequestSequence = (screen.stockRequestSequence || 0) + 1;
            if (!materialId) {
                screen.stockPreview = null; screen.stockPreviewRecordId = '';
                delete screen.values.stockVersion;
                const version = screen.controls?.find(([field]) => field.name === 'stockVersion')?.[1]; version?.set('');
                stationCalculate(screen); return;
            }
            const operation = screen.descriptor.operations.find(item => item.kind === 'preview' && /\/stock\//.test(item.route));
            if (!operation) return;
            screen.stockPreview = null; screen.stockPreviewRecordId = '';
            delete screen.values.stockVersion;
            screen.controls?.find(([field]) => field.name === 'stockVersion')?.[1]?.set('');
            stationCalculate(screen);
            try {
                const req = request(operation, { materialId, entryId });
                const result = await api(req.path, { method: req.method });
                if (sequence !== screen.stockRequestSequence || String(stationValue(screen, 'materialId') || '') !== materialId) return;
                screen.stockPreview = copy(result); screen.stockPreviewRecordId = String(entryId || '');
                screen.values.stockVersion = read(result, 'version') || '';
                screen.controls?.find(([field]) => field.name === 'stockVersion')?.[1]?.set(screen.values.stockVersion);
                stationCalculate(screen);
            } catch (error) {
                if (sequence === screen.stockRequestSequence) { screen.stockPreview = null; screen.stockPreviewRecordId = ''; stationCalculate(screen); errorFocus(screen, error); }
            }
        }
        function bindStationEvents(screen) {
            if (screen.stationEventsBound || !stationEventForms.includes(stationForm(screen))) return;
            screen.stationEventsBound = true;
            const update = event => {
                if (!['create', 'edit'].includes(screen.operation?.kind)) return;
                const target = event.target, wrapper = target.closest?.('[data-field]'), path = wrapper?.dataset.field || '';
                if (!path) return;
                if (stationForm(screen) === 'frmFirstAmountMaterials' && path === 'openingAmount') {
                    const quantity = stationScaled(stationValue(screen, 'quantity')) ?? 0n, amount = stationScaled(stationValue(screen, 'openingAmount')) ?? 0n;
                    stationSet(screen, 'buyPrice', quantity === 0n ? 0n : stationDivide(amount, quantity)); return;
                }
                if (stationForm(screen) === 'frmChangePrices' && path === 'supplierAccountId' && event.type === 'change') screen.controls.find(([field]) => field.name === 'approvedAccountId')?.[1]?.set(stationValue(screen, 'supplierAccountId'));
                if (event.type === 'change' && /^(?:materialId|materialId\[)/i.test(path)) { void refreshStationStock(screen); return; }
                if (['input', 'change'].includes(event.type)) stationCalculate(screen);
            };
            screen.form.addEventListener('input', update); screen.form.addEventListener('change', update);
            screen.form.addEventListener('click', event => {
                const path = event.target.closest?.('[data-field]')?.dataset.field || '';
                if (/^charges(?:\[|$)/.test(path)) queueMicrotask(() => stationCalculate(screen));
            });
        }
        function bindQuickSaleDraft(screen, find, layout) {
            const date = find('date'), shift = find('workTimeId'), rows = find('rows'), version = find('draftVersion');
            const draft = screen.descriptor.operations.find(o => o.id === 'quick-sales.draft');
            if (!draft || !date || !shift || !rows || !version) return;
            let sequence = 0;
            async function loadDraft(keepReadings) {
                const current = ++sequence;
                version.set('');
                if (!date.get() || !shift.get()) return;
                const req = request(draft, { date: date.get(), workTimeId: shift.get(), entryId: screen.record?.entryId || screen.record?.id });
                const result = await api(req.path);
                if (current !== sequence || !layout.isConnected) return;
                if (!keepReadings || !rows.get().length) rows.set(result.rows);
                version.set(result.version);
            }
            for (const control of [date, shift]) control.node.addEventListener('change', () => ctx.guard(() => loadDraft(false)));
            if (date.get() && shift.get()) ctx.guard(() => loadDraft(screen.operation.kind === 'edit'));
        }
        function prepareRecordPeriod(screen) {
            const find = name => screen.recordControls.find(([spec]) => spec.name === name)?.[1];
            const first = find('from'), last = find('to');
            if (!first || !last) return;
            screen.recordDateMode = el('select', { 'aria-label': 'فترة عرض السجلات' }, [el('option', { value: 'day', text: screen.stationEntry ? 'عرض حسب تاريخ' : 'خلال يوم' }), el('option', { value: 'range', text: 'خلال فترة' }), el('option', { value: 'all', text: 'كافة السجلات' })]);
            first.set(ctx.today()); last.set(ctx.today());
            const period = window.PetroXWebFields.datePeriod(screen.recordDateMode, first.node, last.node);
            screen.recordFilters.prepend(period);
            screen.recordFilters.querySelector(':scope > .action-button')?.remove();
            screen.recordFilters.className = 'receipt-inline-toolbar record-period-toolbar';
            if (stationForm(screen) !== 'frm_TankConsumptionHistory') {
                screen.recordFilters.addEventListener('change', () => ctx.guard(async () => {
                    if (screen.recordDateMode.value !== 'all' && !first.get()) return;
                    if (screen.recordDateMode.value === 'range' && (!last.get() || last.get() < first.get())) return;
                    screen.listValues.page = '1';
                    await loadRecords(screen);
                }));
            }
        }
        function tradeLayout(screen, layout, actions) {
            if (!screen.inlineEntry) return;
            const find = name => screen.controls.find(([spec]) => spec.name === name)?.[1];
            const amount = find('sourceAmount'), price = find('price'), sourceCurrency = find('sourceCurrencyId'), targetCurrency = find('targetCurrencyId');
            if (!amount || !price || !sourceCurrency || !targetCurrency) return;
            const valueSpec = { name: 'targetAmount', label: 'القيمة', type: 'decimal', required: true, minimum: '0.0001', maximum: '1000000000000', clientOnly: true };
            const value = scalar(valueSpec, read(screen.values, 'targetAmount'), valueSpec.name, screen);
            screen.controls.push([valueSpec, value]); screen.tradeValue = value;
            const priceCurrency = scalar({ name: 'priceCurrencyId', label: 'عملة السعر', type: 'id', lookup: 'currencies', required: true }, targetCurrency.get(), 'priceCurrencyId', screen);
            const syncCurrencies = (from, to) => { to.set(from.get()); };
            targetCurrency.nativeInput.addEventListener('change', () => syncCurrencies(targetCurrency, priceCurrency));
            priceCurrency.nativeInput.addEventListener('change', () => setTargetCurrency(priceCurrency.get()));
            const setTargetCurrency = targetCurrency.set;
            targetCurrency.set = currency => { setTargetCurrency(currency); priceCurrency.set(currency); };
            function compound(control, currency, label, name) {
                control.node.classList.add('currency-trade-money', 'currency-trade-' + name);
                control.node.querySelector('.web-field-caption').textContent = label;
                control.input.setAttribute('aria-label', label);
                currency.node.querySelector('.web-field-label')?.remove(); currency.node.classList.add('currency-trade-currency');
                control.node.querySelector('.web-field-editor').append(currency.node);
                return control.node;
            }
            const number = field('رقم السند', el('input', { value: screen.values.id || '', readOnly: true, tabIndex: -1, 'aria-label': 'رقم السند', dir: 'ltr' }), { class: 'field currency-trade-number' });
            const date = find('date'), account = find('accountId'), notes = find('notes');
            date.node.classList.add('currency-trade-date'); account.node.classList.add('currency-trade-account'); notes.node.classList.add('currency-trade-notes');
            const main = [compound(amount, sourceCurrency, 'المبلغ', 'amount'), date.node, number, compound(price, priceCurrency, 'السعر', 'price'), compound(value, targetCurrency, 'القيمة', 'value'), account.node, notes.node];
            const extra = screen.controls.filter(([spec, control]) => !['sourceCurrencyId', 'targetCurrencyId', 'id', 'entryId'].includes(spec.name) && !stateField(spec.name) && !main.includes(control.node)).map(([, control]) => control.node);
            const options = el('details', { class: 'currency-trade-options' }, [el('summary', { text: 'خيارات إضافية' }), el('div', { class: 'backend-fields' }, extra), screen.nav]);
            const description = el('div', { class: 'currency-trade-description' }, [notes.node, options]);
            layout.className = 'currency-trade-fields'; layout.replaceChildren(...main.slice(0, -1), description);
            for (const [spec, control] of screen.controls) if (['id', 'entryId'].includes(spec.name) || stateField(spec.name)) { control.node.hidden = true; layout.append(control.node); }
            const reset = async () => { screen.values = {}; screen.record = null; screen.controls = null; await selectOperation(screen, relatedOperation(screen, 'create'), { keep: true }); };
            const refresh = button('تحديث', 'refresh', async () => { await reset(); screen.listValues.page = '1'; await loadRecords(screen); }, { class: 'action-button receipt-refresh' });
            const adding = screen.operation.kind === 'create', editing = screen.operation.kind === 'edit';
            const add = adding ? button('إضافة', 'save', () => {}, { type: 'submit', class: 'action-button primary' }) : button('إضافة', 'save', reset, { class: 'action-button primary' });
            const edit = button('تعديل', 'save', () => {}, { type: 'submit', class: 'action-button receipt-edit', disabled: !editing });
            const buttons = el('div', { class: 'receipt-inline-buttons' }, [refresh, add, edit, button('إغلاق', 'close', () => ctx.closeScreen?.(screen.key))]);
            if (!adding && !editing) buttons.prepend(el('button', { type: 'submit', class: 'action-button', text: screen.operation.title }));
            actions.className = 'receipt-inline-actions currency-trade-actions'; actions.replaceChildren(screen.recordFilters, buttons);
            for (const [control, scale] of [[amount, 4], [price, 8], [value, 4]]) {
                const validate = control.validate;
                control.validate = () => {
                    control.input.setCustomValidity('');
                    if (control.get() !== '' && tradeDecimal(control.get(), scale) == null) { control.input.setCustomValidity('أدخل رقماً غير سالب حتى ' + scale + ' منازل عشرية.'); return false; }
                    return validate();
                };
                control.input.addEventListener('input', event => {
                    if (event.target !== control.input || document.activeElement !== control.input || screen.running) return;
                    const sourceAmount = tradeDecimal(amount.get(), 4);
                    if (sourceAmount == null) return;
                    if (control === value) {
                        const targetAmount = tradeDecimal(value.get(), 4);
                        if (targetAmount != null && sourceAmount > 0n) price.set(tradeText(tradeQuotient(targetAmount * 100000000n, sourceAmount), 8));
                    } else {
                        const rate = tradeDecimal(price.get(), 8);
                        if (rate != null) value.set(tradeText(tradeQuotient(sourceAmount * rate, 100000000n), 4));
                    }
                });
            }
        }
        function fieldsFor(operation) {
            const fields = [...operation.fields];
            for (const name of routeNames(operation.route)) if (!fields.some(f => f.name === name)) {
                const lookup = /\/tanks\/\{id\}/.test(operation.route) ? 'tanks' : '';
                fields.unshift({ name, label: lookup ? 'الخزان' : 'معرف السجل', type: 'id', required: true, lookup });
            }
            return fields;
        }
        function currentValues(screen, validate = false) {
            const body = {};
            for (const [f, control] of screen.controls || []) {
                if (validate && control.validate?.() === false) { control.input?.reportValidity?.(); control.input?.focus?.(); throw Object.assign(new Error('راجع الحقل: ' + f.label), { field: f.name }); }
                if (f.clientOnly) continue;
                const value = control.get();
                if (validate && f.required && stateField(f.name) && value === '') throw Object.assign(new Error('حمّل أحدث بيانات السجل أو المعاينة قبل تنفيذ العملية.'), { field: f.name });
                if (value !== '' && value != null || f.required || ['text', 'textarea', 'password', 'boolean', 'object', 'array', 'ids', 'strings', 'choices'].includes(f.type)) body[f.name] = value;
            }
            if (screen.periodMode && screen.periodFirst) {
                const mode = screen.periodMode.value, date = screen.periodFirst.get(), end = screen.periodLast?.get() || date;
                if (validate && (!date || mode === 'range' && (!end || end < date))) throw new Error('حدد تاريخاً صحيحاً وبداية الفترة قبل نهايتها.');
                const names = new Set(screen.controls.map(([f]) => f.name));
                if (names.has('dateMode')) {
                    body.dateMode = mode; if (names.has('date')) body.date = date;
                    delete body.from; delete body.to;
                    if (mode === 'range') { if (names.has('from')) body.from = date; if (names.has('to')) body.to = end; }
                } else if (names.has('from')) {
                    body.from = date; body.to = mode === 'range' ? end : date;
                    if (mode === 'month') { body.from = date.slice(0, 7) + '-01'; const d = new Date(date + 'T00:00:00Z'); body.to = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth() + 1, 0)).toISOString().slice(0, 10); }
                    if (mode === 'year') { body.from = date.slice(0, 4) + '-01-01'; body.to = date.slice(0, 4) + '-12-31'; }
                    if (mode === 'through') delete body.from;
                }
            }
            if (screen.descriptor.id==='report-currency-differences') {
                body.showBalanceDetails=screen.balanceDetails!==false;
                body.onlySelectedAccounts=true;
            }
            if (screen.descriptor.id==='accounting:exchange-revaluation') body.branchId=screen.periodBranch;
            if (screen.descriptor.id === 'report-operation-history') body.ignoreHistoryDate = !!screen.ignoreHistoryDate;
            return body;
        }
        function saveEditor(screen) { Object.assign(screen.values, currentValues(screen)); if (screen.tradeValue) screen.values.targetAmount = screen.tradeValue.get(); }
        function postingCommand(operation) {
            return operation.kind === 'action' && ['post','unpost'].includes(operation.id);
        }
        function updatePostingButtons(screen) {
            const commands = screen.descriptor.operations.filter(postingCommand);
            if (!commands.length || !['create','edit'].includes(screen.operation.kind)) return;
            const posted = screen.record?.posted ?? screen.record?.journal?.posted;
            for (const op of commands) {
                const button = screen.nav.querySelector('[data-operation="' + op.id + '"]');
                if (button) button.disabled = !screen.record || (op.id === 'post' ? posted === true : posted === false);
            }
            if (screen.record && screen.operation.kind === 'edit') {
                screen.form.querySelector('[type=submit]').disabled = posted === true || screen.record.canEdit === false;
                const remove = screen.form.querySelector('[data-command="delete"]');
                if (remove) remove.disabled = posted === true || screen.record.canDelete === false;
            }
        }
        async function returnToEntry(screen) {
            const draft = screen.entryDraft;
            if (!draft || screen.running || screen.distributing) return;
            screen.entryDraft = null;
            screen.record = draft.record;
            screen.values = draft.values;
            screen.controls = null;
            screen.result.inert = false;
            screen.pager.hidden = false;
            await selectOperation(screen, draft.operation, { keep:true });
            await loadRecords(screen);
        }
        function bindFundInventory(screen, layout, find) {
            const preview = screen.descriptor.operations.find(o => o.kind === 'preview');
            if (!preview) return;
            const outputs = ['systemAmount','difference'].map((name,i) => {
                const spec = stationOutput(name, i ? 'فارق الجرد' : 'رصيد الصندوق');
                const control = scalar(spec, read(screen.record,name),name,screen);
                screen.controls.push([spec,control]); layout.append(control.node);
                return control;
            });
            const names = ['date','fundAccountId','counterpartAccountId','currencyId','countedAmount'];
            let lastKey, pending;
            const values = () => Object.fromEntries(names.map(name => [name,find(name).get()]));
            const refresh = async () => {
                const body = values(), key = JSON.stringify(body), version = find('balanceVersion');
                if (lastKey === key && pending) return pending;
                lastKey = key; version.set(''); outputs.forEach(control => control.set(''));
                pending = null;
                if (Object.values(body).some(value => value == null || value === '')) return;
                const req = request(preview, body);
                if (screen.operation.kind === 'edit' && screen.record?.id) req.path += '?entryId=' + encodeURIComponent(screen.record.id);
                pending = api(req.path, { method:req.method, body:req.body }).then(result => {
                    if (!layout.isConnected || lastKey !== key || JSON.stringify(values()) !== key) return;
                    version.set(result.balanceVersion);
                    outputs[0].set(result.systemAmount); outputs[1].set(result.difference);
                    return result.balanceVersion;
                }).catch(error => {
                    if (lastKey !== key || !layout.isConnected) return;
                    pending = null;
                    throw error;
                });
                return pending;
            };
            screen.refreshFund = refresh;
            for (const name of names) find(name).node.addEventListener('change', () => ctx.guard(refresh));
            ctx.guard(refresh);
        }
        function request(operation, values) {
            let route = pathOnly(operation.route);
            const used = new Set(routeNames(route));
            for (const name of used) { const value = values[name]; if (value == null || value === '') throw Object.assign(new Error('حدد معرف السجل أولاً.'), { field: name }); route = route.replace('{' + name + '}', encodeURIComponent(value)); }
            const body = Object.fromEntries(Object.entries(values).filter(([name]) => !used.has(name)));
            if (operation.method === 'GET') {
                const [path, existing] = route.split('?'), query = new URLSearchParams(existing || '');
                for (const [name, value] of Object.entries(body)) if (value !== '' && value != null) { if (Array.isArray(value)) value.forEach(v => query.append(name, String(v))); else if (typeof value !== 'object') query.set(name, String(value)); }
                return { path: path + (query.size ? '?' + query : ''), method: 'GET' };
            }
            return { path: route, method: operation.method, body };
        }
        function relatedOperation(screen, kind, source = screen.operation) {
            const prefix = source.id.includes('.') ? source.id.split('.')[0] + '.' : '';
            return screen.descriptor.operations.find(o => o.kind === kind && (!prefix || o.id.startsWith(prefix)));
        }
        async function printRecord(operation, row) {
            const record = flattenRecord(row);
            const entryId = read(record, 'entryId') ?? read(record, 'id') ?? read(record, 'documentId');
            const req = request(operation, { ...record, entryId });
            await showPdf(await api(req.path, { method: req.method, body: req.body }));
        }
        function flattenRecord(result) {
            let value = result?.record || result;
            if (!value || typeof value !== 'object' || Array.isArray(value)) return {};
            const values = { ...copy(value.values || {}), ...copy(value.header || {}), ...copy(value) };
            if (value.entryId != null) values.id = value.entryId;
            if (value.groupId != null) values.id = value.groupId;
            if (value.branchId != null) values.id = value.branchId;
            if (value.preferences) values.expectedRevision = value.revision;
            if (value.values && !value.accounts) values.accounts = copy(value.values);
            const precision = read(value.values, 'displayDecimalPlaces');
            if (precision != null) values.displayDecimalPlaces = precision;
            return values;
        }
        function absorb(screen, result, operation) {
            if (!result || typeof result !== 'object' || Array.isArray(result)) return;
            const values = flattenRecord(result);
            const pumpDraft = /\/(?:daily-sales|quick-sales)\/draft(?:\?|$)/.test(operation.route), stockPreview = /\/stock\//.test(operation.route);
            if (stockPreview) screen.stockPreview = copy(result);
            if (pumpDraft || stockPreview) delete values.version;
            Object.assign(screen.values, values);
            if (['preview', 'draft'].includes(operation.kind) || /draft|stock/.test(operation.id)) {
                if (result.version) {
                    if (pumpDraft) screen.values.draftVersion = result.version;
                    if (stockPreview) screen.values.stockVersion = result.version;
                }
                if (result.balanceVersion) screen.values.balanceVersion = result.balanceVersion;
            }
            if (values.version && !['preview', 'draft'].includes(operation.kind)) screen.record = values;
        }
        async function selectOperation(screen, operation, { keep = false } = {}) {
            if (screen.running || screen.distributing || screen.fieldsLoading) return;
            if (screen.inlineEntry && operation.kind === 'list') { await loadRecords(screen, operation); return; }
            if (screen.controls) saveEditor(screen);
            const report = screen.descriptor.id.startsWith('report-');
            if (report && operation.kind === 'pdf') { await execute(screen, operation); return; }
            if (screen.inlineEntry && screen.controls && ['create','edit'].includes(screen.operation?.kind) && ['preview','action'].includes(operation.kind) && !screen.entryDraft) {
                screen.openSequence = (screen.openSequence || 0) + 1;
                const draftFields = Object.fromEntries(screen.controls.map(([spec,control]) => [spec.name,control.get()]));
                screen.entryDraft = { operation:screen.operation, record:screen.record, values:copy({ ...screen.values, ...draftFields }) };
                if (operation.kind === 'action' && routeNames(operation.route).includes('id')) screen.values = { id:screen.record?.id, version:screen.record?.version };
                else screen.values = {};
                screen.result.inert = true;
            }
            if (screen.operation?.id === operation.id && screen.controls && keep) { for (const [f, control] of screen.controls) control.set(read(screen.values, f.name) ?? defaultValue(f, screen)); return; }
            if (operation.kind === 'create' && !keep && screen.operation && !['preview', 'draft', 'create'].includes(screen.operation.kind)) { screen.values = {}; screen.record = null; screen.selectedIndexes.clear(); }
            if (screen.currencyTrade && screen.inlineEntry) { screen.form.after(screen.recordFilters, screen.nav); screen.tradeValue = null; }
            else if (screen.form.contains(screen.nav)) screen.form.after(screen.nav);
            screen.operation = operation; screen.refreshFund = null; refreshers.set(screen, []);
            const fields = fieldsFor(operation).filter(f => !confirmationField(f.name));
            const transition = screen.formTransition = (screen.formTransition || 0) + 1;
            screen.fieldsLoading = true;
            screen.form.inert = true;
            try { await warm(fields, screen); }
            finally { screen.form.inert = false; screen.fieldsLoading = false; }
            if (transition !== screen.formTransition) return;
            screen.controls = fields.map(f => [f, buildField(f, read(screen.values, f.name) ?? (f.name === 'entryId' ? screen.values.id : undefined), f.name, screen)]);
            const layout = el('div', { class: 'backend-fields' }, screen.controls.map(([, control]) => control.node));
            const actions = el('div', { class: 'backend-submit-row' }, [el('button', { type: 'submit', class: 'action-button primary', text: operation.title }), button('مسح الحقول', 'close', async () => { screen.values = {}; screen.controls = null; await selectOperation(screen, operation, { keep: true }); })]);
            screen.form.replaceChildren(...(report || screen.inlineEntry ? [] : [el('h2', { text: operationTitle(screen, operation) })]), layout, screen.error, actions);
            screen.periodMode = screen.periodFirst = screen.periodLast = null;
            const find = name => screen.controls.find(([f]) => f.name === name)?.[1];
            const firstDate = find('date') || find('from'), lastDate = find('to');
            if (firstDate && (report || lastDate)) {
                let mode = find('dateMode')?.nativeInput || find('dateMode')?.input;
                if (!mode) mode = el('select', { 'aria-label': 'نوع عرض التاريخ' }, ['day','through','range','month','year'].map((value, i) => el('option', { value, text: ['خلال يوم','حتى يوم','خلال الفترة','خلال شهر','خلال سنة'][i] })));
                if (!find('dateMode')) { mode.value = report ? 'through' : 'range'; if (report) mode.disabled = true; }
                const first = firstDate.node, last = lastDate?.node || window.PetroXWebFields.create('date', { label: 'إلى', value: ctx.today(), pinnable: false });
                if (!firstDate.get()) firstDate.set(ctx.today()); if (lastDate && !lastDate.get()) lastDate.set(ctx.today());
                const period = window.PetroXWebFields.datePeriod(mode, first, last); period.classList.add('report-options-row');
                find('dateMode')?.node.remove(); if (find('date') && find('from')) find('from').node.remove(); layout.append(period);
                screen.periodMode = mode; screen.periodFirst = firstDate; screen.periodLast = lastDate;
            }
            screen.controls.forEach(([f, control]) => { if (['page','pageSize','rowIndexes','selectedRowIndexes'].includes(f.name) || stateField(f.name) || stationForm(screen) === 'frmSettlement' && f.name === 'tankAllocations') control.node.hidden = true; if (f.type === 'boolean') { control.node.classList.add('report-options-row'); layout.append(control.node); } if (f.lookup === 'accounts' || f.lookup === 'account-numbers') control.node.classList.add('report-account-field'); if (f.name === 'reportKind') { control.node.classList.add('report-type-field'); layout.prepend(control.node); } });
            if (report) {
                const accountFields = [...layout.children].filter(node => node.classList.contains('report-account-field'));
                let anchor = [...layout.children].find(node => node.classList.contains('web-field') && !node.matches('.report-type-field,.report-options-row,.report-account-field'));
                for (const account of accountFields) if (anchor) { anchor.after(account); anchor = account; }
                if (!screen.desktopReport && !find('reportKind')) layout.prepend(field('نوع التقرير', el('select', { disabled: true }, el('option', { text: screen.descriptor.title })), { class: 'field report-type-field' }));
                const reset = actions.lastChild; reset.remove();
                for (const printing of screen.descriptor.operations.filter(o => o.kind === 'pdf')) actions.append(button(printing.title, 'print', () => execute(screen, printing)));
                if (!screen.descriptor.operations.some(o => o.kind === 'pdf')) actions.append(button('طباعة الكل', 'print', () => {}, { disabled: true }), button('طباعة المحدد', 'print', () => {}, { disabled: true }));
                actions.append(button('إغلاق', 'close', () => ctx.closeScreen?.(screen.key))); screen.nav.hidden = true;
            }
            if (screen.descriptor.id === 'accounting:accounts' && ['create','edit'].includes(operation.kind)) {
                const fields = find('values');
                const child = name => fields.children.find(([spec]) => spec.name === name)[1];
                const parent = child('FatherNumber'), number = child('AccountNumber');
                number.input.readOnly = true;
                const grid = fields.node.querySelector('.backend-fields');
                grid.classList.add('account-directory-fields');
                for (const name of ['FatherNumber','AccountName','AccountType','AccountNumber','AccountReference']) grid.append(child(name).node);
                const original = operation.kind === 'edit' ? screen.record?.values : null;
                parent.nativeInput.addEventListener('change', async () => {
                    const selected = parent.get();
                    number.set('');
                    if (!selected) return;
                    if (original && String(read(original,'FatherNumber')) === selected) { number.set(read(original,'AccountNumber')); return; }
                    try {
                        const next = await api('accounting/accounts/next-number?parent=' + encodeURIComponent(selected));
                        if (parent.get() === selected) number.set(next.number);
                    } catch (error) { if (parent.get() === selected && parent.node.isConnected) errorFocus(screen,error); }
                });
            }
            if (stationForm(screen)==='frm_TankConsumptionStart' && operation.kind==='edit') pumpLinks(screen,layout,actions);
            inlineRecordActions(screen,operation,layout,actions);
            if (screen.periodEnd) await periodEndFields(screen, layout, actions);
            else if (screen.desktopReport) await desktopReportFields(screen, layout, actions);
            stationEntryLayout(screen, layout);
            if (screen.recordDateMode && !screen.currencyTrade && ['create','edit'].includes(operation.kind)) {
                actions.prepend(screen.recordFilters);
                actions.classList.add('entry-actions-with-period');
            }
            if (screen.currencyTrade) tradeLayout(screen, layout, actions);
            if (screen.descriptor.id === 'accounting:fund-inventory' && ['create','edit'].includes(operation.kind)) bindFundInventory(screen,layout,find);
            accountingEntryLayout(screen,layout);
            if (screen.inlineEntry && !screen.currencyTrade && screen.descriptor.domain === 'accounting' && !screen.nav.hidden && ['create','edit'].includes(operation.kind)) {
                actions.insertBefore(screen.nav,actions.lastElementChild);
            }
            if (screen.entryDraft) actions.append(button('العودة إلى الإدخال','close',()=>returnToEntry(screen)));
            if (stationForm(screen) === 'frmDailySalse2' && ['create','edit'].includes(operation.kind)) bindQuickSaleDraft(screen, find, layout);
            screen.error.hidden = true;
            screen.controls.forEach(([, control]) => control.node.field?.syncControl?.());
            screen.nav.querySelectorAll('button').forEach(node => { const active = node.dataset.operation === operation.id; node.classList.toggle('active', active); node.setAttribute('aria-pressed', String(active)); });
            for (const command of screen.descriptor.operations.filter(o => o.kind === 'action' && routeNames(o.route).includes('id'))) {
                const node = screen.nav.querySelector('[data-operation="' + command.id + '"]');
                if (node) node.disabled = !(screen.entryDraft?.record || screen.record);
            }
            if (screen.inlineEntry && operation.kind==='edit' && !screen.record) actions.querySelector('[type=submit]').disabled=true;
            updatePostingButtons(screen);
            if (!fields.length) screen.form.classList.add('backend-no-fields'); else screen.form.classList.remove('backend-no-fields');
            if (stationEventForms.includes(stationForm(screen))) {
                bindStationEvents(screen); stationDecorateControls(screen); stationCalculate(screen);
                const materialId = String(stationValue(screen, 'materialId') || ''), entryId = String(read(screen.values, 'id') || read(screen.values, 'entryId') || '');
                if (['create', 'edit'].includes(operation.kind) && materialId && (!screen.stockPreview || String(read(screen.stockPreview, 'materialId')) !== materialId || screen.stockPreviewRecordId !== entryId)) void refreshStationStock(screen);
            }
        }
        function displayValue(value, key = '') {
            if (typeof value === 'boolean') return value ? 'نعم' : 'لا';
            if (value == null || value === '') return '—';
            if (/^(?:state|status)$/i.test(key)) return ({ pending: 'قيد الانتظار', running: 'قيد التنفيذ', completed: 'مكتملة', failed: 'تعذرت', interrupted: 'توقفت قبل الاكتمال' })[value] || String(value);
            if (/^kind$/i.test(key) && ['backup','restore'].includes(value)) return value === 'backup' ? 'نسخ احتياطي' : 'استعادة معزولة';
            if (/^(?:UpdatedAt|CreatedAt|EnterTime)$/i.test(key) && /^\d{4}-\d{2}-\d{2}[T ]/.test(String(value))) return String(value).slice(0, 16).replace('T', ' ');
            if (identifier(key)) return String(value);
            const normalized = String(value).replace(/,(?=\d{3}(?:,|\.|$))/g, '');
            return numeric(normalized) ? decimalText(normalized) : String(value);
        }
        function fieldTitles(screen, operation) {
            const titles = new Map(), prefix = operation.id.includes('.') ? operation.id.split('.')[0] + '.' : '';
            const collect = fields => { for (const f of fields || []) { if (!titles.has(f.name.toLowerCase())) titles.set(f.name.toLowerCase(), f.label); collect(f.fields); } };
            collect(operation.fields);
            for (const op of screen.descriptor.operations.filter(o => !prefix || o.id.startsWith(prefix))) collect(op.fields);
            return titles;
        }
        function resultBlock(value, title = '', depth = 0, titles = new Map()) {
            if (value == null) return el('p', { class: 'muted', text: 'لا توجد بيانات.' });
            if (Array.isArray(value)) return staticTable(value, title, titles);
            if (typeof value !== 'object') return el('p', { text: displayValue(value) });
            const node = el('section', { class: 'backend-result-block' }); if (title) node.append(el('h3', { text: title }));
            const scalars = Object.entries(value).filter(([key, item]) => !internal(key) && (item == null || typeof item !== 'object'));
            if (scalars.length) node.append(el('dl', { class: 'backend-result-values' }, scalars.flatMap(([key, item]) => [el('dt', { text: titles.get(key.toLowerCase()) || auditTitle(key) }), el('dd', { text: displayValue(item, key) })])));
            if (depth < 5) for (const [key, item] of Object.entries(value)) if (item && typeof item === 'object' && !sensitive(key) && !['columns', 'appliedFilters'].includes(key)) {
                const details = el('details', { open: depth < 1 }, [el('summary', { text: (titles.get(key.toLowerCase()) || auditTitle(key)) + (Array.isArray(item) ? ' (' + item.length + ')' : '') }), resultBlock(item, '', depth + 1, titles)]); node.append(details);
            }
            return node;
        }
        function staticTable(rows, title = '', titles = new Map()) {
            const block = el('div', { class: 'backend-table-wrap' }); if (title) block.append(el('h3', { text: title }));
            if (!rows.length) { block.append(el('p', { class: 'muted', text: 'لا توجد سجلات.' })); return block; }
            const objects = rows.map(row => row && typeof row === 'object' ? row : { value: row });
            const keys = [...new Set(objects.flatMap(row => Object.keys(row)))].filter(key => !internal(key));
            const titleFor = key => titles.get(key.toLowerCase()) || auditTitle(key);
            block.append(el('table', { class: 'backend-result-table' }, [el('thead', {}, el('tr', {}, keys.map(key => el('th', { scope: 'col', text: titleFor(key) })))), el('tbody', {}, objects.map(row => el('tr', {}, keys.map(key => el('td', { 'data-label': titleFor(key) }, row[key] && typeof row[key] === 'object' ? resultBlock(row[key], '', 4, titles) : displayValue(row[key], key))))))]));
            return block;
        }
        function desktopGrid(screen, result, operation) {
            const report = screen.node.dataset.report;
            const grid = el('div', {class:'desktop-grid-scroll'});
            const table = el('table', {class:'backend-result-table desktop-result-table','aria-label':screen.descriptor.title});
            const head = el('thead'), body = el('tbody');
            const columns = result.columns.filter(c => !c.hidden || report==='currency-differences' && ['الرصيد','حالته'].includes(c.title));
            const detailAttrs = c => report==='currency-differences' && ['الرصيد','حالته'].includes(c.title) ? {'data-balance-detail':true, hidden:!screen.balanceDetails} : {};
            if (report === 'trial-balance') {
                head.append(el('tr', {}, ['رصيد أول الفترة','حركة الفترة','رصيد آخر الفترة'].map(text=>el('th',{text,colSpan:2,scope:'colgroup'})).concat(columns.slice(6).map(c=>el('th',{text:c.title,rowSpan:2,scope:'col'})))),
                    el('tr', {}, columns.slice(0,6).map((c,i)=>el('th',{text:i%2?'دائن':'مدين',scope:'col'}))));
            } else if(report==='exchange-revaluation') {
                const single=c=>el('th',{text:c.title,rowSpan:2,scope:'col'});
                head.append(el('tr',{},[single(columns[0]),...['المبلغ','المقابل التاريخي','المقابل الحالي','الفارق'].map(text=>el('th',{text,colSpan:2,scope:'colgroup'})),...columns.slice(9).map(single)]),
                    el('tr',{},columns.slice(1,9).map((_,i)=>el('th',{text:i%2?'دائن':'مدين',scope:'col'}))));
            } else head.append(el('tr', {}, columns.map(c=>el('th',{text:c.title,scope:'col',...detailAttrs(c)}))));
            table.append(head,body); grid.append(table); screen.result.replaceChildren(grid);
            const details = el('div',{class:'desktop-history-detail'});
            if (report==='operation-history') screen.result.append(details);
            const offset = (Number(result.page)-1)*Number(result.pageSize);
            let last = null, loaded = offset, next = Number(result.page)+1, pending = false, total = Number(result.totalRows);
            const selectRow = (index,event) => {
                if (!event.ctrlKey && !event.metaKey && !event.shiftKey) screen.selectedIndexes.clear();
                if (event.shiftKey && last != null) for (let n=Math.min(last,index); n<=Math.max(last,index); n++) screen.selectedIndexes.add(n);
                else if ((event.ctrlKey || event.metaKey) && screen.selectedIndexes.has(index)) screen.selectedIndexes.delete(index);
                else screen.selectedIndexes.add(index);
                last=index;
                for (const row of body.rows) row.setAttribute('aria-selected',String(screen.selectedIndexes.has(Number(row.dataset.index))));
            };
            const appendRows = rows => {
                const fragment = document.createDocumentFragment();
                for (const row of rows) {
                    const index=loaded++, tr=el('tr',{class:'report-result-row',tabIndex:0,'data-index':index,'aria-selected':String(screen.selectedIndexes.has(index))});
                    tr.dataset.reportTone=row.rowTone || 'plain';
                    if(row.loss) tr.classList.add('loss-row');
                    for (const c of columns) {
                        const raw=read(row,c.key);
                        tr.append(el('td',{'data-label':c.title,...detailAttrs(c),text:raw==null || raw==='' ? '' : displayValue(raw,c.key)}));
                    }
                    const choose=event=>{
                        selectRow(index,event);
                        if(report==='operation-history') {
                            const split=name=>String(read(row,name) ?? '').split('$');
                            const previous=split('Description'), current=split('DescriptionNew');
                            const records=split('columnsname').map((name,i)=>({'الحقل':name,'القيمة السابقة':previous[i] || '', 'القيمة الجديدة':current[i] || ''}));
                            details.replaceChildren(staticTable(records));
                        }
                    };
                    tr.addEventListener('click',choose);
                    tr.addEventListener('keydown',event=>{
                        if(event.key===' '||event.key==='Enter') {event.preventDefault();choose(event);}
                        if(event.key==='ArrowDown'||event.key==='ArrowUp') {
                            const sibling=event.key==='ArrowDown'?tr.nextElementSibling:tr.previousElementSibling;
                            if(sibling){event.preventDefault();sibling.focus();sibling.click();}
                        }
                    });
                    fragment.append(tr);
                }
                body.append(fragment);
            };
            appendRows(result.rows);
            if(report==='trial-balance' && result.summary?.balanced != null) {
                const totals=result.summary;
                const names=['رصيد أول الفترة','حركة الفترة','رصيد آخر الفترة'], pairs=[['openingDebit','openingCredit'],['debit','credit'],['closingDebit','closingCredit']];
                const differences=pairs.map(([a,b],i)=>{
                    const diff=stationScaled(totals[a])-stationScaled(totals[b]);
                    return diff===0n?'':names[i]+' — فرق '+decimalText(stationText(diff<0n?-diff:diff))+(diff>0n?' لصالح المدين':' لصالح الدائن');
                }).filter(Boolean);
                screen.result.append(el('div',{class:'trial-balance-status '+(totals.balanced?'balanced':'unbalanced'),text:totals.balanced?'الميزان متزن: المدين يساوي الدائن في رصيد أول الفترة وحركة الفترة ورصيد آخر الفترة.':'الميزان غير متزن للحسابات المعروضة — '+differences.join('؛ ')}));
            }
            const filter=copy(screen.reportFilter);
            const more=async()=>{
                if(pending || loaded>=total || !grid.isConnected || grid.scrollTop+grid.clientHeight+48<grid.scrollHeight) return;
                pending=true;
                try {
                    const req=request(operation,{...filter,page:next,pageSize:result.pageSize});
                    const data=await api(req.path,{method:req.method,body:req.body});
                    if(!grid.isConnected)return;
                    appendRows(data.rows); total=data.rows.length?Number(data.totalRows):loaded; next++;
                } catch(error) { if(grid.isConnected) errorFocus(screen,error); }
                finally {pending=false;}
            };
            grid.addEventListener('scroll',more);
            if (window.requestAnimationFrame) window.requestAnimationFrame(more);
        }
        function renderResult(screen, result, operation) {
            if (screen.entryDraft && operation.id === 'payroll.preview') {
                screen.pager.hidden = true;
                screen.result.replaceChildren(staticTable(result.rows || [], operation.title, new Map([
                    ['employeeid','رقم الموظف'],['accountid','رقم الحساب'],['accountname','الموظف'],['job','الوظيفة'],['salary','الراتب'],['existingentryid','القيد السابق']
                ])), el('p',{text:'إجمالي الرواتب: ' + displayValue(result.total) + ' — المبلغ المتبقي للترحيل: ' + displayValue(result.pendingTotal)}));
                screen.result.inert = false;
                return;
            }
            if (screen.inlineEntry && !['list', 'report'].includes(operation.kind)) { screen.entryStatus.textContent = operation.title + ' — ' + (result?.documentNumber ? 'رقم ' + result.documentNumber : 'تمت العملية'); return; }
            if (screen.periodEnd && operation.kind === 'preview' && result?.rows) { periodEndGrid(screen,result,operation); return; }
            if (screen.desktopReport && operation.kind === 'report' && result?.columns) { desktopGrid(screen, result, operation); return; }
            const labels = fieldTitles(screen, operation);
            const rows = Array.isArray(result) ? result : result?.items || result?.rows;
            screen.result.replaceChildren();
            if (!Array.isArray(rows) || !['list', 'report'].includes(operation.kind)) {
                screen.result.append(resultBlock(result, '', 0, labels));
                if (screen.descriptor.id === 'managed-database' && result?.id) screen.result.append(button('تحديث حالة العملية', 'refresh', async () => { screen.values.id = result.id; await selectOperation(screen, screen.descriptor.operations.find(o => o.id === 'operation'), { keep: true }); await execute(screen); }));
                return;
            }
            const page = Number(result.page || screen.values.page || 1), size = Number(result.pageSize || screen.values.pageSize || 100);
            const total = Number(result.totalRows ?? result.total ?? result.totalCount ?? rows.length), pages = Math.max(1, Math.ceil(total / size));
            const setPage = async next => { if (screen.inlineEntry) { screen.listValues.page = String(next); await loadRecords(screen, operation); } else { screen.values.page = String(next); screen.controls.find(([f]) => f.name === 'page')?.[1].set(String(next)); await execute(screen); } };
            const pageInput = el('input', { type: 'number', min: 1, max: pages, value: page, 'aria-label': 'الصفحة', onchange: () => ctx.guard(() => setPage(Math.min(pages, Math.max(1, Number(pageInput.value) || 1)))) });
            const pageSize = el('select', { 'aria-label': 'حجم الصفحة' }, [...new Set([30,50,100,200,500,size])].sort((a,b)=>a-b).map(value => el('option', { value, text: value }))); pageSize.value = String(size);
            pageSize.addEventListener('change', () => { if (screen.inlineEntry) screen.listValues.pageSize = pageSize.value; else { screen.values.pageSize = pageSize.value; screen.controls.find(([f]) => f.name === 'pageSize')?.[1].set(pageSize.value); } ctx.guard(() => setPage(1)); });
            screen.pager ||= el('div');
            window.PetroXWebFields.recordPager(screen.pager, [button('الأولى',null,()=>setPage(1),{disabled:page<=1}), button('السابق',null,()=>setPage(page-1),{disabled:page<=1}), pageInput, el('span',{text:'من '+pages}), button('التالي',null,()=>setPage(page+1),{disabled:page>=pages}), button('الأخيرة',null,()=>setPage(pages),{disabled:page>=pages}), el('span',{class:'records-page-size-label',text:'حجم الصفحة'}), pageSize]);
            if (!screen.pager.parentNode) screen.header.append(screen.pager);
            const selectionStatus = el('span', { class: 'muted', text: screen.selectedIndexes.size + ' صف محدد' });
            screen.result.append(el('div', { class: 'backend-result-heading' }, [el('strong', { text: result?.title || operation.title }), el('span', { class: 'muted', text: `${rows.length} سجل معروض${result?.totalRows != null || result?.total != null ? ' من ' + (result.totalRows ?? result.total) : ''}` }), operation.kind === 'report' ? selectionStatus : null]));
            const flatRows = rows.map(row => row?.values ? { ...row.values, id: row.id, version: row.version } : row);
            const descriptions = new Map(); for (const op of screen.descriptor.operations) for (const f of op.fields || []) { descriptions.set(f.name.toLowerCase(), f.label); for (const child of f.fields || []) descriptions.set(child.name.toLowerCase(), child.label); }
            const declared = result?.columns?.filter(c => !c.hidden && !internal(c.key)).map(c => ({ key: c.key, title: c.title || c.name || auditTitle(c.key) }));
            const keys = [...new Set(flatRows.flatMap(row => row && typeof row === 'object' ? Object.keys(row) : ['value']))].filter(key => !internal(key) && !['canEdit', 'canDelete', 'rowKind', 'rowType', 'rowTone'].includes(key) && (flatRows.some(row => row?.[key] == null || typeof row?.[key] !== 'object')));
            if (screen.descriptor.id === 'accounting:accounts') {
                const parentKey = keys.findIndex(key => key.toLowerCase() === 'fathernumber');
                if (parentKey >= 0) keys.splice(parentKey,1);
                descriptions.set('fathername','الحساب الأب');
            }
            const tankColumns = stationForm(screen)==='frm_TanksSetup' ? [['name','اسم الخزان'],['materialName','المادة'],['capacityLiters','السعة'],['availableLiters','الكمية المتوفرة']] :
                stationForm(screen)==='frm_TankTransfer' ? [['movementDate','التاريخ'],['sourceName','الخزان المصدر'],['targetName','الخزان الهدف'],['materialName','المادة'],['quantityLiters','الكمية باللتر']] :
                stationForm(screen)==='frm_TankConsumptionHistory' ? [['id','الرقم'],['tankName','الخزان'],['pumpName','المضخة'],['materialName','المادة'],['selected','العملية'],['effectiveAt','تاريخ ووقت التحويل'],['previousRead','القراءة السابقة'],['currentRead','قراءة التحويل'],['canEdit','قابل للتعديل']] : null;
            const amanatColumns = {
                frmIncomMaterials: [['id','الرقم'],['accountName','حساب الأمانات'],['materialName','المادة'],['quantity','الكمية'],['percent','نسبة الفائدة'],['date','التاريخ'],['notes','ملاحظات']],
                frmSpendMaterial: [['id','الرقم'],['accountName','حساب الأمانات'],['pumpName','المضخة'],['workerName','العامل'],['materialName','المادة'],['quantity','الكمية'],['targetName','الجهة'],['carType','نوع المركبة'],['carNumber','رقم اللوحة'],['driverName','اسم السائق'],['phone','تلفون السائق'],['spendNumber','رقم أمر الصرف'],['date','التاريخ'],['notes','ملاحظات']]
            };
            const desktopColumns = tankColumns || amanatColumns[stationForm(screen)];
            const columns = desktopColumns ? desktopColumns.map(([key,title])=>({key,title})) : declared?.length ? declared : keys.map(key => ({ key, title: descriptions.get(key.toLowerCase()) || auditTitle(key) }));
            if (!columns.length && !rows.length) columns.push({title:'السجلات'});
            const table = el('table', { class: 'backend-result-table', 'data-operation':operation.id }), body = el('tbody'), all = el('input', { type: 'checkbox', 'aria-label': 'تحديد جميع الصفوف المعروضة' });
            const reportRows = operation.kind === 'report';
            const hasPrint = screen.descriptor.operations.some(item => item.kind === 'pdf' && routeNames(item.route).some(name => ['id', 'entryId', 'documentId'].includes(name)));
            const hasRecordActions = !reportRows && !screen.stationEntry && !tankColumns && (!!relatedOperation(screen, 'edit', operation) || !!relatedOperation(screen, 'delete', operation) || hasPrint);
            if(tankColumns) screen.pager.hidden=true;
            table.append(el('thead', {}, el('tr', {}, [(tankColumns || screen.stationEntry) ? null : el('th', {}, all), ...columns.map(c => el('th', { scope: 'col', text: c.title })), reportRows || hasRecordActions ? el('th', { text: reportRows ? 'السجل' : 'العمليات' }) : null])), body);
            if (!rows.length) {
                all.disabled=true;
                body.append(el('tr',{},el('td',{class:'grid-empty',colSpan:table.tHead.rows[0].cells.length,text:'لا توجد سجلات ضمن الخيارات المحددة.'})));
            }
            const offset = (page - 1) * size;
            const rowControls = [];
            flatRows.forEach((row, index) => {
                const globalIndex = offset + index, check = el('input', { type: 'checkbox', checked: screen.selectedIndexes.has(globalIndex), 'aria-label': 'تحديد الصف ' + (globalIndex + 1) });
                const tr = el('tr', { tabIndex: 0 });
                const toggle = () => { if (check.checked) screen.selectedIndexes.add(globalIndex); else screen.selectedIndexes.delete(globalIndex); tr.classList.toggle('selected', check.checked); screen.values.rowIndexes = [...screen.selectedIndexes].sort((a, b) => a - b); screen.values.selectedRowIndexes = [...screen.values.rowIndexes]; selectionStatus.textContent = screen.selectedIndexes.size + ' صف محدد'; };
                check.addEventListener('change', toggle); rowControls.push(check);
                const editOperation = relatedOperation(screen, 'edit', operation);
                const history=stationForm(screen)==='frm_TankConsumptionHistory';
                const canEdit = !!editOperation && (history || read(row,'canEdit') !== false);
                const editable = !reportRows && (canEdit || screen.stationEntry && (hasPrint || relatedOperation(screen, 'delete', operation)));
                const open = async () => {
                    if (!editable || screen.running || screen.distributing || screen.fieldsLoading || screen.recordsLoading || screen.historyEditing || (screen.inlineEntry && screen.listOperation!==operation)) return;
                    const sequence = screen.openSequence = (screen.openSequence || 0) + 1;
                    const get = relatedOperation(screen, 'read', operation) || relatedOperation(screen, 'record', operation);
                    const rowValues = flattenRecord(rows[index]);
                    let record = rowValues;
                    if (get) {
                        const req = request(get, Object.fromEntries(fieldsFor(get).map(f => [f.name, read(rowValues, f.name)])));
                        const result = await api(req.path, { method: req.method, body: req.body });
                        record = { ...rowValues, ...flattenRecord(result) };
                    }
                    if (sequence !== screen.openSequence || screen.running || screen.distributing) return;
                    screen.record = record; screen.values = { ...record }; screen.controls = null;
                    const editor = editOperation || relatedOperation(screen, 'create', operation);
                    await selectOperation(screen, editor, {keep:true});
                    if (!canEdit) screen.form.querySelector('[type=submit]').disabled = true;
                    if (sequence !== screen.openSequence) return;
                    body.querySelectorAll('.record-focused').forEach(node => node.classList.remove('record-focused'));
                    tr.classList.add('record-focused');
                };
                const rowKind = String(read(row, 'rowKind') ?? read(row, 'rowType') ?? '').toLowerCase();
                const reportKind = /^(?:total|opening|closing|data|account)$/.test(rowKind) ? rowKind : 'data';
                const rawDifference = read(row, 'deffQuantity') ?? read(row, 'difference') ?? read(row, 'differenceQuantity');
                const scaledDifference = stationScaled(rawDifference);
                const differenceTone = scaledDifference == null || scaledDifference === 0n ? 'zero' : scaledDifference < 0n ? 'negative' : 'positive';
                if (!reportRows && screen.descriptor.permissionForm === 'frmSettlement') tr.classList.add('settlement-row', 'settlement-' + differenceTone);
                if (reportRows) tr.classList.add('report-result-row', 'report-' + reportKind);
                if (reportRows && read(row, 'rowTone')) tr.dataset.reportTone = read(row, 'rowTone');
                const cells = columns.map(c => {
                    const cell = el('td', { 'data-label': c.title }, displayValue(read(row, c.key), c.key));
                    if(history && c.key==='selected')cell.textContent=read(row,c.key)?'ربط':'فك الربط';
                    if(history && c.key==='canEdit')cell.textContent=read(row,c.key)?'نعم':'لا';
                    if (!reportRows && screen.descriptor.permissionForm === 'frmSettlement' && (/^(?:deffQuantity|difference|differenceQuantity)$/i.test(c.key) || /^(?:state|status|الحالة)$/i.test(c.key))) {
                        cell.classList.add('settlement-difference-cell'); cell.dataset.differenceTone = differenceTone;
                    }
                    return cell;
                });
                const actions = [];
                const deleteOperation = relatedOperation(screen, 'delete', operation);
                const iconAction = (title, iconName, action, disabled = false) => el('button', { type: 'button', class: 'icon-button', title, 'aria-label': title, disabled, onclick: event => { event.stopPropagation(); ctx.guard(action); } }, el('img', { src: '/assets/icons/' + iconName + '.png', alt: '' }));
                if (hasRecordActions) {
                    if (editOperation) actions.push(iconAction('تعديل', 'edit', open, read(row, 'canEdit') === false));
                    if (deleteOperation) actions.push(iconAction('حذف', 'delete', async () => {
                        if (screen.inlineEntry) {
                            const previous=screen.record;
                            screen.record=flattenRecord(rows[index]);
                            try { await execute(screen,deleteOperation); }
                            finally { if(screen.record)screen.record=previous; }
                        } else {
                            saveEditor(screen); screen.record=flattenRecord(rows[index]); Object.assign(screen.values,screen.record);
                            await selectOperation(screen,deleteOperation,{keep:true}); await execute(screen,deleteOperation);
                        }
                    }, read(row, 'canDelete') === false));
                    const printOperation = screen.descriptor.operations.find(item => item.kind === 'pdf' && routeNames(item.route).some(name => ['id', 'entryId', 'documentId'].includes(name)));
                    if (printOperation) actions.push(iconAction('طباعة', 'print', async () => {
                        await printRecord(printOperation, row);
                    }));
                }
                if(!tankColumns && !screen.stationEntry) tr.append(el('td', { 'data-label': 'تحديد' }, check));
                tr.append(...cells);
                if (reportRows) tr.append(el('td', { 'data-label': 'السجل' }, String(globalIndex + 1)));
                else if (hasRecordActions) tr.append(el('td', { 'data-label': 'العمليات' }, el('div', { class: 'row-actions' }, actions)));
                if (editable) {
                    tr.addEventListener('click', event => { if (!event.target.closest('button,input,select,textarea,a,label')) ctx.guard(open); });
                    tr.addEventListener('keydown', event => {
                        if (event.target === tr && ['Enter',' '].includes(event.key)) { event.preventDefault(); ctx.guard(open); }
                    });
                }
                toggle(); body.append(tr);
            });
            all.addEventListener('change', () => rowControls.forEach(check => { check.checked = all.checked; check.dispatchEvent(new Event('change')); }));
            screen.result.append(el('div', { class: 'backend-table-wrap' }, table));
            if (result.summary) screen.result.append(resultBlock(result.summary, 'الإجماليات', 0, labels));
        }
        function errorFocus(screen, error) {
            screen.error.textContent = error.message; screen.error.hidden = false;
            const name = error.field?.replace(/^\$\.?/, '')?.toLowerCase();
            if (name) {
                const nodes = [...screen.form.querySelectorAll('[data-field]')], node = nodes.find(n => n.dataset.field.toLowerCase() === name) || nodes.find(n => n.dataset.field.toLowerCase().endsWith('.' + name));
                if (node?.focus && node.field) node.focus(); else node?.querySelector('input,select,textarea,button')?.focus();
            }
        }
        async function committed(screen, result, operation, pending) {
            if (screen.descriptor.id === 'basic-settings' && operation.kind === 'edit')
                setDisplayPlaces(Number(read(result?.values, 'displayDecimalPlaces')));
            ctx.clearPending(pending); absorb(screen, result, operation);
            if (!screen.reloadPumpLinks || operation.kind !== 'edit') renderResult(screen, result, operation);
            notify((screen.descriptor.id === 'managed-database' && ['pending','running'].includes(result?.state) ? 'بدأت العملية: ' : 'تمت العملية: ') + operation.title);
            references.clear(); state.lookups.clear();
            if (screen.descriptor.id === 'display-settings') await ctx.refreshPreferences();
            for (const [key, opened] of state.screens) if (key !== screen.key) opened.loaded = false;
            if (operation.kind === 'delete') { screen.record = null; delete screen.values.version; delete screen.values.id; }
        }
        async function write(screen, operation, req) {
            if (operation.requiresConfirmation) {
                if (!await confirm('هل تريد ' + operation.title + (screen.values.id ? ' للسجل ' + screen.values.id : '') + '؟')) return null;
                for (const f of operation.fields) if (['confirm', 'confirmed'].includes(f.name)) req.body[f.name] = true;
            }
            const pending = { userId: state.user.userId, kind: 'backend', backendScreen: screen.key, operationId: operation.id, title: operation.title, path: req.path, method: req.method, body: copy(req.body), key: screen.resumeKey || crypto.randomUUID(), ...(screen.recoverySeed ? { screenSeed: copy(screen.recoverySeed) } : {}) };
            if (screen.descriptor.id === 'managed-database') pending.requestStatePath = 'system/database/operations/' + pending.key;
            const resuming = !!screen.resumeKey; delete screen.resumeKey;
            ctx.beginPending(pending, { resume: resuming });
            try {
                for (;;) {
                    try {
                        const result = await api(req.path, { method: req.method, body: pending.body, key: pending.key });
                        if (result == null || typeof result !== 'object') throw Object.assign(new Error('لم يصل تأكيد صالح للعملية. تحقق من نتيجتها.'), { httpStatus: 200, code: 0 });
                        await committed(screen, result, operation, pending); return result;
                    }
                    catch (error) {
                        if (error.code === 4094 && error.details?.existingRequestKey) {
                            pending.existingRequestKey = error.details.existingRequestKey; ctx.persistPending(pending);
                            const previous = await api('backend/requests/' + encodeURIComponent(pending.existingRequestKey));
                            if (previous.state === 'completed') {
                                renderResult(screen, previous.result, operation);
                                if (!await confirm(error.message + '\nعُرضت نتيجة العملية السابقة. هل تريد إنشاء عملية ثانية مستقلة؟')) { ctx.clearPending(pending); return null; }
                                pending.body.confirmDuplicate = true; delete pending.existingRequestKey; ctx.persistPending(pending); continue;
                            }
                            throw error;
                        }
                        if (confirmationField(error.field || '') && error.httpStatus === 409 || confirmationField(error.field || '') && error.code && error.httpStatus === 400) {
                            if (!await confirm(error.message)) { ctx.clearPending(pending); return null; }
                            pending.body[error.field] = true; ctx.persistPending(pending); continue;
                        }
                        if (error.httpStatus >= 400 && error.httpStatus < 500 && ![401, 403].includes(error.httpStatus) && ![4090, 4093, 4094, 4096].includes(error.code)) ctx.clearPending(pending);
                        throw error;
                    }
                }
            } finally { ctx.finishPending(pending); }
        }
        async function execute(screen, operation = screen.operation) {
            if (screen.running || screen.distributing || screen.fieldsLoading) return;
            if(screen.historyEditing===false && operation.kind==='edit')return;
            screen.error.hidden = true;
            let completed = false;
            try {
                if (screen.form.querySelector('.is-refreshing')) throw new Error('انتظر اكتمال تحديث القائمة قبل تنفيذ العملية.');
                if (screen.refreshFund && ['create','edit'].includes(operation.kind)) {
                    screen.distributing = true;
                    try {
                        if (!await screen.refreshFund()) throw new Error('أكمل حقول الجرد لاحتساب رصيد الصندوق قبل الحفظ.');
                    } finally { screen.distributing = false; }
                }
                const allocation = screen.controls.find(([f, control]) => control.distribute)?.[1];
                if (allocation && !['GET','DELETE'].includes(operation.method) && ['create','edit'].includes(operation.kind)) {
                    for (const [f, control] of screen.controls) if (!control.distribute && control.validate?.() === false) throw new Error('راجع الحقل: ' + f.label);
                    screen.distributing = true;
                    try { if (!await allocation.distribute()) return; } finally { screen.distributing = false; }
                }
                const selectedField = operation.fields.find(f => ['rowIndexes', 'selectedRowIndexes'].includes(f.name));
                if (operation.kind === 'pdf' && selectedField) screen.controls.find(([f]) => f.name === selectedField.name)?.[1].set([...screen.selectedIndexes].sort((a, b) => a - b));
                const recordCommand = screen.inlineEntry && operation !== screen.operation && (operation.kind === 'delete' || postingCommand(operation));
                const values = recordCommand ? Object.fromEntries(fieldsFor(operation).filter(f=>!confirmationField(f.name)).map(f=>[f.name,read(screen.record,f.name)])) : currentValues(screen, true);
                Object.assign(screen.values, values);
                if (screen.descriptor.id === 'accounting:accounts' && values.values && ['create','edit'].includes(operation.kind)) {
                    const original = screen.record?.values;
                    // Allocate again under the server transaction when creating or moving an account.
                    if (operation.kind === 'create' || String(read(original,'FatherNumber')) !== String(values.values.FatherNumber))
                        values.values = { ...values.values, AccountNumber: '' };
                }
                if (operation.kind === 'pdf' && (screen.descriptor.id.startsWith('report-') || selectedField)) {
                    if (!screen.reportFilter) throw new Error('اعرض التقرير أولاً لتطابق الطباعة النتائج.');
                    if (filterSignature(values) !== filterSignature(screen.reportFilter)) throw new Error('تغيّرت خيارات التقرير. اعرض التقرير مجدداً قبل الطباعة.');
                    if (selectedField) { values[selectedField.name] = [...screen.selectedIndexes].sort((a, b) => a - b); if (!values[selectedField.name].length) throw new Error('حدد صفوفاً من التقرير أولاً.'); if (screen.snapshotVersion) values.expectedSnapshotVersion = screen.snapshotVersion; }
                }
                if(screen.periodEnd && ['pdf','create'].includes(operation.kind)){
                    if(!screen.periodPreview || !values.version) throw new Error('اعرض الأرصدة الحالية أولاً.');
                    if(operation.kind==='pdf'){
                        for(const key of Object.keys(values)) if(!operation.fields.some(f=>f.name===key))delete values[key];
                        delete values.selectedAccountIds;
                        values.expectedVersion=screen.periodPreview.version;
                        if(operation.fields.some(f=>f.name==='selectedAccountIds' && f.required)){
                            values.selectedRowIndexes=[...screen.selectedIndexes].map(i=>screen.periodRowIndexes[i]);
                            if(!values.selectedRowIndexes.length)throw new Error('حدد صفوف الحسابات للطباعة.');
                        }
                    }
                }
                const req = request(operation, values), reading = req.method === 'GET' || ['preview', 'draft', 'report', 'pdf', 'dashboard'].includes(operation.kind);
                screen.running = true; screen.form.setAttribute('aria-busy', 'true'); screen.form.querySelector('[type=submit]').disabled = true;
                const result = reading ? await api(req.path, { method: req.method, body: req.body }) : await write(screen, operation, req);
                if (result == null) return;
                completed = true;
                if (operation.kind === 'pdf' || result.mimeType === 'application/pdf') await showPdf(result);
                else {
                    if (operation.kind === 'report') {
                        if (!screen.reportFilter || filterSignature(values) !== filterSignature(screen.reportFilter) || result.snapshotVersion && screen.snapshotVersion !== result.snapshotVersion) { screen.selectedIndexes.clear(); screen.values.rowIndexes = []; screen.values.selectedRowIndexes = []; }
                        screen.reportFilter = copy(values); screen.snapshotVersion = result.snapshotVersion; if (result.snapshotVersion) screen.values.expectedSnapshotVersion = result.snapshotVersion;
                    }
                    if (postingCommand(operation) && recordCommand) {
                        screen.record = flattenRecord(result);
                        screen.values.version = screen.record.version;
                    } else if (operation.kind !== 'list' && operation.kind !== 'report') absorb(screen, result, operation);
                    if(screen.reloadPumpLinks && operation.kind==='edit')await screen.reloadPumpLinks(values.tankId);
                    else renderResult(screen, result, operation);
                    for (const [f, control] of screen.controls) if (stateField(f.name) && !screen.reloadPumpLinks) control.set(read(screen.values, f.name));
                    if (screen.tradeValue && read(result, 'targetAmount') != null) screen.tradeValue.set(read(result, 'targetAmount'));
                }
            } catch (error) { errorFocus(screen, error); }
            finally { screen.running = false; screen.form.removeAttribute('aria-busy'); const submit = screen.form.querySelector('[type=submit]'); if (submit) submit.disabled = !!screen.form.querySelector('.is-refreshing') || (screen.inlineEntry && screen.operation.kind==='edit' && (!screen.record || read(screen.record,'canEdit')===false || screen.historyEditing===false)); }
            updatePostingButtons(screen);
            if (completed && postingCommand(operation)) {
                await loadRecords(screen);
            } else if (completed && screen.entryDraft && operation.kind === 'action') {
                await returnToEntry(screen);
            } else if (completed && screen.inlineEntry && ['create', 'edit', 'delete'].includes(operation.kind)) {
                screen.values = {}; screen.record = null; screen.controls = null; screen.selectedIndexes.clear();
                await selectOperation(screen, relatedOperation(screen, 'create', operation) || relatedOperation(screen, 'edit', operation), { keep: true });
                try { await loadRecords(screen); } catch (error) { notify('تم الحفظ، وتعذر تحديث السجلات: ' + error.message, true); }
            }
        }
        async function loadRecords(screen, operation = screen.listOperation) {
            if (!operation) return;
            const sequence = screen.listSequence = (screen.listSequence || 0) + 1;
            screen.listOperation = operation; screen.recordsLoading = true; screen.result.setAttribute('aria-busy', 'true');
            try {
                const values = { ...screen.listValues };
                for (const [spec] of screen.recordControls || []) delete values[spec.name];
                Object.assign(values, fieldsValue(screen.recordControls || []));
                if (screen.recordDateMode) {
                    const from = screen.recordControls.find(([spec]) => spec.name === 'from')?.[1].get();
                    if (screen.recordDateMode.value === 'all') { delete values.from; delete values.to; }
                    else { values.from = from; values.to = screen.recordDateMode.value === 'range' ? screen.recordControls.find(([spec]) => spec.name === 'to')?.[1].get() : from; }
                }
                const req = request(operation, values); const result = await api(req.path, { method: req.method, body: req.body });
                if (sequence !== screen.listSequence) return;
                screen.listValues = values; renderResult(screen, result, operation);
            } catch (error) {
                if (sequence === screen.listSequence) throw error;
            } finally {
                if (sequence === screen.listSequence) { screen.recordsLoading = false; screen.result.removeAttribute('aria-busy'); }
            }
        }
        async function init(screen, descriptor) {
            descriptor = stationOutputs(descriptor);
            if (!descriptor.id.startsWith('document-print:')) {
                const printing = [...state.descriptors?.values() || []].filter(d => d.id.startsWith('document-print:') && d.permissionForm === descriptor.permissionForm);
                descriptor = { ...descriptor, operations: [...descriptor.operations, ...printing.flatMap(d => d.operations.map(o => ({ ...o, id: d.id + ':' + o.id })))] };
            }
            screen.periodEnd = ['accounting:account-closure','accounting:exchange-revaluation'].includes(descriptor.id);
            screen.desktopReport = screen.periodEnd || descriptor.id.startsWith('report-') && reportMenuForms.has(descriptor.permissionForm);
            if (screen.desktopReport) { screen.node.classList.add('desktop-report'); screen.node.dataset.report = descriptor.id.split(/:|report-/).pop(); }
            screen.currencyTrade = /^accounting:currency-trade:(buy|sell)$/.test(descriptor.id);
            if (screen.currencyTrade) screen.node.classList.add('currency-trade-screen');
            screen.descriptor = descriptor; screen.values = {}; screen.selectedIndexes = new Set(); screen.controls = null;
            const createOperation = descriptor.operations.find(o => o.kind === 'create');
            screen.listOperation = descriptor.operations.find(o => o.kind === 'list' && !/lookups/.test(o.id));
            screen.inlineEntry = descriptor.id !== 'managed-database' && !!screen.listOperation && (!!createOperation || descriptor.operations.some(o=>o.kind === 'edit'));
            screen.stationEntry = screen.inlineEntry && (descriptor.domain === 'station' || descriptor.operations.some(o => o.route.includes('/station/')));
            screen.listValues = {};
            screen.node.classList.add('backend-screen');
            screen.nav = el('div', { class: 'backend-operations', role: 'group', 'aria-label': 'عمليات الشاشة' });
            screen.form = el('form', { class: 'backend-form', onsubmit: event => { event.preventDefault(); ctx.guard(() => execute(screen)); } });
            screen.error = el('p', { class: 'form-error', role: 'alert', hidden: true }); screen.result = el('div', { class: 'backend-results', 'aria-live': 'polite' });
            const heading = el('h1', { class: 'receipt-screen-heading', text: descriptor.title });
            screen.entryStatus = el('p', { class: 'backend-entry-status', role: 'status' });
            screen.frame = el('div', { class: 'backend-input-frame receipt-inline-host' }, [heading, screen.form, screen.nav, screen.entryStatus]);
            window.PetroXWebFields.foldSection(screen.frame, heading, () => [screen.form, screen.nav, screen.recordFilters].filter(Boolean));
            screen.pager = el('div');
            screen.header = window.PetroXWebFields.recordsHeader(screen.frame, screen.pager);
            screen.node.append(screen.header, screen.result);
            if (descriptor.id.startsWith('report-')) screen.node.classList.add('report-records-screen');
            if (['report-profit-loss', 'report-financial-position'].includes(descriptor.id)) {
                screen.node.classList.add('financial-report');
                screen.node.prepend(heading);
            }
            const inlinePreview = op => op.kind === 'preview' && /\/(?:amanat\/balance|stock\/|quick-sales\/draft)/.test(op.route);
            const navigation = descriptor.operations.filter(op => {
                if (inlinePreview(op) && (createOperation || descriptor.domain === 'station')) return false;
                if (!screen.inlineEntry) return true;
                if ((screen.currencyTrade || descriptor.id === 'accounting:fund-inventory') && op.kind === 'preview') return false;
                if (op.kind === 'pdf' && routeNames(op.route).some(name => ['id','entryId','documentId'].includes(name))) return false;
                if (['create','list','read','record','edit'].includes(op.kind)) return false;
                return !screen.stationEntry || !['preview','delete','pdf'].includes(op.kind);
            });
            for (const op of navigation) screen.nav.append(el('button', { type:'button', 'data-operation':op.id,
                text:operationTitle(screen, op), onclick:() => ctx.guard(() => screen.inlineEntry && postingCommand(op) ? execute(screen, op) : selectOperation(screen, op)) }));

            if (screen.inlineEntry) {
                const fields = fieldsFor(screen.listOperation).filter(f => !stateField(f.name) && !['page','pageSize'].includes(f.name));
                await warm(fields, screen);
                const recordScreen = { ...screen, operation: screen.listOperation };
                screen.recordControls = fields.map(f => [f, buildField(f, defaultValue(f, recordScreen), f.name, recordScreen)]);
                for (const f of fieldsFor(screen.listOperation)) screen.listValues[f.name] = defaultValue(f, recordScreen);
                const records = el('div', { class: 'backend-record-filters' }, screen.recordControls.map(([, control]) => control.node));
                const refresh = button('تحديث السجلات', 'refresh', () => { screen.listValues.page = '1'; return loadRecords(screen); });
                screen.form.after(records); records.append(refresh); screen.recordFilters = records;
                const lists = descriptor.operations.filter(o=>o.kind==='list' && !/lookups/.test(o.id));
                if(lists.length>1){
                    const selector=el('select',{'aria-label':'سجلات الشاشة'},lists.map(op=>el('option',{value:op.id,text:operationTitle(screen,op)})));
                    records.prepend(field('السجلات',selector));
                    selector.addEventListener('change',()=>ctx.guard(async()=>{
                        if(screen.running || screen.recordsLoading){selector.value=screen.listOperation.id;return;}
                        const op=lists.find(item=>item.id===selector.value);
                        screen.listOperation=op;screen.listValues={};screen.record=null;screen.values={};screen.controls=null;
                        screen.selectedIndexes.clear();screen.openSequence=(screen.openSequence||0)+1;
                        await selectOperation(screen,relatedOperation(screen,'create',op) || relatedOperation(screen,'edit',op),{keep:true});
                        await loadRecords(screen,op);
                    }));
                }
                prepareRecordPeriod(screen);
                if (!screen.recordDateMode && stationForm(screen) !== 'frm_TankConsumptionHistory') {
                    for (const [,control] of screen.recordControls) control.node.addEventListener('change', () => ctx.guard(async () => {
                        screen.listValues.page = '1';
                        await loadRecords(screen);
                    }));
                }
                screen.nav.hidden = !screen.nav.children.length;
            }
            const first = stationForm(screen)==='frm_TankConsumptionStart' && descriptor.operations.some(o=>o.kind==='edit') ? descriptor.operations.find(o=>o.kind==='edit') : screen.periodEnd ? descriptor.operations.find(o=>o.kind==='preview') || descriptor.operations[0] : screen.inlineEntry ? createOperation || descriptor.operations.find(o=>o.kind==='edit') : descriptor.operations.find(o => o.kind === 'list' && !/lookups/.test(o.id)) || descriptor.operations.find(o => ['record', 'read', 'report'].includes(o.kind)) || descriptor.operations[0];
            await selectOperation(screen, first, { keep: true });
        }
        async function load(screen) { if (screen.desktopReport && screen.descriptor.id === 'report-trial-balance') { await execute(screen); return; } if (screen.inlineEntry) { await loadRecords(screen); return; } if (screen.operation && !fieldsFor(screen.operation).some(f => f.required && !read(screen.values, f.name) && !defaultValue(f, screen)) && ['list', 'record', 'read'].includes(screen.operation.kind)) await execute(screen); }
        async function recovered(screen, result, pending) {
            if (!screen) return;
            const operation = screen.descriptor.operations.find(o => o.id === pending.operationId) || screen.operation;
            let sameDraft = false;
            try {
                const req = request(operation, currentValues(screen, false));
                sameDraft = screen.operation.id === operation.id && window.PetroXPendingOperations.identity({ ...pending, body: req.body, path: req.path, method: req.method }) === window.PetroXPendingOperations.identity(pending);
            } catch { /* A different or unfinished editor remains available. */ }
            if (sameDraft) { Object.assign(screen.values, copy(pending.body || {})); absorb(screen, result, operation); }
            renderResult(screen, result, operation);
        }
        async function resumeWithInput(screen, pending) {
            const existing = [...document.querySelectorAll('.backend-recovery-dialog')].find(node => node.dataset.pendingRecoveryKey === pending.key);
            if (existing) { existing.querySelector('input')?.focus(); return; }
            const operation = screen.descriptor.operations.find(o => o.id === pending.operationId);
            if (!operation) throw new Error('لم تعد العملية الأصلية متاحة لهذا المستخدم.');
            // The recovery form edits only the redacted secrets in a separate copy.
            // The open screen's operation, controls and unfinished draft stay intact.
            const body = copy(pending.body), inputs = [];
            function collect(fields, values, prefix = '') {
                for (const f of fields || []) {
                    const name = own(values, f.name) || f.name, path = prefix + f.name;
                    if (f.type === 'password' || /password/i.test(f.name)) {
                        const input = el('input', { type: 'password', required: true, autocomplete: 'off', 'aria-label': f.label });
                        inputs.push({ input, values, name, node: field(f.label, input, { 'data-field': path }) });
                    } else if (f.type === 'object') {
                        const child = values[name] || {}, count = inputs.length;
                        collect(f.fields, child, path + '.');
                        if (inputs.length > count && values[name] == null) values[name] = child;
                    }
                    else if (f.type === 'array') for (const [index, row] of (values[name] || []).entries()) collect(f.fields, row, path + '[' + index + '].');
                }
            }
            collect(operation.fields, body);
            if (!inputs.length) throw new Error('تعذر تحديد حقول كلمات المرور لإتمام الطلب الأصلي.');
            const dialog = el('dialog', { class: 'backend-recovery-dialog', 'data-pending-recovery-key': pending.key, 'aria-label': 'إتمام العملية المعلقة' });
            const recovery = { key: pending.backendScreen, descriptor: screen.descriptor, values: body, resumeKey: pending.key, result: el('div'), running: false };
            recovery.error = el('p', { class: 'form-error', role: 'alert', hidden: true });
            const save = el('button', { type: 'submit', class: 'action-button primary', text: 'إتمام العملية' });
            recovery.form = el('form', { class: 'backend-form', onsubmit: event => { event.preventDefault(); ctx.guard(async () => {
                if (recovery.running || !recovery.form.reportValidity()) return;
                for (const item of inputs) item.values[item.name] = item.input.value;
                recovery.running = true; save.disabled = true; recovery.error.hidden = true;
                try {
                    const result = await write(recovery, operation, { path: pending.path, method: pending.method, body });
                    if (result != null) { dialog.close(); await ctx.refreshAffectedScreens(); }
                } catch (error) { recovery.resumeKey = pending.key; errorFocus(recovery, error); }
                finally { recovery.resumeKey = pending.key; recovery.running = false; save.disabled = false; }
            }); } }, [el('h2', { text: operation.title }), el('p', { text: 'أعد إدخال كلمات المرور لإتمام الطلب الأصلي.' }), ...inputs.map(item => item.node), recovery.error,
                el('div', { class: 'backend-submit-row' }, [save, button('إغلاق', 'close', () => { if (!recovery.running) dialog.close(); })])]);
            dialog.append(recovery.form); document.body.append(dialog);
            dialog.addEventListener('cancel', event => { if (recovery.running) event.preventDefault(); });
            dialog.addEventListener('close', () => { for (const item of inputs) item.input.value = ''; dialog.remove(); }, { once: true });
            dialog.showModal(); inputs[0].input.focus();
        }
        return { init, load, recovered, resumeWithInput, selectOperation, execute, write, request, buildField, currentValues, flattenRecord, renderResult, references, refreshFamily, reset: () => { references.clear(); refreshers.clear(); } };
    }
    function renderConfiguredDashboard(ctx, data, top) { return window.PetroXDashboard.render(ctx.element, data, top); }
    window.PetroXWorkbench = { create, parseJSON, setDisplayPlaces, decimalText, decimalCompare, normalizeDecimal, renderConfiguredDashboard, pathOnly };
})();
