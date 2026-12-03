(() => {
  const byId = id => document.getElementById(id);
  const form = byId('connection-form');
  let busy = false;
  let savedSql = false;
  function toggle() {
    const sql = byId('mode').value === 'sql';
    byId('sql-fields').hidden = !sql;
    byId('remote-fields').hidden = sql;
    byId('create-database').hidden = !sql;
    const credentials = sql && byId('authentication').value === 'sql';
    document.querySelectorAll('.sql-credentials').forEach(element => element.hidden = !credentials);
    ['server', 'database'].forEach(id => byId(id).required = sql);
    ['sql-username', 'sql-password'].forEach(id => byId(id).required = credentials);
    byId('url').required = !sql;
    byId('review-migrations').hidden = !sql || !savedSql;
    if (!sql || !savedSql) byId('apply-migrations').hidden = true;
  }
  function value() {
    const sql = byId('mode').value === 'sql';
    return {mode:byId('mode').value,databaseSystem:byId('databaseSystem').value,server:byId('server').value.trim(),database:byId('database').value.trim(),authentication:byId('authentication').value,username:byId(sql?'sql-username':'remote-username').value,password:byId(sql?'sql-password':'remote-password').value,encrypt:byId('encrypt').checked,url:byId('url').value.trim()};
  }
  function show(message, error = false) {
    const result = byId('result'); result.hidden = false; result.textContent = message; result.classList.toggle('error',error);
  }
  async function send(action) {
    if (busy || !form.reportValidity()) return;
    const data = value();
    if(action === 'create-database' && !confirm(`هل تريد إنشاء قاعدة بيانات جديدة باسم «${data.database}» على «${data.server}»؟`)) return;
    busy = true; form.querySelectorAll('button').forEach(button => button.disabled = true);
    show(action === 'save' ? 'جارٍ فحص الاتصال وحفظه…' : action === 'test' ? 'جارٍ فحص الاتصال…' : 'جارٍ إنشاء قاعدة البيانات…');
    try {
      const response = await fetch('/api/v1/setup/'+action,{method:'POST',headers:{'Content-Type':'application/json','X-PetroX-Setup-Key':document.body.dataset.setupKey},body:JSON.stringify(data)});
      const result = await response.json();
      if(!response.ok || !result.status) throw new Error((result.errors||[]).map(item=>item.message).concat(result.messages||[]).filter(Boolean).join('\n') || 'تعذر تنفيذ الطلب.');
      show((result.messages||['تمت العملية.']).join('\n'));
      if(action==='save') {
        byId('current-status').textContent = 'تم حفظ الاتصال ويعمل API بالإعدادات الجديدة.';
        savedSql = result.data.configured && result.data.mode === 'sql'; toggle();
        if(result.data.compatible) {
          const link = document.createElement('a'); link.href='/'; link.textContent=' فتح شاشة دخول PetroX'; byId('result').append(document.createElement('br'),link);
          if(result.data.mode === 'remote') setTimeout(()=>{ window.close(); if(!window.closed) location.assign('/'); },1500);
        }
      }
    } catch(error) { show(error.message || 'تعذر الاتصال بالخادم.',true); }
    finally { busy=false; form.querySelectorAll('button').forEach(button=>button.disabled=false); }
  }
  async function runMigrations(action) {
    if (busy) return;
    if (action === 'apply' && !confirm('هل راجعت قائمة التحديثات؟ سيتم تنفيذ التحديثات المعلّقة على قاعدة البيانات المحفوظة.')) return;
    busy = true; form.querySelectorAll('button').forEach(button => button.disabled = true);
    byId('apply-migrations').hidden = true;
    show(action === 'preview' ? 'جارٍ التحقق من قاعدة البيانات وفحص التحديثات…' : 'جارٍ تنفيذ تحديثات قاعدة البيانات…');
    try {
      const response = await fetch('/api/v1/setup/migrations/' + action, {
        method: 'POST',
        headers: { 'X-PetroX-Setup-Key': document.body.dataset.setupKey }
      });
      const result = await response.json();
      if (!response.ok || !result.status) throw new Error((result.errors||[]).map(item=>item.message).concat(result.messages||[]).filter(Boolean).join('\n') || 'تعذر تنفيذ الطلب.');
      if (action === 'preview') {
        const pending = result.data.pending || [];
        show((result.messages||[]).join('\n') + (pending.length ? '\n\n' + pending.map(name=>'• '+name).join('\n') : ''));
        byId('apply-migrations').hidden = pending.length === 0;
        byId('apply-migrations').textContent = 'تنفيذ التحديثات المعلّقة (' + pending.length + ')';
      } else {
        show((result.messages||['تم تنفيذ التحديثات.']).join('\n'));
      }
    } catch(error) { show(error.message || 'تعذر الاتصال بالخادم.', true); }
    finally { busy=false; form.querySelectorAll('button').forEach(button=>button.disabled=false); }
  }
  byId('mode').addEventListener('change',toggle); byId('authentication').addEventListener('change',toggle);
  byId('test-connection').addEventListener('click',()=>send('test')); byId('create-database').addEventListener('click',()=>send('create-database'));
  byId('review-migrations').addEventListener('click',()=>runMigrations('preview')); byId('apply-migrations').addEventListener('click',()=>runMigrations('apply'));
  form.addEventListener('submit',event=>{event.preventDefault();send('save');}); toggle();
  fetch('/api/v1/setup/status').then(response=>response.json()).then(result=>{savedSql=result.data.configured&&result.data.mode==='sql';toggle();byId('current-status').textContent=result.data.configured?'يوجد اتصال محفوظ؛ يمكنك فحص إعدادات جديدة وحفظها.':'لم يُضبط الاتصال بعد. أدخل بيانات قاعدة PetroX أو عنوان المزود.';}).catch(()=>{byId('current-status').textContent='تعذر قراءة حالة الاتصال.';});
})();
