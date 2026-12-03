/* Shared web input controls. Values remain exact strings until the API consumes them. */
(() => {
    'use strict';
    const PIN_NAMESPACE = 'petrox-web-fields:v1:';
    const digits = value => String(value ?? '').replace(/[٠-٩۰-۹]/g, c => String(c.charCodeAt(0) >= 1776 ? c.charCodeAt(0) - 1776 : c.charCodeAt(0) - 1632));
    const element = (tag, className) => { const node = document.createElement(tag); if (className) node.className = className; return node; };
    function bindRefresh(root, label, { refresh, onRefresh, isDisabled = () => !!root.disabled, setBusy, onError } = {}) {
        const callback = refresh || onRefresh;
        if (typeof callback !== 'function' || !label) return root;
        let pending = null;
        const title = label.title, caption = label.textContent.trim();
        const associated = label.control || [...root.querySelectorAll('input,select,textarea')].find(input => input.id && input.id === label.htmlFor);
        if (associated && !associated.hasAttribute('aria-label')) associated.setAttribute('aria-label', caption);
        const spinner = element('span', 'web-field-refresh-spinner'); spinner.hidden = true; spinner.setAttribute('aria-hidden', 'true'); label.append(spinner);
        const status = element('span', 'web-field-refresh-status'); status.hidden = true; status.setAttribute('role', 'status'); status.setAttribute('aria-live', 'polite'); root.append(status);
        label.classList.add('web-field-refresh-label'); label.setAttribute('role', 'button'); label.tabIndex = 0;
        label.setAttribute('aria-label', 'تحديث ' + caption); label.title = 'تحديث ' + caption;
        Object.defineProperty(root, 'refreshing', { configurable: true, get: () => !!pending });
        Object.defineProperty(root, 'refreshEnabled', { configurable: true, get: () => !pending && !isDisabled() });
        root.syncRefreshState = () => { label.setAttribute('aria-disabled', String(!root.refreshEnabled)); return root; };
        root.refresh = () => {
            if (pending) return pending;
            if (isDisabled()) { root.syncRefreshState(); return Promise.resolve(undefined); }
            // Schedule the callback after publishing this promise so a synchronous
            // second activation also shares the same refresh.
            pending = Promise.resolve().then(async () => {
                try {
                    const result = await callback(root);
                    root.dispatchEvent(new CustomEvent('lookuprefresh', { bubbles: true, detail: { result } }));
                    return result;
                } catch (error) {
                    status.textContent = error?.message || 'تعذر تحديث القائمة. أعد المحاولة.'; status.hidden = false;
                    root.dispatchEvent(new CustomEvent('lookuprefresherror', { bubbles: true, detail: { error } })); onError?.(error, root);
                    throw error;
                } finally {
                    pending = null; root.classList.remove('is-refreshing'); root.removeAttribute('aria-busy'); spinner.hidden = true;
                    setBusy?.(false);
                    root.syncRefreshState(); label.title = title || 'تحديث ' + caption;
                    root.dispatchEvent(new CustomEvent('refreshstatechange', { bubbles: true, detail: { refreshing: false } }));
                }
            });
            status.hidden = true; status.textContent = ''; root.classList.add('is-refreshing'); root.setAttribute('aria-busy', 'true'); spinner.hidden = false;
            label.setAttribute('aria-disabled', 'true'); label.title = 'جارٍ تحديث ' + caption + '…'; setBusy?.(true);
            root.dispatchEvent(new CustomEvent('refreshstatechange', { bubbles: true, detail: { refreshing: true } }));
            return pending;
        };
        label.addEventListener('click', event => { event.preventDefault(); root.refresh().catch(() => {}); });
        label.addEventListener('keydown', event => {
            if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); event.stopPropagation(); root.refresh().catch(() => {}); }
        });
        root.syncRefreshState();
        return root;
    }
    function controlIcon(name) {
        const image = element('img'); image.alt = ''; image.width = image.height = 24;
        const drawing = name === 'pin' ? '<path d="M16 3l5 5-4 2-4 6-5-5 6-4 2-4zM8 11l-3 3 5 5 3-3M5 19l-3 3"/>' : '<rect x="3" y="5" width="18" height="17" rx="2"/><path d="M7 2v6m10-6v6M3 11h18"/>';
        image.src = 'data:image/svg+xml,' + encodeURIComponent('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#005bff" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round">' + drawing + '</svg>'); return image;
    }

    function parseNumber(value, { maximumFractionDigits = 8, integer = false, signed = true } = {}) {
        const text = digits(value).replace(/[\s,٬]/g, '').replace(/٫/g, '.');
        if (!/^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/.test(text) || !signed && text.startsWith('-')) return null;
        const negative = text.startsWith('-'), unsigned = text.replace(/^[+-]/, ''), parts = unsigned.split('.');
        const whole = (parts[0] || '0').replace(/^0+(?=\d)/, ''), fraction = parts[1] || '';
        if (fraction.length > (integer ? 0 : maximumFractionDigits)) return null;
        const nonzero = /[1-9]/.test(whole + fraction);
        return (negative && nonzero ? '-' : '') + whole + (fraction ? '.' + fraction : '');
    }
    function compareNumbers(left, right) {
        const a = parseNumber(left, { maximumFractionDigits: 100 }), b = parseNumber(right, { maximumFractionDigits: 100 });
        if (a == null || b == null) return null;
        const parts = value => { const [whole, fraction = ''] = value.replace(/^-/, '').split('.'); return { whole, fraction, negative: value.startsWith('-') }; };
        const x = parts(a), y = parts(b), places = Math.max(x.fraction.length, y.fraction.length);
        const scaled = p => BigInt(p.whole + p.fraction.padEnd(places, '0')) * (p.negative ? -1n : 1n);
        const first = scaled(x), second = scaled(y); return first === second ? 0 : first < second ? -1 : 1;
    }
    function parseDate(value) {
        const text = digits(value).trim();
        let year, month, day;
        let match = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(text);
        if (match) [, year, month, day] = match;
        else { match = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/.exec(text); if (!match) return null; [, day, month, year] = match; }
        year = Number(year); month = Number(month); day = Number(day);
        const leap = year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0);
        const lengths = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];
        if (year < 1753 || year > 9998 || month < 1 || month > 12 || day < 1 || day > lengths[month - 1]) return null;
        return String(year).padStart(4, '0') + '-' + String(month).padStart(2, '0') + '-' + String(day).padStart(2, '0');
    }
    const dateText = iso => iso ? iso.split('-').reverse().join('/') : '';
    const ones = ['', 'واحد', 'اثنان', 'ثلاثة', 'أربعة', 'خمسة', 'ستة', 'سبعة', 'ثمانية', 'تسعة'];
    const teens = ['عشرة', 'أحد عشر', 'اثنا عشر', 'ثلاثة عشر', 'أربعة عشر', 'خمسة عشر', 'ستة عشر', 'سبعة عشر', 'ثمانية عشر', 'تسعة عشر'];
    const tens = ['', '', 'عشرون', 'ثلاثون', 'أربعون', 'خمسون', 'ستون', 'سبعون', 'ثمانون', 'تسعون'];
    const hundreds = ['', 'مئة', 'مئتان', 'ثلاثمئة', 'أربعمئة', 'خمسمئة', 'ستمئة', 'سبعمئة', 'ثمانمئة', 'تسعمئة'];
    const scales = [null, ['ألف', 'ألفان', 'آلاف'], ['مليون', 'مليونان', 'ملايين'], ['مليار', 'ملياران', 'مليارات'], ['تريليون', 'تريليونان', 'تريليونات'], ['كوادريليون', 'كوادريليونان', 'كوادريليونات'], ['كوينتليون', 'كوينتليونان', 'كوينتليونات'], ['سكستليون', 'سكستليونان', 'سكستليونات'], ['سبتليون', 'سبتليونان', 'سبتليونات'], ['أوكتليون', 'أوكتليونان', 'أوكتليونات'], ['نونليون', 'نونليونان', 'نونليونات'], ['ديسليون', 'ديسليونان', 'ديسليونات'], ['أنديسليون', 'أنديسليونان', 'أنديسليونات']];
    function smallWords(value) {
        const n = Number(value), hundred = Math.floor(n / 100), rest = n % 100;
        const lower = rest < 10 ? ones[rest] : rest < 20 ? teens[rest - 10] : (rest % 10 ? ones[rest % 10] + ' و' : '') + tens[Math.floor(rest / 10)];
        return [hundreds[hundred], lower].filter(Boolean).join(' و');
    }
    function integerToArabicWords(value) {
        const raw = String(value).replace(/^0+(?=\d)/, '');
        if (!/^\d+$/.test(raw)) return '';
        if (!/[1-9]/.test(raw)) return 'صفر';
        const groups = []; for (let end = raw.length; end > 0; end -= 3) groups.unshift(raw.slice(Math.max(0, end - 3), end));
        if (groups.length > scales.length) return raw.split('').map(d => d === '0' ? 'صفر' : ones[Number(d)]).join(' ');
        const parts = [];
        groups.forEach((group, position) => {
            const count = Number(group), scale = groups.length - position - 1;
            if (!count) return;
            if (!scale) parts.push(smallWords(count));
            else if (count === 1) parts.push(scales[scale][0]);
            else if (count === 2) parts.push(scales[scale][1]);
            else parts.push(smallWords(count) + ' ' + scales[scale][count >= 3 && count <= 10 ? 2 : 0]);
        });
        return parts.join(' و');
    }
    function currencyInfo(currency) {
        if (currency && typeof currency === 'object') return { name: 'ريال', dual: 'ريالان', plural: 'ريالات', accusative: 'ريالًا', fractionName: 'فلس', fractionDual: 'فلسان', fractionPlural: 'فلوس', fractionAccusative: 'فلسًا', fractionDigits: 2, ...currency };
        const name = String(currency || 'ريال');
        if (name === 'ريال') return currencyInfo({});
        if (name === 'دولار') return currencyInfo({ name, dual: 'دولاران', plural: 'دولارات', accusative: 'دولارًا', fractionName: 'سنت', fractionDual: 'سنتان', fractionPlural: 'سنتات', fractionAccusative: 'سنتًا' });
        return { name, dual: name + 'ان', plural: name, accusative: name, fractionDigits: null };
    }
    function countedUnit(value, unit) {
        const n = BigInt(value), words = integerToArabicWords(value), last = Number(n % 100n);
        if (n === 1n) return unit.name + ' واحد';
        if (n === 2n) return unit.dual || words + ' ' + unit.name;
        return words + ' ' + (last >= 3 && last <= 10 ? unit.plural || unit.name : last === 0 ? unit.name : unit.accusative || unit.name);
    }
    function amountToArabicWords(value, currency = 'ريال') {
        const parsed = parseNumber(value, { maximumFractionDigits: 8 }); if (parsed == null) return '';
        const negative = parsed.startsWith('-'), [whole, rawFraction = ''] = parsed.replace(/^-/, '').split('.');
        const fraction = rawFraction.replace(/0+$/, ''), info = currencyInfo(currency), parts = [countedUnit(whole, info)];
        if (fraction) {
            if (info.fractionName && Number.isInteger(info.fractionDigits) && fraction.length <= info.fractionDigits) {
                const count = fraction.padEnd(info.fractionDigits, '0');
                parts.push(countedUnit(count, { name: info.fractionName, dual: info.fractionDual, plural: info.fractionPlural, accusative: info.fractionAccusative }));
            } else parts.push(integerToArabicWords(fraction) + ' من ' + integerToArabicWords('1' + '0'.repeat(fraction.length)) + ' ' + info.name);
        }
        return 'فقط ' + (negative ? 'سالب ' : '') + parts.join(' و') + ' لا غير';
    }

    class BaseField {
        constructor(options = {}, type = 'text') {
            this.options = options; this.id = options.id || 'web-field-' + crypto.randomUUID(); this.type = type;
            this.root = element('div', 'web-field web-field-' + type + (options.className ? ' ' + options.className : ''));
            this.root.id = this.id + '-field'; this.root.dataset.fieldId = this.id;
            this.label = element('label', 'web-field-label'); this.editor = element('div', 'web-field-editor');
            if (options.icon) {
                const supplied = typeof options.icon === 'function' ? options.icon() : options.icon;
                let icon = supplied?.nodeType ? supplied : element('img');
                if (!supplied?.nodeType) { icon.src = String(supplied); icon.alt = ''; }
                if (icon.tagName === 'IMG' && /^(?:data:image\/svg\+xml|.*\.svg(?:[?#]|$))/i.test(icon.src)) {
                    const mask = element('span', (icon.className ? icon.className + ' ' : '') + 'web-field-icon-mask');
                    mask.setAttribute('aria-hidden', 'true'); mask.title = icon.title;
                    mask.style.setProperty('--web-field-icon-image', 'url(' + JSON.stringify(icon.src) + ')'); icon = mask;
                }
                icon.classList.remove('receipt-field-icon'); icon.classList.add('web-field-icon'); this.label.append(icon);
            }
            const text = element('span', 'web-field-caption'); text.textContent = options.label || ''; this.label.append(text); this.root.append(this.label, this.editor);
            this.pinKey = options.pinKey ? PIN_NAMESPACE + options.pinKey : null; this._pinned = false; this._pinValue = ''; this._disabled = !!options.disabled;
            this.root.field = this;
            for (const name of ['value', 'pinned', 'disabled']) Object.defineProperty(this.root, name, { configurable: true, get: () => this[name], set: value => { this[name] = value; } });
            for (const name of ['setValue', 'focus', 'setPinned', 'reset', 'validate', 'checkValidity', 'setOptions', 'setAccounts', 'setCurrency']) this.root[name] = (...args) => this[name]?.(...args);
        }
        mount(input, watchInput = true) {
            this.input = input; this.input.id = this.id; this.root.input = input; this.label.htmlFor = this.id;
            input.required = !!this.options.required; input.readOnly = !!this.options.readOnly; input.disabled = this._disabled;
            if (this.options.placeholder != null) input.placeholder = this.options.placeholder;
            if (this.options.maxLength != null || this.options.maximumLength != null) input.maxLength = this.options.maxLength ?? this.options.maximumLength;
            if (watchInput) { input.addEventListener('input', () => this.edited()); input.addEventListener('change', () => this.edited()); }
        }
        initialize(value, pinnable = false) {
            if (pinnable) {
                this.pin = element('button', 'web-field-pin'); this.pin.type = 'button'; this.pin.append(controlIcon('pin')); this.pin.setAttribute('aria-label', 'تثبيت ' + (this.options.label || 'القيمة'));
                this.pin.addEventListener('click', () => { if (!this.disabled && !this.options.readOnly) this.setPinned(!this.pinned); });
                this.editor.append(this.pin); this.root.pin = this.pin;
            }
            this.setValue(value ?? '');
            if (this.pinKey && this.pin) {
                try { const saved = JSON.parse(localStorage.getItem(this.pinKey) || 'null'); if (saved?.pinned) { this.setValue(saved.value); if (this.value !== '' && this.validate()) { this._pinned = true; this._pinValue = this.value; } else localStorage.removeItem(this.pinKey); } } catch { /* The current field remains usable without persistent storage. */ }
            }
            this.updatePin(); this.disabled = this._disabled;
        }
        get value() { return this.input.value; }
        set value(value) { this.setValue(value); }
        setValue(value, { emit = false, preservePin = false } = {}) { this.input.value = value == null ? '' : String(value); if (!preservePin) this.syncPin(); if (emit) this.input.dispatchEvent(new Event('input', { bubbles: true })); return this.root; }
        get pinned() { return this._pinned; }
        set pinned(value) { this.setPinned(value); }
        setPinned(value) {
            if (!this.pin || this.disabled || this.options.readOnly) return false;
            if (value && (this.value === '' || !this.validate())) { this.focus(); return false; }
            this._pinned = !!value; this._pinValue = this._pinned ? this.value : ''; this.storePin(); this.updatePin();
            this.root.dispatchEvent(new CustomEvent('pinchange', { bubbles: true, detail: { pinned: this.pinned, value: this._pinValue } }));
            this.options.onPinChange?.(this.pinned, this._pinValue, this.root); return true;
        }
        storePin() { if (!this.pinKey) return; try { if (this.pinned) localStorage.setItem(this.pinKey, JSON.stringify({ pinned: true, value: this._pinValue })); else localStorage.removeItem(this.pinKey); } catch { /* Pin state still works in memory. */ } }
        syncPin() { if (this.pinned && this.value !== '' && this.validate()) { this._pinValue = this.value; this.storePin(); } }
        updatePin() { if (!this.pin) return; this.pin.classList.toggle('is-pinned', this.pinned); this.pin.setAttribute('aria-pressed', String(this.pinned)); this.pin.title = (this.pinned ? 'إلغاء تثبيت ' : 'تثبيت ') + (this.options.label || 'القيمة'); }
        edited() { this.input.setCustomValidity(''); this.validate(); this.syncPin(); this.options.onInput?.(this.value, this.root); }
        focus() { this.input.focus(); }
        reset(value = this.options.defaultValue ?? '') { this.setValue(this.pinned ? this._pinValue : value); return this.root; }
        validate() { return this.input.checkValidity(); }
        checkValidity() { return this.validate(); }
        get disabled() { return this._disabled; }
        set disabled(value) { this._disabled = !!value; this.root.classList.toggle('is-disabled', this._disabled); this.input.disabled = this._disabled; if (this.pin) this.pin.disabled = this._disabled || !!this.options.readOnly; }
    }
    class SingleLineField extends BaseField {
        constructor(options = {}) { super(options, 'text'); const input = element('input'); input.type = options.password || options.type === 'password' ? 'password' : 'text'; this.editor.append(input); this.mount(input); this.initialize(options.value, !!options.pinnable); }
    }
    // Adopt the existing control so its values, validation and business handlers survive.
    // Every screen uses the same label/editor shell as the receipt fields.
    class ExistingField extends BaseField {
        constructor(input, options = {}) {
            const type = input.tagName === 'TEXTAREA' ? 'notes' : input.tagName === 'SELECT' || input.input?.getAttribute('role') === 'combobox' ? 'select' : /numeric|decimal/.test(input.inputMode || '') ? 'number' : 'text';
            super({ ...options, id: input.input?.id || input.id || options.id }, type);
            this.control = input; this.input = input.input || input; this.root.input = this.input;
            this.label.htmlFor = this.input.id; this.editor.classList.add('field-control-segment'); this.editor.append(input);
            if (input.tagName === 'SELECT' && options.searchable !== false && window.PetroXAccountControls?.picker) {
                const blank = '__petrox_blank__';
                const items = () => [...input.options].filter(option => !option.disabled).map(option => ({ id: option.value || blank, accountName: option.textContent, accountNumber: '', displayLabel: option.textContent }));
                this.picker = window.PetroXAccountControls.picker(items(), input.value || blank, this.id + '-picker', { displayLabel: option => option.displayLabel });
                this.picker.input.required = input.required; this.picker.input.setAttribute('aria-label', options.label || input.getAttribute('aria-label') || 'اختيار');
                this.picker.querySelector('.account-toggle').setAttribute('aria-label', 'عرض قائمة ' + (options.label || 'القيم'));
                input.classList.add('web-field-select-native'); input.tabIndex = -1; input.setAttribute('aria-hidden', 'true'); this.editor.append(this.picker);
                this.label.htmlFor = this.picker.input.id; this.root.picker = this.picker; this.root.input = this.picker.input;
                const sync = () => { this.picker.setAccounts(items()); this.picker.value = input.value || blank; this.picker.disabled = input.disabled; this.picker.input.setCustomValidity(input.validationMessage || ''); };
                this.syncControl = sync; sync();
                this.picker.addEventListener('change', event => { event.stopPropagation(); input.value = this.picker.value === blank ? '' : this.picker.value; this.sendingChange = true; try { input.dispatchEvent(new Event('change', { bubbles: true })); } finally { this.sendingChange = false; } });
                input.addEventListener('change', () => { if (!this.sendingChange) sync(); }); input.addEventListener('input', sync);
                this.observer = new MutationObserver(() => { if (input.isConnected) sync(); }); this.observer.observe(input, { childList: true, subtree: true, attributes: true, attributeFilter: ['disabled', 'selected', 'label', 'value'] });
            }
        }
        get value() { return this.control.value; }
        set value(value) { this.setValue(value); }
        setValue(value, { emit = false } = {}) { this.control.value = value == null ? '' : String(value); this.syncControl?.(); if (emit) this.control.dispatchEvent(new Event('change', { bubbles: true })); return this.root; }
        focus() { (this.picker || this.control).focus(); }
        get disabled() { return !!this.control.disabled; }
        set disabled(value) { this.control.disabled = !!value; this.syncControl?.(); }
        validate() { return this.control.checkValidity?.() !== false; }
    }
    function wrap(label, input, options = {}) {
        if (!input.id) input.id = 'field-' + crypto.randomUUID();
        if (input.type === 'checkbox') {
            const root = element('label', 'web-checkbox'); root.htmlFor = input.id;
            const caption = element('span'); caption.textContent = label; root.append(input, caption); return root;
        }
        if (input.type === 'date' && !input.classList.contains('web-field-date-native')) return create('date', { ...options, id: input.id + '-display', label, nativeInput: input, value: input.value, required: input.required, readOnly: input.readOnly, disabled: input.disabled, pinnable: false });
        return new ExistingField(input, { ...options, label }).root;
    }
    class NumericField extends BaseField {
        constructor(options = {}, type = 'number', deferred = false) {
            super(options, type); const input = element('input'); input.type = 'text'; input.inputMode = options.integer ? 'numeric' : 'decimal'; input.dir = 'ltr'; this.editor.append(input); this.mount(input);
            input.addEventListener('focus', () => { if (this.displayed === input.value) input.value = this.exact; this.displayed = null; });
            input.addEventListener('input', () => { this.displayed = null; });
            input.addEventListener('blur', () => { const parsed = parseNumber(this.value, this.numberOptions()); if (parsed != null) this.setValue(parsed); this.validate(); });
            if (!deferred) this.initialize(options.value, !!options.pinnable);
        }
        numberOptions() { return { maximumFractionDigits: this.options.maximumFractionDigits ?? this.options.scale ?? 8, integer: !!this.options.integer, signed: this.options.signed !== false }; }
        get value() { return this.displayed != null && this.displayed === this.input.value ? this.exact : parseNumber(this.input.value, this.numberOptions()) ?? ''; }
        set value(value) { this.setValue(value); }
        setValue(value, { emit = false, preservePin = false } = {}) { const parsed = parseNumber(value, this.numberOptions()); this.exact = parsed; this.displayed = null;
            this.input.value = value == null || value === '' ? '' : parsed ?? String(value);
            if (parsed != null && parsed !== '' && !this.options.integer && document.activeElement !== this.input && window.PetroXWorkbench) {
                this.displayed = window.PetroXWorkbench.decimalText(parsed, this.type === 'amount'); this.input.value = this.displayed;
            }
            this.validate(); this.updateWords?.(); if (!preservePin) this.syncPin(); if (emit) this.input.dispatchEvent(new Event('input', { bubbles: true })); return this.root; }
        validate() {
            const raw = this.displayed != null && this.displayed === this.input.value ? this.exact : this.input.value.trim(), parsed = parseNumber(raw, this.numberOptions()); let message = '';
            if (raw && parsed == null) message = 'أدخل رقمًا صالحًا ضمن المنازل العشرية المسموحة.';
            else if (parsed != null && this.options.positive && compareNumbers(parsed, '0') <= 0) message = 'أدخل مبلغًا موجبًا.';
            else if (parsed != null && this.options.minimum != null && compareNumbers(parsed, this.options.minimum) < 0) message = 'القيمة أقل من الحد المسموح.';
            else if (parsed != null && this.options.maximum != null && compareNumbers(parsed, this.options.maximum) > 0) message = 'القيمة أكبر من الحد المسموح.';
            this.input.setCustomValidity(message); return this.input.checkValidity();
        }
    }
    class AmountField extends NumericField {
        constructor(options = {}) {
            super({ positive: true, ...options }, 'amount', true); this.wordsNode = element('div', 'web-field-amount-words'); this.wordsNode.id = this.id + '-words'; this.wordsNode.setAttribute('aria-live', 'polite');
            this.root.append(this.wordsNode); this.root.amountWords = this.wordsNode; this.input.setAttribute('aria-describedby', this.wordsNode.id);
            this.initialize(options.value, !!options.pinnable); this.updateWords();
        }
        currency() { return typeof this.options.currency === 'function' ? this.options.currency() : this.options.currency || 'ريال'; }
        updateWords() { if (this.wordsNode) { this.wordsNode.textContent = this.input.value.trim() ? amountToArabicWords(this.value, this.currency()) : ''; this.wordsNode.hidden = !this.wordsNode.textContent; } }
        edited() { this.updateWords(); super.edited(); }
        setCurrency(currency) { this.options.currency = currency; this.updateWords(); return this.root; }
        get words() { return this.wordsNode.textContent; }
    }
    const optionAdapter = option => {
        if (option == null) return null;
        if (typeof option !== 'object') return { id: String(option), accountName: String(option), accountNumber: String(option), displayLabel: String(option) };
        const id = option.id ?? option.value ?? option.key, label = option.label ?? option.name ?? option.text ?? option.accountName ?? String(id ?? '');
        if (id == null) return null;
        return { ...option, id, accountName: String(label), accountNumber: String(option.accountNumber ?? option.number ?? id), displayLabel: String(label) };
    };
    class SelectField extends BaseField {
        constructor(options = {}) {
            super(options, 'select'); if (!window.PetroXAccountControls?.picker) throw new Error('Load account-controls.js before creating a SelectField.');
            this.items = (options.options || []).map(optionAdapter).filter(Boolean);
            this.picker = window.PetroXAccountControls.picker(this.items, options.value, this.id + '-picker', { displayLabel: item => item.displayLabel });
            this.editor.append(this.picker); this.mount(this.picker.input, false); this.root.picker = this.picker;
            this.picker.addEventListener('change', () => this.edited()); this.initialize(options.value, options.pinnable !== false);
            bindRefresh(this.root, this.label, {
                refresh: options.refresh || options.onRefresh ? async () => { const items = await (options.refresh || options.onRefresh)(this.root); if (Array.isArray(items)) this.setOptions(items); return items; } : null,
                isDisabled: () => this._disabled || !!options.readOnly,
                setBusy: busy => { this._refreshing = busy; this.disabled = this._disabled; }, onError: options.onRefreshError
            });
        }
        get value() { return this.picker.value; }
        set value(value) { this.setValue(value); }
        setValue(value, { emit = false, preservePin = false } = {}) { this.picker.value = value ?? ''; this.validate(); if (!preservePin) this.syncPin(); if (emit) this.root.dispatchEvent(new Event('change', { bubbles: true })); return this.root; }
        setOptions(options) { this.items = (options || []).map(optionAdapter).filter(Boolean); this.picker.setAccounts(this.items); if (this.pinned && !this.items.some(item => String(item.id) === this._pinValue)) { this._pinned = false; this._pinValue = ''; this.storePin(); this.updatePin(); } this.validate(); return this.root; }
        setAccounts(options) { return this.setOptions(options); }
        refresh() { return this.root.refresh?.() || Promise.resolve(undefined); }
        validate() { this.input.setCustomValidity(this.value || !this.options.required && !this.input.value.trim() ? '' : 'اختر قيمة من نتائج البحث.'); return this.input.checkValidity(); }
        get disabled() { return this._disabled || !!this._refreshing; }
        set disabled(value) { this._disabled = !!value; const disabled = this.disabled || !!this.options.readOnly; this.root.classList.toggle('is-disabled', this._disabled); this.picker.disabled = disabled; if (this.pin) this.pin.disabled = disabled; if (this.root.refresh) this.label.setAttribute('aria-disabled', String(disabled)); }
    }
    class DateField extends BaseField {
        constructor(options = {}) {
            super(options, 'date'); const input = element('input'); input.type = 'text'; input.inputMode = 'numeric'; input.dir = 'ltr'; input.maxLength = 10; input.autocomplete = 'off'; this.editor.append(input); this.mount(input);
            this.nativeDate = options.nativeInput || element('input'); this.nativeDate.classList.add('web-field-date-native'); if (!this.nativeDate.id) this.nativeDate.id = this.id + '-native'; this.nativeDate.type = 'date'; this.nativeDate.min = '1753-01-01'; this.nativeDate.max = '9998-12-31'; this.nativeDate.tabIndex = -1; this.nativeDate.setAttribute('aria-hidden', 'true');
            this.calendar = element('button', 'web-field-calendar'); this.calendar.type = 'button'; this.calendar.append(controlIcon('calendar')); this.calendar.setAttribute('aria-label', 'اختيار التاريخ'); this.editor.append(this.calendar, this.nativeDate);
            input.addEventListener('input', () => { this.nativeDate.value = this.value; this.nativeDate.dispatchEvent(new Event('input', { bubbles: true })); });
            input.addEventListener('focus', () => { this.focusValue = this.value; });
            input.addEventListener('blur', () => { const iso = this.value; if (iso) this.setValue(iso); this.validate(); if (this.focusValue !== this.value) this.nativeDate.dispatchEvent(new Event('change', { bubbles: true })); });
            input.addEventListener('click', () => this.selectPart());
            input.addEventListener('keydown', event => this.dateKey(event));
            this.nativeDate.addEventListener('input', () => { const value = this.nativeDate.value; if (value !== this.value) this.setValue(value); });
            this.nativeDate.addEventListener('change', () => { this.setValue(this.nativeDate.value, { emit: true }); });
            this.calendar.addEventListener('click', () => { if (this.disabled || this.options.readOnly) return; if (this.nativeDate.showPicker) this.nativeDate.showPicker(); else { this.nativeDate.focus(); this.nativeDate.click(); } });
            this.initialize(options.value, options.pinnable !== false); this.root.nativeDate = this.nativeDate;
        }
        get value() {
            const text = digits(this.input.value).trim();
            if (this.format === 'year') return /^\d{4}$/.test(text) ? parseDate(text + '-01-01') || '' : '';
            if (this.format === 'month') { const match = /^(\d{1,2})\/(\d{4})$/.exec(text); return match ? parseDate(match[2] + '-' + match[1] + '-01') || '' : ''; }
            return parseDate(text) || '';
        }
        set value(value) { this.setValue(value); }
        setValue(value, { emit = false, preservePin = false } = {}) { const iso = parseDate(value); this.input.value = value == null || value === '' ? '' : iso ? this.format === 'year' ? iso.slice(0, 4) : this.format === 'month' ? iso.slice(5, 7) + '/' + iso.slice(0, 4) : dateText(iso) : String(value); this.nativeDate.value = iso || ''; this.validate(); if (!preservePin) this.syncPin(); if (emit) this.input.dispatchEvent(new Event('input', { bubbles: true })); return this.root; }
        setFormat(format = 'day') { const iso = this.nativeDate.value || this.value; this.format = format; this.input.maxLength = format === 'year' ? 4 : format === 'month' ? 7 : 10; this.input.placeholder = format === 'year' ? 'yyyy' : format === 'month' ? 'MM/yyyy' : 'dd/MM/yyyy'; this.setValue(iso); return this.root; }
        parts() {
            if (this.format === 'year') return [[0, 4, 'year']];
            const names = this.format === 'month' ? ['month','year'] : ['day','month','year'], segments = this.input.value.split('/');
            if (segments.length === names.length) { let cursor = 0; return segments.map((part,i)=>{const start=cursor;cursor+=part.length+1;return[start,cursor-1,names[i]];}); }
            return this.format === 'month' ? [[0, 2, 'month'], [3, 7, 'year']] : [[0, 2, 'day'], [3, 5, 'month'], [6, 10, 'year']];
        }
        selectPart(index) { const parts = this.parts(); if (index == null) index = Math.max(0, parts.findIndex(([start, end]) => this.input.selectionStart >= start && this.input.selectionStart <= end)); this.partIndex = Math.min(parts.length - 1, Math.max(0, index)); const [start, end] = parts[this.partIndex]; this.input.setSelectionRange(start, end); }
        dateKey(event) {
            if (this.disabled || this.options.readOnly || event.ctrlKey || event.metaKey || event.altKey || !['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(event.key)) return;
            event.preventDefault();
            const parts = this.parts(), index = Math.max(0, parts.findIndex(([start, end]) => this.input.selectionStart >= start && this.input.selectionStart <= end));
            if (event.key === 'ArrowLeft' || event.key === 'ArrowRight') { this.selectPart(Math.max(0, Math.min(parts.length - 1, index + (event.key === 'ArrowRight' ? 1 : -1)))); return; }
            const iso = this.value || this.nativeDate.value; if (!iso) { this.selectPart(index); return; }
            let [year, month, day] = iso.split('-').map(Number); const step = event.key === 'ArrowUp' ? 1 : -1, kind = parts[index][2];
            if (kind === 'year') year = Math.min(9998, Math.max(1753, year + step));
            else if (kind === 'month') { month += step; if (month === 0) { month = 12; year--; } if (month === 13) { month = 1; year++; } }
            else { const date = new Date(Date.UTC(year, month - 1, day + step)); year = date.getUTCFullYear(); month = date.getUTCMonth() + 1; day = date.getUTCDate(); }
            if (year < 1753 || year > 9998) { this.selectPart(index); return; }
            day = Math.min(day, new Date(Date.UTC(year, month, 0)).getUTCDate());
            this.setValue(`${year}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`, { emit: true }); this.selectPart(index);
        }
        validate() { this.input.setCustomValidity(this.input.value.trim() && !this.value ? 'أدخل تاريخًا صالحًا بصيغة يوم/شهر/سنة.' : ''); return this.input.checkValidity(); }
        get disabled() { return this._disabled; }
        set disabled(value) { this._disabled = !!value; this.root.classList.toggle('is-disabled', this._disabled); this.input.disabled = this._disabled; this.nativeDate.disabled = this.calendar.disabled = this._disabled || !!this.options.readOnly; if (this.pin) this.pin.disabled = this._disabled || !!this.options.readOnly; }
    }
    class NotesField extends BaseField {
        constructor(options = {}) { super(options, 'notes'); const input = element('textarea'); input.rows = options.rows || 3; this.editor.append(input); this.mount(input); this.initialize(options.value, !!options.pinnable); }
    }
    const classes = { text: SingleLineField, singleLine: SingleLineField, number: NumericField, numeric: NumericField, amount: AmountField, select: SelectField, date: DateField, notes: NotesField, textarea: NotesField };
    function create(type, options) { const Field = classes[type] || ({ SingleLineField, NumericField, AmountField, SelectField, DateField, NotesField })[type]; if (!Field) throw new Error('Unknown web field type: ' + type); return new Field(options).root; }

    const cssLength = value => typeof value === 'number' ? value + 'px' : String(value);
    const argb = value => { if (typeof value !== 'number') return String(value); const n = value >>> 0; return `rgba(${n >>> 16 & 255},${n >>> 8 & 255},${n & 255},${(n >>> 24) / 255})`; };
    function applySettings(settings = {}, target = document.documentElement) {
        const data = settings.webAppearance || settings, style = target.style;
        const set = (prefix, key, value) => { if (value != null) style.setProperty(prefix + key, String(value)); };
        function font(prefix, values, label = false) {
            if (!values) return;
            const stem = label ? 'label-' : '';
            set(prefix, label ? 'label-font' : 'font-family', values.family ?? values.FontFamily);
            const size = values.size ?? values.FontSize; if (size != null) set(prefix, label ? 'label-size' : 'font-size', values.FontSize != null && values.size == null ? size + 'pt' : cssLength(size));
            set(prefix, label ? 'label-fore' : 'fore-color', values.color != null ? argb(values.color) : values.ForeArgb != null ? argb(values.ForeArgb) : null);
            const flags = values.FontStyle;
            if (values.bold != null || flags != null) set(prefix, stem + (label ? 'weight' : 'font-weight'), values.bold ?? !!(flags & 1) ? '700' : '400');
            if (values.italic != null || flags != null) set(prefix, stem + (label ? 'style' : 'font-style'), values.italic ?? !!(flags & 2) ? 'italic' : 'normal');
            if (values.underline != null || values.strike != null || flags != null) set(prefix, stem + (label ? 'decoration' : 'text-decoration'), [values.underline ?? !!(flags & 4) ? 'underline' : '', values.strike ?? !!(flags & 8) ? 'line-through' : ''].filter(Boolean).join(' ') || 'none');
        }
        function section(name, prefix, fallback = {}) {
            const value = data[name] || fallback; font(prefix, value.font); font(prefix, value.labelFont, true);
            set(prefix, 'back-color', value.background != null ? argb(value.background) : null); set(prefix, 'label-back', value.labelBackground != null ? argb(value.labelBackground) : null);
            set(prefix, 'icon-display', value.showIcon != null ? value.showIcon ? 'inline-block' : 'none' : null);
            set(prefix, 'icon-size', value.iconSize != null ? cssLength(value.iconSize) : null);
            set(prefix, 'label-align', value.labelAlignment); set(prefix, 'label-width', value.labelWidth != null ? cssLength(value.labelWidth) : null);
            if (name === 'notes' && value.labelAlignment != null) set(prefix, 'label-vertical', ({ top: 'flex-start', center: 'center', bottom: 'flex-end' })[value.labelAlignment] || 'center');
            for (const kind of ['margin', 'padding']) for (const side of ['top', 'right', 'bottom', 'left']) set(prefix, kind + '-' + side, value[kind]?.[side] != null ? cssLength(value[kind][side]) : null);
            set(prefix, 'border-color', value.border?.color); set(prefix, 'border-width', value.border?.width != null ? cssLength(value.border.width) : null); set(prefix, 'border-style', value.border?.style);
            set(prefix, 'border-radius', value.radius != null ? cssLength(value.radius) : null); set(prefix, 'height', value.height != null ? cssLength(value.height) : null);
        }
        const desktop = data.preferences || data;
        section('input', '--web-field-', desktop.TextBox ? { font: desktop.TextBox, labelFont: desktop.Label, background: argb(desktop.TextBox.BackArgb), labelBackground: argb(desktop.Label?.BackArgb ?? -1), border: { color: argb(desktop.FieldBorderArgb ?? -1) } } : {});
        section('notes', '--web-notes-', data.notes || {});
        scheduleLayout(); return target;
    }
    function openEditorDialog({ title, content, titleTabs, owner = document.body, trigger, className = '', readOnly = false, onAccept, onClose } = {}) {
        const dialog = element('dialog', 'distribution-dialog ' + className);
        dialog.setAttribute('aria-label', title); dialog.dir = 'rtl';
        const heading = element('h2'); heading.textContent = title;
        const close = element('button', 'distribution-close'); close.type = 'button'; close.textContent = '×'; close.setAttribute('aria-label', 'إغلاق');
        const header = element('div', 'distribution-header'); header.append(heading, close);
        if (titleTabs) { heading.hidden = true; mountTitleTabs(header, titleTabs); }
        const body = element('div', 'distribution-body'); body.append(content);
        const error = element('p', 'form-error distribution-error'); error.hidden = true; error.setAttribute('role', 'alert');
        const accept = element('button', 'action-button primary'); accept.type = 'button'; accept.textContent = 'اعتماد التوزيع'; accept.hidden = readOnly; accept.dataset.distributionAction = 'accept';
        const cancel = element('button', 'action-button'); cancel.type = 'button'; cancel.textContent = readOnly ? 'إغلاق' : 'إلغاء'; cancel.dataset.distributionAction = 'cancel';
        const footer = element('div', 'distribution-actions'); footer.append(accept, cancel);
        dialog.append(header, body, error, footer); owner.append(dialog);
        let accepted = false, busy = false, finished = false;
        const dismiss = () => { if (!busy) dialog.close(); };
        close.addEventListener('click', dismiss); cancel.addEventListener('click', dismiss);
        dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); });
        dialog.addEventListener('keydown', event => { if (event.key === 'Enter' && event.target.matches('input:not([type=button]):not([type=submit])')) event.preventDefault(); });
        accept.addEventListener('click', async () => {
            if (busy) return; busy = true; accept.disabled = true; error.hidden = true;
            try { if (await onAccept?.() === false) return; accepted = true; dialog.close(); }
            catch (failure) { error.textContent = failure.message || 'راجع بيانات التوزيع.'; error.hidden = false; }
            finally { busy = false; accept.disabled = false; }
        });
        dialog.addEventListener('close', () => {
            if (finished) return; finished = true;
            try { onClose?.({ accepted }); } finally { dialog.remove(); if (trigger?.isConnected) trigger.focus({ preventScroll: true }); }
        });
        dialog.showModal(); (body.querySelector('input:not(:disabled),select:not(:disabled),button:not(:disabled)') || cancel).focus({ preventScroll: true });
        return dialog;
    }
    function foldSection(frame, heading, targets) {
        heading.classList.add('screen-frame-title');
        const toggle = element('button', 'screen-fold-toggle'); toggle.type = 'button'; toggle.setAttribute('aria-label', 'طي حقول الشاشة'); toggle.setAttribute('aria-expanded', 'true');
        const previouslyHidden = new WeakMap();
        toggle.addEventListener('click', () => {
            const collapsed = frame.classList.toggle('fields-collapsed');
            toggle.setAttribute('aria-expanded', String(!collapsed));
            toggle.setAttribute('aria-label', collapsed ? 'فتح حقول الشاشة' : 'طي حقول الشاشة');
            for (const node of typeof targets === 'function' ? targets() : targets) {
                if (!node) continue;
                if (collapsed) previouslyHidden.set(node, node.hidden);
                node.hidden = collapsed || previouslyHidden.get(node) === true;
            }
        });
        heading.prepend(toggle); return toggle;
    }
    function selectTitleTab(tabs, selected) {
        for (const button of tabs.querySelectorAll(':scope > button')) {
            const active = button === selected;
            button.setAttribute('aria-selected', String(active)); button.tabIndex = active ? 0 : -1;
            button.classList.toggle('active', active);
        }
    }
    const boundTitleTabs = new WeakSet();
    function mountTitleTabs(heading, tabs) {
        heading.classList.add('screen-frame-title', 'frame-tab-header');
        let caption = heading.querySelector(':scope > .frame-title-text');
        if (!caption) {
            caption = element('span', 'frame-title-text');
            const text = [...heading.childNodes].filter(node => node.nodeType === 3 || node.nodeType === 1 && !node.matches('button,.frame-title-tabs'));
            caption.append(...text); heading.append(caption);
        }
        if (!caption.textContent.trim()) caption.textContent = heading.getAttribute('aria-label') || tabs.getAttribute('aria-label') || '';
        const detail = tabs.querySelector('.frame-tab-detail');
        if (detail) { detail.classList.remove('frame-tab-detail'); detail.classList.add('frame-title-detail'); caption.append(document.createTextNode(' — '), detail); }
        const previous = heading.querySelector(':scope > .frame-title-tabs'); if (previous && previous !== tabs) previous.remove();
        tabs.classList.add('frame-title-tabs'); tabs.setAttribute('role', 'tablist');
        for (const button of tabs.querySelectorAll(':scope > button')) {
            button.classList.remove('action-button', 'primary'); button.classList.add('frame-title-tab'); button.setAttribute('role', 'tab');
            if (!button.id) button.id = 'frame-tab-' + crypto.randomUUID();
            button.querySelectorAll('img').forEach(image => image.remove());
            button.tabIndex = button.getAttribute('aria-selected') === 'true' || button.classList.contains('active') ? 0 : -1;
        }
        heading.insertBefore(tabs, caption);
        if (!boundTitleTabs.has(tabs)) {
            boundTitleTabs.add(tabs);
            tabs.addEventListener('keydown', event => {
                if (!['ArrowLeft','ArrowRight','Home','End'].includes(event.key)) return;
                const buttons = [...tabs.querySelectorAll(':scope > button')].filter(button => !button.disabled), current = buttons.indexOf(event.target.closest('[role=tab]'));
                if (current < 0 || !buttons.length) return;
                event.preventDefault();
                const rtl = (getComputedStyle(tabs).direction || tabs.closest('[dir]')?.dir || document.documentElement.dir) === 'rtl';
                const forward = (event.key === 'ArrowLeft') === rtl;
                const next = event.key === 'Home' ? 0 : event.key === 'End' ? buttons.length - 1 : (current + (forward ? 1 : -1) + buttons.length) % buttons.length;
                buttons[next].click();
                const replacement = heading.querySelector(':scope > .frame-title-tabs');
                (replacement?.querySelectorAll(':scope > button')[next] || buttons[next]).focus();
            });
        }
        return tabs;
    }
    function datePeriod(mode, first, last) {
        mode.classList.remove('web-field-select-native'); mode.removeAttribute('aria-hidden'); mode.removeAttribute('tabindex');
        if (!mode.getAttribute('aria-label')) mode.setAttribute('aria-label', 'نوع عرض التاريخ');
        first.input?.setAttribute('aria-label', 'تاريخ العرض'); last.input?.setAttribute('aria-label', 'نهاية الفترة');
        const node = element('div', 'report-date-period');
        const compound = element('div', 'report-date-compound'); const modeHost = element('div', 'report-date-mode'); modeHost.append(mode);
        const dates = element('div', 'report-date-first'); dates.append(first); compound.append(modeHost, dates);
        const end = element('div', 'report-date-end'); end.append(last); compound.append(end); node.append(compound);
        for (const root of [first, last]) { root.querySelector('.web-field-label')?.remove(); root.querySelector('.web-field-calendar')?.remove(); root.classList.add('period-date-editor'); }
        for (const option of mode.options || []) if (option.value === 'range') option.textContent = 'خلال الفترة من';
        node.layoutPeriod = () => {
            if (!node.isConnected || node.getBoundingClientRect().width <= 0) return;
            measureContext ||= document.createElement('canvas').getContext('2d'); if (!measureContext) return;
            const width = (input, text) => { const style = getComputedStyle(input); measureContext.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`; return measureContext.measureText(text).width + (parseFloat(style.paddingLeft) || 0) + (parseFloat(style.paddingRight) || 0); };
            const modeWidth = Math.ceil(Math.max(width(mode, 'خلال الفترة من'), ...[...mode.options].map(option => width(mode, option.textContent))) + 4);
            const dateEditor = first.querySelector('.web-field-editor'), dateStyle = getComputedStyle(dateEditor);
            const calendar = first.querySelector('.web-field-calendar'), calendarStyle = calendar && getComputedStyle(calendar), calendarWidth = calendar ? calendar.getBoundingClientRect().width + (parseFloat(calendarStyle.marginLeft) || 0) + (parseFloat(calendarStyle.marginRight) || 0) : 0;
            const dateWidth = Math.ceil(width(first.input, '88/88/8888') + calendarWidth + (parseFloat(dateStyle.paddingLeft) || 0) + (parseFloat(dateStyle.paddingRight) || 0) + 4);
            node.style.setProperty('--period-mode-width', modeWidth + 'px'); node.style.setProperty('--period-date-width', dateWidth + 'px');
        };
        const sync = () => { end.hidden = mode.value !== 'range'; first.hidden = false; first.field?.setFormat('day'); last.field?.setFormat('day'); node.classList.toggle('period-range', mode.value === 'range'); scheduleLayout(); };
        mode.addEventListener('change', sync); sync(); node.sync = sync; return node;
    }
    const gridSelector = '.backend-fields,.currency-trade-fields,.receipt-fields,.form-grid,.sales-header,.report-filters,.statement-all,.statement-single';
    const originalColumns = new WeakMap();
    let layoutFrame = null, measureContext;
    let fieldPageId = 0;
    // Keep forms and commands fixed while rows scroll, including at large text sizes.
    // When the editor cannot fit, navigate the fields from the existing title bar.
    function fitFieldPages(scope) {
        for (const frame of scope.querySelectorAll('.records-header > .receipt-inline-host')) {
            const financial = frame.closest('.financial-report');
            const heading = (financial || frame).querySelector(':scope > .screen-frame-title');
            if (!heading || !frame.clientHeight) continue;
            const candidates = financial ? [frame.parentElement] : frame.querySelectorAll(':scope > .backend-form > :is(.backend-fields,.currency-trade-fields), :scope > .statement-controls, .receipt-fields, :scope > .sales-header');
            const fields = Array.from(candidates).find(node => node.clientHeight > 0 && node.scrollHeight > node.clientHeight + 2 && getComputedStyle(node).overflowY === 'hidden');
            let pages = heading.querySelector(':scope > .field-page-controls');
            if (!fields) { if (pages) pages.remove(); continue; }
            if (!pages) {
                pages = element('span', 'field-page-controls');
                pages.setAttribute('role','group');
                pages.setAttribute('aria-label','التنقل بين حقول الشاشة');
                for (const [step,label,symbol] of [[-1,'الحقول السابقة','▴'],[1,'الحقول التالية','▾']]) {
                    const move = document.createElement('button');
                    move.type = 'button'; move.title = label; move.setAttribute('aria-label',label); move.textContent = symbol;
                    move.addEventListener('click', () => {
                        const area = pages.fieldArea;
                        area.scrollTop += step * Math.max(1, area.clientHeight - 20);
                        scheduleLayout();
                    });
                    pages.append(move);
                }
                heading.append(pages);
            }
            if (pages.fieldArea !== fields) {
                pages.fieldArea = fields;
                fields.addEventListener('scroll', scheduleLayout, { passive:true });
                fields.id ||= 'field-page-' + (++fieldPageId);
                for (const move of pages.children) move.setAttribute('aria-controls',fields.id);
            }
            pages.firstChild.disabled = fields.scrollTop <= 1;
            pages.lastChild.disabled = fields.scrollTop + fields.clientHeight >= fields.scrollHeight - 1;
        }
    }

    function layoutFields(scope = document) {
        for (const period of scope.querySelectorAll('.report-date-period')) period.layoutPeriod?.();
        const grids = [...scope.querySelectorAll(gridSelector)]; if (scope.matches?.(gridSelector)) grids.unshift(scope);
        for (const grid of grids) {
            if (grid.getBoundingClientRect().width <= 0) continue;
            const items = [...grid.children].filter(node => !node.hidden && getComputedStyle(node).display !== 'none');
            const columns = getComputedStyle(grid).gridTemplateColumns.split(/\s+/).length;
            if (grid.matches('.backend-fields:not(.account-directory-fields,.station-desktop-fields,.accounting-desktop-fields)')) {
                let row = [], used = 0;
                const finish = () => { if (row.length && used < columns) row.at(-1).style.gridColumn = 'span ' + (row.at(-1)._fieldSpan + columns - used); row = []; used = 0; };
                for (const node of items.sort((a, b) => Number(getComputedStyle(a).order) - Number(getComputedStyle(b).order))) {
                    if (!originalColumns.has(node)) originalColumns.set(node, node.style.gridColumn);
                    node.style.gridColumn = originalColumns.get(node);
                    if (!node.matches('.web-field') || node.matches('.wide,.report-type-field,.report-options-row')) { finish(); continue; }
                    const span = Math.min(columns, Number(/span\s+(\d+)/.exec(getComputedStyle(node).gridColumn)?.[1]) || 1);
                    if (used + span > columns) finish();
                    node._fieldSpan = span; row.push(node); used += span; if (used === columns) finish();
                }
                finish();
            }
            const groups = [];
            for (const root of items.filter(node => node.matches('.web-field') && !node.matches('.period-date-editor'))) {
                const label = root.querySelector(':scope > .web-field-label'), caption = label?.querySelector('.web-field-caption');
                if (!label || !caption) continue;
                const style = getComputedStyle(label), words = caption.textContent.trim().replace(/\s*\*$/, '').split(/\s+/).length;
                const short = words < 3; if (root.classList.contains('web-field-short-label') !== short) root.classList.toggle('web-field-short-label', short);
                measureContext ||= document.createElement('canvas').getContext('2d'); if (!measureContext) continue;
                measureContext.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
                const textWidth = measureContext.measureText(caption.textContent).width;
                const image = label.querySelector('.web-field-icon'), imageStyle = image && getComputedStyle(image);
                const iconWidth = imageStyle?.display !== 'none' && image ? image.getBoundingClientRect().width + (parseFloat(imageStyle.marginLeft) || 0) + (parseFloat(style.columnGap) || 0) : 0;
                const natural = Math.ceil((short ? textWidth : Math.min(textWidth, 190)) + iconWidth + (parseFloat(style.paddingLeft) || 0) + (parseFloat(style.paddingRight) || 0) + (parseFloat(style.borderLeftWidth) || 0) + 2);
                const right = root.getBoundingClientRect().right;
                // Full-row notes use their own appearance and label column.
                const kind = root.classList.contains('web-field-notes') ? 'notes' : 'input';
                let group = groups.find(group => group.kind === kind && Math.abs(group.right - right) < 2); if (!group) { group = { right, kind, width: 0, roots: [] }; groups.push(group); }
                group.width = Math.max(group.width, natural); group.roots.push(root);
            }
            for (const group of groups) for (const root of group.roots) root.style.setProperty('--wf-column-label-width', group.width + 'px');
        }
        fitFieldPages(scope);
    }
    function recordsHeader(frame, pager) {
        const row = document.createElement('div');
        row.className = 'records-header';
        row.append(frame, pager);
        return row;
    }
    function recordPager(root, controls) {
        if (!root.dataset.pagerContentId && window.matchMedia?.('(max-width:900px)').matches) root.dataset.collapsed = 'true';
        const paths = {
            first: 'M19 5v14M5 5l7 7-7 7', previous: 'M9 5l7 7-7 7',
            next: 'M15 5l-7 7 7 7', last: 'M5 5v14M19 5l-7 7 7 7',
            collapse: 'M15 5l-7 7 7 7', expand: 'M9 5l7 7-7 7'
        };
        const glyph = name => {
            const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
            svg.setAttribute('viewBox', '0 0 24 24'); svg.setAttribute('aria-hidden', 'true'); svg.setAttribute('focusable', 'false');
            const path = document.createElementNS(svg.namespaceURI, 'path');
            for (const [key, value] of Object.entries({ d: paths[name], fill: 'none', stroke: 'currentColor', 'stroke-width': '1.8', 'stroke-linecap': 'round', 'stroke-linejoin': 'round' })) path.setAttribute(key, value);
            svg.append(path); return svg;
        };
        const actions = { 'الأولى': 'first', 'السابق': 'previous', 'التالي': 'next', 'الأخيرة': 'last' };
        root.classList.add('records-page-controls'); root.setAttribute('role', 'group'); root.setAttribute('aria-label', 'التنقل بين صفحات السجلات');
        const content = document.createElement('div'); content.className = 'records-page-content';
        content.id = root.dataset.pagerContentId || 'record-pages-' + crypto.randomUUID(); root.dataset.pagerContentId = content.id;
        for (const control of controls) {
            const label = control.tagName === 'BUTTON' ? control.getAttribute('aria-label') || control.textContent.trim() : '';
            if (actions[label]) {
                control.classList.add('records-nav-button'); control.dataset.pageAction = actions[label];
                control.title = label; control.setAttribute('aria-label', label); control.replaceChildren(glyph(actions[label]));
            }
            content.append(control);
        }
        const toggle = document.createElement('button'); toggle.type = 'button'; toggle.className = 'records-pager-toggle'; toggle.setAttribute('aria-controls', content.id);
        const sync = () => {
            const collapsed = root.dataset.collapsed === 'true'; content.hidden = collapsed;
            toggle.setAttribute('aria-expanded', String(!collapsed)); toggle.title = collapsed ? 'إظهار التنقل بين الصفحات' : 'طي التنقل إلى اليسار';
            toggle.setAttribute('aria-label', toggle.title); toggle.replaceChildren(glyph(collapsed ? 'expand' : 'collapse'));
        };
        toggle.addEventListener('click', () => { root.dataset.collapsed = String(root.dataset.collapsed !== 'true'); sync(); });
        root.replaceChildren(toggle, content); sync(); return root;
    }
    function scheduleLayout() {
        if (!window.document?.documentElement) return;
        if (layoutFrame != null) return;
        layoutFrame = requestAnimationFrame(() => { layoutFrame = null; layoutFields(); });
    }
    const layoutObserver = new MutationObserver(scheduleLayout);
    layoutObserver.observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['hidden', 'class'] });
    window.addEventListener('resize', scheduleLayout); document.fonts?.ready.then(scheduleLayout);
    window.PetroXWebFields = { ExistingField, SingleLineField, NumericField, AmountField, SelectField, DateField, NotesField, create, wrap, layoutFields, scheduleLayout, mountTitleTabs, selectTitleTab, bindRefresh, applySettings, parseNumber, parseDate, dateText, compareNumbers, integerToArabicWords, amountToArabicWords, openEditorDialog, foldSection, datePeriod, recordPager, recordsHeader, pinNamespace: PIN_NAMESPACE };
})();
