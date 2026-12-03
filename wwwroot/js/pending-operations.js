/* Durable request receipts. A failed response blocks only the matching operation. */
(() => {
    'use strict';
    const storageKey = 'petrox-pending-writes';
    const legacyKey = 'petrox-pending-write';
    const clone = value => JSON.parse(JSON.stringify(value));
    const unordered = new Set(['accountIds', 'employeeIds', 'enabledItemIds', 'phoneNumbers', 'documentTypes', 'tankAllocations']);
    function canonical(value, name = '') {
        if (Array.isArray(value)) { const items = value.map(item => canonical(item)); return unordered.has(name) ? items.sort((a, b) => JSON.stringify(a).localeCompare(JSON.stringify(b))) : items; }
        if (value && typeof value === 'object') return Object.fromEntries(Object.keys(value).sort().filter(key => !/^confirm/i.test(key) && !/password/i.test(key) && !/(^version$|Version$|^expected.*Revision$)/i.test(key)).map(key => [key, canonical(value[key], key)]));
        return value;
    }
    const screenOf = operation => operation.backendScreen || operation.screen || operation.kind;
    const identity = operation => JSON.stringify({ userId: Number(operation.userId), screen: screenOf(operation), kind: operation.kind, operation: operation.operationId || operation.method, method: operation.method, path: operation.path, body: canonical(operation.body) });
    function redacted(operation) {
        const copy = clone(operation);
        function redact(value) {
            if (!value || typeof value !== 'object') return;
            for (const key of Object.keys(value)) { if (/password/i.test(key)) { delete value[key]; copy.requiresInput = true; } else redact(value[key]); }
        }
        redact(copy.body); return copy;
    }
    function create(storage = window.localStorage, session = window.sessionStorage) {
        let operations = [];
        const active = new Set();
        const read = (target, key) => { try { return JSON.parse(target.getItem(key) || 'null'); } catch { return null; } };
        const saved = read(storage, storageKey);
        if (Array.isArray(saved)) operations = saved.filter(x => x && x.key && x.path && x.method && x.body);
        const legacy = [read(storage, legacyKey), read(session, legacyKey)].filter(x => x?.key);
        for (const item of legacy) if (!operations.some(x => x.key === item.key && Number(x.userId) === Number(item.userId))) operations.push(item);
        function persist() {
            storage.setItem(storageKey, JSON.stringify(operations.map(redacted)));
            // Remove the legacy singleton only after its durable migration succeeded.
            storage.removeItem(legacyKey); session.removeItem(legacyKey);
        }
        if (legacy.length) persist();
        function merge() {
            const latest = read(storage, storageKey);
            if (!Array.isArray(latest)) return;
            operations = latest.filter(x => x?.key).map(item => {
                const runtime = operations.find(x => x.key === item.key && Number(x.userId) === Number(item.userId));
                return runtime && active.has(runtime.key) ? runtime : item;
            });
        }
        function equivalent(request) { merge(); const signature = identity(request); return operations.find(x => identity(x) === signature); }
        function assertAvailable(request, { resume = false } = {}) {
            const duplicate = equivalent(request);
            if (duplicate && (!resume || duplicate.key !== request.key || active.has(duplicate.key))) {
                const error = new Error('توجد عملية معلقة من الشاشة نفسها وبالبيانات نفسها. تحقق من نتيجتها لإتمامها قبل تكرارها. يمكنك تنفيذ عمليات أخرى.');
                error.pendingKey = duplicate.key; throw error;
            }
        }
        function add(operation, options) {
            assertAvailable(operation, options);
            const index = operations.findIndex(x => x.key === operation.key && Number(x.userId) === Number(operation.userId));
            operation.createdAt ||= new Date().toISOString();
            if (index < 0) operations.push(operation); else operations[index] = operation;
            persist(); return operation;
        }
        function update(operation) {
            merge();
            const index = operations.findIndex(x => x.key === operation.key && Number(x.userId) === Number(operation.userId));
            if (index < 0) operations.push(operation); else operations[index] = operation;
            persist();
        }
        function remove(operation) {
            if (!operation) return;
            merge();
            operations = operations.filter(x => x.key !== operation.key || Number(x.userId) !== Number(operation.userId));
            active.delete(operation.key); persist();
        }
        return { list: () => { merge(); return operations.slice(); }, equivalent, assertAvailable, add, update, remove,
            begin: operation => { if (active.has(operation.key)) throw new Error('العملية نفسها قيد التنفيذ.'); active.add(operation.key); },
            end: operation => { if (operation) active.delete(operation.key); },
            isActive: operation => !!operation && active.has(operation.key),
            find: key => { merge(); return operations.find(x => x.key === key); }, screenOf };
    }
    window.PetroXPendingOperations = { create, identity, canonical, storageKey };
})();
