/* 只把副本发给本站。浏览器不持久化正文、访问密码或照片凭据。 */
(function () {
  'use strict';
  const form = document.querySelector('[data-moment-editor]');
  if (!form) return;
  const state = form.querySelector('[data-draft-state]');
  const field = name => form.elements.namedItem(name);
  const submit = form.querySelector('button[type="submit"]');
  if (state) {
    let dirty = false, inFlight = null, submitting = false, conflict = false, timer;
    const schedule = () => {
      clearTimeout(timer);
      timer = setTimeout(save, 1500);
    };
    const changed = () => {
      dirty = true;
      if (conflict || submitting) return;
      state.textContent = navigator.onLine ? '修改待保存…' : '网络已断开，请保留本页。联网后会重试。';
      schedule();
    };
    const save = () => {
      if (!dirty || inFlight || submitting || conflict || !navigator.onLine) return;
      dirty = false;
      state.textContent = '正在保存私人副本…';
      let failed = false;
      const data = new FormData(form);
      const url = new URL(location.pathname, location.origin);
      url.searchParams.set('handler', 'Autosave');
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), 20000);
      inFlight = fetch(url, {
        method: 'POST', body: data, cache: 'no-store', signal: controller.signal,
        keepalive: document.hidden && new Blob([...data.values()]).size < 56000
      }).then(async response => {
        if (response.status === 409) {
          conflict = true;
          submit.disabled = true;
          state.textContent = '另一处已更改记录或副本。为避免覆盖，已暂停保存，请先复制改动，再打开最新记录。';
          return;
        }
        if (!response.ok) throw new Error();
        const result = await response.json();
        if (result.revision !== Number(field('DraftRevision').value) + 1) throw new Error();
        field('DraftRevision').value = result.revision;
        if (result.revision === 1) {
          const resume = new URL(location.href);
          resume.searchParams.set('resume', field('DraftId').value);
          history.replaceState(history.state, '', resume);
        }
        if (!dirty) {
          form.dispatchEvent(new Event('draft-saved'));
          state.textContent = '私人副本已自动保存 · ' + new Date().toLocaleTimeString('zh-CN', { hour: '2-digit', minute: '2-digit' });
        }
      }).catch(() => {
        failed = true;
        dirty = true;
        state.textContent = '副本尚未保存，请保留本页并检查网络或登录状态。';
        clearTimeout(timer);
        timer = setTimeout(save, 15000);
      }).finally(() => {
        clearTimeout(timeout);
        inFlight = null;
        if (!failed && dirty && !conflict) {
          if (document.hidden) save();
          else schedule();
        }
      });
    };
    form.addEventListener('input', changed);
    form.addEventListener('change', changed);
    window.addEventListener('offline', () => {
      if (dirty && !conflict) state.textContent = '网络已断开，请保留本页。联网后会重试。';
    });
    window.addEventListener('online', save);
    window.addEventListener('pagehide', save);
    document.addEventListener('visibilitychange', () => { if (document.hidden) save(); });
    form.addEventListener('submit', async event => {
      if (submitting || conflict || inFlight) {
        event.preventDefault();
        event.stopImmediatePropagation();
        if (submitting || conflict) return;
        submitting = true;
        await inFlight;
        submitting = false;
        if (!conflict) form.requestSubmit(submit);
        return;
      }
      submitting = true;
      clearTimeout(timer);
    }, true);
    window.addEventListener('pageshow', event => {
      if (event.persisted && submitting) location.replace('/admin/moments');
    });
  }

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
