/* Searchable account fields and the checked account hierarchy. */
(() => {
    'use strict';
    const normalize = value => String(value ?? '').normalize('NFKD').replace(/[\u064b-\u065f\u0670ـ]/g, '').replace(/[أإآ]/g, 'ا').replace(/ى/g, 'ي').replace(/[٠-٩۰-۹]/g, digit => String(digit.charCodeAt(0) >= 1776 ? digit.charCodeAt(0) - 1776 : digit.charCodeAt(0) - 1632)).toLowerCase().trim();
    function node(tag, attrs = {}, children = []) {
        const result = document.createElement(tag);
        for (const [key, value] of Object.entries(attrs)) if (key in result && !key.startsWith('aria')) result[key] = value; else result.setAttribute(key, value);
        for (const child of children) result.append(child instanceof Node ? child : document.createTextNode(String(child)));
        return result;
    }
    function picker(accounts, value, id, { displayLabel } = {}) {
        const input = node('input', { id: id + '-search', type: 'text', role: 'combobox', autocomplete: 'off', placeholder: 'ابحث باسم الحساب أو رقمه', 'aria-autocomplete': 'list', 'aria-expanded': 'false', 'aria-controls': id + '-options', required: true });
        const toggle = node('button', { type: 'button', className: 'account-toggle', tabIndex: -1, 'aria-label': 'عرض قائمة الحسابات' }, ['⌄']);
        const list = node('div', { id: id + '-options', role: 'listbox', className: 'account-options', hidden: true });
        const wrapper = node('div', { id, className: 'account-combobox' }, [input, toggle, list]);
        let options = accounts, selected = '', visible = [], active = -1;
        // A popover remains a descendant for modal focus and field settings, but
        // paints in the browser's top layer above every scrolling frame.
        list.setAttribute('popover', 'manual');
        let floating = false, observing = false, resizeObserver;
        function positionList(event) {
            if (list.hidden || event?.target instanceof Node && list.contains(event.target)) return;
            if (!wrapper.isConnected) { close(); return; }
            const rect = wrapper.getBoundingClientRect(), viewport = window.visualViewport;
            const leftEdge = (viewport?.offsetLeft || 0) + 8, topEdge = (viewport?.offsetTop || 0) + 8;
            const rightEdge = leftEdge + (viewport?.width || window.innerWidth) - 16, bottomEdge = topEdge + (viewport?.height || window.innerHeight) - 16;
            const width = Math.max(0, Math.min(Math.max(rect.width, 220), rightEdge - leftEdge));
            list.style.position = 'fixed'; list.style.inset = 'auto'; list.style.margin = '0'; list.style.minWidth = '0'; list.style.width = width + 'px';
            const desired = Math.min((list.scrollHeight || 240) + 2, 240), below = Math.max(0, bottomEdge - rect.bottom - 4), above = Math.max(0, rect.top - topEdge - 4);
            const upwards = below < desired && above > below, height = Math.min(desired, upwards ? above : below);
            list.style.maxHeight = height + 'px';
            list.style.left = Math.max(leftEdge, Math.min(rect.right - width, rightEdge - width)) + 'px';
            list.style.top = Math.max(topEdge, Math.min(upwards ? rect.top - height - 4 : rect.bottom + 4, bottomEdge - height)) + 'px';
        }
        const outside = event => { if (!wrapper.contains(event.target)) close(); };
        function observe(open) {
            if (observing === open) return; observing = open;
            const action = open ? 'addEventListener' : 'removeEventListener';
            window[action]('scroll', positionList, true); window[action]('resize', positionList);
            window.visualViewport?.[action]('scroll', positionList); window.visualViewport?.[action]('resize', positionList);
            document[action]('pointerdown', outside, true);
            if (open && window.ResizeObserver) { resizeObserver = new ResizeObserver(() => positionList()); resizeObserver.observe(wrapper); }
            else { resizeObserver?.disconnect(); resizeObserver = null; }
        }
        const label = account => displayLabel ? displayLabel(account) : account.accountName + ' · ' + account.accountNumber;
        function close() { if (floating) { floating = false; try { list.hidePopover(); } catch { /* Removal also closes a native popover. */ } } list.hidden = true; observe(false); input.setAttribute('aria-expanded', 'false'); input.removeAttribute('aria-activedescendant'); active = -1; }
        list.addEventListener('toggle', event => { if (event.newState === 'closed' && floating) { floating = false; close(); } });
        function validity() { input.setCustomValidity(selected ? '' : 'اختر حساباً من نتائج البحث.'); }
        function choose(account, emit = true, keepOpen = false) {
            selected = account ? String(account.id) : ''; input.value = account ? label(account) : ''; validity(); if (!keepOpen) close();
            if (emit) wrapper.dispatchEvent(new Event('change', { bubbles: true }));
        }
        function highlight(index) {
            active = Math.max(0, Math.min(visible.length - 1, index));
            const buttons = list.querySelectorAll('[role=option]');
            buttons.forEach((button, i) => { button.classList.toggle('highlighted', i === active); button.setAttribute('aria-selected', String(i === active)); });
            if (buttons[active]) { choose(visible[active], selected !== String(visible[active].id), true); input.setAttribute('aria-activedescendant', buttons[active].id); buttons[active].scrollIntoView?.({ block: 'nearest' }); }
        }
        function render() {
            if (input.disabled) return;
            const query = selected && input.value === label(options.find(a => String(a.id) === selected) || { accountName: '', accountNumber: '' }) ? '' : normalize(input.value);
            const matches = options.filter(a => normalize(a.accountName + ' ' + a.accountNumber).includes(query));
            visible = matches.slice(0, 120); active = -1;
            list.replaceChildren(...visible.map((account, index) => {
                const option = node('button', { id: id + '-option-' + index, type: 'button', role: 'option', tabIndex: -1, className: 'account-option', 'aria-selected': 'false' }, [node('span', {}, [account.accountName]), node('small', { dir: 'ltr' }, [account.accountNumber])]);
                option.addEventListener('pointerdown', event => event.preventDefault());
                option.addEventListener('click', () => { choose(account); input.focus(); });
                return option;
            }));
            if (!matches.length) list.append(node('p', { className: 'account-no-results' }, [options.length ? 'لا توجد حسابات مطابقة.' : 'حدد الحسابات من الشجرة أولاً.']));
            if (matches.length > visible.length) list.append(node('p', { className: 'account-no-results' }, ['اكتب جزءاً من الاسم أو الرقم لتضييق النتائج.']));
            list.hidden = false; input.setAttribute('aria-expanded', 'true');
            positionList();
            if (!floating && wrapper.isConnected && typeof list.showPopover === 'function') { try { list.showPopover(); floating = true; } catch { /* Fixed positioning remains available in older browsers. */ } }
            positionList(); observe(true);
        }
        Object.defineProperty(wrapper, 'value', { get: () => selected, set: idValue => choose(options.find(a => String(a.id) === String(idValue)), false) });
        Object.defineProperty(wrapper, 'disabled', { get: () => input.disabled, set: disabled => { input.disabled = toggle.disabled = !!disabled; if (disabled) close(); } });
        wrapper.input = input; wrapper.focus = () => input.focus(); wrapper.checkValidity = () => input.checkValidity();
        wrapper.setAccounts = updated => { options = updated; const account = options.find(a => String(a.id) === selected); choose(account, false); if (!list.hidden) render(); };
        wrapper.value = value || '';
        input.addEventListener('input', () => { const hadSelection = !!selected; selected = ''; validity(); render(); if (hadSelection) wrapper.dispatchEvent(new Event('change', { bubbles: true })); });
        input.addEventListener('focus', render);
        input.addEventListener('keydown', event => {
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') { event.preventDefault(); if (list.hidden) render(); highlight(active < 0 ? (event.key === 'ArrowDown' ? 0 : visible.length - 1) : active + (event.key === 'ArrowDown' ? 1 : -1)); }
            else if (event.key === 'Enter' && !list.hidden) {
                event.preventDefault();
                const account = active >= 0 ? visible[active] : options.find(a => String(a.id) === selected) || visible[0];
                if (account) choose(account, selected !== String(account.id));
            }
            else if (event.key === 'Escape') { event.stopPropagation(); close(); }
            else if (event.key === 'Tab') close();
        });
        wrapper.addEventListener('focusout', event => { if (!wrapper.contains(event.relatedTarget)) close(); });
        toggle.addEventListener('click', () => { const wasOpen = !list.hidden; input.focus(); if (wasOpen) close(); else render(); });
        return wrapper;
    }
    function tree(accounts, onChange, { selectedIds = null, compact = false } = {}) {
        const byId = new Map(accounts.map(a => [Number(a.id), { ...a, children: [] }]));
        const roots = [];
        for (const account of byId.values()) {
            const parent = byId.get(Number(account.parentId));
            let cyclic = parent === account, ancestor = parent, seen = new Set([Number(account.id)]);
            while (ancestor && !cyclic) { if (seen.has(Number(ancestor.id))) { cyclic = true; break; } seen.add(Number(ancestor.id)); ancestor = byId.get(Number(ancestor.parentId)); }
            if (parent && !cyclic) parent.children.push(account); else roots.push(account);
        }
        const leaves = accounts.filter(a => a.isLeaf), eligible = new Set(leaves.map(a => Number(a.id))), selected = new Set((selectedIds || leaves.map(a => a.id)).map(Number).filter(id => eligible.has(id)));
        const expanded = new Set(compact ? [] : roots.map(a => Number(a.id)));
        const search = node('input', { type: 'search', placeholder: 'بحث في شجرة الحسابات', 'aria-label': 'بحث في شجرة الحسابات' });
        const count = node('span', { className: 'tree-count' });
        const list = node('div', { role: 'tree', 'aria-label': 'تحديد الحسابات', className: 'account-tree-list' });
        const all = node('button', { type: 'button', className: 'tree-select-all' }, ['تحديد الكل']), clear = node('button', { type: 'button' }, ['مسح التحديد']);
        const wrapper = node('div', { className: 'account-tree' }, [node('div', { className: 'tree-heading' }, [node('strong', {}, ['دليل الحسابات']), count]), search, node('div', { className: 'tree-selection-actions' }, [all, clear]), list]);
        if (compact) {
            wrapper.classList.add('desktop-account-tree');
            const root = node('input', { type:'checkbox', 'aria-label':'شجرة الحسابات' });
            root.addEventListener('change', () => (root.checked ? all : clear).click());
            wrapper.replaceChildren(node('label', { className:'desktop-tree-root' }, [root, 'شجرة الحسابات']), list);
            wrapper.rootCheck = root;
        }
        const descendantLeaves = account => { const result = account.isLeaf ? [Number(account.id)] : []; for (const child of account.children) result.push(...descendantLeaves(child)); return result; };
        const leafCache = new Map([...byId.values()].map(account => [Number(account.id), descendantLeaves(account)]));
        const checkedState = account => { const ids = leafCache.get(Number(account.id)), checked = ids.filter(id => selected.has(id)).length; return { checked: ids.length > 0 && checked === ids.length, mixed: checked > 0 && checked < ids.length }; };
        function updateChecks() {
            if (wrapper.rootCheck) {
                wrapper.rootCheck.checked = leaves.length > 0 && selected.size === leaves.length;
                wrapper.rootCheck.indeterminate = selected.size > 0 && selected.size < leaves.length;
            }
            count.textContent = selected.size + ' حساب محدد';
            list.querySelectorAll('[data-account-id]').forEach(row => {
                const account = byId.get(Number(row.dataset.accountId)), state = checkedState(account), input = row.querySelector('input');
                input.checked = state.checked; input.indeterminate = state.mixed; row.setAttribute('aria-checked', state.mixed ? 'mixed' : String(state.checked));
            });
        }
        function changed() { updateChecks(); onChange([...selected]); }
        function render() {
            const term = normalize(search.value);
            const matches = account => normalize(account.accountName + ' ' + account.accountNumber).includes(term) || account.children.some(matches);
            function branch(account, level, inheritedMatch = false) {
                const ownMatch = !!term && normalize(account.accountName + ' ' + account.accountNumber).includes(term);
                if (term && !inheritedMatch && !matches(account)) return null;
                const open = !!term || expanded.has(Number(account.id));
                const item = node('div', { role: 'treeitem', className: 'account-tree-item', 'data-account-id': String(account.id), 'aria-level': String(level), 'aria-checked': 'false' });
                const input = node('input', { type: 'checkbox', 'aria-label': 'تحديد ' + account.accountName });
                const caption = node('label', { className: 'tree-account-label' }, [input, node('span', {}, [node('span', { className: 'tree-account-name' }, [account.accountName]), node('small', { dir: 'ltr' }, [account.accountNumber])])]);
                input.addEventListener('change', () => { for (const id of leafCache.get(Number(account.id))) if (input.checked) selected.add(id); else selected.delete(id); changed(); });
                const row = node('div', { className: 'tree-account-row' });
                if (account.children.length) {
                    item.setAttribute('aria-expanded', String(open));
                    const expand = node('button', { type: 'button', className: 'tree-expander' + (open ? ' expanded' : ''), 'aria-label': (open ? 'طي ' : 'توسيع ') + account.accountName }, ['⌄']);
                    expand.addEventListener('click', () => { if (expanded.has(Number(account.id))) expanded.delete(Number(account.id)); else expanded.add(Number(account.id)); render(); });
                    row.append(expand);
                } else row.append(node('span', { className: 'tree-expander-space' }));
                row.append(caption); item.append(row);
                if (account.children.length && open) item.append(node('div', { role: 'group', className: 'account-tree-children' }, account.children.map(child => branch(child, level + 1, inheritedMatch || ownMatch)).filter(Boolean)));
                return item;
            }
            list.replaceChildren(...roots.map(account => branch(account, 1)).filter(Boolean));
            if (!list.children.length) list.append(node('p', { className: 'muted' }, ['لا توجد حسابات مطابقة.']));
            updateChecks();
        }
        wrapper.getSelectedLeafIds = () => [...selected];
        all.addEventListener('click', () => { leaves.forEach(a => selected.add(Number(a.id))); changed(); });
        clear.addEventListener('click', () => { selected.clear(); changed(); });
        search.addEventListener('input', render); render();
        return wrapper;
    }
    window.PetroXAccountControls = { picker, tree, normalize };
})();
