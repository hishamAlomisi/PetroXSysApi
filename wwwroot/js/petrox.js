/* PetroX ASP.NET interface. All business reads and writes use the existing API. */
(() => {
    'use strict';
    const $ = id => document.getElementById(id);
    const state = { token: sessionStorage.getItem('petrox-token'), user: null, menus: [], screens: new Map(), descriptors: new Map(), menuRoutes: new Map(), active: 'home', lookups: new Map(), notices: [], preferencesRevision: -1, editing: null, mutationKey: null, mutationSignature: null, busy: false, pdfUrl: null, pending: null };
    const voucherFormTemplate = $('voucher-form').cloneNode(true);
    const suspendedVouchers = new Map();
    const pendingOperations = window.PetroXPendingOperations.create();
    state.pending = pendingOperations.list()[0] || null;
    window.PetroXWebDisplaySettings.apply(window.PetroXWebDisplaySettings.defaults());
    const kindTitles = { payment: 'سند صرف عملاء', receipt: 'سند قبض عملاء', simple: 'قيد بسيط' };
    const routes = { 'سندصرفعملاءToolStripMenuItem': 'payment', 'سندقبضعملاءToolStripMenuItem': 'receipt', 'القيودالبسيطةToolStripMenuItem': 'simple', 'كشفحسابToolStripMenuItem': 'statement', 'dashBourdToolStripMenuItem': 'home', 'شاشةالمبيعات3ToolStripMenuItem': 'daily-sales' };
    const forms = { payment: 'frmSpending', receipt: 'frmRecivingFound', simple: 'frmSimpleTies', statement: 'frmAccountsReports', 'daily-sales': 'frmDailySalse3', 'local-settings': 'frmDakhl', 'web-display-settings': 'frm_DisplaySettings' };
    const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Riyadh', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
    const amountText = value => window.PetroXWorkbench.decimalText(value);
    const recordAmountKeys = new Set(['debit','credit','mcDebit','mcCredit','balance','amountText','accountAmountText']);
    const normalizeDigits = value => String(value).replace(/[٠-٩۰-۹]/g, x => String(x.charCodeAt(0) >= 1776 ? x.charCodeAt(0) - 1776 : x.charCodeAt(0) - 1632));
    function element(tag, attrs = {}, children = []) {
        const node = document.createElement(tag);
        for (const [key, value] of Object.entries(attrs)) {
            if (key.startsWith('on') && typeof value === 'function') node.addEventListener(key.slice(2), value);
            else if (key === 'class') node.className = value;
            else if (key === 'text') node.textContent = value;
            else if (key === 'style') Object.assign(node.style, value);
            else if (key in node && !key.startsWith('aria')) node[key] = value;
            else node.setAttribute(key, value);
        }
        for (const child of (Array.isArray(children) ? children : [children])) if (child != null) node.append(child instanceof Node ? child : document.createTextNode(String(child)));
        return node;
    }
    const icon = kind => kind ? element('img', { src: `/assets/icons/${kind}.png`, alt: '' }) : null;
    const button = (text, kind, action, attrs = {}) => element('button', { type: 'button', class: 'action-button', onclick: event => guard(() => action(event)), ...attrs }, [icon(kind), text]);
    function field(text, input, attrs = {}) {
        const iconName = input.tagName === 'TEXTAREA' ? 'notes' : input.type === 'date' ? 'calendar' : input.inputMode === 'decimal' ? 'coins' : 'document';
        const root = window.PetroXWebFields.wrap(text, input, { icon: () => receiptIcon(iconName, 'web-field-icon') });
        const classes = (attrs.class || 'field').split(/\s+/).filter(name => name && (!root.classList.contains('web-checkbox') || !['field', 'web-field'].includes(name)));
        root.classList.add(...classes);
        for (const [key, value] of Object.entries(attrs)) if (key !== 'class') root.setAttribute(key, value);
        return root;
    }
    function select(options, value, attrs = {}) {
        const node = element('select', attrs, options.map(o => element('option', { value: String(o.value ?? o.id), text: o.name ?? o.accountName ?? o.text })));
        if (value != null) node.value = String(value);
        return node;
    }
    function dateInput(value = today(), attrs = {}) { return element('input', { type: 'date', value, min: '1753-01-01', max: '9998-12-31', required: true, ...attrs }); }
    function checkbox(text, value, attrs = {}) {
        const input = element('input', { type: 'checkbox', checked: value, ...attrs });
        return field(text, input, { class: 'check-field' });
    }
    async function guard(action) { try { await action(); } catch (error) { notify(error.message || 'تعذر إكمال العملية.', true); } }
    class ApiError extends Error { constructor(message, code, field, httpStatus, details = null, errors = []) { super(message); this.code = code; this.field = field; this.httpStatus = httpStatus; this.details = details; this.errors = errors; } }
    async function api(path, { method = 'GET', body, key, timeout = 95000 } = {}) {
        const headers = { Accept: 'application/json' };
        if (state.token) headers.Authorization = `Bearer ${state.token}`;
        if (body !== undefined) headers['Content-Type'] = 'application/json';
        if (key) headers['Idempotency-Key'] = key;
        let response;
        try { response = await fetch(`/api/v1/${path}`, { method, headers, body: body === undefined ? undefined : JSON.stringify(body), signal: AbortSignal.timeout(timeout) }); }
        catch (error) { throw new ApiError('تعذر الاتصال بالخادم. تحقق من الاتصال وأعد المحاولة. تُعاد عملية الحفظ بالمفتاح نفسه لمنع تكرارها.', 0, null, 0); }
        const places = response.headers?.get?.('X-PetroX-Decimal-Places');
        if (places != null) window.PetroXWorkbench.setDisplayPlaces(Number(places));
        let result;
        try { result = window.PetroXWorkbench.parseJSON(await response.text()); } catch { throw new ApiError('استجابة الخادم غير صالحة؛ يرجى مراجعة اتصال الخادم.', 0, null, response.status); }
        if (response.ok && result.status !== true && !result.errors?.length) throw new ApiError('لم يصل تأكيد صالح من الخادم. تحقق من نتيجة العملية قبل إعادة الحفظ.', 0, null, response.status);
        if (!response.ok || !result.status) {
            const problem = result.errors?.[0];
            if (response.status === 401 && !path.startsWith('auth/login') && !path.startsWith('auth/set-initial')) showLogin();
            throw new ApiError(problem?.message || result.messages?.join('\n') || 'تعذر إكمال الطلب.', problem?.code || result.status_code, problem?.field, response.status, problem?.details || result.details || result.data, result.errors || []);
        }
        return result.data;
    }
    function notify(message, error = false, record = true) {
        const toast = element('div', { class: `toast${error ? ' error' : ''}`, text: message });
        const receiptDialog = $('voucher-dialog');
        let region = $('toast-region');
        if (receiptDialog?.open && receiptDialog.classList.contains('receipt-create-dialog') && !state.editing?.inlineScreen) {
            region = $('receipt-toast-region');
            if (!region) { region = element('div', { id: 'receipt-toast-region', class: 'receipt-toast-region', role: 'status', 'aria-live': 'polite' }); receiptDialog.append(region); }
        }
        region.append(toast);
        setTimeout(() => toast.remove(), 6500);
        if (record) {
            state.notices.unshift({ message, time: new Date() }); state.notices = state.notices.slice(0, 30);
            $('notification-count').hidden = false; $('notification-count').textContent = String(state.notices.length);
            $('notification-list').replaceChildren(...state.notices.map(n => element('p', {}, [n.message, element('small', { class: 'muted', text: ' · ' + n.time.toLocaleTimeString('ar-SA', { timeZone: 'Asia/Riyadh' }) })])));
        }
    }
    function confirm(message) {
        if ($('confirm-dialog').open) return Promise.resolve(false);
        return new Promise(resolve => {
            $('confirm-message').textContent = message;
            const finish = value => { $('confirm-dialog').close(); $('confirm-yes').onclick = null; $('confirm-no').onclick = null; $('confirm-dialog').onclose = null; resolve(value); };
            $('confirm-yes').onclick = () => finish(true); $('confirm-no').onclick = () => finish(false); $('confirm-dialog').onclose = () => finish(false);
            $('confirm-dialog').showModal(); $('confirm-no').focus();
        });
    }
    function showLogin() {
        state.screens.get('home')?.scrollObserver?.disconnect();
        suspendedVouchers.clear();
        const voucherDialog = $('voucher-dialog');
        if (state.editing?.inlineScreen) { voucherDialog.removeAttribute('open'); voucherDialog.classList.remove('receipt-inline-dialog'); document.body.append(voucherDialog); state.editing = null; }
        state.token = null; state.user = null; sessionStorage.removeItem('petrox-token'); state.lookups.clear(); workbench.reset(); state.screens.clear(); $('workspace').replaceChildren(); state.preferencesRevision = -1;
        $('application').hidden = true; $('login-screen').hidden = false;
        for (const dialog of document.querySelectorAll('dialog[open]')) dialog.close();
        $('user-name').focus();
    }
    async function login(event) {
        event.preventDefault(); $('login-error').hidden = true; $('login-button').disabled = true;
        const initial = !$('initial-password').hidden;
        const body = { userName: $('user-name').value, password: $('password').value };
        if (initial) { body.newPassword = $('new-password').value; body.confirmPassword = $('confirm-password').value; }
        try {
            const token = await api(initial ? 'auth/set-initial-password' : 'auth/login', { method: 'POST', body });
            state.token = token.accessToken; state.user = token.user; sessionStorage.setItem('petrox-token', state.token);
            for (const id of ['password', 'new-password', 'confirm-password']) $(id).value = '';
            if ($('remember-user').checked) localStorage.setItem('petrox-remembered-user', body.userName);
            else localStorage.removeItem('petrox-remembered-user');
            await startApplication();
        } catch (error) {
            if (error.code === 4012) { $('initial-password').hidden = false; $('new-password').required = true; $('confirm-password').required = true; $('login-button').textContent = 'تعيين كلمة المرور والدخول'; $('new-password').focus(); }
            $('login-error').textContent = error.message; $('login-error').hidden = false;
        } finally { $('login-button').disabled = false; }
    }
    function denied(form, control = '') { return state.user?.permissions?.some(p => p.objectName.toLowerCase() === form.toLowerCase() && p.controlName.toLowerCase() === control.toLowerCase() && !p.allowed); }
    function canOpen(id, parent) { return !denied('frm_container', id) && (!parent || !denied('frm_container', parent)); }
    function closeMenus() { document.querySelectorAll('.menu-popup').forEach(x => x.hidden = true); document.querySelectorAll('.menu-trigger').forEach(x => x.setAttribute('aria-expanded', 'false')); }
    function descriptorRoute(descriptor) { return ({ 'daily-sales3': 'daily-sales', 'account-statements': 'statement', dashboard: 'home', 'voucher:payment': 'payment', 'voucher:receipt': 'receipt', 'voucher:simple': 'simple', 'display-settings': 'web-display-settings' })[descriptor.id] || 'backend:' + descriptor.id; }
    function routeFor(menu) { return routes[menu] || state.menuRoutes.get(menu) || (menu === 'الاعداداتToolStripMenuItem' ? 'local-settings' : ['tS_new','tS_open','tS_Save','tS_Backup','tS_restor','ts_Db','serverType'].includes(menu) ? 'connection' : null); }
    function localPreferences() {
        const defaults = { openDashboard: true, printAction: 'preview', previewWidth: 'normal' };
        try {
            const saved = JSON.parse(localStorage.getItem('petrox-local-settings:' + state.user.userId) || 'null');
            if (saved) return { openDashboard: saved.openDashboard !== false, printAction: ['preview','download','browser'].includes(saved.printAction) ? saved.printAction : 'preview', previewWidth: ['normal','compact','wide'].includes(saved.previewWidth) ? saved.previewWidth : 'normal' };
        } catch {}
        return defaults;
    }
    function applyLocalPreferences() { document.documentElement.style.setProperty('--pdf-page-max-width', ({ normal: '900px', compact: '640px', wide: '1200px' })[localPreferences().previewWidth]); }
    function initLocalSettings(screen) {
        screen.node.classList.add('backend-screen');
        const prefs = localPreferences(), openDashboard = element('input', { type: 'checkbox', checked: prefs.openDashboard });
        const printAction = select([{ value: 'preview', name: 'عرض المعاينة أولاً' }, { value: 'download', name: 'تنزيل ملف PDF مباشرة' }, { value: 'browser', name: 'فتح نافذة طباعة المتصفح بعد المعاينة' }], prefs.printAction);
        const previewWidth = select([{ value: 'normal', name: 'عرض معتاد' }, { value: 'compact', name: 'عرض مضغوط' }, { value: 'wide', name: 'عرض واسع' }], prefs.previewWidth);
        const form = element('form', { class: 'backend-form', onsubmit: event => { event.preventDefault(); localStorage.setItem('petrox-local-settings:' + state.user.userId, JSON.stringify({ openDashboard: openDashboard.checked, printAction: printAction.value, previewWidth: previewWidth.value })); applyLocalPreferences(); notify('حُفظت إعدادات هذا المتصفح للمستخدم الحالي.'); } }, [
            element('div', { class: 'backend-fields' }, [field('فتح الإحصائية تلقائياً', openDashboard), field('تفضيل الطباعة', printAction), field('عرض صفحات المعاينة', previewWidth)]),
            element('p', { class: 'muted', text: 'اختر الطابعة وحجم الورق من نافذة طباعة المتصفح على جهازك. يُحمّل ملف PDF بحجمه الأصلي.' }),
            element('div', { class: 'backend-submit-row' }, [element('button', { type: 'submit', class: 'action-button primary', text: 'حفظ الإعدادات' }), button('الإعدادات الافتراضية', 'refresh', () => { openDashboard.checked = true; printAction.value = 'preview'; previewWidth.value = 'normal'; localStorage.removeItem('petrox-local-settings:' + state.user.userId); applyLocalPreferences(); notify('استُعيدت الإعدادات الافتراضية لهذا المتصفح.'); })])
        ]);
        screen.node.append(element('h1', { class: 'screen-title', text: 'إعدادات هذا المتصفح' }), form);
    }
    function initScreenDirectory(screen) {
        screen.node.classList.add('backend-directory');
        const search = element('input', { type: 'search', placeholder: 'ابحث باسم الشاشة أو القسم', 'aria-label': 'البحث في دليل الشاشات' }), list = element('div', { class: 'backend-directory-grid' });
        const domains = { accounting: 'الحسابات', station: 'المحطات', administration: 'إدارة النظام', reports: 'التقارير' };
        const reachable = new Set();
        const visit = (nodes, parent) => { for (const menu of nodes) if (canOpen(menu.id, parent)) { const route = routeFor(menu.id); if (route) reachable.add(route); visit(menu.children || [], parent || menu.id); } };
        visit(state.menus);
        function render() {
            const term = search.value.trim().toLowerCase();
            const descriptors = [...state.descriptors.values()].filter(d => reachable.has(descriptorRoute(d)) && (d.title + ' ' + (domains[d.domain] || d.domain)).toLowerCase().includes(term));
            list.replaceChildren(...descriptors.map(d => element('button', { type: 'button', class: 'backend-directory-card', onclick: () => guard(() => openScreen(descriptorRoute(d))) }, [element('span', { class: 'backend-domain', text: domains[d.domain] || d.domain }), element('strong', { text: d.title }), element('small', { text: d.operations.length + ' عمليات متاحة' })])));
            if (!descriptors.length) list.append(element('p', { class: 'muted', text: 'لا توجد شاشات مطابقة.' }));
        }
        search.addEventListener('input', render); render(); screen.node.append(element('h1', { class: 'screen-title', text: screen.title }), search, list);
    }
    function menuGlyph(item) { return item.icon ? element('img', { src: `/assets/icons/${item.icon}.png`, alt: '' }) : element('span', { class: 'menu-icon-space', 'aria-hidden': 'true' }); }
    function menuItem(item, parent) {
        if (item.children?.length) {
            if (!canOpen(item.id, parent)) return element('button', { type: 'button', disabled: true }, [menuGlyph(item), item.text]);
            return element('details', {}, [element('summary', {}, [menuGlyph(item), item.text]), element('div', {}, item.children.map(x => menuItem(x, parent)))]);
        }
        const route = routeFor(item.id), logout = item.id === 'تسجيلالخروجToolStripMenuItem';
        const form = forms[route] || (route?.startsWith('backend:') ? state.descriptors.get(route.slice(8))?.permissionForm : null);
        return element('button', { type: 'button', class: !route && !logout ? 'unavailable' : '', text: '', disabled: !canOpen(item.id, parent) || (route === 'home' && !state.dashboardAllowed) || (form && denied(form)) || (!route && !logout), title: !route && !logout ? 'لا توجد عملية ويب متاحة لهذا الأمر.' : item.text, onclick: () => {
            closeMenus(); if (logout) guard(logoutAction); else if (route === 'connection') window.open('/connection/setup', '_blank', 'noopener'); else if (route) guard(() => openScreen(route));
        } }, [menuGlyph(item), item.text]);
    }
    function positionMenu(popup) {
        popup.style.translate = '';
        popup.style.maxHeight = '';
        if (popup.closest('.desktop-menubar') && window.innerWidth <= 650) return;
        const bounds = popup.getBoundingClientRect(), edge = 8;
        const density = Number(document.querySelector('.petrox-header')?.style.getPropertyValue('--header-density')) || 1;
        const shift = bounds.left < edge ? edge - bounds.left : bounds.right > window.innerWidth - edge ? window.innerWidth - edge - bounds.right : 0;
        popup.style.translate = `${shift / density}px 0`;
        popup.style.maxHeight = `${Math.max(96, Math.min(popup.id === 'search-results' ? 288 : Infinity, (window.innerHeight - bounds.top - edge) / density))}px`;
    }
    function renderMenus() {
        $('main-menu').replaceChildren(...state.menus.map((item, index) => {
            const popup = element('div', { id: `main-popup-${index}`, class: 'menu-popup', hidden: true }, (item.children || []).map(x => menuItem(x, item.id)));
            const trigger = element('button', { class: 'menu-trigger', type: 'button', 'aria-expanded': 'false', 'aria-haspopup': 'true', 'aria-controls': popup.id, disabled: !canOpen(item.id), onclick: event => { event.stopPropagation(); showMenu(trigger, popup.hidden); }, onpointerenter: () => { if (!trigger.disabled && document.querySelector('.menu-trigger[aria-expanded="true"]')) showMenu(trigger, true); } }, [element('img', { src: `/assets/icons/menu-${item.id}.png`, alt: '' }), element('span', { text: item.text })]);
            return element('div', { class: 'menu-group', 'data-menu-id': item.id }, [trigger, popup]);
        }));
        layoutHeader();
    }
    function showMenu(trigger, open) {
        const popup = $(trigger.getAttribute('aria-controls'));
        closeMenus();
        if (!open || trigger.disabled) return;
        popup.hidden = false; trigger.setAttribute('aria-expanded', 'true'); positionMenu(popup);
    }
    function layoutHeader() {
        const header = document.querySelector('.petrox-header'), menu = $('main-menu'), tools = document.querySelector('.header-tools'), logo = document.querySelector('.top-brand');
        if (!header || !menu || !tools || !logo || !header.getBoundingClientRect().width) return;
        header.style.setProperty('--header-density', '1');
        if (window.innerWidth <= 650) return;
        const menuWidth = [...menu.children].reduce((sum, group) => sum + group.getBoundingClientRect().width, 0), style = getComputedStyle(header);
        const spacing = ['paddingLeft', 'paddingRight', 'borderLeftWidth', 'borderRightWidth'].reduce((sum, key) => sum + (parseFloat(style[key]) || 0), 0) + (parseFloat(style.columnGap) || 0) * 2;
        const required = logo.getBoundingClientRect().width + menuWidth + tools.getBoundingClientRect().width + spacing + 2;
        header.style.setProperty('--header-density', String(Math.min(1, header.getBoundingClientRect().width / required)));
    }
    const normalizeSearch = value => String(value || '').toLowerCase().normalize('NFD').replace(/\p{M}|[ـ&]/gu, '').replace(/[آأإٱ]/g, 'ا').replace(/ة/g, 'ه').replace(/ى/g, 'ي').normalize('NFC');
    let selectedSearchResult = -1;
    function hideSearch(clear = false) {
        $('search-results').hidden = true; $('screen-search').setAttribute('aria-expanded', 'false'); $('screen-search').removeAttribute('aria-activedescendant');
        if (clear) $('screen-search').value = '';
    }
    function selectSearchResult(index) {
        const options = [...$('search-results').querySelectorAll('[role="option"]')];
        if (!options.length) return;
        selectedSearchResult = (index + options.length) % options.length;
        options.forEach((option, i) => option.setAttribute('aria-selected', String(i === selectedSearchResult)));
        $('screen-search').setAttribute('aria-activedescendant', options[selectedSearchResult].id);
        options[selectedSearchResult].scrollIntoView?.({ block: 'nearest' });
    }
    function searchScreens() {
        const query = normalizeSearch($('screen-search').value.trim()), terms = query.split(/\s+/).filter(Boolean);
        if (!terms.length) { hideSearch(); return; }
        const matches = [], representedRoutes = new Set();
        function flatten(nodes, path = '', parent) {
            for (const node of nodes) {
                if (!canOpen(node.id, parent)) continue;
                const route = routeFor(node.id), fullPath = [path, node.text].filter(Boolean).join(' / ');
                if (node.children?.length) { flatten(node.children, fullPath, parent || node.id); continue; }
                if (!route || (route === 'home' && !state.dashboardAllowed) || route === 'connection' || (forms[route] && denied(forms[route]))) continue;
                const descriptor = route.startsWith('backend:') ? state.descriptors.get(route.slice(8)) : null;
                if (descriptor && denied(descriptor.permissionForm)) continue;
                representedRoutes.add(route);
                if (terms.every(term => normalizeSearch(fullPath).includes(term))) matches.push({ title: node.text, path, route, menu: node });
            }
        }
        flatten(state.menus);
        matches.sort((a, b) => Number(!normalizeSearch(a.title).startsWith(query)) - Number(!normalizeSearch(b.title).startsWith(query)) || a.title.localeCompare(b.title, 'ar'));
        $('search-results').replaceChildren(...matches.slice(0, 12).map((item, index) => element('button', { id: `screen-result-${index}`, type: 'button', role: 'option', 'aria-selected': 'false', onclick: () => { hideSearch(true); guard(() => openScreen(item.route)); }, onpointerenter: () => selectSearchResult(index) }, [menuGlyph(item.menu || {}), element('span', { class: 'search-result-caption', text: item.title }), element('small', { class: 'search-result-path', text: item.path })])));
        if (!matches.length) $('search-results').append(element('p', { class: 'muted', text: 'لا توجد شاشات متاحة تطابق البحث' }));
        $('search-results').hidden = false; $('screen-search').setAttribute('aria-expanded', 'true'); selectedSearchResult = -1;
        if (matches.length) selectSearchResult(0);
        positionMenu($('search-results'));
    }
    function tickClock() { const now = new Date(); $('header-date').textContent = now.toLocaleDateString('ar', { timeZone: 'Asia/Riyadh', weekday: 'long' }) + ' ' + now.toLocaleDateString('en-GB', { timeZone: 'Asia/Riyadh' }); $('header-time').textContent = now.toLocaleTimeString('en-US', { timeZone: 'Asia/Riyadh', hour12: true, hour: '2-digit', minute: '2-digit', second: '2-digit' }); }
    async function getLookup(key) {
        if (!state.lookups.has(key)) {
            const promise = api(`lookups/${key}`).catch(error => { if (state.lookups.get(key) === promise) state.lookups.delete(key); throw error; }); state.lookups.set(key, promise);
        }
        return state.lookups.get(key);
    }
    async function refreshPreferences() {
        const data = await api('display-settings');
        window.PetroXWebDisplaySettings.apply(data.webAppearance || window.PetroXWebDisplaySettings.defaults());
        state.preferencesRevision = data.webRevision || 0;
    }
    async function startApplication() {
        window.PetroXWorkbench.setDisplayPlaces(state.user.displayDecimalPlaces);
        $('login-screen').hidden = true; $('application').hidden = false;
        $('status-user').textContent = 'المستخدم: ' + state.user.displayName; $('status-group').textContent = 'المجموعة: ' + state.user.permissionGroupName; $('status-fund').textContent = 'الصندوق: ' + (state.user.fundName || '—');
        if (!state.menus.length) { const response = await fetch('/assets/menus.json'); if (!response.ok) throw new Error('تعذر تحميل قوائم البرنامج.'); state.menus = await response.json(); }
        const descriptors = await api('backend/screens');
        state.descriptors = new Map(descriptors.map(screen => [screen.id, screen])); state.menuRoutes.clear();
        for (const descriptor of descriptors) {
            const route = descriptorRoute(descriptor);
            for (const menu of descriptor.menuControls || []) state.menuRoutes.set(menu, route);
            for (const [menu, form] of Object.entries(window.PetroXMenuForms || {})) if (form === descriptor.permissionForm && !state.menuRoutes.has(menu)) state.menuRoutes.set(menu, route);
        }
        const homeMenu = state.menus.find(group => group.children?.some(item => item.id === 'dashBourdToolStripMenuItem'));
        state.dashboardAllowed = !denied('frm_dashboard') && canOpen('dashBourdToolStripMenuItem', homeMenu?.id);
        if (state.dashboardAllowed) {
            const access = await api('system/dashboard-access/' + state.user.userId);
            state.dashboardAllowed = access?.values?.showDashboard !== false;
        }
        renderMenus(); tickClock();
        showPending();
        try { await refreshPreferences(); } catch (error) { notify('تعذر تحميل إعدادات العرض المشتركة: ' + error.message, true); }
        applyLocalPreferences();
        if (state.dashboardAllowed) await openScreen(localPreferences().openDashboard ? 'home' : 'screens');
        else { state.active = null; updateTabs(); }
    }
    async function logoutAction() {
        if (!await confirm('هل تريد تسجيل الخروج؟')) return;
        try { await api('auth/logout', { method: 'POST' }); } finally { showLogin(); }
    }
    function updateTabs() {
        $('tabs').hidden = !state.screens.size;
        $('workspace').classList.toggle('empty-workspace', !state.screens.size && !state.dashboardAllowed);
        $('tabs').replaceChildren(...[...state.screens].map(([key, screen]) => element('div', { class: `workspace-tab${state.active === key ? ' active' : ''}` }, [
            element('button', { type: 'button', role: 'tab', 'aria-selected': String(state.active === key), text: screen.title, onclick: () => guard(() => openScreen(key)) }),
            key === 'home' ? null : element('button', { type: 'button', class: 'tab-close', text: '×', 'aria-label': 'إغلاق ' + screen.title, onclick: () => guard(() => closeScreen(key)) })
        ])));
    }
    async function closeScreen(key) {
        if (kindTitles[key] && (state.busy || voucherLookupBusy())) return;
        suspendedVouchers.delete(key);
        if (state.editing?.inlineScreen?.key === key) {
            const dialog = $('voucher-dialog');
            dialog.removeAttribute('open'); dialog.classList.remove('receipt-inline-dialog'); document.body.append(dialog);
            state.editing = null; state.mutationKey = null; state.mutationSignature = null;
        }
        const screen = state.screens.get(key); screen?.node.remove(); state.screens.delete(key);
        if (state.active === key) state.active = [...state.screens.keys()].pop() || (state.dashboardAllowed ? 'home' : null);
        if (state.active) await openScreen(state.active);
        else { $('workspace-title').textContent = 'الرئيسية'; updateTabs(); }
    }
    async function openScreen(key) {
        if (key === 'home' && !state.dashboardAllowed) return;
        if (kindTitles[key] && state.editing?.inlineScreen?.key !== key && (state.busy || voucherLookupBusy())) return;
        const descriptor = key.startsWith('backend:') ? state.descriptors.get(key.slice(8)) : null;
        if (key.startsWith('backend:') && !descriptor) throw new Error('لا توجد عملية متاحة لهذه الشاشة للمستخدم الحالي.');
        const form = descriptor?.permissionForm || forms[key];
        if (form && denied(form)) throw new Error('ليس لديك صلاحية فتح هذه الشاشة.');
        if (!state.screens.has(key)) {
            const screen = { key, title: descriptor?.title || kindTitles[key] || (key === 'web-display-settings' ? 'إعدادات العرض' : key === 'statement' ? 'كشف حساب' : key === 'daily-sales' ? 'البيع اليومي — إدخال سريع' : key === 'screens' ? 'دليل الشاشات' : key === 'local-settings' ? 'إعدادات هذا المتصفح' : 'الرئيسية'), node: element('section', { class: 'screen', role: 'tabpanel', hidden: true }), page: 1 };
            state.screens.set(key, screen); $('workspace').append(screen.node);
            if (key === 'web-display-settings') screen.settingsController = window.PetroXWebDisplaySettings.create({ api, mutate, notify, denied }, screen);
            else if (descriptor) await workbench.init(screen, descriptor); else if (key === 'screens') initScreenDirectory(screen); else if (key === 'local-settings') initLocalSettings(screen); else if (kindTitles[key]) initVoucherScreen(screen); else if (key === 'statement') await initStatementScreen(screen); else if (key === 'daily-sales') window.PetroXDailySales.init(screen, salesContext()); else initHome(screen);
        }
        state.active = key; for (const [id, screen] of state.screens) screen.node.hidden = id !== key; updateTabs();
        const screen = state.screens.get(key);
        $('workspace-title').textContent = screen.title;
        $('application').classList.remove('mobile-nav-open'); $('sidebar-backdrop').hidden = true; $('mobile-nav-toggle').setAttribute('aria-expanded','false');
        if (kindTitles[key] && !state.busy) await openInlineReceipt(screen);
        if (!screen.loaded) { screen.loaded = true; if (screen.settingsController) await screen.settingsController.init(); else if (descriptor) await workbench.load(screen); else if (kindTitles[key]) { if (screen.recordsInitialized) await loadVouchers(screen); else { await refreshInlineReceipt(screen); screen.recordsInitialized = true; } } else if (key === 'home') await loadDashboard(screen); else if (key === 'daily-sales') await window.PetroXDailySales.load(screen); else if (key === 'statement' && screen.report) await loadStatement(screen); }
    }
    function pager(screen, total, pageSize, reload) {
        const last = Math.max(1, Math.ceil(total / pageSize));
        const navigate = async value => { screen.page = Math.max(1, Math.min(last, Number(value) || 1)); await reload(); };
        const page = element('input', { type: 'number', min: 1, max: last, value: screen.page, 'aria-label': 'الصفحة', onchange: () => guard(() => navigate(page.value)) });
        const pageSizes = kindTitles[screen.key] ? [30,50,100] : [50,100,200,500];
        const size = select(pageSizes.map(id => ({ id, name: id })), pageSize, { 'aria-label': 'حجم الصفحة', onchange: () => guard(async () => { screen.pageSize = Number(size.value); screen.page = 1; await reload(); }) });
        screen.pager.classList.add('records-page-controls');
        window.PetroXWebFields.recordPager(screen.pager, [button('الأولى',null,()=>navigate(1),{disabled:screen.page<=1}), button('السابق',null,()=>navigate(screen.page-1),{disabled:screen.page<=1}), page, element('span',{text:'من '+last}), button('التالي',null,()=>navigate(screen.page+1),{disabled:screen.page>=last}), button('الأخيرة',null,()=>navigate(last),{disabled:screen.page>=last}), element('span',{class:'records-page-size-label',text:'حجم الصفحة'}), size]);
    }
    function buildGrid(screen, columns, rows, rowActions, selection = null) {
        screen.selected = null;
        if (!rows.length && !kindTitles[screen.key]) { screen.grid.replaceChildren(element('div', { class: 'grid-empty', text: 'لا توجد سجلات خلال الفترة المحددة.' })); return; }
        const cols = [...columns]; if (selection && screen.key !== 'statement') cols.unshift({ key: '_selection', title: 'تحديد', width: 50 }); if (rowActions) cols.push({ key: '_actions', title: 'العمليات', width: 105 });
        const widths = cols.map(c => c.width || 100), totalWidth = widths.reduce((sum, value) => sum + value, 0);
        const table = element('table', { class: `data-grid${rowActions ? ' with-actions' : ''}`, style: { width: `${totalWidth}px` }, 'aria-label': screen.title }, [element('colgroup', {}, widths.map(width => element('col', { style: { width: `${width}px` } }))), element('thead', {}, [element('tr', {}, cols.map(c => element('th', { scope: 'col' }, element('span', { class: 'web-grid-text', text: c.title }))))] )]);
        const body = element('tbody');
        if (!rows.length) body.append(element('tr', { class: 'voucher-empty-row', 'aria-label': 'لا توجد سجلات خلال الفترة المحددة' }, cols.map(c => element('td', { 'data-label': c.title }, element('span', { class: 'web-grid-text', text: '\u00a0' })))));
        const checks = []; let lastIndex = null;
        for (const [index, row] of rows.entries()) {
            const tr = element('tr', { class: row.rowKind || '', tabIndex: 0, onclick: event => { table.querySelectorAll('.selected').forEach(x => x.classList.remove('selected')); tr.classList.add('selected'); screen.selected = row; if (kindTitles[screen.key] && row.canEdit && !denied(forms[screen.key], 'btnEdit') && !event.target.closest('button,input')) guard(() => openVoucher(screen.key, row.entryId)); }, onkeydown: event => { if (event.target !== tr) return; if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); tr.click(); } } });
            if (selection && screen.key === 'statement') {
                const absolute=selection.offset+index;
                tr.dataset.rowIndex=absolute;
                const mark = event => {
                    if (!(event.ctrlKey || event.metaKey || event.shiftKey)) selection.selected.clear();
                    if (event.shiftKey && lastIndex != null) {
                        for(let i=Math.min(lastIndex,absolute);i<=Math.max(lastIndex,absolute);i++) selection.selected.add(i);
                    } else if ((event.ctrlKey || event.metaKey) && selection.selected.has(absolute)) selection.selected.delete(absolute);
                    else selection.selected.add(absolute);
                    lastIndex=absolute;
                    for(const item of body.rows){const checked=selection.selected.has(Number(item.dataset.rowIndex));item.setAttribute('aria-selected',String(checked));item.classList.toggle('checked-row',checked);}
                    selection.changed?.(); screen.updateStatementButtons?.();
                };
                tr.setAttribute('aria-selected',String(selection.selected.has(absolute)));tr.classList.toggle('checked-row',selection.selected.has(absolute));
                tr.addEventListener('click',mark);
            }
            for (const c of cols) {
                if (c.key === '_selection') {
                    const rowIndex = selection.offset + index, check = element('input', { type: 'checkbox', checked: selection.selected.has(rowIndex), 'aria-label': 'تحديد الصف ' + (rowIndex + 1), onclick: event => event.stopPropagation() });
                    const changed = () => { if (check.checked) selection.selected.add(rowIndex); else selection.selected.delete(rowIndex); tr.classList.toggle('checked-row', check.checked); selection.changed?.(); };
                    check.addEventListener('change', changed); checks.push(check); tr.classList.toggle('checked-row', check.checked); tr.append(element('td', { 'data-label': 'تحديد' }, check)); continue;
                }
                if (c.key === '_actions') { tr.append(element('td', { 'data-label': c.title }, rowActions(row))); continue; }
                const raw = typeof c.value === 'function' ? c.value(row) : row[c.key];
                let text = '';
                if (raw != null && raw !== '') {
                    text = c.numeric || recordAmountKeys.has(c.key) ? amountText(raw) : String(raw).replace(/T00:00:00(?:\.000)?(?:Z)?$/, '');
                }
                tr.append(element('td', { class: c.text ? 'text-cell' : '', title: text, 'data-label': c.title }, element('span', { class: 'web-grid-text', text })));
            }
            body.append(tr);
        }
        if (selection && screen.key !== 'statement') {
            const all = element('input', { type: 'checkbox', 'aria-label': 'تحديد جميع الصفوف المعروضة', onchange: () => checks.forEach(check => { check.checked = all.checked; check.dispatchEvent(new Event('change')); }) });
            table.querySelector('thead th').replaceChildren(all);
        }
        table.append(body); screen.grid.replaceChildren(table);
    }
    function voucherColumns(kind) {
        const common = [{ key: 'date', title: 'التاريخ', width: 100 }, { key: 'notes', title: 'ملاحظات', width: 280, text: true }];
        const tail = [{ key: 'userName', title: 'المستخدم', width: 110, text: true }, { key: 'prints', title: 'الطبعات', width: 75 }, { key: 'enterTime', title: 'وقت الإدخال', width: 150 }];
        if (kind === 'simple') return [{ key: 'documentNumber', title: 'الرقم', width: 85 }, { key: 'amountText', title: 'المبلغ', width: 120 }, { key: 'currencyName', title: 'العملة', width: 95 }, { key: 'fromAccountName', title: 'من حساب', width: 190, text: true }, { key: 'toAccountName', title: 'الى حساب', width: 190, text: true }, ...common, ...tail];
        const name = kind === 'payment' ? 'الصرف' : 'القبض';
        return [{ key: 'documentNumber', title: 'الرقم', width: 80 }, { key: 'paymentMethod', title: name, width: 80 }, { key: 'amountText', title: 'مبلغ ' + name, width: 120 }, { key: 'currencyName', title: 'عملة ' + name, width: 105 }, { key: 'accountAmountText', title: 'مبلغ الحساب', width: 120 }, { key: 'accountCurrencyName', title: 'عملة الحساب', width: 100, value: row => screenCurrencyName(row.accountCurrencyId, row.currencyName) }, { key: 'accountName', title: 'اسم الحساب', width: 190, text: true }, ...common, { key: 'handedBy', title: 'مناولة', width: 130, text: true }, { key: 'fundAccountName', title: 'الصندوق', width: 155, text: true }, ...tail];
    }
    let currencyCache = [];
    function screenCurrencyName(id, fallback = '') { return currencyCache.find(c => Number(c.id) === Number(id))?.name || fallback; }
    function initVoucherScreen(screen) {
        screen.dateMode = select([{ value: 'day', name: 'خلال يوم' }, { value: 'range', name: 'خلال الفترة' }, { value: 'all', name: 'كافة السجلات' }], 'day', { 'aria-label': 'فترة عرض السجلات' });
        screen.from = dateInput(); screen.to = dateInput(); screen.to.hidden = true;
        screen.dateMode.addEventListener('change', () => { screen.from.hidden = screen.dateMode.value === 'all'; screen.to.hidden = screen.dateMode.value !== 'range'; });
        screen.grid = element('div', { class: 'grid-wrap' }); screen.pager = element('div', { class: 'pager' });
        initInlineReceiptScreen(screen);
    }
    function initInlineReceiptScreen(screen) {
        screen.node.classList.add('receipt-records-screen');
        screen.node.classList.add('voucher-' + screen.key + '-screen');
        screen.numberBadge = element('span', { class: 'voucher-selected-number', dir: 'ltr', 'aria-label': 'رقم السند المحدد' });
        screen.inlineHost = element('div', { class: 'receipt-inline-host' }, element('h1', { class: 'receipt-screen-heading' }, [element('span', { text: screen.title }), screen.numberBadge]));
        const controls = window.PetroXWebFields;
        const from = controls.create('date', { id: screen.key + '-from-display', value: today(), pinnable: false });
        const to = controls.create('date', { id: screen.key + '-to-display', value: today(), pinnable: false });
        screen.from = from.nativeDate; screen.to = to.nativeDate;
        from.classList.add('receipt-display-date'); to.classList.add('receipt-display-date');
        screen.dateMode.querySelector('[value="range"]').textContent = 'خلال فترة';
        for (const [root, label] of [[from, 'تاريخ بداية العرض'], [to, 'تاريخ نهاية العرض']]) {
            root.input.setAttribute('aria-label', label);
        }
        screen.inlineToolbar = controls.datePeriod(screen.dateMode, from, to); screen.inlineToolbar.classList.add('receipt-inline-toolbar');
        window.PetroXWebFields.foldSection(screen.inlineHost, screen.inlineHost.querySelector('h1'), () => [...screen.inlineHost.children].filter(node => node.tagName !== 'H1'));
        screen.node.append(controls.recordsHeader(screen.inlineHost, screen.pager), screen.grid);
    }
    async function openInlineReceipt(screen) {
        if (state.editing?.inlineScreen === screen) return;
        suspendInlineReceipt();
        if (restoreInlineReceipt(screen)) return;
        const dialog = $('voucher-dialog');
        dialog.removeAttribute('open'); screen.inlineHost.append(dialog); dialog.classList.add('receipt-inline-dialog');
        dialog.setAttribute('open', '');
        configureVoucherDialog({ kind: screen.key, row: null, inlineScreen: screen }, element('input', { id: 'v-number', readOnly: true, value: '', tabIndex: -1 }));
        $('voucher-fields').replaceChildren(); $('voucher-error').hidden = true;
        const finish = beginVoucherWait('جارٍ تحميل بيانات السند…');
        try { await populateVoucher(screen.key, undefined, screen); }
        catch (error) { $('voucher-error').textContent = error.message; $('voucher-error').hidden = false; throw error; }
        finally { finish(); if (state.active === screen.key) $('v-amount')?.focus(); }
    }
    function suspendInlineReceipt() {
        if (!state.editing?.inlineScreen) return;
        const dialog = $('voucher-dialog'), form = $('voucher-form');
        suspendedVouchers.set(state.editing.kind, { form, editing: state.editing, mutationKey: state.mutationKey, mutationSignature: state.mutationSignature });
        form.remove(); $('receipt-toast-region')?.remove();
        dialog.removeAttribute('open'); dialog.classList.remove('receipt-inline-dialog'); document.body.append(dialog);
        const replacement = voucherFormTemplate.cloneNode(true); dialog.append(replacement); bindVoucherForm(replacement);
        state.editing = null; state.mutationKey = null; state.mutationSignature = null;
    }
    function restoreInlineReceipt(target) {
        const screen = target?.key ? target : state.screens.get(state.active);
        const saved = suspendedVouchers.get(screen?.key);
        if (!saved || !state.screens.has(screen.key)) {
            if (!target?.key) { state.editing = null; state.mutationKey = null; state.mutationSignature = null; }
            return false;
        }
        suspendedVouchers.delete(screen.key);
        const dialog = $('voucher-dialog');
        $('voucher-form').replaceWith(saved.form); screen.inlineHost.append(dialog);
        dialog.classList.add('receipt-create-dialog', 'receipt-inline-dialog');
        state.editing = saved.editing; state.mutationKey = saved.mutationKey; state.mutationSignature = saved.mutationSignature;
        dialog.setAttribute('open', ''); syncVoucherWaiting();
        if (state.active === screen.key) $('v-amount')?.focus();
        return true;
    }
    async function refreshInlineReceipt(screen, origin) {
        if (state.busy || voucherLookupBusy()) return;
        const finish = beginVoucherWait('جارٍ تحديث السجلات…', origin);
        try { if (state.editing?.inlineScreen === screen) resetReceiptForNext(state.editing); screen.page = 1; await loadVouchers(screen); }
        finally { finish(); }
    }
    async function loadVouchers(screen) {
        const sequence = screen.sequence = (screen.sequence || 0) + 1;
        const query = new URLSearchParams({ page: screen.page, pageSize: screen.pageSize || 100 });
        if (screen.dateMode.value !== 'all') { if (!screen.from.value || (screen.dateMode.value === 'range' && !screen.to.value)) throw new Error('حدد تاريخ بداية الفترة ونهايتها.'); query.set('from', screen.from.value); query.set('to', screen.dateMode.value === 'range' ? screen.to.value : screen.from.value); }
        if (query.get('from') > query.get('to')) throw new Error('بداية الفترة يجب ألا تكون بعد نهايتها.');
        screen.grid.setAttribute('aria-busy', 'true');
        try {
            const [data, currencies] = await Promise.all([api(`vouchers/${screen.key}?${query}`), getLookup('currencies')]);
            if (sequence !== screen.sequence) return; currencyCache = currencies;
            buildGrid(screen, voucherColumns(screen.key), data.items, row => voucherActions(screen.key, row)); pager(screen, data.totalCount, data.pageSize, () => loadVouchers(screen));
        } catch (error) { if (sequence === screen.sequence) screen.grid.replaceChildren(element('div', { class: 'grid-empty', text: error.message })); throw error; }
        finally { if (sequence === screen.sequence) screen.grid.removeAttribute('aria-busy'); }
    }
    function voucherActions(kind, row) {
        return element('div', { class: 'row-actions' }, [
            element('button', { type: 'button', class: 'icon-button', title: row.canEdit ? 'تعديل' : 'هذا المستند يحتوي تفاصيل لا يمكن تعديلها من هذه الشاشة.', 'aria-label': `تعديل السند ${row.documentNumber}`, disabled: !row.canEdit || denied(forms[kind], 'btnEdit'), onclick: event => { event.stopPropagation(); guard(() => openVoucher(kind, row.entryId, event.currentTarget)); } }, icon('edit')),
            element('button', { type: 'button', class: 'icon-button', title: 'حذف', 'aria-label': `حذف السند ${row.documentNumber}`, disabled: denied(forms[kind], 'btnDelete'), onclick: event => { event.stopPropagation(); guard(() => deleteVoucher(kind, row.entryId)); } }, icon('delete')),
            element('button', { type: 'button', class: 'icon-button', title: 'طباعة', 'aria-label': `طباعة السند ${row.documentNumber}`, onclick: event => { event.stopPropagation(); guard(() => printVoucher(kind, row.entryId)); } }, icon('print'))
        ]);
    }
    function accountSelect(accounts, value, id, options) { return window.PetroXAccountControls.picker(accounts, value, id || 'account-' + crypto.randomUUID(), options); }
    function receiptIcon(name, className = 'receipt-field-icon') {
        const paths = {
            document: '<path d="M14 2H5a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h7M14 2l6 6M14 2v6h6v4M7 8h3M7 12h5"/><circle cx="18" cy="18" r="5"/><path d="M18 15v6m-3-3h6"/>',
            wallet: '<path d="M20 7H5a3 3 0 0 1 0-6h12a2 2 0 0 1 2 2v4M4 5v14a3 3 0 0 0 3 3h14a1 1 0 0 0 1-1V8a1 1 0 0 0-1-1M22 12h-6a3 3 0 0 0 0 6h6"/><circle cx="17" cy="15" r=".6"/>',
            coins: '<ellipse cx="15" cy="4" rx="6" ry="2.5"/><path d="M9 4v4c0 1.4 2.7 2.5 6 2.5s6-1.1 6-2.5V4M9 8v4c0 1.4 2.7 2.5 6 2.5s6-1.1 6-2.5V8M12 14v4c0 1.4 2 2.5 5 2.5s4-1.1 4-2.5v-6"/><ellipse cx="6" cy="14" rx="5" ry="2.5"/><path d="M1 14v5c0 1.4 2.2 2.5 5 2.5s5-1.1 5-2.5v-5M1 17c0 1.4 2.2 2.5 5 2.5s5-1.1 5-2.5"/>',
            bank: '<path d="M2 8l10-6 10 6H2zm2 2v10m5-10v10m6-10v10m5-10v10M2 22h20M3 20h18"/>',
            notes: '<rect x="3" y="4" width="18" height="18" rx="2"/><path d="M8 2v5m8-5v5M7 11h10M7 16h5"/>',
            exchange: '<path d="M3 6h18m-5-5l5 5-5 5M21 18H3m5-5l-5 5 5 5"/>',
            calendar: '<rect x="3" y="5" width="18" height="17" rx="1"/><path d="M7 2v6m10-6v6M3 11h18"/>',
            pin: '<g transform="rotate(35 12 12)"><path d="M12 16v7M9 2h6l-1 6 3 3v4H7v-4l3-3-1-6z"/></g>',
            save: '<path d="M4 2h14l4 4v16H2V2h2zM7 2v7h10V2M7 22V13h10v9"/>',
            close: '<path d="M4 4l16 16M20 4L4 20"/>',
            chevron: '<path d="M4 8l8 8 8-8"/>',
            hash: '<path d="M9 2L6 22M18 2l-3 20M3 8h19M2 16h19"/>'
        };
        return element('img', { class: className, alt: '', width: 24, height: 24, src: 'data:image/svg+xml,' + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="${name === 'calendar' || name === 'close' ? '#0a155d' : '#005bff'}" stroke-width="${name === 'chevron' ? 2.75 : name === 'close' ? 2.2 : 2}" stroke-linecap="round" stroke-linejoin="round">${paths[name]}</svg>`) });
    }
    const continuingReceipt = editing => editing?.kind === 'receipt' && !editing.row;
    const receiptPinKey = () => `petrox-receipt-pins:${state.user?.userId || 0}`;
    function loadReceiptPins() { try { const value = JSON.parse(localStorage.getItem(receiptPinKey()) || '{}'); return value && typeof value === 'object' && !Array.isArray(value) ? value : {}; } catch { return {}; } }
    function persistReceiptPins(pins) { try { localStorage.setItem(receiptPinKey(), JSON.stringify(pins)); } catch { /* Pins still work for the current open form. */ } }
    function receiptField(label, control, name, iconName) {
        const editor = element('div', { class: 'receipt-field-editor' }, control);
        return element('div', { class: `receipt-field receipt-${name}` }, [element('label', { class: 'receipt-field-label', htmlFor: control.input?.id || control.id }, [iconName ? receiptIcon(iconName) : null, label].filter(Boolean)), editor]);
    }
    function attachReceiptPin(picker, name, label, pins) {
        const pin = element('button', { id: `v-${name}-pin`, type: 'button', class: 'receipt-pin', 'aria-label': 'تثبيت ' + label }, receiptIcon('pin'));
        const update = () => { const active = Object.hasOwn(pins, name); pin.classList.toggle('is-pinned', active); pin.setAttribute('aria-pressed', String(active)); pin.title = (active ? 'إلغاء تثبيت ' : 'تثبيت ') + label; };
        pin.addEventListener('click', () => {
            if (state.busy) return;
            if (Object.hasOwn(pins, name)) delete pins[name];
            else { if (!picker.value) { picker.focus(); notify('اختر قيمة ' + label + ' أولاً.', true); return; } pins[name] = picker.value; }
            persistReceiptPins(pins); update();
        });
        picker.addEventListener('change', () => { if (Object.hasOwn(pins, name)) { if (picker.value) pins[name] = picker.value; else delete pins[name]; persistReceiptPins(pins); update(); } });
        picker.querySelector('.account-toggle').replaceChildren(receiptIcon('chevron', 'receipt-chevron'));
        picker.append(pin); update();
    }
    function displayReceiptDate(value) { return value ? value.split('-').reverse().join('/') : ''; }
    function receiptDateControl(date) {
        date.classList.add('receipt-date-native'); date.tabIndex = -1; date.setAttribute('aria-hidden', 'true');
        const display = element('input', { id: 'v-date-display', value: displayReceiptDate(date.value), type: 'text', inputMode: 'numeric', maxLength: 10, required: true, dir: 'ltr', 'aria-label': 'التاريخ', autocomplete: 'off' });
        const calendar = element('button', { type: 'button', class: 'receipt-calendar', 'aria-label': 'اختيار التاريخ' }, receiptIcon('calendar'));
        const wrapper = element('div', { class: 'receipt-date-control' }, [display, calendar, date]); wrapper.input = display;
        display.addEventListener('input', () => {
            const value = normalizeDigits(display.value).trim(), match = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/.exec(value);
            date.value = match ? `${match[3]}-${match[2].padStart(2, '0')}-${match[1].padStart(2, '0')}` : '';
            display.setCustomValidity(date.value && date.checkValidity() ? '' : 'أدخل التاريخ بصيغة يوم/شهر/سنة.');
        });
        date.addEventListener('change', () => { display.value = displayReceiptDate(date.value); display.setCustomValidity(''); });
        calendar.addEventListener('click', () => { if (date.showPicker) date.showPicker(); else { date.focus(); date.click(); } });
        return wrapper;
    }
    function configureVoucherDialog(editing, number) {
        const modern = continuingReceipt(editing) || !!editing.inlineScreen, dialog = $('voucher-dialog'), header = dialog.querySelector('.dialog-title'), actions = dialog.querySelector('.dialog-actions');
        $('receipt-toast-region')?.remove();
        dialog.classList.toggle('receipt-create-dialog', modern);
        $('voucher-fields').className = modern ? 'voucher-fields receipt-fields' : 'voucher-fields';
        const title = element('h2', { id: 'voucher-title', text: `${editing.row ? 'تعديل' : 'إضافة'} ${kindTitles[editing.kind]}` });
        const close = element('button', { type: 'button', 'data-close-voucher': '', class: modern ? 'receipt-close icon-button' : 'icon-button', 'aria-label': 'إغلاق' }, modern ? receiptIcon('close') : icon('close'));
        header.className = modern ? 'dialog-title receipt-dialog-header' : 'dialog-title';
        header.replaceChildren(...(modern ? [element('div', { class: 'receipt-dialog-heading' }, [receiptIcon('document', 'receipt-title-icon'), title]), element('div', { class: 'receipt-number-field' }, [element('label', { htmlFor: 'v-number' }, [receiptIcon('hash'), 'الرقم']), number]), close] : [title, close]));
        actions.className = modern ? 'dialog-actions receipt-dialog-actions' : 'dialog-actions';
        const save = element('button', { id: 'voucher-save', type: 'submit', class: 'action-button primary', disabled: denied(forms[editing.kind], editing.inlineScreen ? 'btnAdd' : editing.row ? 'btnEdit' : 'btnAdd') }, [modern ? receiptIcon('save') : icon('save'), editing.inlineScreen ? 'إضافة' : 'حفظ']);
        const closeAction = element('button', { type: 'button', 'data-close-voucher': '', class: modern ? 'action-button receipt-cancel' : 'action-button' }, [modern ? receiptIcon('close') : icon('close'), editing.inlineScreen ? 'إغلاق' : 'إلغاء']);
        if (editing.inlineScreen) {
            header.hidden = true;
            actions.classList.add('receipt-inline-actions');
            const refresh = button('تحديث', 'refresh', event => refreshInlineReceipt(editing.inlineScreen, event.currentTarget), { class: 'action-button receipt-refresh' });
            const edit = element('button', { id: 'voucher-edit', type: 'submit', class: 'action-button receipt-edit', disabled: !editing.row || denied(forms[editing.kind], 'btnEdit') }, [receiptIcon('save'), 'تعديل']);
            const buttons = element('div', { class: 'receipt-inline-buttons' }, [refresh, save, edit, closeAction]);
            actions.replaceChildren(editing.inlineScreen.inlineToolbar, buttons);
        } else { header.hidden = false; actions.replaceChildren(save, closeAction); }
    }
    const voucherDisabled = new Map(), voucherFieldsDisabled = new Map();
    function voucherLookupBusy() { return [...$('voucher-fields').querySelectorAll('[aria-busy="true"]')].some(node => node.classList.contains('web-field') || node.classList.contains('receipt-currency-control')); }
    function syncVoucherWaiting() {
        const dialog = $('voucher-dialog'), form = $('voucher-form');
        let status = $('voucher-wait-status');
        if (!status) { status = element('div', { id: 'voucher-wait-status', class: 'voucher-wait-status', role: 'status', 'aria-live': 'polite', hidden: true }); $('voucher-fields').before(status); }
        status.hidden = !state.busy; status.replaceChildren(element('span', { class: 'voucher-wait-spinner', 'aria-hidden': 'true' }), element('span', { text: state.voucherWaitMessage || 'جارٍ إتمام العملية…' }));
        form.setAttribute('aria-busy', String(!!state.busy)); dialog.classList.toggle('is-waiting', !!state.busy);
        if (state.busy) {
            for (const node of dialog.querySelectorAll('input,select,textarea,button')) { if (!voucherDisabled.has(node)) voucherDisabled.set(node, node.disabled); }
            for (const root of $('voucher-fields').querySelectorAll('.web-field')) if (root.field) { if (!voucherFieldsDisabled.has(root)) voucherFieldsDisabled.set(root, root.disabled); root.disabled = true; }
            for (const node of dialog.querySelectorAll('input,select,textarea,button')) node.disabled = true;
        } else {
            for (const [root, disabled] of voucherFieldsDisabled) if (root.isConnected) root.disabled = disabled;
            for (const [node, disabled] of voucherDisabled) if (node.isConnected) node.disabled = disabled;
            voucherFieldsDisabled.clear(); voucherDisabled.clear();
            $('voucher-save').disabled = !state.editing || voucherLookupBusy() || denied(forms[state.editing.kind], state.editing.inlineScreen ? 'btnAdd' : state.editing.row ? 'btnEdit' : 'btnAdd');
            if ($('voucher-edit')) $('voucher-edit').disabled = !state.editing?.row || voucherLookupBusy() || denied(forms[state.editing?.kind], 'btnEdit');
        }
        $('v-currency')?.closest('.receipt-currency-control')?.syncRefreshState?.();
    }
    function beginVoucherWait(message, origin) {
        state.busy = true; state.voucherWaitMessage = message;
        const wasDisabled = origin?.disabled;
        if (origin) { origin.disabled = true; origin.setAttribute('aria-busy', 'true'); origin.classList.add('voucher-event-waiting'); }
        syncVoucherWaiting();
        return () => {
            state.busy = false; state.voucherWaitMessage = ''; syncVoucherWaiting();
            if (origin?.isConnected) { origin.disabled = wasDisabled; origin.removeAttribute('aria-busy'); origin.classList.remove('voucher-event-waiting'); }
        };
    }
    function resetReceiptForNext(editing) {
        if (editing.receiptFields) {
            const fields = editing.receiptFields;
            for (const [name, root] of Object.entries(fields)) if (name !== 'date') root.reset('');
            fields.date.reset(today()); $('v-number').value = ''; $('v-currency').value = String(editing.defaultCurrency || '');
            fields.amount.setCurrency(receiptCurrency(editing));
            editing.row = null; if (editing.inlineScreen) { editing.inlineScreen.numberBadge.textContent = ''; editing.inlineScreen.selected = null; editing.inlineScreen.grid.querySelectorAll('.selected').forEach(row => row.classList.remove('selected')); } editing.confirmations = {}; state.mutationKey = null; state.mutationSignature = null; $('voucher-error').hidden = true; syncVoucherWaiting(); return;
        }
        $('v-amount').value = ''; $('v-notes').value = ''; $('v-handed').value = ''; $('v-number').value = '';
        $('v-date').value = today(); $('v-date-display').value = displayReceiptDate(today()); $('v-date-display').setCustomValidity('');
        $('v-currency').value = String(editing.defaultCurrency || '');
        for (const name of ['fund', 'account']) $('v-' + name).value = editing.receiptPins[name] || '';
        editing.confirmations = {}; state.mutationKey = null; state.mutationSignature = null; $('voucher-error').hidden = true;
    }
    async function openVoucher(kind, entryId, origin) {
        if (state.busy || voucherLookupBusy()) return;
        if (state.editing?.inlineScreen?.key === kind && !entryId) { $('v-amount')?.focus(); return; }
        const inlineScreen = state.screens.get(kind)?.inlineHost && state.screens.get(kind);
        if (inlineScreen) {
            if (state.active !== kind) await openScreen(kind);
            await openInlineReceipt(inlineScreen);
            const finish = beginVoucherWait('جارٍ تحميل بيانات السند…', origin);
            try { await populateVoucher(kind, entryId, inlineScreen); }
            finally { finish(); }
            return;
        }
        suspendInlineReceipt();
        if (!$('voucher-dialog').open) {
            configureVoucherDialog({ kind, row: entryId ? { entryId } : null }, element('input', { id: 'v-number', readOnly: true, value: '', tabIndex: -1 }));
            $('voucher-fields').replaceChildren(); $('voucher-error').hidden = true;
            $('voucher-dialog').showModal();
        }
        const finish = beginVoucherWait('جارٍ تحميل بيانات السند…', origin);
        try { await populateVoucher(kind, entryId); }
        catch (error) { $('voucher-error').textContent = error.message; $('voucher-error').hidden = false; throw error; }
        finally { finish(); if (state.editing && $('voucher-dialog').open) (continuingReceipt(state.editing) ? $('v-amount') : $('v-date'))?.focus(); }
    }
    async function populateVoucher(kind, entryId, inlineScreen = null) {
        const [currencies, debit, credit, funds, row] = await Promise.all([getLookup('currencies'), getLookup('accounts?purpose=debit'), getLookup('accounts?purpose=credit'), kind === 'simple' ? [] : getLookup('funds'), entryId ? api(`vouchers/${kind}/${entryId}`) : null]);
        if (row && !row.canEdit) throw new Error('هذا المستند يحتوي تفاصيل إضافية؛ عدّله من برنامج PetroX.');
        const existing = inlineScreen && state.editing?.inlineScreen === inlineScreen && state.editing.kind === kind && state.editing.receiptFields;
        if (!existing) state.editing = { kind, row, inlineScreen };
        const editing = state.editing;
        editing.row = row; editing.confirmations = {}; state.mutationKey = null; state.mutationSignature = null;
        const modern = continuingReceipt(editing) || !!inlineScreen;
        $('voucher-error').hidden = true;
        if (modern) {
            if (!existing) renderCreateReceipt(currencies, kind === 'payment' ? debit : credit, funds, debit);
            const fields = editing.receiptFields;
            if (row) {
                const values = { amount: row.amountText, date: row.date, notes: row.notes, ...(kind === 'simple' ? { from: row.fromAccountId, to: row.toAccountId, reference: row.referenceNumber } : { account: row.accountId, fund: row.fundAccountId, handed: row.handedBy }) };
                for (const [name, value] of Object.entries(values)) fields[name].setValue(value ?? '', { preservePin: true });
                $('v-number').value = row.documentNumber; $('v-currency').value = String(row.currencyId); fields.amount.setCurrency(() => receiptCurrency(editing));
            } else resetReceiptForNext(editing);
            if (inlineScreen) inlineScreen.numberBadge.textContent = row ? '#' + row.documentNumber : '';
            syncVoucherWaiting();
            return;
        }
        const date = dateInput(row?.date || today(), { id: 'v-date' });
        const number = element('input', { id: 'v-number', value: row?.documentNumber || (modern ? '' : 'تلقائي عند الحفظ'), readOnly: true, 'aria-label': 'الرقم' });
        const amount = element('input', { id: 'v-amount', inputMode: 'decimal', value: row?.amountText || '', required: true, maxLength: 40, dir: 'ltr' });
        const currency = select(currencies, row?.currencyId || currencies.find(c => c.isDefault)?.id || currencies[0]?.id, { id: 'v-currency', required: true, 'aria-label': 'العملة' });
        const notes = element('textarea', { id: 'v-notes', value: row?.notes || '', rows: 3, maxLength: 100000 });
        configureVoucherDialog(state.editing, number);
        const fields = modern ? [] : [field('الرقم', number), field('التاريخ', date)];
        if (kind === 'simple') {
            fields.push(field('من حساب', accountSelect(debit, row?.fromAccountId, 'v-from')), field('الى حساب', accountSelect(credit, row?.toAccountId, 'v-to')));
        } else if (!modern) {
            fields.push(field(kind === 'payment' ? 'صرف من حساب' : 'قبض الى حساب', accountSelect(kind === 'payment' ? debit : credit, row?.accountId, 'v-account')), field('الصندوق', accountSelect(funds, row?.fundAccountId || funds[0]?.id, 'v-fund')));
        }
        const money = element('div', { class: 'money-pair' }, [amount, currency]);
        money.input = amount;
        const moneyField = field('المبلغ', money);
        if (modern) {
            const pins = loadReceiptPins();
            for (const [name, options] of [['fund', funds], ['account', credit]]) if (pins[name] && !options.some(option => String(option.id) === String(pins[name]))) delete pins[name];
            persistReceiptPins(pins); state.editing.receiptPins = pins; state.editing.defaultCurrency = currency.value;
            const fund = accountSelect(funds, pins.fund || funds[0]?.id, 'v-fund', { displayLabel: account => account.accountName });
            const account = accountSelect(credit, pins.account, 'v-account');
            attachReceiptPin(fund, 'fund', 'الصندوق', pins); attachReceiptPin(account, 'account', 'الحساب', pins);
            fields.push(receiptField('الصندوق', fund, 'fund', 'wallet'), receiptField('التاريخ', receiptDateControl(date), 'date'), receiptField('المبلغ', money, 'amount', 'coins'), receiptField('مناولة', element('input', { id: 'v-handed', value: '', maxLength: 1500 }), 'handed', 'exchange'), receiptField('الحساب', account, 'account', 'bank'), receiptField('الملاحظات', notes, 'notes', 'notes'));
        } else fields.push(moneyField, kind === 'simple' ? null : field('مناولة', element('input', { id: 'v-handed', value: row?.handedBy || '', maxLength: 1500 })), field('الملاحظات', notes, { class: 'field wide' }));
        $('voucher-fields').replaceChildren(...fields.filter(Boolean));
        $('voucher-form').oninput = () => { if (!state.busy) { state.mutationKey = null; state.mutationSignature = null; } };
        if (!$('voucher-dialog').open) $('voucher-dialog').showModal(); (modern || row ? amount : date).focus();
    }
    function receiptCurrency(editing) {
        const currency = editing.currencies.find(item => String(item.id) === $('v-currency').value);
        return currency?.name === 'يمني' ? { name: 'ريال يمني', dual: 'ريالان يمنيان', plural: 'ريالات يمنية', accusative: 'ريالًا يمنيًا', fractionDigits: null } : currency?.name || 'ريال';
    }
    async function refreshReceiptLookup(key, family) {
        await api('backend/cache/refresh', { method: 'POST', body: { families: [family] } });
        for (const cached of state.lookups.keys()) if (family === 'accounts' ? /^(accounts(?:\?|$)|funds$)/.test(cached) : cached === 'currencies') state.lookups.delete(cached);
        return getLookup(key);
    }
    function renderCreateReceipt(currencies, accounts, funds, debit = accounts) {
        const editing = state.editing, controls = window.PetroXWebFields;
        editing.currencies = currencies;
        const number = element('input', { id: 'v-number', value: '', readOnly: true, tabIndex: -1, 'aria-label': 'الرقم' });
        configureVoucherDialog(editing, number);
        const make = (type, name, label, iconName, options = {}) => {
            const id = name === 'date' ? 'v-date-display' : ['account', 'fund', 'from', 'to'].includes(name) ? `v-${name}-search` : `v-${name}`;
            const root = controls.create(type, { id, label, icon: receiptIcon(iconName), pinKey: `${state.user.userId}:${editing.kind}:${name}`, ...options });
            root.classList.add(`receipt-${name}`);
            if (['account', 'fund', 'from', 'to'].includes(name)) { root.id = `v-${name}`; root.picker.querySelector('.account-toggle').replaceChildren(receiptIcon('chevron', 'receipt-chevron')); }
            if (root.pin) { root.pin.id = `v-${name}-pin`; root.pin.replaceChildren(receiptIcon('pin')); }
            return root;
        };
        const defaultCurrency = currencies.find(c => c.isDefault)?.id || currencies[0]?.id;
        const currency = select(currencies, defaultCurrency, { id: 'v-currency', required: true, 'aria-label': 'العملة' });
        const amount = make('amount', 'amount', 'المبلغ', 'coins', { required: true, positive: true, signed: false, maxLength: 40, maximumFractionDigits: 8, currency: () => receiptCurrency(editing) });
        const currencyRefresh = element('button', { type: 'button', class: 'receipt-currency-refresh', 'aria-label': 'تحديث العملة من المصدر', tabIndex: -1 }, [icon('refresh'), element('span', { class: 'currency-refresh-caption', text: 'العملة' })]);
        const currencyControl = element('div', { class: 'receipt-currency-control' }, [currency, currencyRefresh]);
        let currencyDisabled = false;
        controls.bindRefresh(currencyControl, currencyRefresh, {
            isDisabled: () => state.busy || currency.disabled,
            setBusy: busy => { if (busy) currencyDisabled = currency.disabled; currency.disabled = busy || currencyDisabled; currencyRefresh.disabled = busy || state.busy; },
            refresh: async () => {
                const selected = currency.value, latest = await refreshReceiptLookup('currencies', 'currencies');
                currency.replaceChildren(...latest.map(item => element('option', { value: String(item.id), text: item.name })));
                currency.value = latest.some(item => String(item.id) === selected) ? selected : '';
                editing.currencies = latest; editing.defaultCurrency = latest.find(item => item.isDefault)?.id || latest[0]?.id || '';
                amount.setCurrency(() => receiptCurrency(editing));
            }
        });
        amount.querySelector('.web-field-editor').append(currencyControl);
        currency.addEventListener('change', () => amount.setCurrency(() => receiptCurrency(editing)));
        const date = make('date', 'date', 'التاريخ', 'calendar', { value: today(), required: true });
        date.nativeDate.id = 'v-date';
        const notes = make('notes', 'notes', 'الملاحظات', 'notes', { maxLength: 100000 });
        let roots, tabRoots;
        if (editing.kind === 'simple') {
            const from = make('select', 'from', 'من حساب', 'bank', { options: debit, required: true, refresh: () => refreshReceiptLookup('accounts?purpose=debit', 'accounts') });
            const to = make('select', 'to', 'الى حساب', 'bank', { options: accounts, required: true, refresh: () => refreshReceiptLookup('accounts?purpose=credit', 'accounts') });
            const reference = make('number', 'reference', 'رقم المرجع', 'hash', { integer: true, signed: false, maxLength: 50 });
            const numberField = field('الرقم', number, { class: 'receipt-number web-field-number' });
            number.placeholder = 'تلقائي عند الحفظ';
            editing.receiptFields = { amount, date, reference, from, to, notes };
            roots = [numberField, date, amount, reference, from, to, notes];
            tabRoots = [date, amount, currency, reference, from, to, notes];
        } else {
            const purpose = editing.kind === 'payment' ? 'debit' : 'credit';
            const account = make('select', 'account', 'الحساب', 'bank', { options: accounts, required: true, placeholder: 'ابحث باسم الحساب أو رقمه', refresh: () => refreshReceiptLookup('accounts?purpose=' + purpose, 'accounts') });
            const handed = make('text', 'handed', 'مناولة', 'exchange', { maxLength: 1500 });
            const fund = make('select', 'fund', 'الصندوق', 'wallet', { options: funds, value: funds[0]?.id, required: true, refresh: () => refreshReceiptLookup('funds', 'accounts') });
            editing.receiptFields = { amount, account, handed, notes, date, fund };
            roots = [fund, date, amount, handed, account, notes];
            tabRoots = [amount, currency, account, handed, notes, date, fund];
            if (editing.kind === 'receipt') try {
                const migrationKey = 'petrox-receipt-pins-migrated:' + state.user.userId;
                if (!localStorage.getItem(migrationKey)) {
                    const old = loadReceiptPins();
                    for (const name of ['account', 'fund']) if (old[name]) { editing.receiptFields[name].value = old[name]; editing.receiptFields[name].setPinned(true); }
                    localStorage.setItem(migrationKey, 'true');
                }
            } catch { /* Current pins remain usable without persistent storage. */ }
        }
        editing.defaultCurrency = currency.value;
        tabRoots.forEach((root, index) => { (root.input || root).tabIndex = index + 1; });
        for (const root of roots) for (const auxiliary of root.querySelectorAll('button,[role=button]')) auxiliary.tabIndex = -1;
        $('voucher-dialog').querySelector('.receipt-close').tabIndex = -1;
        let next = tabRoots.length + 1;
        if (editing.inlineScreen) {
            const screen = editing.inlineScreen;
            screen.dateMode.tabIndex = next++;
            for (const input of screen.inlineToolbar.querySelectorAll('input:not(.web-field-date-native)')) input.tabIndex = next++;
        }
        for (const action of $('voucher-dialog').querySelectorAll('.receipt-inline-buttons button, .dialog-actions>button')) action.tabIndex = next++;
        $('voucher-fields').replaceChildren(...roots);
        $('voucher-form').oninput = () => { if (!state.busy) { state.mutationKey = null; state.mutationSignature = null; } };
        if (!$('voucher-dialog').open) $('voucher-dialog').showModal(); amount.focus();
    }
    async function saveVoucher(event) {
        event.preventDefault();
        const editing = state.editing;
        const updating = !!editing?.row && (!editing.inlineScreen || event.submitter?.id === 'voucher-edit');
        if (state.submitting || state.busy || voucherLookupBusy() || !editing || (event.submitter?.id === 'voucher-edit' && !editing.row) || denied(forms[editing.kind], updating ? 'btnEdit' : 'btnAdd') || !$('voucher-form').reportValidity()) return;
        state.submitting = true;
        const finish = beginVoucherWait('جارٍ حفظ السند…');
        try { await submitVoucher(event, updating); } finally { state.submitting = false; finish(); if (continuingReceipt(state.editing) && $('voucher-dialog').open && !$('v-amount').value) $('v-amount').focus(); }
    }
    async function submitVoucher(event, updating) {
        event.preventDefault();
        const editing = state.editing; if (!editing) return;
        const amount = editing.receiptFields ? editing.receiptFields.amount.value : normalizeDigits($('v-amount').value).replace(/,/g, '').trim();
        if (!/^\d+(\.\d{1,8})?$/.test(amount) || Number(amount) <= 0 || !Number.isFinite(Number(amount))) { $('voucher-error').textContent = 'أدخل مبلغاً موجباً صالحاً بثماني منازل عشرية كحد أقصى.'; $('voucher-error').hidden = false; $('v-amount').focus(); return; }
        if (updating && !await confirm('هل تريد حفظ تعديل السند رقم ' + editing.row.documentNumber + '؟')) return;
        if (editing.inlineScreen && editing.row && !updating && !await confirm('سيتم استبدال رقم السند ' + editing.row.documentNumber + ' تلقائياً برقم جديد عند الحفظ كسند جديد. هل تريد الإضافة؟')) return;
        const body = { date: $('v-date').value, amount, currencyId: Number($('v-currency').value), notes: $('v-notes').value, handedBy: $('v-handed')?.value || '' };
        if (editing.kind === 'simple') { if (editing.receiptFields?.reference) body.referenceNumber = editing.receiptFields.reference.value; body.fromAccountId = Number($('v-from').value); body.toAccountId = Number($('v-to').value); }
        else { body.accountId = Number($('v-account').value); body.fundAccountId = Number($('v-fund').value); }
        if (updating) { body.version = editing.row.version; body.confirmed = true; }
        const path = `vouchers/${editing.kind}${updating ? '/' + editing.row.entryId : ''}`, method = updating ? 'PUT' : 'POST';
        const signature = JSON.stringify({ path, method, body }); if (state.mutationSignature !== signature) { state.mutationKey = crypto.randomUUID(); state.mutationSignature = signature; editing.confirmations = {}; }
        Object.assign(body, editing.confirmations || {});
        const pending = { userId: state.user.userId, path, method, body, key: state.mutationKey, kind: editing.kind, screen: editing.kind, title: kindTitles[editing.kind] };
        try { pendingOperations.assertAvailable(pending); beginPending(pending); }
        catch (error) { $('voucher-error').textContent = error.message; $('voucher-error').hidden = false; return; }
        $('voucher-error').hidden = true; showPending();
        let continueEntry = false;
        try {
            let result;
            while (true) {
                try { result = await api(path, { method, body, key: state.mutationKey }); break; }
                catch (error) {
                    if (['confirmDifferentDate', 'confirmCreditLimit', 'confirmDuplicate'].includes(error.field)) { if (!await confirm(error.message)) { clearPending(pending); return; } body[error.field] = true; editing.confirmations[error.field] = true; persistPending(pending); continue; }
                    throw error;
                }
            }
            if (!validCommit(result, pending)) throw new ApiError('لم يصل تأكيد صالح للحفظ. تحقق من نتيجة العملية.', 0, null, 200);
            clearPending(pending);
            if ((continuingReceipt(editing) || editing.inlineScreen) && $('voucher-dialog').open) { resetReceiptForNext(editing); continueEntry = true; }
            else { $('voucher-dialog').close(); state.editing = null; state.mutationKey = null; state.mutationSignature = null; }
            notify(`تم ${updating ? 'تعديل' : 'حفظ'} ${kindTitles[editing.kind]} رقم ${result.documentNumber}.`);
            await refreshAffectedScreens();
        } catch (error) {
            if (error.code && error.httpStatus >= 400 && error.httpStatus < 500 && ![401,403].includes(error.httpStatus) && ![4090,4093,4096].includes(error.code)) clearPending(pending);
            $('voucher-error').textContent = error.message; $('voucher-error').hidden = false;
            if (error.code === 4094) $('voucher-error').textContent += '\nأغلق النافذة وأعد فتح السجل لتحميل آخر تعديل.';
        } finally { finishPending(pending); showPending(); }
    }
    async function deleteVoucher(kind, entryId) {
        const row = await api(`vouchers/${kind}/${entryId}`);
        if (!await confirm(`هل تريد حذف ${kindTitles[kind]} رقم ${row.documentNumber} بقيمة ${row.amountText} ${row.currencyName}؟\nسيُحذف السند وتفاصيل قيده المحاسبي.`)) return;
        const key = crypto.randomUUID();
        const pending = { userId: state.user.userId, path: `vouchers/${kind}/${entryId}`, method: 'DELETE', body: { version: row.version, confirmed: true }, key, kind, screen: kind, title: 'حذف ' + kindTitles[kind] };
        beginPending(pending);
        try {
            for (;;) {
                try {
                    const result = await api(`vouchers/${kind}/${entryId}`, { method: 'DELETE', body: pending.body, key });
                    if (!validCommit(result, pending)) throw new ApiError('لم يصل تأكيد صالح للحذف. تحقق من نتيجة العملية.', 0, null, 200);
                    break;
                }
                catch (error) { if (error.code && error.httpStatus >= 400 && error.httpStatus < 500 && ![401,403].includes(error.httpStatus) && ![4090,4093,4096].includes(error.code)) clearPending(pending); throw error; }
            }
            clearPending(pending);
        } finally { finishPending(pending); }
        notify('تم حذف السند رقم ' + row.documentNumber + '.'); await refreshAffectedScreens();
    }
    function persistPending(pending = state.pending) { if (pending) pendingOperations.update(pending); state.pending = pendingOperations.list()[0] || null; showPending(); }
    function beginPending(pending, options) { pendingOperations.add(pending, options); pendingOperations.begin(pending); state.pending = pendingOperations.list()[0] || null; showPending(); }
    function finishPending(pending) { pendingOperations.end(pending); state.pending = pendingOperations.list()[0] || null; showPending(); }
    function clearPending(pending = state.pending) { pendingOperations.remove(pending); state.pending = pendingOperations.list()[0] || null; showPending(); }
    const confirmationFields = new Set(['confirmDifferentDate', 'confirmCreditLimit', 'confirmDuplicate', 'confirmInsufficientStock']);
    function validCommit(result, pending) {
        if (pending.kind === 'web-display-settings') {
            const revision = Number(result?.webRevision), expected = Number(pending.body.expectedWebRevision);
            return result?.webAppearance && typeof result.webAppearance === 'object' && !Array.isArray(result.webAppearance) && Number.isSafeInteger(revision) && Number.isSafeInteger(expected) && expected >= 0 && revision > expected;
        }
        if (pending.kind === 'backend') return result != null && typeof result === 'object';
        if (!result || !Number.isSafeInteger(Number(result.entryId)) || Number(result.entryId) <= 0) return false;
        const expectedEntry = pending.method === 'PUT' || pending.method === 'DELETE' ? Number(pending.path.split('/').at(-1)) : null;
        if (expectedEntry && Number(result.entryId) !== expectedEntry) return false;
        if (pending.method === 'DELETE') return result.deleted === true && Number(result.documentId) > 0;
        if (pending.kind === 'daily-sales') return Number(result.documentId) > 0 && Number(result.documentNumber) > 0 && Number(result.currencyId) > 0 && Number(result.workTimeId) > 0 && typeof result.version === 'string' && result.version.length > 0 && Array.isArray(result.rows) && result.rows.length > 0 && Array.isArray(result.payments) && typeof result.billTotalText === 'string' && typeof result.payAmountText === 'string';
        return Number(result.documentNumber) > 0;
    }
    function sameWebAppearance(left, right) {
        const normalize = value => window.PetroXPendingOperations.canonical(window.PetroXWebDisplaySettings.normalize(value));
        return JSON.stringify(normalize(left)) === JSON.stringify(normalize(right));
    }
    async function confirmedWebSettings(pending) {
        const result = await api('display-settings');
        return validCommit(result, pending) && sameWebAppearance(result.webAppearance, pending.body.webAppearance) ? result : null;
    }
    async function mutate({ path, method, body, kind, summary, onSuccess, screen, operationId }) {
        const pending = { userId: state.user.userId, path, method, body: JSON.parse(JSON.stringify(body)), key: crypto.randomUUID(), kind, screen: screen || kind, operationId, title: summary };
        pendingOperations.assertAvailable(pending);
        let result;
        try {
            if (['PUT','DELETE'].includes(method) && !await confirm(`هل تريد ${summary || (method === 'DELETE' ? 'إلغاء الفاتورة' : 'حفظ تعديل الفاتورة')}؟${method === 'DELETE' ? '\nستُلغى الفاتورة وتُعاد حركاتها المحاسبية والمخزنية.' : ''}`)) return null;
            beginPending(pending);
            for (;;) {
                try { result = await api(path, { method, body: pending.body, key: pending.key }); break; }
                catch (error) {
                    if (confirmationFields.has(error.field)) { if (!await confirm(error.message)) { clearPending(pending); return null; } pending.body[error.field] = true; persistPending(pending); continue; }
                    throw error;
                }
            }
            if (!validCommit(result, pending)) throw new ApiError('لم يصل تأكيد صالح للعملية. تحقق من نتيجتها قبل بدء عملية جديدة.', 0, null, 200);
            clearPending(pending);
        } catch (error) {
            if (error.code && error.httpStatus >= 400 && error.httpStatus < 500 && ![401,403].includes(error.httpStatus) && ![4090,4093,4096].includes(error.code)) clearPending(pending);
            throw error;
        } finally { finishPending(pending); }
        if (onSuccess) await onSuccess(result);
        notify(summary || 'تم حفظ العملية بنجاح.'); await refreshAffectedScreens(); return result;
    }
    function salesContext() { return { element, field, select, accountSelect, button, dateInput, checkbox, api, guard, notify, confirm, amountText, today, denied, state, refreshAffectedScreens, mutate, showPdf }; }
    function showPending() {
        const operations = pendingOperations.list(), mine = operations.filter(x => Number(x.userId) === Number(state.user?.userId));
        state.pending = mine[0] || operations[0] || null;
        $('pending-operation').hidden = !operations.length;
        $('voucher-save').replaceChildren($('voucher-dialog').classList.contains('receipt-create-dialog') ? receiptIcon('save') : icon('save'), state.editing?.inlineScreen ? 'إضافة' : 'حفظ');
        syncVoucherWaiting();
        $('pending-text').textContent = mine.length ? `${mine.length} عملية بانتظار التأكيد. يمكنك متابعة العمل دون تكرار الطلب نفسه.` : 'عملية بانتظار مستخدمها للتحقق. يمكنك متابعة عملك.';
        $('recover-operation').hidden = mine.length !== 1;
        $('recover-operation').disabled = mine.length === 1 && pendingOperations.isActive(mine[0]);
        let list = $('pending-list');
        if (!list) { list = element('div', { id: 'pending-list', class: 'pending-list' }); $('pending-operation').append(list); }
        list.replaceChildren(...mine.map(pending => element('div', { class: 'pending-request', 'data-pending-key': pending.key }, [
            element('span', { text: pending.title || kindTitles[pending.kind] || pending.backendScreen || pending.kind }),
            mine.length > 1 ? element('small', { text: new Date(pending.createdAt || Date.now()).toLocaleTimeString('ar-SA', { timeZone: 'Asia/Riyadh', hour: '2-digit', minute: '2-digit' }) }) : null,
            mine.length > 1 ? element('button', { type: 'button', class: 'action-button', disabled: pendingOperations.isActive(pending), onclick: () => guard(() => recoverOperation(pending.key)) }, 'التحقق من نتيجة العملية') : null
        ].filter(Boolean))));
    }
    async function recoverOperation(key) {
        const pending = typeof key === 'string' ? pendingOperations.find(key) : pendingOperations.list().find(x => Number(x.userId) === Number(state.user?.userId));
        if (!pending || pendingOperations.isActive(pending)) return;
        if (Number(pending.userId) !== Number(state.user?.userId)) throw new Error('سجل الدخول بالمستخدم الذي بدأ العملية المعلقة.');
        let finishReceiptWait;
        if (kindTitles[pending.kind] && pending.kind === state.editing?.kind && $('voucher-dialog').open) {
            if (state.busy || voucherLookupBusy()) return;
            const row = [...document.querySelectorAll('[data-pending-key]')].find(node => node.dataset.pendingKey === pending.key);
            finishReceiptWait = beginVoucherWait('جارٍ التحقق من نتيجة السند…', row?.querySelector('button') || $('recover-operation'));
        }
        pendingOperations.begin(pending); showPending();
        let replaying = false;
        try {
            let request;
            if (pending.requestStatePath) { try { request = { state: 'completed', result: await api(pending.requestStatePath) }; } catch (error) { if (error.httpStatus === 404) request = { state: 'not_found' }; else throw error; } }
            else request = await api(`${pending.kind === 'backend' || pending.kind === 'web-display-settings' ? 'backend' : pending.kind === 'daily-sales' ? 'daily-sales' : 'vouchers'}/requests/${encodeURIComponent(pending.existingRequestKey || pending.key)}`);
            if (!request || !['pending','completed','not_found'].includes(request.state)) throw new ApiError('لم يصل تأكيد صالح لحالة العملية. حاول التحقق مجدداً.', 0, null, 200);
            if (request.state === 'pending') { notify('العملية ما زالت قيد المعالجة. تحقق مرة أخرى بعد قليل.', false, false); return; }
            if (request.state === 'not_found' && pending.kind === 'web-display-settings') {
                const confirmed = await confirmedWebSettings(pending);
                if (confirmed) request = { state: 'completed', result: confirmed };
            }
            let result = request.result;
            if (request.state !== 'completed') {
                if (pending.kind === 'backend' && pending.requiresInput) {
                    await openScreen(pending.backendScreen); const screen = state.screens.get(pending.backendScreen);
                    if (!screen) throw new Error('افتح الشاشة الأصلية لإدخال البيانات مجدداً.');
                    await workbench.resumeWithInput(screen, pending);
                    notify('أعد إدخال كلمات المرور؛ سيُعاد استخدام رقم الطلب الأصلي.', false, false); return;
                }
                if (!await confirm('لا يوجد تأكيد محفوظ للطلب. هل تريد إعادة الطلب الأصلي بالمفتاح نفسه؟')) return;
                replaying = true;
                for (;;) {
                    try { result = await api(pending.path, { method: pending.method, body: pending.body, key: pending.key }); break; }
                    catch (error) {
                        if (pending.kind === 'web-display-settings' && error.code === 4094 && error.field === 'expectedWebRevision') {
                            result = await confirmedWebSettings(pending);
                            if (result) break;
                            clearPending(pending);
                        }
                        if (pending.kind === 'backend' && error.code === 4094 && error.details?.existingRequestKey) {
                            pending.existingRequestKey = error.details.existingRequestKey; persistPending(pending);
                            const previous = await api('backend/requests/' + encodeURIComponent(pending.existingRequestKey));
                            if (previous.state === 'completed') {
                                if (!await confirm(error.message + '\nهل تريد إنشاء عملية ثانية مستقلة بعد التحقق من العملية السابقة؟')) { result = previous.result; break; }
                                pending.body.confirmDuplicate = true; delete pending.existingRequestKey; persistPending(pending); continue;
                            }
                            throw error;
                        }
                        if (confirmationFields.has(error.field)) {
                            if (!await confirm(error.message)) { clearPending(pending); return; }
                            pending.body[error.field] = true; persistPending(pending); continue;
                        }
                        throw error;
                    }
                }
            }
            if (!validCommit(result, pending)) throw new ApiError('لم تصل نتيجة محفوظة صالحة للعملية. حاول التحقق مجدداً.', 0, null, 200);
            clearPending(pending);
            notify('تم تنفيذ العملية وتأكيد نجاحها.');
            if (pending.kind === 'web-display-settings') {
                const settings = state.screens.get('web-display-settings');
                if (settings?.settingsController) settings.settingsController.onRecovered(result, { preserveDraft: !sameWebAppearance(settings.settingsController.getAppearance(), pending.body.webAppearance) });
                else if (Number(result.webRevision) >= state.preferencesRevision) window.PetroXWebDisplaySettings.apply(result.webAppearance);
                state.preferencesRevision = Math.max(state.preferencesRevision, Number(result.webRevision), settings?.settingsController?.getRevision() ?? -1);
            }
            else if (pending.kind === 'backend') {
                const alreadyOpen = state.screens.has(pending.backendScreen);
                await openScreen(pending.backendScreen);
                const screen = state.screens.get(pending.backendScreen);
                if (pending.backendScreen !== 'statement') await workbench.recovered(screen, result, pending);
                else if (screen?.inputs && !alreadyOpen) {
                    if (screen.mode !== 'single') { screen.mode = 'single'; renderStatementControls(screen); }
                    screen.inputs.account.value = pending.body.accountId; screen.chosenAccount = pending.body.accountId;
                    screen.inputs.currency.value = 'currency:' + pending.body.currencyId;
                    const saved = pending.screenSeed?.filter; if (saved) { screen.inputs.dateMode.value = saved.dateMode; screen.inputs.from.value = saved.from || saved.date; screen.inputs.to.value = saved.to || saved.date; }
                    if (!screen.report) await loadStatement(screen);
                }
            }
            else if (pending.kind === 'daily-sales') { const screen = state.screens.get('daily-sales'); if (screen) window.PetroXDailySales.onRecovered(screen, result, pending); }
            else if (pending.kind === state.editing?.kind && $('voucher-dialog').open && (continuingReceipt(state.editing) || state.editing?.inlineScreen) && receiptDraftMatches(pending) && (pending.method === 'POST' || pending.method === 'PUT' && state.editing.row?.entryId === Number(pending.path.split('/').at(-1)))) resetReceiptForNext(state.editing);
            await refreshAffectedScreens();
        } catch (error) {
            if (replaying && error.code && error.httpStatus >= 400 && error.httpStatus < 500 && ![401,403].includes(error.httpStatus) && ![4090,4093,4094,4096].includes(error.code)) clearPending(pending);
            throw error;
        }
        finally { finishPending(pending); finishReceiptWait?.(); if (continuingReceipt(state.editing) && $('voucher-dialog').open && !$('v-amount').value) $('v-amount').focus(); }
    }
    function receiptDraftMatches(pending) {
        const body = { date: $('v-date').value, amount: state.editing.receiptFields?.amount.value || normalizeDigits($('v-amount').value).replace(/,/g, '').trim(), currencyId: Number($('v-currency').value), notes: $('v-notes').value, handedBy: $('v-handed')?.value || '' };
        if (state.editing.kind === 'simple') { body.fromAccountId = Number($('v-from').value); body.toAccountId = Number($('v-to').value); if (Object.hasOwn(pending.body, 'referenceNumber')) body.referenceNumber = state.editing.receiptFields?.reference.value || ''; }
        else { body.accountId = Number($('v-account').value); body.fundAccountId = Number($('v-fund').value); }
        return JSON.stringify(window.PetroXPendingOperations.canonical(body)) === JSON.stringify(window.PetroXPendingOperations.canonical(pending.body));
    }
    async function refreshAffectedScreens() {
        for (const [key, screen] of state.screens) {
            if (key === state.active) { if (key.startsWith('backend:')) await workbench.load(screen); else if (kindTitles[key]) await loadVouchers(screen); else if (key === 'statement' && screen.report) await loadStatement(screen); else if (key === 'home') await loadDashboard(screen); else if (key === 'daily-sales') await window.PetroXDailySales.load(screen); }
            else screen.loaded = false;
        }
    }
    async function showPdf(data) {
        if (data.mimeType !== 'application/pdf' || typeof data.base64 !== 'string') throw new Error('ملف الطباعة المستلم غير صالح.');
        if (state.pdfUrl) URL.revokeObjectURL(state.pdfUrl);
        const bytes = Uint8Array.from(atob(data.base64), x => x.charCodeAt(0)); state.pdfUrl = URL.createObjectURL(new Blob([bytes], { type: 'application/pdf' }));
        $('pdf-download').href = state.pdfUrl; $('pdf-download').download = data.fileName || 'PetroX.pdf';
        if (localPreferences().printAction === 'download') { $('pdf-download').click(); return; }
        const previewUrl = state.pdfUrl;
        const currentPreview = () => $('print-dialog').open && state.pdfUrl === previewUrl;
        $('pdf-pages').replaceChildren(element('p', { class: 'muted', text: 'جارٍ عرض صفحات المستند…' })); $('pdf-print').disabled = true; $('print-dialog').showModal();
        try {
            const pdfjs = await import('/vendor/pdfjs/pdf.min.mjs');
            pdfjs.GlobalWorkerOptions.workerSrc = '/vendor/pdfjs/pdf.worker.min.mjs';
            if (!currentPreview()) return;
            const previous = state.pdfLoadingTask;
            state.pdfLoadingTask = null;
            if (previous) await previous.destroy();
            if (!currentPreview()) return;
            const task = pdfjs.getDocument({ data: bytes, cMapUrl: '/vendor/pdfjs/cmaps/', cMapPacked: true, standardFontDataUrl: '/vendor/pdfjs/standard_fonts/', isEvalSupported: false });
            state.pdfLoadingTask = task;
            const pdf = await task.promise;
            if (!currentPreview()) return;
            $('pdf-pages').replaceChildren();
            const previewCount = Math.min(pdf.numPages, 100);
            for (let number = 1; number <= previewCount; number++) {
                if (!currentPreview()) return;
                const page = await pdf.getPage(number), viewport = page.getViewport({ scale: 1.6 });
                if (!currentPreview()) return;
                const canvas = element('canvas', { width: Math.ceil(viewport.width), height: Math.ceil(viewport.height), 'aria-label': `صفحة ${number} من ${pdf.numPages}` });
                const sheet = element('div', { class: 'pdf-page' }, [canvas]); $('pdf-pages').append(sheet);
                await page.render({ canvasContext: canvas.getContext('2d'), viewport }).promise;
                page.cleanup();
            }
            if (!currentPreview()) return;
            if (pdf.numPages > previewCount) $('pdf-pages').append(element('p', { class: 'muted', text: `تعرض المعاينة أول ${previewCount} صفحة. نزّل ملف PDF لعرض وطباعة الصفحات ${pdf.numPages} كاملة.` }));
            else { $('pdf-print').disabled = false; if (localPreferences().printAction === 'browser') window.print(); }
        } catch (error) { if (currentPreview()) $('pdf-pages').replaceChildren(element('p', { class: 'form-error', text: 'تعذر عرض المعاينة. يمكنك تنزيل ملف PDF وعرضه وطباعته.' })); }
    }
    async function printVoucher(kind, entryId) { await showPdf(await api(`print/vouchers/${kind}/${entryId}`, { method: 'POST' })); }
    function documentKind(type) { const text = String(type || '').replace(/\s|ـ/g, ''); if (text.includes('صرف')) return 'payment'; if (text.includes('قبض')) return 'receipt'; if (text.includes('بسيط')) return 'simple'; return null; }
    async function initStatementScreen(screen) {
        screen.grid = element('div', { class: 'grid-wrap' }); screen.pager = element('div', { class: 'pager' }); screen.totals = element('div', { class: 'report-totals', hidden: true });
        screen.mode = 'single'; screen.caption = element('div', { class: 'statement-heading', text: 'حدد الحساب والفترة ثم انقر تحديث.' });
        screen.node.classList.add('statement-screen');
        screen.controls = element('div', { class: 'statement-controls', id: 'statement-fields-' + crypto.randomUUID(), role: 'tabpanel' }); screen.tree = element('aside', { class: 'statement-tree', 'aria-label': 'الحسابات' });
        const heading = screen.frameHeading = element('div', { class: 'receipt-screen-heading', 'aria-label': 'كشف حساب' });
        screen.frame = element('div', { class: 'statement-input-frame receipt-inline-host' }, [heading, screen.caption, screen.controls]);
        window.PetroXWebFields.foldSection(screen.frame, heading, [screen.caption, screen.controls]);
        screen.node.append(element('div', { class: 'statement-layout' }, [screen.tree, element('div', { class: 'statement-body' }, [window.PetroXWebFields.recordsHeader(screen.frame, screen.pager), screen.grid, screen.totals])]));
        screen.grid.append(element('div', { class: 'grid-empty', text: 'اختر الحساب وحدد خيارات الكشف.' }));
        try {
            const [options, accounts, currencies, treeAccounts] = await Promise.all([api('reports/options'), getLookup('accounts?purpose=report'), getLookup('currencies'), getLookup('account-tree')]);
            screen.options = options; screen.accounts = accounts; screen.currencies = currencies; screen.treeAccounts = treeAccounts;
            screen.selectedAccountIds = new Set(treeAccounts.filter(a => a.isLeaf).map(a => Number(a.id)));
            renderStatementControls(screen); renderAccountTree(screen);
        } catch (error) { screen.controls.append(element('p', { class: 'form-error', text: error.message }), button('إعادة المحاولة', 'refresh', async () => { screen.node.remove(); state.screens.delete('statement'); await openScreen('statement'); })); }
    }
    function renderAccountTree(screen) {
        const branch = select(screen.options.branches, screen.statementBranch || 0, { 'aria-label':'الفرع', disabled:!screen.options.branchFilteringSupported });
        const scope = screen.treeAccounts.filter(a=>!Number(branch.value) || !a.isLeaf || Number(a.branchId)===Number(branch.value));
        branch.addEventListener('change',()=>{
            screen.statementBranch=Number(branch.value);
            screen.selectedAccountIds=new Set(screen.treeAccounts.filter(a=>a.isLeaf && (!screen.statementBranch || Number(a.branchId)===screen.statementBranch)).map(a=>Number(a.id)));
            screen.chosenAccount=null; resetStatement(screen); renderStatementControls(screen); renderAccountTree(screen);
        });
        const control = window.PetroXAccountControls.tree(scope, ids => {
            screen.selectedAccountIds = new Set(ids);
            resetStatement(screen);
            const allowed = screen.accounts.filter(a => screen.selectedAccountIds.has(Number(a.id)));
            if (screen.inputs.account) { screen.inputs.account.setAccounts(allowed); if (!screen.inputs.account.value) screen.chosenAccount = null; }
            screen.caption.textContent = ids.length ? `حدد الحساب والفترة. ${ids.length} حساب فرعي ضمن التحديد.` : 'حدد حساباً أو مجموعة من شجرة الحسابات لعرض الكشف.';
        }, {selectedIds:[...screen.selectedAccountIds]});
        const toggle = element('button', { type: 'button', class: 'tree-mobile-toggle', text: 'تحديد الحسابات', 'aria-expanded': 'false', onclick: () => { screen.tree.classList.toggle('mobile-expanded'); toggle.setAttribute('aria-expanded', String(screen.tree.classList.contains('mobile-expanded'))); } });
        screen.tree.replaceChildren(toggle,branch,control);
    }
    function resetStatement(screen) {
        screen.sequence = (screen.sequence || 0) + 1; screen.page = 1; screen.report = null; screen.selected = null; screen.dirty = false;
        screen.totals.hidden = true; screen.pager.replaceChildren(); screen.caption.textContent = 'حدد الحساب والفترة ثم انقر تحديث.';
        screen.statementSelected = new Set(); screen.statementSnapshotVersion = null; if (screen.selectionCount) screen.selectionCount.textContent = '0 صف محدد';
        screen.grid.replaceChildren(element('div', { class: 'grid-empty', text: 'حدد خيارات الكشف ثم انقر تحديث.' }));
    }
    function renderStatementControls(screen) {
        const opts = screen.options, currencies = screen.currencies;
        screen.savedOptions ||= {};
        const tabs = element('div', { class: 'report-tabs', role: 'tablist', 'aria-label': 'نوع كشف الحساب' }, [['single', 'حساب واحد'], ['all', 'كافة الحسابات']].map(([key, title]) => element('button', { type: 'button', class: screen.mode === key ? 'active' : '', text: title, 'aria-selected': String(screen.mode === key), onclick: () => { if (screen.mode === key) return; screen.savedOptions[screen.mode] = Object.fromEntries(Object.entries(screen.inputs || {}).map(([name, input]) => [name, { value: input.value, checked: input.checked }])); resetStatement(screen); screen.mode = key; renderStatementControls(screen); } })));
        window.PetroXWebFields.mountTitleTabs(screen.frameHeading, tabs);
        for (const tab of tabs.children) tab.setAttribute('aria-controls', screen.controls.id);
        screen.controls.setAttribute('aria-labelledby', tabs.querySelector('[aria-selected=true]').id);
        const dateMode = select(['day','through','range','month','year'].map((value,i)=>({value,name:['خلال يوم','حتى يوم','خلال الفترة','خلال شهر','خلال سنة'][i]})), 'through', { 'aria-label': 'نوع الفترة' }), from = dateInput(), to = dateInput();
        const period = window.PetroXWebFields.datePeriod(dateMode, field('التاريخ', from), field('إلى', to)); 
        dateMode.addEventListener('change', () => to.hidden = dateMode.value !== 'range');
        screen.inputs = { dateMode, from, to };
        let content;
        if (screen.mode === 'single') {
            const account = accountSelect(screen.accounts.filter(a => screen.selectedAccountIds.has(Number(a.id))), screen.chosenAccount, 'statement-account');
            account.addEventListener('change', () => { screen.chosenAccount = account.value ? Number(account.value) : null; });
            const currencyModes = opts.currencyModes.filter(o => o.value !== 'single');
            const currency = select([...currencyModes, ...currencies.map(c => ({ value: 'currency:' + c.id, name: c.name }))], 'total', { 'aria-label': 'العملة' });
            const documentType = select([{ value: '', name: 'كافة المستندات' }, ...opts.documentTypes.map(d => ({ value: d, name: d }))], '', { 'aria-label': 'نوع المستند' });
            const balance = checkbox('مع رصيد تفصيلي', true), opening = checkbox('بدون رصيد سابق', false), invoices = checkbox('عرض تفاصيل الفواتير', false);
            Object.assign(screen.inputs, { account, currency, documentType, balance: balance.firstChild, opening: opening.firstChild, invoices: invoices.firstChild });
            content = element('div', { class: 'statement-single' }, [
                field('الحساب', account), field('العملة', currency), field('المستند', documentType),
                element('div', { class: 'statement-options-period' }, [element('div', { class: 'action-row report-options-row' }, [balance, opening, invoices]), period])
            ]);
        } else {
            const reportType = select(opts.reportTypes, 'balances'), currency = select([{ value: '', name: 'كافة العملات' }, ...currencies], '', { 'aria-label': 'العملة' });
            const side = select(opts.sides, 'all', { 'aria-label': 'الدائنون والمدينون' });
            const hideZero = checkbox('إخفاء الحسابات ذات الرصيد صفر', true), hideRevenue = checkbox('إخفاء المصروفات والإيرادات', false), detailRevenue = checkbox('عرض تفاصيل المصروفات والإيرادات والفوارق', false);
            Object.assign(screen.inputs, { reportType, currency, side, hideZero: hideZero.firstChild, hideRevenue: hideRevenue.firstChild, detailRevenue: detailRevenue.firstChild });
            content = element('div', { class: 'statement-all' }, [
                field('نوع الكشف', reportType), field('العملة', currency), field('الحالة', side),
                element('div', { class: 'statement-options-period' }, [element('div', { class: 'action-row report-options-row' }, [hideZero, hideRevenue, detailRevenue]), period])
            ]);
        }
        screen.selectionCount = element('span', { class: 'muted', text: (screen.statementSelected?.size || 0) + ' صف محدد' });
        const selectedOp = screen.mode === 'single' ? 'account-selected-pdf' : 'accounts-selected-pdf';
        const actions = element('div',{class:'action-row'},[
            button('تحديث','refresh',async()=>{screen.page=1;await loadStatement(screen);}),
            button('طباعة الكل','print',()=>printStatement(screen)),
            button('طباعة المحدد','print',()=>printStatement(screen,true),{disabled:!state.descriptors.get('account-statements')?.operations.some(o=>o.id===selectedOp)})
        ]);
        screen.updateStatementButtons=null;
        if(screen.mode==='single'){
            const edit=button('تعديل المستند','edit',()=>openVoucher(documentKind(screen.selected.documentType),screen.selected.entryId));
            const match=button('مطابقة','save',()=>reconcileStatementRow(screen,screen.selected,!['1','2'].includes(String(screen.selected.conformity))));
            const caption=match.lastChild;
            screen.updateStatementButtons=()=>{
                const row=screen.selected, kind=documentKind(row?.documentType), matched=['1','2'].includes(String(row?.conformity));
                edit.disabled=!row?.entryId || !kind || denied(forms[kind],'btnEdit');
                match.disabled=!row?.entryId || row.rowKind!=='movement' || Number(row.conformity)===-1 || screen.lastFilter?.currencyMode==='total' || screen.lastFilter?.withoutOpeningBalance || !state.descriptors.get('account-statements')?.operations.some(o=>o.id===(matched?'unmatch':'match'));
                caption.textContent=matched?'إلغاء المطابقة':'مطابقة';
            };
            actions.append(edit,match);screen.updateStatementButtons();
        }
        actions.append(button('خروج','close',()=>closeScreen('statement')));
        for (const [name, saved] of Object.entries(screen.savedOptions[screen.mode] || {})) {
            const input = screen.inputs[name]; if (!input) continue;
            if (saved.value !== undefined) input.value = saved.value; if (saved.checked !== undefined) input.checked = saved.checked;
            const field = input.closest('.web-field')?.field;
            if (field?.nativeDate === input) field.setValue(input.value); else field?.syncControl?.();
        }
        period.sync();
        screen.controls.replaceChildren(content, actions);
        screen.controls.onchange = () => { if (screen.report) { screen.dirty = true; screen.selected = null; screen.statementSelected = new Set(); screen.selectionCount.textContent = '0 صف محدد'; screen.updateStatementButtons?.(); screen.grid.querySelectorAll('.selected,.checked-row').forEach(x => { x.classList.remove('selected','checked-row'); x.querySelector('input[type=checkbox]') && (x.querySelector('input[type=checkbox]').checked = false); }); screen.caption.textContent = 'تغيّرت خيارات الكشف. انقر تحديث لعرض النتائج الجديدة.'; } };
    }
    function statementFilter(screen) {
        const input = screen.inputs;
        if (!input.from.value || (input.dateMode.value === 'range' && !input.to.value)) throw new Error('حدد تاريخ بداية الفترة ونهايتها.');
        const filter = { dateMode: input.dateMode.value, date: input.from.value, from: input.from.value, to: input.dateMode.value === 'range' ? input.to.value : input.from.value, page: screen.page, pageSize: screen.pageSize || 100 };
        if (filter.from > filter.to) throw new Error('بداية الفترة يجب ألا تكون بعد نهايتها.');
        if (screen.mode === 'single') {
            if (!input.account.value) throw new Error('اختر الحساب أولاً.');
            Object.assign(filter, { accountId: Number(input.account.value), currencyMode: input.currency.value.startsWith('currency:') ? 'single' : input.currency.value, currencyId: input.currency.value.startsWith('currency:') ? Number(input.currency.value.split(':')[1]) : null, documentType: input.documentType.value || null, showBalance: input.balance.checked, withoutOpeningBalance: input.opening.checked, showInvoiceDetails: input.invoices.checked });
        } else {
            if (!screen.selectedAccountIds.size) throw new Error('حدد الحسابات من الشجرة أولاً.');
            Object.assign(filter, { accountIds: [...screen.selectedAccountIds], reportType: input.reportType.value, currencyId: input.currency.value ? Number(input.currency.value) : null, branchId: screen.statementBranch || null, side: input.side.value, hideZero: input.hideZero.checked, hideRevenueExpenses: input.hideRevenue.checked, showRevenueExpenseDetails: input.detailRevenue.checked });
        }
        return filter;
    }
    async function loadStatement(screen) {
        const sequence = screen.sequence = (screen.sequence || 0) + 1;
        const filter = statementFilter(screen), mode = screen.mode; screen.grid.setAttribute('aria-busy', 'true');
        try {
            const data = await api(`reports/${mode === 'single' ? 'account' : 'accounts'}/query`, { method: 'POST', body: filter }); if (sequence !== screen.sequence || mode !== screen.mode) return;
            const signature = value => JSON.stringify(Object.fromEntries(Object.entries(value || {}).filter(([key]) => !['page','pageSize'].includes(key))));
            if (!screen.statementSelected || screen.lastMode !== mode || signature(filter) !== signature(screen.lastFilter) || screen.statementSnapshotVersion !== data.snapshotVersion) screen.statementSelected = new Set();
            screen.statementSnapshotVersion = data.snapshotVersion;
            screen.report = data; screen.dirty = false; screen.lastFilter = filter; screen.lastMode = mode; screen.caption.textContent = data.title;
            const widths = { debit: 100, credit: 100, currency: 100, mcDebit: 100, mcCredit: 100, balance: 100, balanceStatus: 70, documentType: 130, documentNumber: 80, date: 100, notes: 400, accountName: 200 };
            const columns = data.columns.filter(c => !c.hidden).map(c => ({ ...c, width: widths[c.key] || 100, text: ['notes', 'accountName', 'documentType'].includes(c.key) }));
            buildGrid(screen, columns, data.rows, null, { selected: screen.statementSelected, offset: (data.page - 1) * data.pageSize, changed: () => { screen.selectionCount.textContent = screen.statementSelected.size + ' صف محدد'; } });
            screen.selectionCount.textContent = screen.statementSelected.size + ' صف محدد';
            screen.updateStatementButtons?.(); screen.totals.hidden = true; screen.totals.replaceChildren(...(data.totals || []).map(t => element('span', { text: `${t.currencyName}: مدين ${amountText(t.debit)} · دائن ${amountText(t.credit)} · الرصيد ${amountText(t.balance)}` })));
            pager(screen, data.totalRows, data.pageSize, () => loadStatement(screen));
        } catch (error) { if (sequence === screen.sequence) { screen.selected = null; screen.report = null; screen.totals.hidden = true; screen.grid.replaceChildren(element('div', { class: 'grid-empty', text: error.message })); } throw error; }
        finally { if (sequence === screen.sequence) screen.grid.removeAttribute('aria-busy'); }
    }
    async function printStatement(screen, selected = false) {
        if (!screen.report || screen.dirty) throw new Error('حدّث الكشف أولاً حتى تطابق الطباعة النتائج المعروضة.');
        const body = { ...screen.lastFilter };
        if (selected) {
            const indexes = [...screen.statementSelected || []].sort((a, b) => a - b); if (!indexes.length) throw new Error('حدد صفوفاً من الكشف أولاً.');
            if (!screen.statementSnapshotVersion) throw new Error('حدّث الكشف لتحميل نسخة النتائج قبل طباعة المحدد.');
            body.selectedRowIndexes = indexes; body.expectedSnapshotVersion = screen.statementSnapshotVersion;
        }
        await showPdf(await api(`print/reports/${screen.lastMode === 'single' ? 'account' : 'accounts'}`, { method: 'POST', body }));
    }
    async function reconcileStatementRow(screen, row, match) {
        if (!screen.report || screen.dirty || screen.lastMode !== 'single') throw new Error('حدّث كشف الحساب أولاً.');
        const filter = screen.lastFilter;
        if (filter.currencyMode === 'total' || filter.withoutOpeningBalance || row.rowKind !== 'movement') throw new Error('المطابقة متاحة لحركة حساب بعملتها الأصلية مع الرصيد السابق.');
        let currencyId = filter.currencyId;
        if (!currencyId) {
            const rawId = row.currencyId || row.CurrencyID;
            const source = String(row.sourceCurrency || row.currency || '').trim();
            const matches = screen.currencies.filter(c => rawId ? String(c.id) === String(rawId) : c.name.trim() === source);
            if (matches.length !== 1) throw new Error('تعذر تحديد عملة الحركة. اختر عملة واحدة وحدّث الكشف.');
            currencyId = matches[0].id;
        }
        const query = new URLSearchParams({ entryId: row.entryId, accountId: filter.accountId, currencyId });
        const snapshot = await api('reports/account/reconciliation-draft?' + query);
        if (snapshot.isMatched === match) { notify(match ? 'الحركة مطابقة بالفعل.' : 'لا توجد مطابقة لهذه الحركة.', false, false); await loadStatement(screen); return; }
        const descriptor = state.descriptors.get('account-statements'), operation = descriptor.operations.find(o => o.id === (match ? 'match' : 'unmatch'));
        if (!operation) throw new Error('لا توجد صلاحية لهذه العملية.');
        const currencyName = screen.currencies.find(c => String(c.id) === String(currencyId))?.name || '';
        const transient = { key: 'statement', descriptor, values: { ...snapshot }, result: element('div'), recoverySeed: { filter: screen.lastFilter } };
        const body = { entryId: snapshot.entryId, accountId: snapshot.accountId, currencyId: snapshot.currencyId, version: snapshot.version };
        const result = await workbench.write(transient, { ...operation, title: `${match ? 'مطابقة' : 'إلغاء مطابقة'} الحركة ${snapshot.entryId} برصيد ${amountText(snapshot.balance)} ${currencyName} (${snapshot.state})` }, { path: 'reports/account/reconciliations', method: match ? 'POST' : 'DELETE', body });
        if (result) await loadStatement(screen);
    }
    function initHome(screen) {
        screen.node.classList.add('home-screen'); screen.content = element('div', { class: 'dashboard-content' });
        screen.dashboard = { period: { dateMode: 'day', date: today(), includeAllRevenueExpenses: false }, dark: true };
        screen.node.append(screen.content);
    }
    function dashboardDateText(value) { return String(value || '').split('-').filter(Boolean).join('/'); }
    function dashboardPeriodText(period) {
        const date = dashboardDateText(period.date);
        if (period.dateMode === 'through') return 'حتى يوم ' + date;
        if (period.dateMode === 'month') return 'خلال شهر ' + String(period.date || '').slice(0, 7).replace('-', '/');
        if (period.dateMode === 'year') return 'خلال سنة ' + String(period.date || '').slice(0, 4);
        if (period.dateMode === 'range') return 'من ' + dashboardDateText(period.from) + ' إلى ' + dashboardDateText(period.to);
        return 'خلال يوم ' + date;
    }
    function dashboardTop(screen, data = null) {
        const period = dashboardPeriodText(screen.dashboard.period);
        const status = data ? 'تم تحديث الإحصائية · ' + period : period;
        const tool = (label, kind, action) => element('button', {
            type:'button', class:'dashboard-tool', title:label, 'aria-label':label, onclick:() => guard(action)
        }, window.PetroXDashboard.icon(kind));
        const actions = element('div', {class:'dashboard-actions'}, [
            tool('تحديث', 'refresh', () => loadDashboard(screen)),
            tool('تحديد فترة عرض الإحصائية', 'calendar', () => openDashboardPeriod(screen)),
            tool(screen.dashboard.dark ? 'التبديل إلى الوضع الفاتح' : 'التبديل إلى الوضع الداكن', screen.dashboard.dark ? 'sun' : 'moon', () => {
                screen.dashboard.dark = !screen.dashboard.dark;
                if (screen.dashboardData) renderDashboard(screen, screen.dashboardData);
                else {
                    screen.content.classList.toggle('dashboard-dark', screen.dashboard.dark);
                    screen.content.querySelector('.dashboard-top')?.replaceWith(dashboardTop(screen));
                }
            })
        ]);
        return element('div', {class:'dashboard-top'}, [element('h1', {text:'لوحة الإحصائيات'}), element('span', {class:'dashboard-status',text:status}), actions]);
    }
    function openDashboardPeriod(screen) {
        if (screen.dashboardDialog?.open) return;
        const period = screen.dashboard.period;
        const mode = element('select', { 'aria-label': 'نوع عرض الفترة' }, [['through', 'حتى يوم'], ['day', 'خلال يوم'], ['month', 'خلال شهر'], ['year', 'خلال سنة'], ['range', 'خلال الفترة من إلى']].map(([value, text]) => element('option', { value, text })));
        mode.value = period.dateMode;
        const date = element('input', { type: 'date', min: '1753-01-01', max: '9998-12-31', value: period.date || today(), 'aria-label': 'تاريخ العرض' });
        const month = element('input', { type: 'month', min: '1753-01', max: '9998-12', value: (period.date || today()).slice(0, 7), 'aria-label': 'الشهر' });
        const year = element('input', { type: 'number', min: 1753, max: 9998, value: (period.date || today()).slice(0, 4), 'aria-label': 'السنة' });
        const from = element('input', { type: 'date', min: '1753-01-01', max: '9998-12-31', value: period.from || period.date || today(), 'aria-label': 'من تاريخ' });
        const to = element('input', { type: 'date', min: '1753-01-01', max: '9998-12-31', value: period.to || period.date || today(), 'aria-label': 'إلى تاريخ' });
        const dateField = (label, input) => element('label', { class: 'dashboard-period-field' }, [element('span', { text: label }), input]);
        const dateFields = element('div', { class: 'dashboard-period-fields' }, [dateField('تاريخ العرض', date), dateField('الشهر', month), dateField('السنة', year), dateField('من', from), dateField('إلى', to)]);
        const includeAll = element('input', { type: 'checkbox', checked: !!period.includeAllRevenueExpenses });
        const includeField = element('label', { class: 'dashboard-period-check' }, [includeAll, element('span', { text: 'عرض كافة الإيرادات والمصروفات' })]);
        const error = element('p', { class: 'form-error', role: 'alert', hidden: true });
        const dialog = element('dialog', { class: 'dashboard-period-dialog', 'aria-label': 'تحديد فترة الإحصائية' });
        const form = element('form', { class: 'dashboard-period-form', onsubmit: event => {
            event.preventDefault(); error.hidden = true;
            const dateMode = mode.value, selectedDate = dateMode === 'month' ? month.value + '-01' : dateMode === 'year' ? year.value + '-01-01' : date.value;
            if (dateMode === 'range' && (!from.value || !to.value || from.value > to.value)) { error.textContent = 'يجب أن يكون تاريخ البداية قبل تاريخ النهاية أو مساوياً لها.'; error.hidden = false; return; }
            if (dateMode === 'year' && (!year.value || Number(year.value) < 1753 || Number(year.value) > 9998)) { error.textContent = 'أدخل سنة بين 1753 و9998.'; error.hidden = false; year.focus(); return; }
            if (dateMode === 'month' && !month.value) { error.textContent = 'حدد الشهر المطلوب.'; error.hidden = false; month.focus(); return; }
            if (dateMode !== 'range' && !selectedDate) { error.textContent = 'حدد تاريخاً صحيحاً.'; error.hidden = false; date.focus(); return; }
            screen.dashboard.period = { dateMode, date: selectedDate, from: from.value, to: to.value, includeAllRevenueExpenses: includeAll.checked };
            dialog.close(); void loadDashboard(screen);
        } }, [element('h2', { text: 'تاريخ ونوع العرض' }), dateField('نوع الفترة', mode), dateFields, includeField, error, element('div', { class: 'dashboard-period-actions' }, [element('button', { type: 'button', class: 'dashboard-tool', onclick: () => dialog.close() }, 'إلغاء'), element('button', { type: 'submit', class: 'dashboard-tool primary' }, 'عرض')])]);
        dialog.append(form); screen.node.append(dialog); screen.dashboardDialog = dialog;
        dialog.addEventListener('close', () => { dialog.remove(); if (screen.dashboardDialog === dialog) screen.dashboardDialog = null; }, { once: true });
        const update = () => { for (const field of [date.parentElement, month.parentElement, year.parentElement, from.parentElement, to.parentElement]) field.hidden = true; if (mode.value === 'month') month.parentElement.hidden = false; else if (mode.value === 'year') year.parentElement.hidden = false; else if (mode.value === 'range') { from.parentElement.hidden = false; to.parentElement.hidden = false; } else date.parentElement.hidden = false; };
        mode.addEventListener('change', update); update(); dialog.showModal();
    }
    function renderDashboard(screen, data) {
        screen.dashboardData = data;
        screen.content.className = 'dashboard-content' + (screen.dashboard.dark ? ' dashboard-dark' : '');
        screen.scrollObserver?.disconnect();
        screen.content.replaceChildren(window.PetroXDashboard.render(element, data, dashboardTop(screen, data)));
        if (window.ResizeObserver) {
            screen.scrollObserver = new ResizeObserver(entries => {
                for (const { target } of entries) target.classList.toggle('has-vertical-overflow', target.scrollHeight > target.clientHeight + 1);
            });
            for (const region of screen.content.querySelectorAll('.ds-panel .ds-scroll')) screen.scrollObserver.observe(region);
        }
    }
    async function loadDashboard(screen) {
        screen.dashboard ||= { period: { dateMode: 'day', date: today(), includeAllRevenueExpenses: false }, dark: true };
        const sequence = screen.dashboardSequence = (screen.dashboardSequence || 0) + 1, period = screen.dashboard.period;
        const body = { dateMode: period.dateMode, date: period.date || today(), includeAllRevenueExpenses: !!period.includeAllRevenueExpenses };
        if (period.dateMode === 'range') { body.from = period.from; body.to = period.to; }
        try {
            const data = await api('dashboard/query', { method: 'POST', body });
            if (sequence !== screen.dashboardSequence) return;
            if (data.configuredItems == null && !data.metrics?.some(metric => metric.value != null) && !['fuelStocks','dailySales','payments','pumps','operations','debtAges'].some(key => data[key]?.length)) throw new Error('الإحصائية غير متاحة لهذا المستخدم.');
            renderDashboard(screen, data);
        } catch (error) {
            if (sequence !== screen.dashboardSequence) return;
            screen.node.style.padding = ''; screen.content.className = 'dashboard-content' + (screen.dashboard.dark ? ' dashboard-dark' : '');
            screen.content.replaceChildren(dashboardTop(screen), element('div', { class: 'home-fallback' }, element('div', { class: 'fallback-note' }, [error.message, ' ', button('إعادة المحاولة', 'refresh', () => loadDashboard(screen))])));
        }
    }
    const workbench = window.PetroXWorkbench.create({ element, field, button, api, confirm, notify, state, showPdf, today, guard, closeScreen, openScreen, persistPending, clearPending, beginPending, finishPending, pendingOperations, refreshAffectedScreens, refreshPreferences });
    const rememberedUser = localStorage.getItem('petrox-remembered-user');
    if (rememberedUser) { $('user-name').value = rememberedUser; $('remember-user').checked = true; }
    $('login-form').addEventListener('submit', login);
    function bindVoucherForm(form) {
    form.addEventListener('submit', saveVoucher);
    form.querySelector('#voucher-fields').addEventListener('refreshstatechange', syncVoucherWaiting);
    form.addEventListener('click', event => {
        if (!event.target.closest('[data-close-voucher]')) return;
        guard(async () => { if (state.busy || voucherLookupBusy()) return; if (state.editing?.inlineScreen) { await closeScreen(state.editing.kind); return; } if (continuingReceipt(state.editing) || await confirm('هل تريد إغلاق شاشة الإدخال دون حفظ؟')) $('voucher-dialog').close(); });
    });
    form.addEventListener('keydown', event => {
        if (!(continuingReceipt(state.editing) || state.editing?.inlineScreen) || event.key !== 'Enter' || event.defaultPrevented || event.isComposing || event.target.closest('button') || event.target.closest('.receipt-inline-toolbar') || event.shiftKey || event.ctrlKey || event.altKey || event.metaKey) return;
        event.preventDefault();
        if (!event.repeat && !state.busy && !state.submitting) $('voucher-form').requestSubmit($('voucher-save'));
    });
    form.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !(continuingReceipt(state.editing) || state.editing?.inlineScreen)) return;
        event.preventDefault(); event.stopPropagation();
        if (!state.busy && !voucherLookupBusy()) { if (state.editing?.inlineScreen) guard(() => closeScreen(state.editing.kind)); else $('voucher-dialog').close(); }
    }, true);
    }
    bindVoucherForm($('voucher-form'));
    document.addEventListener('keydown', event => {
        const select = event.target;
        if (select.tagName !== 'SELECT' || select.disabled || !['ArrowDown', 'ArrowUp'].includes(event.key)) return;
        event.preventDefault();
        const options = [...select.options].filter(option => !option.disabled && !option.hidden && !option.closest('optgroup[disabled]'));
        const index = options.indexOf(select.selectedOptions[0]), direction = event.key === 'ArrowDown' ? 1 : -1;
        const next = index < 0 ? (direction > 0 ? 0 : options.length - 1) : Math.max(0, Math.min(options.length - 1, index + direction));
        if (options[next] && select.value !== options[next].value) { select.value = options[next].value; select.dispatchEvent(new Event('input', { bubbles: true })); select.dispatchEvent(new Event('change', { bubbles: true })); }
    });
    const floatingNotifications = element('div', { class: 'floating-notifications' }, [$('pending-operation'), $('toast-region')]);
    document.body.append(floatingNotifications);
    $('voucher-dialog').addEventListener('cancel', event => { if (state.busy) event.preventDefault(); });
    $('voucher-dialog').addEventListener('close', restoreInlineReceipt);
    $('recover-operation').addEventListener('click', () => guard(recoverOperation));
    $('screen-search').addEventListener('input', searchScreens); $('logout-button').addEventListener('click', () => guard(logoutAction));
    $('screen-search').setAttribute('role', 'combobox'); $('screen-search').setAttribute('aria-autocomplete', 'list'); $('screen-search').setAttribute('aria-expanded', 'false'); $('search-results').setAttribute('role', 'listbox');
    $('screen-search').addEventListener('keydown', event => {
        if (event.isComposing) return;
        if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault(); if ($('search-results').hidden) searchScreens(); else selectSearchResult(selectedSearchResult + (event.key === 'ArrowDown' ? 1 : -1));
        } else if (event.key === 'Enter' && !$('search-results').hidden) {
            event.preventDefault(); $('search-results').querySelector('[aria-selected="true"]')?.click();
        } else if (event.key === 'Escape') { event.preventDefault(); hideSearch(true); }
    });
    document.querySelector('.screen-search>img').addEventListener('click', () => $('screen-search').focus());
    document.querySelector('.screen-search').addEventListener('focusout', () => setTimeout(() => { if (!document.activeElement?.closest('.screen-search')) hideSearch(); }, 0));
    $('main-menu').addEventListener('keydown', event => {
        const trigger = event.target.closest('.menu-trigger'), popup = event.target.closest('.menu-popup');
        if (trigger) {
            const triggers = [...$('main-menu').querySelectorAll('.menu-trigger:not(:disabled)')], index = triggers.indexOf(trigger);
            if (['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) {
                event.preventDefault(); const next = event.key === 'Home' ? 0 : event.key === 'End' ? triggers.length - 1 : (index + (event.key === 'ArrowLeft' ? 1 : -1) + triggers.length) % triggers.length;
                const open = trigger.getAttribute('aria-expanded') === 'true'; triggers[next]?.focus(); if (open) showMenu(triggers[next], true);
            } else if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault(); showMenu(trigger, true); const options = [...$(trigger.getAttribute('aria-controls')).querySelectorAll('button:not(:disabled),summary')].filter(x => !x.closest('details') || x.tagName === 'SUMMARY'); (event.key === 'ArrowDown' ? options[0] : options.at(-1))?.focus();
            }
        } else if (popup && ['ArrowDown', 'ArrowUp', 'Home', 'End'].includes(event.key)) {
            event.preventDefault();
            const options = [...popup.querySelectorAll('button:not(:disabled),summary')].filter(x => { for (let detail = x.parentElement.closest('details'); detail; detail = detail.parentElement.closest('details')) if (!detail.open && x !== detail.querySelector(':scope>summary')) return false; return true; });
            const index = options.indexOf(document.activeElement), next = event.key === 'Home' ? 0 : event.key === 'End' ? options.length - 1 : (index + (event.key === 'ArrowDown' ? 1 : -1) + options.length) % options.length;
            options[next]?.focus();
        } else if (popup && event.key === 'ArrowLeft' && event.target.tagName === 'SUMMARY') {
            event.preventDefault(); event.target.parentElement.open = true; event.target.parentElement.querySelector('div button:not(:disabled),div summary')?.focus(); positionMenu(popup);
        } else if (popup && event.key === 'ArrowRight' && event.target.closest('details')) {
            event.preventDefault(); const detail = event.target.closest('details'); detail.open = false; detail.querySelector(':scope>summary').focus();
        }
    });
    $('notifications-button').addEventListener('click', () => { $('notifications').hidden = !$('notifications').hidden; $('notifications-button').setAttribute('aria-expanded', String(!$('notifications').hidden)); });
    function toggleNavigation(open) { $('application').classList.toggle('mobile-nav-open', open); $('sidebar-backdrop').hidden = !open; $('mobile-nav-toggle').setAttribute('aria-expanded', String(open)); }
    $('mobile-nav-toggle').addEventListener('click', () => toggleNavigation(!$('application').classList.contains('mobile-nav-open')));
    $('sidebar-backdrop').addEventListener('click', () => toggleNavigation(false));
    $('pdf-close').addEventListener('click', () => $('print-dialog').close()); $('pdf-print').addEventListener('click', () => window.print());
    document.addEventListener('click', event => { if (!event.target.closest('.menu-group')) closeMenus(); if (!event.target.closest('.screen-search')) hideSearch(); if (!event.target.closest('.footer-notifications')) { $('notifications').hidden = true; $('notifications-button').setAttribute('aria-expanded', 'false'); } });
    document.addEventListener('keydown', event => {
        if (event.ctrlKey && event.key.toLowerCase() === 'k' && !$('application').hidden && !document.querySelector('dialog[open]')) { event.preventDefault(); $('screen-search').focus(); }
        if (event.key === 'Escape') { const menuTrigger = event.target.closest('.menu-popup')?.parentElement.querySelector('.menu-trigger'); closeMenus(); menuTrigger?.focus(); if (!menuTrigger && $('application').classList.contains('mobile-nav-open')) { toggleNavigation(false); $('mobile-nav-toggle').focus(); } hideSearch(); $('notifications').hidden = true; $('notifications-button').setAttribute('aria-expanded', 'false'); }
    });
    window.addEventListener('resize', () => { if (window.innerWidth > 650) toggleNavigation(false); closeMenus(); hideSearch(); layoutHeader(); });
    if (window.ResizeObserver) new ResizeObserver(layoutHeader).observe(document.querySelector('.petrox-header'));
    new MutationObserver(layoutHeader).observe(document.documentElement, { attributes: true, attributeFilter: ['style', 'data-web-appearance-applied'] });
    document.fonts?.ready.then(layoutHeader);
    setInterval(tickClock, 1000);
    setInterval(() => { if (state.token && !document.hidden) refreshPreferences().catch(() => {}); }, 30000);
    guard(async () => { if (state.token) { try { state.user = await api('auth/me'); await startApplication(); } catch { showLogin(); } } });
})();
