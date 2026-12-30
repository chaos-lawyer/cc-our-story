/* 正文、密码、个人照片仅随本站表单发送。页面存活期间只在内存中记录提交进度。 */
(function () {
  'use strict';
  const form = document.querySelector('[data-moment-editor]');
  if (!form || !form.elements.namedItem('SubmissionId')) return;
  const field = name => form.elements.namedItem(name);
  const state = form.querySelector('[data-draft-state]');
  const notice = form.querySelector('[data-notice]');
  const retry = form.querySelector('[data-retry]');
  const login = form.querySelector('[data-login]');
  const own = form.dataset.own === '1';
  const owner = Number(field('EditorId').value);
  const revision = () => Number(field('DraftRevision').value);
  const conflictText = '另一处已更新记录或副本，已暂停保存。请保留本页文字，核对最新版本。';
  const offlineText = '网络已断开，请保留本页。联网后再核对。';
  let version = 0, dirty = false, timer, saving, checking, unsynced, submitting = false;
  let completed = false, verifying = false, conflict = form.dataset.conflict === '1', uncertain = false, leaving = false;
  const pendingPhotos = () => Number(form.dataset.photoPending) > 0 || form.dataset.photoBusy === '1';
  const guarded = () => !completed && !leaving && (dirty || saving || submitting || uncertain || conflict || pendingPhotos());
  const emit = (event, detail) => form.dispatchEvent(new CustomEvent(event, { detail }));
  const mark = () => { form.dataset.unsaved = guarded() ? '1' : '0'; };
  const warn = (message, recover = false, signIn = false) => {
    notice.hidden = false;
    notice.querySelector('[data-write-error]').textContent = message;
    retry.hidden = !recover;
    login.hidden = !signIn;
    state.textContent = conflict ? '保存已暂停' : uncertain ? '提交待核对' : '尚未保存';
    emit('write-error', message);
    mark();
  };
  function stop() {
    conflict = true;
    clearTimeout(timer);
    form.querySelectorAll('[data-next], [data-later], [name=Intent], [data-withdraw]').forEach(b => b.disabled = true);
    form.querySelector('[data-conflict-tools]').hidden = false;
    warn(conflictText);
  }
  function schedule(ms = 1500) {
    clearTimeout(timer);
    if (own && !conflict && !completed && !submitting && !uncertain) timer = setTimeout(save, ms);
  }
  function changed(event) {
    if (!event.target.name?.startsWith('Input.') || completed || conflict) return;
    version++;
    dirty = true;
    mark();
    if (!own) { state.textContent = '修改尚未保存'; return; }
    if (submitting || uncertain) return;
    const label = navigator.onLine ? '有新修改待保存' : '离线 · 尚未保存';
    if (state.textContent !== label) state.textContent = label;
    schedule();
  }
  const request = async (params, body) => {
    const url = new URL(location.pathname, location.origin);
    url.search = new URLSearchParams(params);
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), 20000);
    try {
      const response = await fetch(url, {
        method: body ? 'POST' : 'GET', body, cache: 'no-store', signal: controller.signal, redirect: 'manual',
        headers: { 'X-Requested-With': 'XMLHttpRequest' },
        keepalive: !!body && document.hidden && new Blob([...body.values()]).size < 56000
      });
      if (response.status === 409) { stop(); return null; }
      if ([0, 401, 403, 404].includes(response.status)) {
        warn('暂时无法核实原账号或记录权限。请保留本页，检查登录和访问权限后重试。', true, true);
        return null;
      }
      if (response.status === 400) {
        warn('提交未通过校验。请检查日期和字段长度，或重新登录原账号后再核对。', true, true);
        return null;
      }
      if (response.status === 422) {
        const result = await response.json();
        const error = result.errors?.[0];
        if (typeof result.isPrivate === 'boolean') field('ReviewedPrivate').value = String(result.isPrivate);
        warn(error?.message || '请检查表单后重试。');
        emit('write-invalid', error?.field);
        return null;
      }
      if (!response.ok) throw new Error();
      return await response.json();
    } finally {
      clearTimeout(timeout);
    }
  };
  function finish(result) {
    if (completed) return;
    completed = true;
    clearTimeout(timer);
    mark();
    emit('write-complete', result);
  }
  // 首次保存可能恰好发生在确认层打开期间。返回原历史项后仍要能刷新恢复。
  function resumeLink() {
    if (completed || !revision()) return;
    const resume = new URL(location.href);
    if (resume.searchParams.has('resume')) return;
    resume.searchParams.set('resume', field('DraftId').value);
    history.replaceState(history.state, '', resume);
  }
  window.addEventListener('popstate', resumeLink);
  function acknowledge(next, sentVersion) {
    field('DraftRevision').value = next;
    unsynced = null;
    if (next === 1) resumeLink();
    if (version !== sentVersion) return;
    dirty = false;
    form.dispatchEvent(new Event('draft-saved'));
    state.textContent = '私人副本已保存 · ' + new Date().toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' });
    if (!uncertain && !retry.hidden) notice.hidden = true;
  }
  // 同一修订号可能来自另一台设备。只承认本页请求标识对应的那次写入。
  async function inspect() {
    if (completed || conflict) return false;
    const result = await request({ handler: 'Check', owner, draft: field('DraftId').value, submission: field('SubmissionId').value });
    if (!result || Number(result.userId) !== owner) return false;
    if (result.complete) { finish(result); return false; }
    if (String(result.sourceVersion ?? '') !== field('SourceVersion').value) { stop(); return false; }
    if (unsynced && result.lastWriteId === unsynced.id && result.revision === revision() + 1)
      acknowledge(result.revision, unsynced.version);
    else if (result.revision !== revision()) { stop(); return false; }
    else unsynced = null;
    if (result.token) field('__RequestVerificationToken').value = result.token;
    if (uncertain) {
      uncertain = false;
      warn('暂未查到提交回执。请再核对内容和可见范围后确认，同一操作不会重复发布。');
    } else if (!retry.hidden) notice.hidden = true;
    verifying = false;
    return true;
  }
  function verify() {
    if (!checking) checking = inspect().catch(() => {
      warn(navigator.onLine ? '核对失败，请保留本页，稍后重试。' : offlineText, true);
      return false;
    }).finally(() => { checking = null; mark(); });
    return checking;
  }
  function writeId() {
    if (crypto.randomUUID) return crypto.randomUUID();
    const bytes = crypto.getRandomValues(new Uint8Array(16));
    const hex = Array.from(bytes, v => v.toString(16).padStart(2, '0')).join('');
    return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join('-');
  }
  const compare = form.querySelector('[data-compare]');
  const fork = form.querySelector('[data-fork]');
  const note = form.querySelector('[data-fork-note]');
  const openFork = form.querySelector('[data-fork-link]');
  const compared = form.querySelector('[data-comparison]');
  const localText = () => field('Input.Title').value + '\n\n' + field('Input.Content').value;
  let forkId;
  compare?.addEventListener('click', async () => {
    compare.disabled = true;
    try {
      const latest = await request({
        handler: 'Compare', owner, draft: field('DraftId').value, source: field('SourceVersion').value
      });
      if (!latest) return;
      form.querySelector('[data-local-text]').textContent = localText();
      form.querySelector('[data-latest-label]').textContent = latest.label;
      form.querySelector('[data-latest-text]').textContent = (latest.title || '') + '\n\n' + (latest.content || '');
      compared.hidden = false;
      compare.textContent = '重新对照';
    } catch {
      note.textContent = '暂时无法读取最新文字，请保留本页，稍后再试。';
    } finally {
      compare.disabled = false;
    }
  });
  form.addEventListener('input', event => {
    if (!conflict || !compared || !event.target.name?.startsWith('Input.')) return;
    if (!compared.hidden) form.querySelector('[data-local-text]').textContent = localText();
    forkId = null;
    openFork.hidden = true;
    note.textContent = '';
  });
  fork?.addEventListener('click', async () => {
    if (!conflict || !own) return;
    const id = forkId ||= writeId();
    const data = new FormData();
    for (const name of ['__RequestVerificationToken', 'DraftId', 'EditorId', 'Input.Title', 'Input.Content', 'Input.MomentDate'])
      data.set(name, field(name).value);
    data.set('fork', id);
    fork.disabled = true;
    note.textContent = '正在另存文字…';
    try {
      const result = await request({ handler: 'Fork' }, data);
      if (!result?.path) {
        note.textContent = '未能另存，请核对登录和表单信息。';
        return;
      }
      openFork.href = result.path;
      openFork.hidden = false;
      note.textContent = forkId === id ? '已另存到我的草稿，原文不变。' : '点击时的文字已另存，此后修改还未保存。';
    } catch {
      note.textContent = '还未收到另存回执，请保留本页，稍后重试。';
    } finally {
      fork.disabled = false;
    }
  });
  async function write() {
    if (!navigator.onLine) { warn(offlineText, true); return false; }
    if ((unsynced || verifying || checking) && !await verify()) return false;
    if (!dirty || completed || conflict) return !dirty;
    state.textContent = '正在保存私人副本…';
    const data = new FormData(form);
    unsynced = { id: writeId(), version };
    data.set('WriteId', unsynced.id);
    const sent = unsynced;
    const result = await request({ handler: 'Autosave' }, data);
    if (!result) return false;
    if (result.revision !== revision() + 1) throw new Error();
    acknowledge(result.revision, sent.version);
    return true;
  }
  function save() {
    if (saving) return saving;
    if (!own || conflict || completed || uncertain || !dirty) return Promise.resolve(!dirty);
    clearTimeout(timer);
    let delay = 1500;
    saving = write().then(ok => {
      if (!ok) delay = 0;
      return ok;
    }).catch(() => {
      warn('副本结果尚未确认，请保留本页。稍后会核对保存进度。', true);
      delay = 15000;
      return false;
    }).finally(() => {
      saving = null;
      mark();
      if (dirty && !submitting && delay) schedule(document.hidden && delay === 1500 ? 0 : delay);
    });
    return saving;
  }
  function lock(value) {
    submitting = value;
    form.setAttribute('aria-busy', String(value));
    form.inert = value;
    form.querySelector('[data-review-dialog]').inert = value;
    mark();
  }
  // 串行化提交。先锁定用户意图，再等当前副本落库，等待过程中已发生的编辑也必须得到确认。
  async function submit(intent, later = false) {
    if (submitting || conflict || completed) return;
    lock(true);
    clearTimeout(timer);
    try {
      if (uncertain || verifying || checking) {
        const wasUnknown = uncertain;
        if (!await verify() || wasUnknown) return;
      }
      if (saving && !await saving) return;
      if (own && dirty && !await save()) return;
      if (conflict || completed || (own && dirty)) return;
      if (later) {
        leaving = true;
        location.assign(form.querySelector('[data-write-return]').href);
        return;
      }
      if (!navigator.onLine) { warn(offlineText, true); return; }
      state.textContent = '正在提交…';
      const data = new FormData(form);
      data.set('Intent', intent);
      if (intent === 'publish' || intent === 'update') data.set('ConfirmAudience', 'true');
      if (intent === 'withdraw') data.set('ConfirmWithdrawal', 'true');
      const response = await request({}, data);
      if (response?.complete) finish(response);
    } catch {
      uncertain = true;
      warn('提交结果未知。请保留本页，先核对提交回执。', true);
      await verify();
    } finally {
      lock(false);
    }
  }
  async function recheck() {
    if (submitting || conflict || completed) return;
    if (saving) await saving;
    if (await verify() && own && dirty) await save();
  }
  retry.addEventListener('click', recheck);
  form.addEventListener('input', changed);
  form.addEventListener('change', changed);
  // 脚本在慢网下可能比表单晚到，接管时一并识别已经输入的文字。
  const early = [...form.querySelectorAll('input[type=text], textarea')].find(e => e.value !== e.defaultValue);
  if (early) changed({ target: early });
  form.addEventListener('photo-pending', mark);
  window.addEventListener('online', recheck);
  window.addEventListener('offline', () => { if (dirty && !conflict) warn(offlineText, true); });
  const hide = () => {
    if (!submitting && !conflict && own && dirty) save();
    verifying = true;
  };
  window.addEventListener('pagehide', hide);
  window.addEventListener('pageshow', event => { if (event.persisted) recheck(); });
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) hide(); else if (verifying) recheck();
  });
  window.addEventListener('beforeunload', event => {
    if (guarded()) { event.preventDefault(); event.returnValue = true; }
  });
  document.addEventListener('click', async event => {
    if (!guarded() || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    const link = event.target.closest('a[href]');
    if (!link || link.target === '_blank' || link.hasAttribute('download') || link.hash && link.pathname === location.pathname) return;
    event.preventDefault();
    if (submitting) return;
    if (!pendingPhotos() && own && !uncertain && !conflict && await save() && !guarded()) {
      location.assign(link.href);
      return;
    }
    if (await window.storyConfirm({
      title: '离开编辑器？',
      text: pendingPhotos() ? '未插入的选图、上传队列和未保存的文字不会保留。已上传的群晖原片仍在。' :
        '尚未确认的修改可能丢失。已保存在站点的私人副本仍会保留。',
      cancel: '继续编辑', ok: '仍要离开', icon: 'circle-alert', tone: 'warning'
    })) { leaving = true; location.assign(link.href); }
  });
  form.writer = { submit, guarded, busy: () => submitting, stopped: () => conflict || completed };
  mark();

  const check = form.querySelector('[data-check-photos]');
  if (!check) return;
  const message = form.querySelector('[data-check-result]');
  const links = form.querySelector('[data-check-links]');
  function locate(url, index) {
    const text = field('Input.Content');
    const cover = field('Input.CoverUrl');
    const start = text.value.indexOf(url);
    if (start < 0 && cover.value !== url) return;
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'btn btn-ghost';
    button.textContent = cover.value === url ? '定位封面' : '定位异常照片 ' + index;
    button.addEventListener('click', () => {
      form.querySelector('[data-markdown-edit]').click();
      const target = cover.value === url ? cover : text;
      const pos = target.value.indexOf(url);
      if (pos < 0) { button.remove(); return; }
      if (target === cover) target.closest('label').classList.add('write-expanded');
      target.focus();
      target.setSelectionRange(pos, pos + url.length);
    });
    links.append(button);
  }
  check.addEventListener('click', async () => {
    check.disabled = true;
    links.replaceChildren();
    let offset = 0, total = 0, missing = 0;
    try {
      for (;;) {
        message.textContent = '正在检查缩略图，已检查 ' + total + ' 张…';
        const data = new FormData();
        data.set('momentId', check.dataset.checkPhotos);
        data.set('offset', offset);
        data.set('__RequestVerificationToken', field('__RequestVerificationToken').value);
        const response = await fetch('/admin/synology?handler=Check', { method: 'POST', body: data });
        if (!response.ok) throw new Error();
        const result = await response.json();
        total += result.checkedCount;
        for (const item of result.items) if (!item.available) locate(item.url, ++missing);
        if (!['ok', 'unavailable'].includes(result.status) || !result.items.length) {
          message.textContent = result.message;
          if (['reconnect', 'paused', 'unbound'].includes(result.status)) {
            const link = document.createElement('a');
            link.href = '/admin/account#synology';
            link.target = '_blank';
            link.rel = 'noopener';
            link.textContent = '前往账号设置';
            links.append(link);
          }
          return;
        }
        if (!result.hasMore) break;
        if (!(result.nextOffset > offset)) throw new Error();
        offset = result.nextOffset;
      }
      message.textContent = '共检查 ' + total + ' 张缩略图，' + (missing
        ? missing + ' 张暂时无法读取。请核对群晖中的原图、共享权限或索引，再重新选图。'
        : '全部可读。');
    } catch {
      message.textContent = '检查未完成，请确认站点登录和网络连接后再试。';
    } finally {
      check.disabled = false;
    }
  });
}());
