(function () {
  'use strict';

  const request = async (handler, params = {}, body = null, signal) => {
    const query = new URLSearchParams({ handler, ...params });
    const response = await fetch('/admin/synology?' + query, {
      method: body ? 'POST' : 'GET', body, signal, cache: 'no-store', redirect: 'error'
    });
    if (response.status === 429) throw new Error('尝试次数过多，请稍后再试。');
    const data = await response.json();
    if (!response.ok || data.error) throw new Error(data.error || '群晖暂时无法连接，请稍后重试。');
    return data;
  };

  const report = (node, error) => {
    node.textContent = error instanceof TypeError || error instanceof SyntaxError
      ? '请求失败，请检查网络或重新登录本站。' : error.message;
  };

  // 只有手动上传才查询目的相册。个人图库始终可选，不依赖相册列表。
  const albumField = document.querySelector('[data-upload-album]');
  let albumRequest;
  const loadAlbums = async (offset = 0) => {
    const select = albumField.querySelector('select');
    const next = albumField.querySelector('button');
    const hint = albumField.querySelector('small');
    if (!offset) select.length = 1;
    albumRequest?.abort();
    albumRequest = new AbortController();
    const signal = albumRequest.signal;
    next.hidden = true;
    hint.textContent = '正在查找未共享的自建相册…';
    try {
      const page = await request('UploadAlbums', { offset }, null, signal);
      if (signal.aborted) return;
      for (const item of page.items) select.add(new Option(item.name, item.id));
      hint.textContent = select.length > 1 || page.hasMore ? '' : '没有可用的未共享自建相册。';
      next.hidden = !page.hasMore;
      next.textContent = '加载更多相册';
      next.onclick = () => loadAlbums(page.nextOffset);
    } catch (error) {
      if (signal.aborted) return;
      report(hint, error);
      next.hidden = false;
      next.textContent = '重新读取相册';
      next.onclick = () => loadAlbums(offset);
    }
  };

  const sync = document.querySelector('[data-avatar-sync]');
  sync?.addEventListener('change', () => {
    document.querySelector('[data-sync-options]').hidden = !sync.checked;
    if (sync.checked) loadAlbums();
  });

  const accountPanel = document.getElementById('synology');
  if (accountPanel) {
    const status = accountPanel.querySelector('[data-account-status]');
    const retry = accountPanel.querySelector('[data-account-retry]');
    const bind = accountPanel.querySelector('[data-synology-bind]');
    const unbind = accountPanel.querySelector('[data-synology-unbind]');
    const forget = accountPanel.querySelector('[data-synology-forget]');
    const impact = accountPanel.querySelector('[data-account-impact]');
    const account = bind.elements.namedItem('account');
    const prompt = forget.dataset.confirm;
    let forgetToken;

    const update = async (form) => {
      retry.hidden = true;
      const buttons = accountPanel.querySelectorAll('button[type="submit"]');
      buttons.forEach(button => { button.disabled = true; });
      const body = form ? new FormData(form) : null;
      const action = !form ? 'Status' : form === bind ? 'Bind' : form === unbind ? 'Unbind' : 'Forget';
      if (form === forget) body.set('forgetToken', forgetToken);
      status.textContent = {
        Status: '正在检查绑定状态…', Bind: '正在验证群晖账号…',
        Unbind: '正在暂停访问…', Forget: '正在删除绑定…'
      }[action];

      try {
        const data = await request(action, {}, body);
        bind.hidden = false;
        unbind.hidden = !data.account || data.paused;
        forgetToken = data.forgetToken;
        forget.hidden = !data.account || !forgetToken;
        impact.hidden = !data.account;
        impact.textContent = '此绑定关联 ' + data.photoCount + ' 张照片，涉及 ' + data.momentCount + ' 篇日记。';
        forget.dataset.confirm = impact.textContent + prompt;
        account.value = data.account || '';
        account.readOnly = !!data.account;
        bind.querySelector('[data-bind-label]').textContent = !data.account ? '绑定账号'
          : data.paused ? '登录并恢复访问' : '重新登录群晖';
        status.textContent = data.account ? (data.paused ? '已暂停 · ' : '已绑定 · ') + data.account
          : (form ? '已永久删除绑定。' : '当前还没有绑定群晖账号。');
        if (data.warning) status.textContent += ' · ' + data.warning;
      } catch (error) {
        report(status, error);
        if (form === forget) forget.hidden = true;
        retry.hidden = form === bind;
      } finally {
        bind.elements.namedItem('password').value = '';
        bind.elements.namedItem('otp').value = '';
        buttons.forEach(button => { button.disabled = false; });
      }
    };

    if (window.isSecureContext) {
      [bind, unbind, forget].forEach(form => form.addEventListener('submit', event => {
        // 解绑复用后台的确认框，由 admin.js 在确认后再次提交。
        if (event.defaultPrevented) return;
        event.preventDefault();
        delete form.dataset.confirmed;
        update(form);
      }));
      retry.addEventListener('click', () => update());
      update();
    } else {
      status.textContent = '请通过 HTTPS 打开本站后再绑定群晖账号。';
    }
  }

  const dialog = document.getElementById('synology-picker');
  const open = document.querySelector('[data-synology-open]');
  if (!dialog || !open) return;

  const composer = open.closest('[data-markdown-composer]');
  const editor = composer?.querySelector('[data-markdown-editor]');
  const cover = composer?.querySelector('.markdown-cover-field input');
  const upload = dialog.querySelector('[data-picker-upload]');
  const file = upload?.querySelector('input[type="file"]');
  const confirmUpload = upload?.querySelector('[data-upload-confirm]');
  const uploadStatus = upload?.querySelector('[data-upload-status]');
  const queue = upload?.querySelector('[data-upload-queue]');
  const dates = dialog.querySelector('[data-picker-dates]');
  const day = dates?.querySelector('[data-picker-date]');
  const allDates = dates?.querySelector('[data-picker-all]');
  const tabs = dialog.querySelectorAll('[data-source]');
  const back = dialog.querySelector('[data-album-back]');
  const grid = dialog.querySelector('[data-picker-items]');
  const status = dialog.querySelector('[data-picker-status]');
  const more = dialog.querySelector('[data-picker-more]');
  const accountLink = dialog.querySelector('[data-bind-link]');
  const insert = dialog.querySelector('[data-select-insert]');
  const setCover = dialog.querySelector('[data-select-cover]');
  const clear = dialog.querySelector('[data-selection-clear]');
  const limit = 30;
  const selected = new Map();
  const ordered = () => [...selected.values()].sort((a, b) => a.order - b.order);
  let sequence = 0;
  let pending = [];
  let source, album, offset, controller;
  let caretKnown = false, uploading = false, all = false;

  editor?.addEventListener('focus', () => { caretKnown = true; });

  const refresh = () => {
    const ids = ordered().map(item => item.id);
    dialog.querySelectorAll('[data-photo-id]').forEach(button => {
      const rank = ids.indexOf(button.dataset.photoId);
      button.setAttribute('aria-pressed', String(rank !== -1));
      button.querySelector('.synology-number').textContent = rank === -1 ? '' : rank + 1;
    });
    dialog.querySelector('[data-selection-count]').textContent = '已选 ' + ids.length + ' 张';
    clear.hidden = !ids.length;
    insert.disabled = uploading || !ids.length;
    if (setCover) setCover.disabled = uploading || ids.length !== 1;
    if (upload && !uploading) {
      const available = limit - selected.size;
      upload.querySelector('.synology-file span').textContent = pending.length ? '重新选择本地照片' : '选择本地照片';
      confirmUpload.disabled = !pending.length || pending.length > available;
      confirmUpload.querySelector('span').textContent = pending.length
        ? '确认上传 ' + pending.length + ' 张原图' : '确认上传原图';
      if (pending.length) uploadStatus.textContent = pending.length > available
        ? '还能选择 ' + available + ' 张，请减少待上传图片或清空已选照片。' : '';
    }
  };

  const albumButton = item => {
    const button = dialog.querySelector('[data-album-template]').content.firstElementChild.cloneNode(true);
    button.querySelector('span').textContent = item.name;
    button.querySelector('small').textContent = item.count == null ? '' : item.count + ' 项';
    button.addEventListener('click', () => {
      album = item;
      back.querySelector('span').textContent = item.name;
      load();
      back.focus();
    });
    return button;
  };

  const photoButton = item => {
    const button = dialog.querySelector('[data-photo-template]').content.firstElementChild.cloneNode(true);
    const image = button.querySelector('img');
    button.title = item.name;
    button.setAttribute('aria-label', item.name);
    button.dataset.photoId = item.id;
    image.addEventListener('error', () => {
      if (!image.hasAttribute('src')) return;
      image.hidden = true;
      button.querySelector('.synology-failed').hidden = false;
    });
    if (window.ccPhotoLoader) image.dataset.photoSrc = item.thumbUrl;
    else image.src = item.thumbUrl;
    button.addEventListener('click', () => {
      if (selected.has(item.id)) selected.delete(item.id);
      else if (!composer || selected.size < limit) {
        if (!composer) selected.clear();
        selected.set(item.id, { id: item.id, token: item.token, order: ++sequence });
      }
      else {
        dialog.querySelector('[data-selection-count]').textContent = '最多选 30 张';
        return;
      }
      refresh();
    });
    return button;
  };

  const load = async (append = false) => {
    controller?.abort();
    controller = new AbortController();
    const signal = controller.signal;
    const albums = (source === 'albums' || source === 'shared') && !album;
    if (!append) {
      offset = 0;
      grid.replaceChildren();
      grid.parentElement.scrollTop = 0;
    }
    grid.classList.toggle('is-albums', albums);
    if (dates) {
      dates.hidden = source !== 'photos';
      allDates.setAttribute('aria-pressed', String(all));
    }
    back.hidden = !album;
    tabs.forEach(button => button.setAttribute('aria-pressed', String(button.dataset.source === source)));
    accountLink.hidden = more.hidden = true;
    if (upload) upload.hidden = source !== 'upload';
    if (!window.isSecureContext) {
      if (upload) upload.hidden = true;
      status.textContent = '请通过 HTTPS 打开本站后再使用群晖相册。';
      return;
    }
    if (source === 'upload') {
      status.textContent = '';
      if (!albumRequest) loadAlbums();
      refresh();
      return;
    }
    status.textContent = albums ? '正在读取相册…' : '正在读取照片…';
    try {
      const params = { offset };
      if (albums) params.shared = source === 'shared';
      else if (album) params.albumId = album.id;
      else if (day?.value && !all) params.date = day.value;
      const page = await request(albums ? 'Albums' : 'Photos', params, null, signal);
      if (signal.aborted) return;
      const buttons = page.items.map(albums ? albumButton : photoButton);
      grid.append(...buttons);
      refresh();
      offset = page.nextOffset ?? offset + page.items.length;
      more.hidden = !page.hasMore;
      more.textContent = '加载更多';
      status.textContent = grid.childElementCount || page.hasMore ? '' : albums ? '这里还没有相册。'
        : params.date ? '这一天没有照片，试试前后几天或“全部日期”。' : '这里还没有照片。';
      if (append && buttons.length) buttons[0].focus({ preventScroll: true });
    } catch (error) {
      if (signal.aborted) return;
      report(status, error);
      accountLink.hidden = more.hidden = false;
      more.textContent = '重试';
    }
  };

  const show = (initial) => {
    source = initial;
    album = null;
    if (day) {
      day.value = editor.form.elements.namedItem('Input.MomentDate').value;
      all = !day.value;
    }
    dialog.showModal();
    load();
  };
  open.addEventListener('click', () => show('photos'));
  composer?.querySelector('[data-synology-upload]').addEventListener('click', () => show('upload'));
  const filterDay = () => {
    all = !day.value;
    if (all) day.value = editor.form.elements.namedItem('Input.MomentDate').value;
    load();
  };
  day?.addEventListener('change', filterDay);
  dates?.querySelector('[data-picker-previous]').addEventListener('click', () => {
    day.stepDown();
    filterDay();
  });
  dates?.querySelector('[data-picker-next]').addEventListener('click', () => {
    day.stepUp();
    filterDay();
  });
  allDates?.addEventListener('click', () => {
    all = !all || !day.value;
    load();
  });
  tabs.forEach(button => button.addEventListener('click', () => {
    source = button.dataset.source;
    album = null;
    load();
  }));
  back.addEventListener('click', () => {
    album = null;
    load();
    dialog.querySelector('[aria-pressed="true"][data-source]').focus();
  });
  more.addEventListener('click', () => load(true));
  clear.addEventListener('click', () => {
    selected.clear();
    refresh();
    dialog.querySelector('[aria-pressed="true"][data-source]').focus();
  });
  const close = () => {
    dialog.close();
    controller?.abort();
    albumRequest?.abort();
    albumRequest = null;
    if (upload) {
      file.value = '';
      queue.replaceChildren();
      uploadStatus.textContent = '';
      pending = [];
    }
    grid.replaceChildren();
    selected.clear();
    refresh();
  };
  dialog.querySelector('[data-picker-close]').addEventListener('click', close);
  dialog.addEventListener('cancel', event => {
    event.preventDefault();
    if (!uploading) close();
  });

  const postBody = () => {
    const body = new FormData();
    body.append('__RequestVerificationToken', editor.form.elements.namedItem('__RequestVerificationToken').value);
    return body;
  };

  // 浏览器到本站的传输有字节进度；随后由本站转存群晖，需等接口确认。
  const sendOriginal = job => new Promise((resolve, reject) => {
    const body = postBody();
    body.append('file', job.file);
    if (job.albumId) body.append('albumId', job.albumId);
    const xhr = new XMLHttpRequest();
    xhr.open('POST', '/admin/synology?handler=Upload');
    xhr.responseType = 'json';
    xhr.upload.onprogress = event => {
      if (event.lengthComputable) job.progress.value = event.loaded * 100 / event.total;
    };
    xhr.upload.onload = () => {
      job.progress.removeAttribute('value');
      job.note.textContent = '正在存入群晖…';
    };
    const unknown = () => reject(new Error('上传结果未确认，请先检查群晖再决定是否重试。'));
    xhr.onerror = xhr.onabort = xhr.ontimeout = unknown;
    xhr.onload = () => {
      if (xhr.response?.error) reject(new Error(xhr.response.error));
      else if (xhr.status >= 200 && xhr.status < 300 && (xhr.response?.item || xhr.response?.message)) resolve(xhr.response);
      else unknown();
    };
    xhr.send(body);
  });

  const uploadOne = async job => {
    job.progress.hidden = false;
    job.progress.value = 0;
    job.note.textContent = '正在上传…';
    job.action.hidden = true;
    job.row.classList.remove('is-error');
    try {
      const { item, duplicate, partial, message } = await sendOriginal(job);
      job.file = null;
      job.note.textContent = message || (duplicate ? '群晖已有此照片，已跳过。'
        : partial ? '原图已上传，未确认加入相册。' : '原图已上传。');
      if (item) {
        if (!selected.has(item.id)) selected.set(item.id, { id: item.id, token: item.token, order: job.order });
        const button = photoButton(item);
        button.disabled = true;
        job.row.prepend(button);
      } else if (!duplicate) {
        job.note.textContent += '请稍后在“个人照片”中选择，无需重新上传。';
      }
    } catch (error) {
      report(job.note, error);
      job.row.classList.add('is-error');
      job.action.hidden = false;
      job.action.textContent = '重试';
      job.action.onclick = () => uploadBatch([job]);
      accountLink.hidden = false;
    } finally {
      job.progress.hidden = true;
    }
  };

  // 单文件串行传输。每个批次只发送明确确认的文件，失败后保留原序号供单张重试。
  const uploadBatch = async jobs => {
    if (uploading || !jobs.length) return;
    if (selected.size + jobs.length > limit) {
      uploadStatus.textContent = '最多选择 30 张，请先减少已选照片。';
      return;
    }
    uploading = true;
    const lock = value => dialog.querySelectorAll('button, input, select').forEach(control => {
      control.disabled = value;
    });
    lock(true);
    accountLink.hidden = true;
    try {
      for (const [index, job] of jobs.entries()) {
        uploadStatus.textContent = '正在上传第 ' + (index + 1) + ' / ' + jobs.length + ' 张';
        await uploadOne(job);
        refresh();
      }
      const failed = jobs.filter(job => job.file).length;
      uploadStatus.textContent = '已处理 ' + jobs.length + ' 张。' + (failed ? failed + ' 张未完成，可单独重试。' : '');
    } finally {
      uploading = false;
      lock(false);
      refresh();
    }
  };

  file?.addEventListener('change', () => {
    for (const job of pending) job.row.remove();
    pending = [];
    uploadStatus.textContent = '';
    for (const image of file.files) {
      const row = upload.querySelector('[data-upload-row]').content.firstElementChild.cloneNode(true);
      const note = row.querySelector('small');
      const action = row.querySelector('button');
      const progress = row.querySelector('progress');
      row.querySelector('strong').textContent = image.name;
      progress.setAttribute('aria-label', image.name + ' 上传进度');
      queue.append(row);
      const job = { file: image, row, note, progress, action };
      if (!image.size || image.size > 20 * 1024 * 1024) {
        job.file = null;
        row.classList.add('is-error');
        note.textContent = !image.size ? '文件为空，已跳过。' : '超过 20 MB，已跳过。';
      } else {
        pending.push(job);
        note.textContent = '待确认 · ' + (image.size / 1024 / 1024).toFixed(2) + ' MB';
      }
      action.hidden = false;
      action.textContent = '移除';
      action.onclick = () => {
        pending = pending.filter(item => item !== job);
        row.remove();
        if (!pending.length) uploadStatus.textContent = '';
        refresh();
      };
    }
    file.value = '';
    refresh();
  });
  confirmUpload?.addEventListener('click', () => {
    const jobs = pending;
    pending = [];
    for (const job of jobs) {
      job.order = ++sequence;
      job.albumId = upload.querySelector('select').value;
      job.note.textContent = '等待上传';
    }
    uploadBatch(jobs);
  });

  const choose = async (asCover) => {
    if (!composer) {
      const [{ token }] = selected.values();
      close();
      open.dispatchEvent(new CustomEvent('avatar-pick', { detail: token }));
      return;
    }
    const body = postBody();
    ordered().forEach(item => body.append('tokens', item.token));
    controller.abort();
    controller = new AbortController();
    const signal = controller.signal;
    const controls = dialog.querySelectorAll('button:not([data-picker-close]), input, select');
    controls.forEach(button => { button.disabled = true; });
    const action = asCover ? setCover : insert;
    const label = action.textContent;
    action.textContent = '处理中…';
    try {
      const { urls } = await request('Select', {}, body, signal);
      if (signal.aborted) return;
      close();
      if (asCover) {
        cover.value = urls[0];
        cover.dispatchEvent(new Event('input', { bubbles: true }));
        cover.focus();
      } else {
        const at = caretKnown ? editor.selectionEnd : editor.value.length;
        const markdown = urls.map(url => '![照片](' + url + ')').join('\n\n');
        const left = editor.value.slice(Math.max(0, at - 2), at);
        const right = editor.value.slice(at, at + 2);
        const before = !left || left === '\n\n' ? '' : (left.endsWith('\n') ? '\n' : '\n\n');
        const after = !right || right === '\n\n' ? '' : (right.startsWith('\n') ? '\n' : '\n\n');
        editor.setRangeText(before + markdown + after, at, at, 'end');
        editor.dispatchEvent(new Event('input', { bubbles: true }));
        composer.querySelector('[data-markdown-edit]').click();
      }
      composer.querySelector('[data-markdown-status]').textContent = asCover
        ? '已设为封面。' : '已插入 ' + urls.length + ' 张群晖照片。';
    } catch (error) {
      if (signal.aborted) return;
      report(status, error);
      accountLink.hidden = false;
      status.scrollIntoView({ block: 'nearest' });
    } finally {
      action.textContent = label;
      controls.forEach(button => { button.disabled = false; });
      refresh();
    }
  };

  insert.addEventListener('click', () => choose(false));
  setCover?.addEventListener('click', () => choose(true));
}());
