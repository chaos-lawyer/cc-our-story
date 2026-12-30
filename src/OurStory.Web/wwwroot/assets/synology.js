(function () {
  'use strict';

  const request = async (handler, params = {}, body = null, signal) => {
    const query = new URLSearchParams({ handler, ...params });
    const transfer = new AbortController();
    const cancel = () => transfer.abort();
    signal?.addEventListener('abort', cancel, { once: true });
    const timer = setTimeout(cancel, 45000);
    try {
      const response = await fetch('/admin/synology?' + query, {
        method: body ? 'POST' : 'GET', body, signal: transfer.signal, cache: 'no-store', redirect: 'error'
      });
      if (response.status === 429) throw new Error('尝试次数过多，请稍后再试。');
      const data = await response.json();
      if (!response.ok || data.error) throw Object.assign(new Error(data.error || '群晖暂时无法连接，请稍后重试。'), { expired: data.expired });
      return data;
    } catch (error) {
      if (transfer.signal.aborted && !signal?.aborted) throw new Error('请求超时，请检查网络并核对操作结果。');
      throw error;
    } finally {
      clearTimeout(timer);
      signal?.removeEventListener('abort', cancel);
    }
  };

  const messageFor = error => error instanceof TypeError || error instanceof SyntaxError
    ? '请求失败，请检查网络或重新登录本站。' : error.message;
  const report = (node, error) => { node.textContent = messageFor(error); };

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
        impact.textContent = '此绑定关联 ' + data.photoCount + ' 张照片，涉及 ' + data.momentCount + ' 篇日记。'
          + (data.videoCount ? '另有 ' + data.videoCount + ' 个故事集短视频引用。' : '');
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
  const cover = editor?.form.elements.namedItem('Input.CoverUrl') || composer?.querySelector('.markdown-cover-field input');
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
  const enhanced = dialog.dataset.enhanced === '1';
  const pickerAccount = dialog.querySelector('[data-picker-account]');
  const tray = dialog.querySelector('.picker-tray');
  const thumbs = tray?.querySelector('.picker-thumbs');
  const zoom = document.getElementById('picker-zoom');
  const controls = upload?.querySelector('[data-transfer-controls]');
  const pause = controls?.querySelector('[data-transfer-pause]');
  const stop = controls?.querySelector('[data-transfer-stop]');
  const albumField = document.querySelector('[data-upload-album]');
  const targetAlbum = albumField.querySelector('select');
  const albumMore = albumField.querySelector('[data-album-more]');
  const albumRefresh = albumField.querySelector('[data-album-refresh]');
  const albumSave = albumField.querySelector('[data-album-save]');
  const albumHint = albumField.querySelector('small');
  let albumRequest, defaultAlbum, albumBusy = false;
  const count = dialog.querySelector('[data-selection-count]');
  const limit = editor ? 30 : 1;
  const selected = new Map();
  const ordered = () => [...selected.values()].sort((a, b) => a.order - b.order);
  const jobs = [];
  const sources = new Map();
  const scroll = grid.parentElement;
  const owner = Number(dialog.dataset.owner);
  let sequence = 0, activeId, coverId, dragId;
  let source = 'photos', album, offset = 0, controller, viewKey;
  let scope, account, verified = false, opened = false, previousDate;
  let uploading = false, sending = false, all = false, command, cursor;
  let previewItem;

  // 打开选图窗前记下插入点。返回时保留用户选择的正文，不覆盖已有文字。
  const rememberCursor = () => { cursor = [editor.selectionStart, editor.selectionEnd]; };
  ['focus', 'select', 'blur'].forEach(type => editor?.addEventListener(type, rememberCursor));
  const pendingJobs = () => jobs.filter(job => job.state === 'pending');
  const waiting = () => jobs.filter(job => job.state === 'waiting');
  const remaining = () => jobs.filter(job => !['selected', 'removed', 'invalid'].includes(job.state));
  const publishProgress = () => {
    if (!editor) return;
    editor.form.dataset.photoPending = String(selected.size + remaining().length);
    editor.form.dataset.photoBusy = uploading || sending ? '1' : '0';
    editor.form.dispatchEvent(new Event('photo-pending'));
  };

  const selectionName = () => ordered().findIndex(value => value.id === activeId);
  const updateTray = () => {
    if (!tray) return;
    tray.hidden = !selected.size;
    if (!selected.has(activeId)) activeId = ordered().at(-1)?.id;
    const existing = new Map([...thumbs.children].map(button => [button.dataset.id, button]));
    const ids = ordered();
    ids.forEach((item, index) => {
      let button = existing.get(item.id);
      if (!button) {
        button = document.createElement('button');
        button.type = 'button';
        button.dataset.id = item.id;
        const preview = document.createElement('img');
        preview.alt = '';
        setThumb(preview, item);
        button.append(preview, document.createElement('span'));
        button.addEventListener('click', () => { activeId = item.id; updateTray(); });
        button.draggable = true;
        button.addEventListener('dragstart', event => {
          dragId = item.id;
          event.dataTransfer.effectAllowed = 'move';
          event.dataTransfer.setData('text/plain', 'photo');
        });
        button.addEventListener('dragover', event => { if (dragId) event.preventDefault(); });
        button.addEventListener('dragend', () => { dragId = null; });
        button.addEventListener('drop', event => {
          if (!dragId) return;
          event.preventDefault();
          move(dragId, item.id);
          dragId = null;
        });
      }
      existing.delete(item.id);
      const label = (index + 1) + (item.id === coverId ? ' 封面' : '');
      button.querySelector('span').textContent = label;
      button.setAttribute('aria-label', '第 ' + label + ' 张，' + item.name);
      button.setAttribute('aria-pressed', String(item.id === activeId));
      if (thumbs.children[index] !== button) thumbs.insertBefore(button, thumbs.children[index] || null);
    });
    existing.forEach(button => button.remove());
    const pos = selectionName();
    tray.querySelector('[data-order=earlier]').disabled = pos < 1 || sending || uploading;
    tray.querySelector('[data-order=later]').disabled = pos === ids.length - 1 || sending || uploading;
    const tag = tray.querySelector('[data-order=cover]');
    tag.setAttribute('aria-pressed', String(!!activeId && activeId === coverId));
    tag.textContent = activeId && activeId === coverId ? '取消封面' : '设为封面';
    if (pos >= 0 && dialog.open) {
      const button = thumbs.children[pos];
      const delta = button.getBoundingClientRect().left - thumbs.getBoundingClientRect().left;
      if (delta < 0 || delta + button.offsetWidth > thumbs.clientWidth) thumbs.scrollLeft += delta;
    }
  };
  function move(id, destination) {
    if (uploading || sending || id === destination) return;
    const list = ordered();
    const slots = list.map(item => item.order);
    const from = list.findIndex(item => item.id === id);
    const to = list.findIndex(item => item.id === destination);
    if (from < 0 || to < 0) return;
    list.splice(to, 0, ...list.splice(from, 1));
    list.forEach((item, i) => { item.order = slots[i]; });
    activeId = id;
    refresh();
    thumbs.querySelector('[aria-pressed=true]')?.focus({ preventScroll: true });
  }
  tray?.addEventListener('click', event => {
    if (uploading || sending) return;
    const action = event.target.dataset.order;
    if (!action || !activeId) return;
    if (action === 'remove') deselect(activeId);
    else if (action === 'cover') coverId = activeId === coverId ? null : activeId;
    else return move(activeId, ordered()[selectionName() + (action === 'earlier' ? -1 : 1)]?.id);
    refresh();
    if (action === 'remove' && !selected.size) tabs[0].focus();
  });

  function refresh() {
    const ids = ordered().map(item => item.id);
    dialog.querySelectorAll('[data-photo-id]').forEach(button => {
      const rank = ids.indexOf(button.dataset.photoId);
      button.setAttribute('aria-pressed', String(rank !== -1));
      button.querySelector('.synology-number').textContent = rank === -1 ? '' : rank + 1;
    });
    if (!selected.has(coverId)) coverId = null;
    count.textContent = '已选 ' + ids.length + '/' + limit;
    clear.hidden = !ids.length && !jobs.length;
    insert.disabled = !verified || uploading || sending || !ids.length;
    if (editor && !sending) insert.textContent = ids.length ? '插入 ' + ids.length + ' 张' : '插入正文';
    if (setCover) setCover.disabled = !verified || uploading || sending || !ids.length || (ids.length > 1 && !coverId);
    updateTray();
    if (upload) {
      const pending = pendingJobs();
      const available = limit - selected.size;
      const valid = pending.length > 0 && pending.length <= available;
      const size = pending.reduce((sum, job) => sum + job.file.size, 0) / 1048576;
      const destination = targetAlbum.selectedOptions[0]?.textContent || '请选择目标相册';
      upload.querySelector('[data-upload-target]').textContent = !pending.length ? ''
        : account + ' · ' + destination + ' · ' + pending.length + ' 张，共 ' + size.toFixed(2) + ' MB';
      upload.querySelector('.synology-file span').textContent = pending.length ? '继续添加本地照片' : '选择本地照片';
      confirmUpload.disabled = !verified || uploading || !valid || !!waiting().length ||
        albumBusy || !albumRequest || targetAlbum.selectedIndex < 0;
      confirmUpload.querySelector('span').textContent = pending.length
        ? '确认上传 ' + pending.length + ' 张原图' : '确认上传原图';
      if (pending.length > available) uploadStatus.textContent = '还能选择 ' + available + ' 张，请先减少待传或已选照片。';
      controls.hidden = !(uploading || waiting().length);
      pause.textContent = uploading ? (command === 'pause' ? '等待本张完成' : '传完这张后暂停') : '继续上传';
      pause.disabled = !!command || !verified;
      stop.disabled = command === 'stop';
    }
    publishProgress();
  }

  const deselect = id => {
    selected.delete(id);
    for (const job of jobs) {
      if (job.item?.id === id && job.state === 'selected') job.state = 'removed';
    }
  };
  const toggle = item => {
    if (uploading || sending || !verified) return;
    if (selected.has(item.id)) deselect(item.id);
    else {
      if (!editor) selected.clear();
      if (selected.size >= limit) {
        count.textContent = '最多选 ' + limit + ' 张';
        return;
      }
      selected.set(item.id, { ...item, order: ++sequence });
      activeId = item.id;
    }
    refresh();
  };
  const albumButton = item => {
    const button = dialog.querySelector('[data-album-template]').content.firstElementChild.cloneNode(true);
    button.querySelector('span').textContent = item.name;
    button.querySelector('small').textContent = item.count == null ? '' : item.count + ' 项';
    button.addEventListener('click', () => {
      album = item;
      load();
      back.focus();
    });
    return button;
  };
  const setThumb = (image, item) => {
    if (window.ccPhotoLoader) image.dataset.photoSrc = item.thumbUrl;
    else image.src = item.thumbUrl;
  };
  const closeZoom = () => {
    if (!zoom?.open) return;
    zoom.close();
    zoom.querySelector('img').removeAttribute('src');
    zoom.querySelector('img').alt = '';
    zoom.querySelector('p').textContent = '';
    previewItem = null;
    window.storyLayers?.close(zoom);
  };
  const showZoom = (item, trigger) => {
    previewItem = item;
    const image = zoom.querySelector('img');
    const note = zoom.querySelector('p');
    note.textContent = '正在读取预览…';
    image.alt = item.name;
    image.onload = () => { if (item === previewItem) note.textContent = item.name; };
    image.onerror = () => { if (item === previewItem) note.textContent = '预览暂不可用，请重新读取或检查群晖绑定。'; };
    image.src = '/admin/synology?handler=Preview&token=' + encodeURIComponent(item.token);
    zoom.querySelector('[data-zoom-select]').textContent = selected.has(item.id) ? '取消选中' : '选中照片';
    zoom.showModal();
    window.storyLayers?.open(zoom, closeZoom, trigger);
  };
  zoom?.addEventListener('cancel', event => { event.preventDefault(); closeZoom(); });
  zoom?.querySelector('[data-zoom-close]').addEventListener('click', closeZoom);
  zoom?.querySelector('[data-zoom-select]').addEventListener('click', () => {
    if (previewItem) toggle(previewItem);
    closeZoom();
  });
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
    setThumb(image, item);
    button.addEventListener('click', () => toggle(item));
    return button;
  };
  const tile = item => {
    if (!zoom) return photoButton(item);
    const card = document.createElement('div');
    card.className = 'synology-card';
    const preview = document.createElement('button');
    preview.type = 'button';
    preview.className = 'picker-preview';
    preview.setAttribute('aria-label', '预览 ' + item.name);
    const text = document.createElement('span');
    text.textContent = '预览';
    preview.append(text);
    preview.addEventListener('click', () => showZoom(item, preview));
    card.append(photoButton(item), preview);
    return card;
  };
  // 每项保存滚动位置和已取到的分页结果。仅保存在当前编辑器内存，不写浏览器存储。
  const rememberView = () => {
    if (viewKey && sources.has(viewKey)) sources.get(viewKey).top = scroll.scrollTop;
  };
  // 只缓存最近访问的来源和日期，避免连续翻日时无限保存缩略图凭据。已选项单独保留。
  const cacheView = cache => {
    sources.delete(viewKey);
    sources.set(viewKey, cache);
    if (sources.size > 12) sources.delete(sources.keys().next().value);
  };
  const keyForSource = () => source + '/' + (album?.id || (source === 'photos' && !all ? day?.value : ''));
  const settingsError = message => {
    verified = false;
    accountLink.hidden = false;
    if (upload) upload.hidden = true;
    status.textContent = message;
    more.hidden = false;
    more.textContent = '重新检查绑定';
    refresh();
  };
  const load = async (append = false, force = false) => {
    if (uploading || sending) return;
    controller?.abort();
    controller = new AbortController();
    const signal = controller.signal;
    if (!append) {
      rememberView();
      viewKey = keyForSource();
      offset = 0;
      grid.replaceChildren();
      scroll.scrollTop = 0;
    }
    const albums = (source === 'albums' || source === 'shared') && !album;
    grid.classList.toggle('is-albums', albums);
    if (dates) {
      dates.hidden = source !== 'photos';
      allDates.setAttribute('aria-pressed', String(all));
    }
    back.hidden = !album;
    back.querySelector('span').textContent = album?.name || '';
    tabs.forEach(button => button.setAttribute('aria-pressed', String(button.dataset.source === source)));
    accountLink.hidden = more.hidden = true;
    if (upload) upload.hidden = source !== 'upload';
    status.textContent = '正在检查群晖绑定…';
    if (!window.isSecureContext) {
      settingsError('请通过 HTTPS 打开本站后再使用群晖相册。');
      return;
    }
    try {
      if (!verified || force) {
        const info = await request('Picker', {}, null, signal);
        if (signal.aborted) return;
        if (owner !== info.user || (scope && scope !== info.scope)) {
          resetSelection();
          scope = null;
          if (owner !== info.user) {
            pickerAccount.textContent = '站内账号已切换';
            settingsError('站内身份已变更，已清除本页的选图，请返回原账号后再编辑。');
            return;
          }
          pickerAccount.textContent = info.account || '未绑定';
          settingsError(info.warning || '群晖会话已变更，已清除旧选择，请核对个人空间后重新选择。');
          return;
        }
        account = info.account;
        pickerAccount.textContent = account ? '群晖账号 ' + account : '未绑定';
        if (!info.scope) { settingsError(info.warning || '请先绑定群晖。'); return; }
        scope = info.scope;
        verified = true;
      }
      refresh();
      status.textContent = '';
      let cache = sources.get(viewKey);
      if (source === 'upload') {
        if (!albumRequest) loadAlbums();
        cacheView(cache || { top: 0 });
        scroll.scrollTop = cache?.top || 0;
        return;
      }
      if (!append && cache && cache.expires > Date.now() && !force) {
        cacheView(cache);
        grid.append(...cache.items.map(albums ? albumButton : tile));
        offset = cache.offset;
        more.hidden = !cache.hasMore;
        more.textContent = '加载更多';
        status.textContent = cache.message;
        refresh();
        scroll.scrollTop = cache.top;
        return;
      }
      status.textContent = albums ? '正在读取相册…' : '正在读取照片…';
      const params = { offset };
      if (albums) params.shared = source === 'shared';
      else if (album) params.albumId = album.id;
      else if (day?.value && !all) params.date = day.value;
      const page = await request(albums ? 'Albums' : 'Photos', params, null, signal);
      if (signal.aborted) return;
      const buttons = page.items.map(albums ? albumButton : tile);
      grid.append(...buttons);
      refresh();
      offset = page.nextOffset ?? offset + page.items.length;
      more.hidden = !page.hasMore;
      more.textContent = '加载更多';
      status.textContent = grid.childElementCount || page.hasMore ? '' : albums ? '这里还没有相册。'
        : params.date ? '这一天没有照片，试试前后几天或“全部日期”。' : '这里还没有照片。';
      if (!cache || !append) cache = { items: [], top: 0, expires: Date.now() + 10 * 60 * 1000 };
      cache.items.push(...page.items);
      Object.assign(cache, { offset, hasMore: page.hasMore, message: status.textContent });
      cacheView(cache);
      if (append && buttons.length) (buttons[0].querySelector('button') || buttons[0]).focus({ preventScroll: true });
    } catch (error) {
      if (signal.aborted) return;
      if (!verified || error.expired) settingsError(messageFor(error) || '绑定已过期，请重新登录群晖。');
      else {
        report(status, error);
        accountLink.hidden = more.hidden = false;
        more.textContent = '重试';
      }
    }
  };
  const show = (initial, trigger) => {
    if (dialog.open) return;
    const date = editor?.form.elements.namedItem('Input.MomentDate')?.value;
    if (!opened || !editor || !enhanced) {
      source = initial;
      album = null;
    } else if (initial === 'upload') {
      source = initial;
      album = null;
    }
    if (day && (!opened || date !== previousDate)) {
      day.value = previousDate = date || '';
      all = !day.value;
    }
    opened = true;
    verified = false;
    dialog.showModal();
    window.storyLayers?.open(dialog, close, trigger);
    refresh();
    load();
  };
  open.addEventListener('click', () => show('photos', open));
  const uploadTrigger = composer?.querySelector('[data-synology-upload]');
  uploadTrigger?.addEventListener('click', () => show('upload', uploadTrigger));
  const filterDay = () => {
    all = !day.value;
    if (all) day.value = previousDate || '';
    load();
  };
  day?.addEventListener('change', filterDay);
  dates?.querySelector('[data-picker-previous]').addEventListener('click', () => {
    day.stepDown(); filterDay();
  });
  dates?.querySelector('[data-picker-next]').addEventListener('click', () => {
    day.stepUp(); filterDay();
  });
  allDates?.addEventListener('click', () => { all = !all || !day.value; load(); });
  const albumPositions = new Map();
  const switchTo = next => {
    if (source === 'albums' || source === 'shared') albumPositions.set(source, album);
    source = next;
    album = albumPositions.get(next);
    load();
  };
  tabs.forEach(button => button.addEventListener('click', () => switchTo(button.dataset.source)));
  back.addEventListener('click', () => {
    album = null;
    load();
    dialog.querySelector('[aria-pressed="true"][data-source]').focus();
  });
  more.addEventListener('click', () => load(verified && !!offset, !verified));
  const resetSelection = () => {
    albumRequest?.abort();
    albumRequest = null;
    defaultAlbum = undefined;
    albumBusy = false;
    sources.clear();
    albumPositions.clear();
    if (upload) {
      file.value = '';
      queue.replaceChildren();
      uploadStatus.textContent = '';
      targetAlbum.length = 1;
      targetAlbum.selectedIndex = 0;
      albumHint.textContent = '';
      albumMore.hidden = albumSave.hidden = true;
      jobs.length = 0;
    }
    selected.clear();
    activeId = coverId = album = viewKey = null;
    sequence = 0;
    opened = false;
    refresh();
  };
  clear.addEventListener('click', () => {
    if (!confirm('放弃本次选图和待传文件？已上传到群晖的原图会保留。')) return;
    resetSelection();
    source = 'photos';
    load();
    tabs[0].focus();
  });
  editor?.form.addEventListener('photo-exclude', () => {
    if (!uploading && !sending) resetSelection();
  });
  const close = () => {
    if (uploading || sending) {
      if (uploading) {
        command = 'pause';
        uploadStatus.textContent = '正在等本张传输结束，暂停后可收起。';
        refresh();
      }
      return false;
    }
    if (!dialog.open) return;
    rememberView();
    dialog.close();
    window.storyLayers?.close(dialog);
    controller?.abort();
    grid.replaceChildren();
    viewKey = null;
    if (!editor) resetSelection();
    if (editor && (selected.size || remaining().length)) {
      composer.querySelector('[data-markdown-status]').textContent = '还有照片未处理。未插入的选择仅留在本页，已上传的原图留在群晖个人空间。';
    }
  };
  dialog.querySelector('[data-picker-close]').addEventListener('click', close);
  dialog.addEventListener('cancel', event => { event.preventDefault(); close(); });
  window.addEventListener('pagehide', () => {
    if (uploading) command = 'stop';
    controller?.abort();
    closeZoom();
    grid.replaceChildren();
    if (!uploading && !sending) resetSelection();
  });
  // 从账号页或另一应用回到选图器时先复核绑定，切换账号后绝不继续派发旧队列。
  document.addEventListener('visibilitychange', () => {
    if (!dialog.open || sending) return;
    if (document.hidden) {
      if (uploading) command = 'pause';
      return;
    }
    if (!uploading) {
      closeZoom();
      verified = false;
      load();
    }
  });
  const postBody = () => {
    const body = new FormData();
    body.append('__RequestVerificationToken', editor.form.elements.namedItem('__RequestVerificationToken').value);
    return body;
  };

  // 日记默认只负责预选，每次提交的仍是用户在本批确认的实际目的地。头像始终单独选择。
  const albumSelection = () => {
    if (albumSave) {
      albumSave.hidden = defaultAlbum === undefined || targetAlbum.selectedIndex < 0 || targetAlbum.value === defaultAlbum;
      albumSave.textContent = targetAlbum.value ? '设为日记默认' : '清除日记默认';
    }
    if (targetAlbum.selectedIndex < 0) {
      albumHint.textContent = '原相册已不可用，请重新选择目标相册或仅存入个人图库。';
    } else if (defaultAlbum && targetAlbum.value === defaultAlbum) {
      albumHint.textContent = '已设为我的日记默认相册，所有设备生效。';
    } else {
      albumHint.textContent = '只列出自己未共享的手动相册。在群晖新建后可点「刷新相册」。';
    }
    if (upload) refresh();
  };
  const setAlbumBusy = busy => {
    albumBusy = busy;
    for (const node of albumField.querySelectorAll('button, select')) node.disabled = busy;
    if (upload) refresh();
  };
  const loadAlbums = async (offset = 0, previous) => {
    albumRequest?.abort();
    albumRequest = new AbortController();
    const signal = albumRequest.signal;
    setAlbumBusy(true);
    albumMore.hidden = true;
    albumHint.textContent = '正在查找未共享的手动相册…';
    if (!offset) {
      targetAlbum.length = 1;
      defaultAlbum = undefined;
      if (albumSave) albumSave.hidden = true;
    }
    try {
      const page = await request('UploadAlbums', { offset, diary: !!upload }, null, signal);
      if (signal.aborted) return;
      if (upload && page.scope !== scope) throw new Error('群晖绑定已变更，请重新打开选图窗口。');
      // 默认相册可能被提前放到第一页，后续分页按编号去重。
      const selection = targetAlbum.selectedIndex;
      const seen = new Set([...targetAlbum.options].map(option => option.value));
      for (const item of page.items) {
        const id = String(item.id);
        if (seen.has(id)) continue;
        seen.add(id);
        targetAlbum.add(new Option(item.name, id));
      }
      if (!offset) {
        defaultAlbum = String(page.defaultAlbumId ?? '');
        targetAlbum.value = previous ?? defaultAlbum;
      } else {
        // 追加选项时浏览器会自动选中首项。失效后仍须用户主动重选。
        targetAlbum.selectedIndex = selection;
      }
      albumMore.hidden = !page.hasMore;
      albumMore.textContent = '加载更多相册';
      albumMore.onclick = () => loadAlbums(page.nextOffset);
      albumSelection();
    } catch (error) {
      if (signal.aborted) return;
      if (!offset && (upload || previous)) targetAlbum.selectedIndex = -1;
      albumHint.textContent = messageFor(error) + (offset ? '' : ' 可刷新相册或手动选择仅存入个人图库。');
      if (offset) {
        albumMore.hidden = false;
        albumMore.textContent = '重新加载本页';
        albumMore.onclick = () => loadAlbums(offset);
      }
    } finally {
      if (!signal.aborted) setAlbumBusy(false);
    }
  };
  targetAlbum.addEventListener('change', albumSelection);
  albumRefresh.addEventListener('click', () => {
    const previous = targetAlbum.selectedIndex < 0 || targetAlbum.value === defaultAlbum ? undefined : targetAlbum.value;
    loadAlbums(0, previous);
  });
  albumSave?.addEventListener('click', async () => {
    if (!verified || albumBusy || targetAlbum.selectedIndex < 0) return;
    const body = postBody();
    body.set('scope', scope);
    body.set('albumId', targetAlbum.value);
    const signal = albumRequest.signal;
    setAlbumBusy(true);
    albumHint.textContent = '正在保存日记默认设置…';
    try {
      const result = await request('DefaultAlbum', {}, body, signal);
      if (signal.aborted) return;
      defaultAlbum = String(result.defaultAlbumId ?? '');
      albumSelection();
      if (!defaultAlbum) albumHint.textContent = '已清除默认相册，日记原图默认仅存入个人图库。';
    } catch (error) {
      if (!signal.aborted) report(albumHint, error);
    } finally {
      if (!signal.aborted) setAlbumBusy(false);
    }
  });
  const sync = document.querySelector('[data-avatar-sync]');
  sync?.addEventListener('change', () => {
    document.querySelector('[data-sync-options]').hidden = !sync.checked;
    if (sync.checked) loadAlbums();
  });

  // 进度只表示原图到了本站，必须等群晖回执才能标为入库。
  const sendOriginal = job => new Promise((resolve, reject) => {
    const body = postBody();
    body.append('file', job.file);
    body.append('scope', job.scope);
    if (job.albumId) body.append('albumId', job.albumId);
    const xhr = new XMLHttpRequest();
    xhr.open('POST', '/admin/synology?handler=Upload');
    xhr.responseType = 'json';
    xhr.timeout = 180000;
    xhr.upload.onprogress = event => {
      if (event.lengthComputable) job.progress.value = event.loaded * 100 / event.total;
    };
    xhr.upload.onload = () => {
      job.progress.removeAttribute('value');
      job.note.textContent = '正在存入群晖…';
    };
    const unknown = () => reject(Object.assign(new Error('上传结果未确认，请先检查群晖个人空间，再决定是否重试。'), { unconfirmed: true }));
    xhr.onerror = xhr.onabort = xhr.ontimeout = unknown;
    xhr.onload = () => {
      if (xhr.response?.error) reject(Object.assign(new Error(xhr.response.error), xhr.response));
      else if (xhr.status >= 200 && xhr.status < 300 && (xhr.response?.item || xhr.response?.message)) resolve(xhr.response);
      else unknown();
    };
    xhr.send(body);
  });
  const uploadOne = async job => {
    job.state = 'sending';
    job.progress.hidden = false;
    job.progress.value = 0;
    job.note.textContent = '正在发往本站…';
    job.action.hidden = true;
    job.row.classList.remove('is-error');
    try {
      const { item, duplicate, partial, message } = await sendOriginal(job);
      job.file = null;
      job.note.textContent = message || (duplicate ? '群晖已有此照片，已跳过。'
        : partial ? '原图已上传，未确认加入相册。' : '原图已上传。');
      if (editor && !duplicate) job.note.textContent += ' 已传到我的群晖个人空间。插入日记并发布后，对方才能在这里看到。';
      sources.clear();
      if (item) {
        job.item = item;
        job.state = 'selected';
        if (!selected.has(item.id)) selected.set(item.id, { ...item, order: job.order });
        activeId = item.id;
        job.row.prepend(photoButton(item));
      } else {
        // 防重回执只说明存在同一文件，不能据此为编辑器授权或添加相册。
        job.state = 'verify';
        job.action.hidden = false;
        job.action.textContent = '去个人照片核对';
        job.action.onclick = () => { all = true; switchTo('photos'); };
      }
    } catch (error) {
      report(job.note, error);
      job.state = error.unconfirmed ? 'unknown' : 'failed';
      job.row.classList.add('is-error');
      job.action.hidden = false;
      job.action.textContent = error.unconfirmed ? '核对后重试' : '重试';
      job.action.onclick = () => {
        if (job.state === 'unknown' && !confirm('已核对群晖个人空间和所选相册，确认需要重试吗？请勿重复上传已入库原图。')) return;
        if (confirm('重新上传到 ' + account + ' · ' + job.destination + '？')) uploadBatch([job]);
      };
      if (error.unconfirmed || error.expired || error.offline) command = 'pause';
      accountLink.hidden = false;
    } finally {
      job.progress.hidden = true;
    }
  };
  const stopWaiting = () => {
    for (const job of waiting()) {
      job.state = 'pending';
      job.note.textContent = '已停止，尚未发送。可移除或重新确认。';
    }
    uploadStatus.textContent = '已停止后续文件，已上传的原图保留在群晖。';
  };
  const lock = value => {
    if (value) {
      for (const button of dialog.querySelectorAll('button:not(:disabled), input:not(:disabled), select:not(:disabled)')) {
        if (controls?.contains(button)) continue;
        button.dataset.busyLock = '1';
        button.disabled = true;
      }
    } else {
      dialog.querySelectorAll('[data-busy-lock]').forEach(button => {
        delete button.dataset.busyLock;
        button.disabled = false;
      });
    }
  };
  const uploadBatch = async batch => {
    if (uploading || !batch.length || !verified) return;
    if (selected.size + batch.length > limit) {
      uploadStatus.textContent = '最多选择 30 张，请先减少已选照片。';
      return;
    }
    uploading = true;
    command = null;
    for (const job of batch) job.state = 'waiting';
    accountLink.hidden = true;
    try {
      for (const [index, job] of batch.entries()) {
        if (command || !navigator.onLine || document.hidden) break;
        uploadStatus.textContent = '正在上传第 ' + (index + 1) + ' / ' + batch.length + ' 张';
        refresh();
        lock(true);
        await uploadOne(job);
        refresh();
        lock(true);
      }
      if (command === 'stop') stopWaiting();
      else if (waiting().length) uploadStatus.textContent = '已暂停，剩余 ' + waiting().length + ' 张未发送。核对进度后再继续。';
      else {
        const unresolved = remaining().length;
        uploadStatus.textContent = '已选 ' + selected.size + ' 张。' + (unresolved ? unresolved + ' 项需要处理，请看明细。' : '');
      }
    } finally {
      uploading = false;
      command = null;
      lock(false);
      refresh();
    }
  };
  window.addEventListener('offline', () => { if (uploading) command = 'pause'; });
  pause?.addEventListener('click', () => {
    if (!uploading) return uploadBatch(waiting());
    command = 'pause';
    refresh();
  });
  stop?.addEventListener('click', () => {
    if (uploading) command = 'stop';
    else stopWaiting();
    refresh();
  });
  file?.addEventListener('change', () => {
    uploadStatus.textContent = '';
    for (const image of file.files) {
      const row = upload.querySelector('[data-upload-row]').content.firstElementChild.cloneNode(true);
      const note = row.querySelector('small');
      const action = row.querySelector('[data-job-action]');
      const progress = row.querySelector('progress');
      row.querySelector('strong').textContent = image.name;
      progress.setAttribute('aria-label', image.name + ' 上传进度');
      queue.append(row);
      const job = { file: image, row, note, progress, action, state: 'pending' };
      jobs.push(job);
      if (!image.size || image.size > 20 * 1024 * 1024) {
        job.file = null;
        job.state = 'invalid';
        row.classList.add('is-error');
        note.textContent = !image.size ? '文件为空，已跳过。' : '超过 20 MB，已跳过。';
      } else {
        note.textContent = '待确认 · ' + (image.size / 1024 / 1024).toFixed(2) + ' MB';
      }
      row.querySelector('[data-job-remove]').onclick = () => {
        if (uploading) return;
        if (job.state === 'unknown' && !confirm('结果仍未核对。只移除此行，不会从群晖删除照片。继续吗？')) return;
        if (job.item) deselect(job.item.id);
        jobs.splice(jobs.indexOf(job), 1);
        row.remove();
        uploadStatus.textContent = '';
        refresh();
      };
    }
    file.value = '';
    refresh();
  });
  confirmUpload?.addEventListener('click', () => {
    const batch = pendingJobs();
    for (const job of batch) {
      job.order ??= ++sequence;
      job.albumId = targetAlbum.value;
      job.scope = scope;
      job.destination = targetAlbum.selectedOptions[0].textContent;
      job.note.textContent = '等待上传';
    }
    uploadBatch(batch);
  });
  const choose = async asCover => {
    if (!verified || uploading || sending || !selected.size) return;
    if (!composer) {
      const [{ token }] = selected.values();
      close();
      open.dispatchEvent(new CustomEvent('avatar-pick', { detail: token }));
      return;
    }
    const chosen = selected.get(coverId) || ordered()[0];
    const list = asCover ? [chosen] : ordered();
    const body = postBody();
    list.forEach(item => body.append('tokens', item.token));
    controller.abort();
    controller = new AbortController();
    const signal = controller.signal;
    const action = asCover ? setCover : insert;
    const label = action.textContent;
    sending = true;
    publishProgress();
    lock(true);
    action.textContent = '处理中…';
    let success = false;
    try {
      const { urls } = await request('Select', {}, body, signal);
      if (signal.aborted) return;
      if (!Array.isArray(urls) || urls.length !== list.length) throw new Error('无法确认选图结果，请重新选择。');
      if (!asCover) {
        const at = Math.min(cursor?.[1] ?? editor.value.length, editor.value.length);
        const markdown = urls.map(url => '![照片](' + url + ')').join('\n\n');
        const left = editor.value.slice(Math.max(0, at - 2), at);
        const right = editor.value.slice(at, at + 2);
        const before = !left || left === '\n\n' ? '' : (left.endsWith('\n') ? '\n' : '\n\n');
        const after = !right || right === '\n\n' ? '' : (right.startsWith('\n') ? '\n' : '\n\n');
        const addition = before + markdown + after;
        if (editor.maxLength > 0 && editor.value.length + addition.length > editor.maxLength) {
          throw new Error('插入后超过正文长度上限，请减少照片或文字。');
        }
        editor.setRangeText(addition, at, at, 'end');
        rememberCursor();
        editor.dispatchEvent(new Event('input', { bubbles: true }));
      }
      if (asCover || coverId) {
        cover.value = urls[list.indexOf(chosen)];
        cover.dispatchEvent(new Event('input', { bubbles: true }));
      }
      list.forEach(item => deselect(item.id));
      success = true;
    } catch (error) {
      if (signal.aborted) return;
      report(status, error);
      if (error.expired || /过期|失效|重新选择/.test(error.message)) {
        status.textContent += ' 请先放弃已过期的选择并重新选图，正文仍保留。';
      }
      accountLink.hidden = false;
      status.scrollIntoView({ block: 'nearest' });
    } finally {
      sending = false;
      action.textContent = label;
      lock(false);
      refresh();
    }
    if (!success) return;
    close();
    if (!asCover) {
      composer.querySelector('[data-markdown-edit]').click();
      editor.focus({ preventScroll: true });
      editor.setSelectionRange(cursor[1], cursor[1]);
    }
    composer.querySelector('[data-markdown-status]').textContent = (asCover
      ? '已设为封面。' : '已插入 ' + list.length + ' 张群晖照片。') +
      (selected.size || remaining().length ? ' 仍有待处理照片，收起后保留在本页。' : '');
  };
  insert.addEventListener('click', () => choose(false));
  setCover?.addEventListener('click', () => choose(true));
}());
