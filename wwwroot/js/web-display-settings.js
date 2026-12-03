/* Web appearance uses its own database revision and never submits Desktop preferences. */
(() => {
    'use strict';
    const sections = [
        ['input', 'حقول الإدخال', 'field'], ['notes', 'الملاحظات', 'notes'],
        ['saveButton', 'زر الحفظ', 'save'], ['otherButton', 'بقية الأزرار', 'button'],
        ['gridHeader', 'عناوين الجدول', 'table'], ['gridRow', 'صفوف الجدول', 'rows'],
        ['screenTitle', 'عناوين الشاشات', 'title'], ['checkbox', 'مربعات الاختيار', 'checkbox'],
        ['otherElements', 'عناصر أخرى', 'field'],
        ['mainHeader', 'الشريط العلوي للشاشة الرئيسية', 'title']
    ];
    const sides = [['top', 'أعلى', '↑'], ['right', 'يمين', '→'], ['bottom', 'أسفل', '↓'], ['left', 'يسار', '←']];
    const copy = value => JSON.parse(JSON.stringify(value));
    function defaults() {
        return {
            input: {"font":{"family":"Tajawal","size":12,"color":"#090f59","bold":true,"italic":false,"underline":false,"strike":false},"background":"#ffffff","showIcon":true,"iconSize":20,"padding":{"top":5,"right":12,"bottom":5,"left":12},"margin":{"top":1,"right":1,"bottom":1,"left":1},"border":{"color":"#547be9","style":"solid","width":1},"radius":6,"height":28,"labelFont":{"family":"Tajawal","size":13,"color":"#090f59","bold":true,"italic":false,"underline":false,"strike":false},"labelBackground":"#d4e5ff"},
            notes: {"font":{"family":"Tajawal","size":12,"color":"#090f59","bold":false,"italic":false,"underline":false,"strike":false},"background":"#ffffff","showIcon":true,"iconSize":20,"padding":{"top":8,"right":12,"bottom":8,"left":12},"margin":{"top":1,"right":1,"bottom":1,"left":1},"border":{"color":"#547be9","style":"solid","width":1},"radius":6,"height":75,"labelFont":{"family":"Tajawal","size":13,"color":"#090f59","bold":true,"italic":false,"underline":false,"strike":false},"labelBackground":"#d4e5ff","labelAlignment":"top"},
            saveButton: {"font":{"family":"Tajawal","size":15,"color":"#ffffff","bold":true,"italic":false,"underline":false,"strike":false},"background":"#008b93","showIcon":true,"iconSize":25,"padding":{"top":8,"right":15,"bottom":8,"left":15},"margin":{"top":1,"right":1,"bottom":0,"left":0},"border":{"color":"#008b93","style":"solid","width":1},"radius":10,"height":25},
            otherButton: {"font":{"family":"Tajawal","size":15,"color":"#090f59","bold":true,"italic":false,"underline":false,"strike":false},"background":"#ffffff","showIcon":true,"iconSize":25,"padding":{"top":8,"right":15,"bottom":8,"left":15},"margin":{"top":1,"right":1,"bottom":0,"left":0},"border":{"color":"#87b3ff","style":"solid","width":1},"radius":10,"height":30},
            gridHeader: {"font":{"family":"Tajawal","size":14,"color":"#090f59","bold":true,"italic":false,"underline":false,"strike":false},"background":"#d4e5ff","showIcon":true,"iconSize":26,"padding":{"top":5,"right":10,"bottom":5,"left":10},"margin":{"top":0,"right":0,"bottom":0,"left":0},"border":{"color":"#b7cbed","style":"solid","width":1},"radius":0,"height":30},
            gridRow: {"font":{"family":"Tajawal","size":13,"color":"#090f59","bold":false,"italic":false,"underline":false,"strike":false},"background":"#ffffff","showIcon":true,"iconSize":26,"padding":{"top":5,"right":7,"bottom":5,"left":5},"margin":{"top":0,"right":0,"bottom":0,"left":0},"border":{"color":"#dce6f5","style":"solid","width":1},"radius":0,"height":30},
            screenTitle: {"font":{"family":"Tajawal","size":24,"color":"#090f59","bold":true,"italic":false,"underline":false,"strike":false},"background":"#d4e5ff","showIcon":true,"iconSize":26,"padding":{"top":8,"right":12,"bottom":8,"left":12},"margin":{"top":0,"right":0,"bottom":0,"left":0},"border":{"color":"#ffffff","style":"solid","width":1},"radius":5,"height":40},
            checkbox: {"font":{"family":"Tajawal","size":16,"color":"#090f59","bold":false,"italic":false,"underline":false,"strike":false},"accent":"#008b93","size":18,"margin":{"top":0,"right":0,"bottom":0,"left":0},"padding":{"top":0,"right":0,"bottom":0,"left":0}},
            otherElements: {"font":{"family":"Tajawal","size":12,"color":"#090f59","bold":false,"italic":false,"underline":false,"strike":false},"background":"#ffffff","showIcon":true,"iconSize":26,"padding":{"top":0,"right":0,"bottom":0,"left":0},"margin":{"top":0,"right":0,"bottom":0,"left":0},"border":{"color":"#b7cbed","style":"none","width":1},"radius":0,"height":24},
            mainHeader: {"font":{"family":"Tajawal","size":14,"color":"#ffffff","bold":true,"italic":false,"underline":false,"strike":false},"background":"#051f49","showIcon":true,"iconSize":30,"padding":{"top":6,"right":9,"bottom":6,"left":8},"margin":{"top":0,"right":0,"bottom":0,"left":0},"border":{"color":"#283e62","style":"none","width":0},"radius":0,"height":86}
        };
    }
    const number = (v, fallback, min, max) => Number.isFinite(Number(v)) ? Math.min(max, Math.max(min, Number(v))) : fallback;
    const color = (v, fallback) => typeof v === 'string' && /^#[0-9a-f]{6}$/i.test(v) ? v : fallback;
    function normalize(source) {
        const result = defaults();
        for (const [name] of sections) {
            const value = source?.[name]; if (!value || typeof value !== 'object') continue;
            const dest = result[name];
            for (const f of ['font', 'labelFont']) if (dest[f] && value[f]) {
                const supplied = value[f], target = dest[f];
                if (typeof supplied.family === 'string' && supplied.family.length <= 80 && /^[\p{L}\p{N} ._-]+$/u.test(supplied.family) && supplied.family.trim()) target.family = supplied.family;
                target.size = number(supplied.size, target.size, 7, 72); target.color = color(supplied.color, target.color);
                for (const flag of ['bold', 'italic', 'underline', 'strike']) if (typeof supplied[flag] === 'boolean') target[flag] = supplied[flag];
            }
            if (name === 'checkbox') {
                dest.accent = color(value.accent, dest.accent); dest.size = number(value.size, dest.size, 12, 48);
                for (const kind of ['padding', 'margin']) for (const [side] of sides) dest[kind][side] = number(value[kind]?.[side], dest[kind][side], 0, 64);
                continue;
            }
            dest.background = color(value.background, dest.background);
            if ('labelBackground' in dest) dest.labelBackground = color(value.labelBackground, dest.labelBackground);
            if (typeof value.showIcon === 'boolean') dest.showIcon = value.showIcon;
            dest.iconSize = number(value.iconSize, dest.iconSize, 8, 96);
            dest.height = number(value.height, dest.height, 24, 400); dest.radius = number(value.radius, dest.radius, 0, 40);
            for (const kind of ['padding', 'margin']) for (const [side] of sides) dest[kind][side] = number(value[kind]?.[side], dest[kind][side], 0, 64);
            dest.border.color = color(value.border?.color, dest.border.color);
            dest.border.width = number(value.border?.width, dest.border.width, 0, 6);
            if (['solid', 'dashed', 'dotted', 'double', 'none'].includes(value.border?.style)) dest.border.style = value.border.style;
            if (name === 'notes' && ['top', 'center', 'bottom'].includes(value.labelAlignment)) dest.labelAlignment = value.labelAlignment;
        }
        return result;
    }
    function apply(source, target = document.documentElement) {
        const values = normalize(source);
        if (window.PetroXWebFields) window.PetroXWebFields.applySettings(values, target);
        const prefixes = { saveButton: '--web-save-', otherButton: '--web-other-', gridHeader: '--web-grid-header-', gridRow: '--web-grid-row-', screenTitle: '--web-title-', otherElements: '--web-misc-', mainHeader: '--web-header-' };
        for (const [section, prefix] of Object.entries(prefixes)) {
            const v = values[section], set = (key, value) => target.style.setProperty(prefix + key, value);
            set('font-family', v.font.family); set('font-size', v.font.size + 'px'); set('fore-color', v.font.color);
            set('font-weight', v.font.bold ? '700' : '400'); set('font-style', v.font.italic ? 'italic' : 'normal'); set('text-decoration', [v.font.underline ? 'underline' : '', v.font.strike ? 'line-through' : ''].filter(Boolean).join(' ') || 'none');
            set('back-color', v.background); set('icon-display', v.showIcon ? 'inline-block' : 'none');
            set('icon-size', v.iconSize + 'px');
            set('height', v.height + 'px'); set('border-radius', v.radius + 'px');
            set('border-color', v.border.color); set('border-width', v.border.width + 'px'); set('border-style', v.border.style);
            for (const kind of ['padding', 'margin']) for (const [side] of sides) set(kind + '-' + side, v[kind][side] + 'px');
        }
        const checkbox = values.checkbox, setCheckbox = (key, value) => target.style.setProperty('--web-checkbox-' + key, value);
        setCheckbox('font-family', checkbox.font.family); setCheckbox('font-size', checkbox.font.size + 'px'); setCheckbox('fore-color', checkbox.font.color);
        setCheckbox('font-weight', checkbox.font.bold ? '700' : '400'); setCheckbox('font-style', checkbox.font.italic ? 'italic' : 'normal');
        setCheckbox('text-decoration', [checkbox.font.underline ? 'underline' : '', checkbox.font.strike ? 'line-through' : ''].filter(Boolean).join(' ') || 'none');
        setCheckbox('accent', checkbox.accent); setCheckbox('size', checkbox.size + 'px');
        for (const kind of ['padding', 'margin']) for (const [side] of sides) setCheckbox(kind + '-' + side, checkbox[kind][side] + 'px');
        target.dataset.webAppearanceApplied = 'true';
        return values;
    }
    function node(tag, attrs = {}, children = []) {
        const n = document.createElement(tag);
        for (const [key, value] of Object.entries(attrs)) {
            if (key.startsWith('on')) n.addEventListener(key.slice(2), value);
            else if (key === 'class') n.className = value;
            else if (key === 'text') n.textContent = value;
            else if (key in n && !key.startsWith('aria')) n[key] = value;
            else n.setAttribute(key, value);
        }
        for (const child of children) if (child != null) n.append(child instanceof Node ? child : document.createTextNode(String(child)));
        return n;
    }
    function icon(name) {
        const paths = {
            field: 'M3 5h18v14H3z M12 5v14 M6 10h3 M15 10h3 M15 14h3',
            notes: 'M4 3h16v18H4z M8 8h8 M8 12h8 M8 16h5',
            save: 'M4 3h13l3 3v15H4z M8 3v6h8V3 M8 21v-8h8v8',
            button: 'M3 6h18v12H3z M8 12h8',
            table: 'M3 4h18v16H3z M3 9h18 M9 4v16 M15 4v16',
            rows: 'M3 4h18v16H3z M3 9h18 M3 14h18',
            title: 'M4 5h16 M12 5v15 M8 20h8',
            checkbox: 'M4 4h16v16H4z M7 12l3 3 7-7',
            margin: 'M3 3h18v18H3z M7 7h10v10H7z',
            padding: 'M4 4h16v16H4z M8 8h8v8H8z',
            reset: 'M4 7v5h5 M4 12a8 8 0 1 0 3-7',
            close: 'M5 5l14 14 M19 5L5 19'
        };
        const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
        for (const [key, value] of Object.entries({ viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', 'stroke-width': '1.7', 'stroke-linecap': 'round', 'stroke-linejoin': 'round', 'aria-hidden': 'true' })) svg.setAttribute(key, value);
        const path = document.createElementNS(svg.namespaceURI, 'path'); path.setAttribute('d', paths[name] || paths.field); svg.append(path); return svg;
    }
    function create(ctx, screen) {
        let appearance = defaults(), revision = 0, selected = 'input', saved = JSON.stringify(appearance), loading = false, saving = false, popup = null;
        const canSave = () => typeof ctx.canSave === 'function' ? !!ctx.canSave() : ctx.canSave === false ? false : !ctx.denied?.('frm_DisplaySettings', 'saveDisplay');
        const root = node('div', { class: 'web-display-settings' });
        const status = node('p', { class: 'wds-status', role: 'status', 'aria-live': 'polite', text: 'جارٍ تحميل إعدادات عرض الويب…' });
        const editor = node('div', { class: 'wds-editor' }), preview = node('div', { class: 'wds-preview', 'aria-label': 'معاينة إعدادات العرض' });
        const categoryButtons = new Map();
        const run = action => Promise.resolve().then(action).catch(error => { status.textContent = error.message || 'تعذر إكمال العملية.'; status.classList.add('error'); ctx.notify?.(status.textContent, true); });
        const tabs = node('nav', { class: 'wds-categories', 'aria-label': 'عناصر العرض' }, sections.map(([key, title, symbol]) => {
            const b = node('button', { type: 'button', class: 'wds-category', onclick: () => { closePopup(); selected = key; renderEditor(); }, 'aria-pressed': key === selected }, [icon(symbol), title]); categoryButtons.set(key, b); return b;
        }));
        const saveButton = node('button', { type: 'button', class: 'action-button primary web-save-button', onclick: () => run(save) }, [icon('save'), 'حفظ الإعدادات']);
        const reloadButton = node('button', { type: 'button', class: 'action-button web-other-button', onclick: () => run(load) }, [icon('reset'), 'تحديث']);
        const resetButton = node('button', { type: 'button', class: 'action-button web-other-button', onclick: () => { appearance = defaults(); renderEditor(); refreshPreview(); changed(); } }, [icon('reset'), 'القيم الافتراضية']);
        root.append(node('div', { class: 'wds-heading' }, [node('div', {}, [node('h2', { text: 'إعدادات عرض الويب' }), node('p', { text: 'اختر العنصر وعدّل خصائصه، ثم راجع المعاينة واحفظ إعداداتك.' })]), status]));
        root.append(node('div', { class: 'wds-layout' }, [node('section', { class: 'wds-options' }, [tabs, editor]), node('section', { class: 'wds-preview-panel' }, [node('h3', { text: 'المعاينة' }), preview])]));
        root.append(node('div', { class: 'wds-actions' }, [saveButton, reloadButton, resetButton]));
        const host = screen.content || screen.node || screen;
        host.replaceChildren(root); screen.node?.classList.add('web-display-settings-screen');
        function changed() { status.classList.remove('error'); status.textContent = JSON.stringify(appearance) === saved ? 'الإعدادات محفوظة.' : 'تغييرات جاهزة للحفظ.'; }
        function control(title, input) { const id = 'wds-' + crypto.randomUUID(); input.id = id; return node('div', { class: 'wds-control' }, [node('label', { htmlFor: id, text: title }), input]); }
        function numeric(title, value, min, max, change, step = '1') {
            return control(title, node('input', { type: 'number', min, max, step, value, oninput: e => { if (!e.target.checkValidity() || !e.target.value.trim()) return; change(Number(e.target.value)); refreshPreview(); changed(); } }));
        }
        function choose(title, choices, value, change) {
            const select = node('select', { onchange: e => { change(e.target.value); refreshPreview(); changed(); } }, choices.map(v => node('option', { value: Array.isArray(v) ? v[0] : v, text: Array.isArray(v) ? v[1] : v })));
            select.value = value; return control(title, select);
        }
        function paint(title, value, change) {
            const label = node('span', { class: 'wds-color-value', text: value });
            const input = node('input', { type: 'color', value, 'aria-label': title, oninput: e => { change(e.target.value); label.textContent = e.target.value; refreshPreview(); changed(); } });
            return control(title, node('div', { class: 'wds-color-control' }, [input, label]));
        }
        function toggle(title, value, change) {
            const input = node('input', { type: 'checkbox', checked: value, onchange: e => { change(e.target.checked); refreshPreview(); changed(); } });
            return node('label', { class: 'wds-check web-checkbox' }, [input, node('span', { text: title })]);
        }
        function fontEditor(title, v) {
            const families = Array.from(new Set(['Tajawal', 'Segoe UI', 'Tahoma', 'Arial', 'Times New Roman', 'Courier New', v.family]));
            return node('fieldset', { class: 'wds-group' }, [node('legend', { text: title }), node('div', { class: 'wds-control-grid' }, [
                choose('الخط', families, v.family, x => v.family = x), numeric('حجم الخط', v.size, 7, 72, x => v.size = x, '0.1'), paint('لون النص', v.color, x => v.color = x)
            ]), node('div', { class: 'wds-font-flags' }, [toggle('عريض', v.bold, x => v.bold = x), toggle('مائل', v.italic, x => v.italic = x), toggle('تحته خط', v.underline, x => v.underline = x), toggle('يتوسطه خط', v.strike, x => v.strike = x)])]);
        }
        function closePopup() { if (popup) { popup.remove(); popup = null; } }
        function openSpacing(kind, anchor) {
            closePopup(); const v = appearance[selected][kind];
            let unified = sides.every(([side]) => v[side] === v.top);
            const inputs = new Map();
            const box = node('div', { class: 'wds-spacing-popover', role: 'dialog', 'aria-label': kind === 'padding' ? 'المسافة الداخلية' : 'الهوامش الخارجية' });
            const grid = node('div', { class: 'wds-spacing-grid' }, sides.map(([side, title, arrow]) => {
                const input = node('input', { type: 'number', min: 0, max: 64, step: '0.1', value: v[side], oninput: e => {
                    if (!e.target.checkValidity() || !e.target.value.trim()) return;
                    const n = Number(e.target.value); v[side] = n;
                    if (unified) for (const [other] of sides) { v[other] = n; inputs.get(other).value = String(n); }
                    refreshPreview(); changed();
                } }); inputs.set(side, input); return control(arrow + ' ' + title, input);
            }));
            box.append(node('div', { class: 'wds-popover-heading' }, [node('strong', { text: kind === 'padding' ? 'المسافة الداخلية' : 'الهوامش الخارجية' }), node('button', { type: 'button', class: 'wds-close', 'aria-label': 'إغلاق', onclick: closePopup }, [icon('close')])]));
            box.append(toggle('توحيد الجهات الأربع', unified, value => { unified = value; if (value) for (const [side] of sides) { v[side] = v.top; inputs.get(side).value = String(v.top); } }), grid);
            anchor.closest('.wds-spacing-anchor').append(box); popup = box; inputs.get('top').focus();
            box.addEventListener('keydown', e => { if (e.key === 'Escape') { closePopup(); anchor.focus(); } });
        }
        function renderEditor() {
            for (const [key, b] of categoryButtons) { b.classList.toggle('active', key === selected); b.setAttribute('aria-pressed', String(key === selected)); }
            const v = appearance[selected], title = sections.find(x => x[0] === selected)[1];
            const parts = [node('h3', { text: title }), fontEditor(selected === 'input' || selected === 'notes' ? 'نص الحقل' : 'النص', v.font)];
            if (v.labelFont) parts.push(fontEditor('عنوان الحقل', v.labelFont));
            const colors = selected === 'checkbox' ? [] : [paint('لون الخلفية', v.background, x => v.background = x)];
            if ('labelBackground' in v) colors.push(paint('خلفية عنوان الحقل', v.labelBackground, x => v.labelBackground = x));
            if (selected === 'checkbox') parts.push(node('fieldset', { class: 'wds-group' }, [node('legend', { text: 'مربع الاختيار' }), node('div', { class: 'wds-control-grid' }, [paint('لون علامة الاختيار', v.accent, x => v.accent = x), numeric('حجم مربع الاختيار', v.size, 12, 48, x => v.size = x)]), node('p', { class: 'wds-checkbox-description', text: 'مربع الاختيار وتسميته عنصر واحد بلا إطار، والتسمية إلى يسار المربع بمسافة 1 بكسل.' })]));
            else {
                const iconSize = numeric('حجم الأيقونة (بكسل)', v.iconSize, 8, 96, x => v.iconSize = x); iconSize.hidden = !v.showIcon;
                parts.push(node('fieldset', { class: 'wds-group' }, [node('legend', { text: 'المظهر' }), node('div', { class: 'wds-control-grid' }, [...colors, numeric('استدارة الزوايا', v.radius, 0, 40, x => v.radius = x), numeric('ارتفاع العنصر', v.height, 24, 400, x => v.height = x), iconSize]), toggle('إظهار الأيقونة', v.showIcon, x => { v.showIcon = x; iconSize.hidden = !x; })]));
            }
            if (selected === 'notes') parts.push(choose('محاذاة عنوان الملاحظات', [['top', 'أعلى'], ['center', 'وسط'], ['bottom', 'أسفل']], v.labelAlignment, x => v.labelAlignment = x));
            if (selected !== 'checkbox') parts.push(node('fieldset', { class: 'wds-group' }, [node('legend', { text: 'الحدود' }), node('div', { class: 'wds-control-grid' }, [paint('لون الحدود', v.border.color, x => v.border.color = x), choose('نمط الحدود', [['solid', 'متصل'], ['dashed', 'متقطع'], ['dotted', 'منقّط'], ['double', 'مزدوج'], ['none', 'بلا حدود']], v.border.style, x => v.border.style = x), numeric('سمك الحدود', v.border.width, 0, 6, x => v.border.width = x, '0.5')])]));
            parts.push(node('div', { class: 'wds-spacing-buttons' }, ['margin', 'padding'].map(kind => {
                const b = node('button', { type: 'button', class: 'wds-spacing-trigger', onclick: () => openSpacing(kind, b) }, [icon(kind), kind === 'margin' ? 'الهوامش الخارجية' : 'المسافة الداخلية']);
                return node('div', { class: 'wds-spacing-anchor' }, [b]);
            })));
            editor.replaceChildren(...parts); refreshPreview();
        }
        function refreshPreview() {
            apply(appearance, preview);
            if (selected === 'mainHeader') {
                const menus = node('div', { class: 'wds-header-menus' }, ['النظام', 'الحسابات', 'المحطات'].map(text => node('button', { type: 'button', class: 'menu-trigger' }, [icon('field'), text])));
                preview.replaceChildren(node('div', { class: 'wds-header-preview' }, [node('img', { class: 'wds-header-logo', src: '/assets/header-logo.png', alt: 'PetroX' }), menus, node('div', { class: 'wds-header-search', text: 'البحث عن شاشة…' }), node('div', { class: 'wds-header-clock', text: '12:30:00 PM • 2026/11/25' })]), node('p', { text: 'تنسيق مستقل للشريط والقوائم والبحث والساعة. الخلفيات والإطارات الأخرى تحتفظ بتصميمها الأصلي.' }));
                return;
            }
            const field = (label, value, notes = false) => {
                if (window.PetroXWebFields) {
                    const instance = window.PetroXWebFields.create(notes ? 'notes' : 'text', { label, value, icon: icon(notes ? 'notes' : 'field') });
                    return instance.root || instance;
                }
                return node('div', { class: 'web-field' + (notes ? ' web-field-notes' : '') }, [node('label', { class: 'web-field-label' }, [icon(notes ? 'notes' : 'field'), label]), node('div', { class: 'web-field-editor' }, [node(notes ? 'textarea' : 'input', { value })])]);
            };
            const cell = (tag, text) => node(tag, {}, [node('span', { class: 'web-grid-text', text })]);
            const table = node('table', { class: 'wds-sample-grid web-appearance-grid' }, [node('thead', {}, [node('tr', {}, ['الحساب', 'العملة', 'المبلغ'].map(text => cell('th', text)))]), node('tbody', {}, [node('tr', {}, ['الصندوق الرئيسي', 'يمني', '1,250.00'].map(text => cell('td', text))), node('tr', {}, ['حساب العميل', 'يمني', '750.00'].map(text => cell('td', text)))])]);
            const checkbox = node('label', { class: 'web-checkbox' }, [node('input', { type: 'checkbox', checked: true }), node('span', { text: 'تفعيل الخيار' })]);
            preview.replaceChildren(node('h3', { class: 'web-appearance-title', text: 'سند قبض عملاء' }), field('الحساب', 'حساب العميل'), field('المبلغ', '1,250.00'), field('الملاحظات', 'دفعة من رصيد الحساب', true), checkbox, table, node('p', { class: 'web-misc-sample', text: 'عناصر أخرى: نصوص مساعدة محددة' }), node('div', { class: 'wds-sample-actions' }, [node('button', { type: 'button', class: 'web-save-button' }, [icon('save'), 'حفظ']), node('button', { type: 'button', class: 'web-other-button' }, [icon('close'), 'إلغاء'])]));
        }
        function setBusy(value) {
            loading = value; saveButton.disabled = value || saving || !canSave(); reloadButton.disabled = value || saving; resetButton.disabled = value || saving;
            editor.querySelectorAll('input,select,button').forEach(n => n.disabled = value || saving);
            for (const b of categoryButtons.values()) b.disabled = value || saving;
        }
        async function load() {
            if (saving) return; closePopup(); setBusy(true); status.classList.remove('error'); status.textContent = 'جارٍ تحميل الإعدادات…';
            try {
                const result = await ctx.api('display-settings');
                appearance = normalize(result.webAppearance); revision = Number(result.webRevision ?? 0); saved = JSON.stringify(appearance);
                renderEditor(); status.textContent = 'الإعدادات محفوظة.';
                return result;
            } finally { setBusy(false); }
        }
        function accepted(result, { preserveDraft = false, allowSameRevision = false } = {}) {
            const committedRevision = Number(result?.webRevision);
            if (!result || !result.webAppearance || !Number.isSafeInteger(committedRevision) || committedRevision < revision || !allowSameRevision && committedRevision === revision) throw new Error('لم يصل تأكيد صالح لحفظ إعدادات الويب.');
            const committed = normalize(result.webAppearance);
            revision = committedRevision; saved = JSON.stringify(committed);
            if (!preserveDraft) appearance = committed;
            apply(committed); ctx.onAppearanceSaved?.(committed, result);
            if (preserveDraft) { refreshPreview(); changed(); }
            else { renderEditor(); status.textContent = 'حُفظت إعدادات عرض الويب.'; }
            return result;
        }
        function onRecovered(result, options = {}) {
            const committedRevision = Number(result?.webRevision);
            if (result?.webAppearance && Number.isSafeInteger(committedRevision) && committedRevision >= 0 && committedRevision < revision) return result;
            return accepted(result, { ...options, allowSameRevision: true });
        }
        async function save() {
            if (loading || saving) return;
            if (!canSave()) throw new Error('ليس لديك صلاحية حفظ إعدادات العرض.');
            closePopup(); saving = true; setBusy(false); status.classList.remove('error'); status.textContent = 'جارٍ حفظ الإعدادات…';
            const body = { webAppearance: normalize(appearance), expectedWebRevision: revision };
            try {
                if (ctx.saveWebAppearance) return accepted(await ctx.saveWebAppearance(body));
                if (!ctx.mutate) throw new Error('تعذر بدء حفظ الإعدادات.');
                const result = await ctx.mutate({ path: 'display-settings', method: 'PUT', body, kind: 'web-display-settings', summary: 'حفظ إعدادات عرض الويب', onSuccess: accepted });
                if (!result) changed(); return result;
            } finally { saving = false; setBusy(false); }
        }
        renderEditor();
        return { init: load, load, save, render: renderEditor, onRecovered, getAppearance: () => copy(appearance), getRevision: () => revision, hasUnsavedChanges: () => JSON.stringify(appearance) !== saved };
    }
    window.PetroXWebDisplaySettings = { create, defaults, normalize, apply };
})();
