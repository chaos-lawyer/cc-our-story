/* 手机和电脑共用正式操作。无脚本仍能使用原生表单，各按钮显式提交各自意图。 */
(function () {
  'use strict';
  const form = document.querySelector('[data-moment-editor]');
  if (!form?.writer || !window.storyLayers || !window.HTMLDialogElement) return;
  const $ = selector => form.querySelector(selector);
  const input = name => form.elements.namedItem('Input.' + name);
  const dialog = $('[data-review-dialog]');
  const confirm = $('[data-confirm-write]');
  const error = $('[data-review-error]');
  const exclude = $('[data-exclude]');
  const editor = input('Content');
  const cover = input('CoverUrl');
  const more = $('[data-more]');
  const canPick = $('[data-synology-open]');
  const publishIntent = confirm.value;
  const publishText = confirm.textContent;
  const scope = form.elements.namedItem('ReviewedPrivate');
  let lastImages, renderedImages, imageTimer, imageRequest, pendingIntent, composing = false;
  dialog.append($('[data-review]'));
  form.classList.add('write-ready');

  // 只还原同源、明确允许的视图与筛选。返回地址不接受任意 URL。
  function restoreOrigin() {
    const origin = form.elements.namedItem('from').value;
    if (!['moments', 'memories'].includes(origin)) return;
    const source = history.state?.editorSource || document.referrer;
    if (!source) return;
    const url = new URL(source, location.origin);
    if (url.origin !== location.origin) return;
    const path = url.pathname;
    if (origin === 'moments' && !/^\/moments(?:\/[a-zA-Z0-9%_-]+)?$/.test(path)) return;
    if (origin === 'memories' && !/^\/memories(?:\/(?:calendar|timeline|today|year|map))?$/.test(path)) return;
    const clean = new URL(path, location.origin);
    for (const key of ['page', 'p', 'year', 'month', 'author']) {
      const value = url.searchParams.get(key);
      if (value && (key === 'author' ? /^(boy|girl)$/ : /^[1-9]\d{0,5}$/).test(value)) clean.searchParams.set(key, value);
    }
    const relative = clean.pathname + clean.search;
    $('[data-write-return]').href = relative;
    document.querySelector('[data-write-finished] a.btn-ghost').href = relative;
    history.replaceState({ ...history.state, editorSource: relative }, '');
  }
  restoreOrigin();

  function audience() {
    const isPrivate = scope.value.toLowerCase() === 'true';
    $('[data-audience]').textContent = isPrivate ? '发布后你们两人可以看，访客无法打开。' :
      (input('Password').value.trim() ? '访客输入单篇密码后可读正文。' : '访客能读正文。') + '群晖日记照片只有你们两人能看。';
  }
  function imageUrl(value) {
    if (!value) return '';
    if (/^\/private\/photos\/[\da-f]{32}(?:\/preview)?$/i.test(value)) return value.replace(/\/preview$/, '') + '/cover';
    if (value.startsWith('/media/preview/')) return '/media/cover/' + value.slice(15);
    if (/^\/uploads\//.test(value)) return '/media/cover/' + value.slice(9);
    return '';
  }
  function thumbnail(el, value) {
    const url = imageUrl(value);
    el.hidden = !url;
    if (!url) el.removeAttribute('src');
    else if (el.getAttribute('src') !== url) {
      el.src = url;
      el.onerror = () => { el.hidden = true; };
    }
  }
  // 编辑时仅展示受本站管理的小图。外部地址不在输入过程中自动访问。
  function images() {
    clearTimeout(imageTimer);
    const estimate = !renderedImages && /!|<img\b/i.test(editor.value);
    const list = renderedImages || Array.from(editor.value.matchAll(/!\[[^\]\n]*\]\(\s*<?([^\s)>]+)>?[^)\n]*\)/g), item => item[1]);
    const explicit = cover.value.trim();
    const url = explicit || list[0];
    const key = JSON.stringify([estimate, list]);
    if (lastImages !== key) {
      const strip = $('[data-images]');
      strip.replaceChildren();
      for (const value of list.slice(0, 5)) {
        const src = imageUrl(value);
        if (!src) continue;
        const img = document.createElement('img');
        img.alt = '正文图片';
        img.dataset.photoSrc = src;
        strip.append(img);
      }
      if (list.length) strip.append((estimate ? '正文预估 ' : '正文共 ') + list.length + ' 张');
      lastImages = key;
    }
    $('[data-cover-auto]').hidden = !explicit;
    $('[data-cover-label]').textContent = explicit ? (imageUrl(explicit) ? '自选封面' : '自选封面链接') : '封面随正文首图';
    thumbnail($('[data-cover-image]'), url);
    if (dialog.open) thumbnail($('[data-review-cover]'), url);
    $('[data-review-date]').textContent = input('MomentDate').value + (estimate ? ' · 正文预估 ' : ' · 正文 ') + list.length + ' 张图片';
    $('[data-external]').hidden = ![explicit, ...list].some(v => v && !v.startsWith('/private/photos/')) &&
      !/(?:https?:\/\/|\/uploads\/)/i.test(editor.value);
  }
  function acceptImages(root) {
    // 群晖预览另带一个 noscript 兼容图片，同一处插图只能计一次。
    renderedImages = [...root.querySelectorAll('img')].filter(img => !img.closest('noscript'))
      .map(img => img.dataset.photoSrc || img.getAttribute('src') || '');
    images();
  }
  async function verifyImages() {
    const snapshot = editor.value;
    if (renderedImages || !/!|<img\b/i.test(snapshot)) return;
    const controller = imageRequest = new AbortController();
    try {
      const html = await $('[data-markdown-composer]').renderMarkdown(snapshot, controller.signal);
      if (!dialog.open || controller.signal.aborted || editor.value !== snapshot) return;
      // template 的内容不插入页面。核对引用式图片和代码示例时不请求外部原图。
      const template = document.createElement('template');
      template.innerHTML = html;
      acceptImages(template.content);
    } catch {
      // 弱网保留标明“预估”的本地数字，不阻塞核对其他内容。
    }
  }
  const showCover = () => {
    cover.closest('label').classList.add('write-expanded');
    cover.focus();
  };
  function summary() {
    const items = ['Mood', 'Location'].map(name => input(name).value.trim()).filter(Boolean);
    if ($('input[type="checkbox"][name="Input.IsTrip"]').checked) items.push('旅行');
    if (input('Summary').value.trim()) items.push('已写摘要');
    if (input('Slug').value.trim()) items.push('已设短名');
    $('[data-more-summary]').textContent = items.join(' · ') || '心情、地点、摘要等';
  }
  function photoPending() {
    const count = Number(form.dataset.photoPending || 0);
    const busy = form.dataset.photoBusy === '1';
    $('[data-pending]').hidden = !count && !busy;
    $('[data-pending-info]').textContent = busy ? '照片仍在处理，请等本次操作完成。' :
      '还有 ' + count + ' 项选图或上传未添加到日记。它们不会保存在私人副本里。';
    exclude.disabled = busy;
    confirm.disabled = busy || (count > 0 && !exclude.checked) || form.writer.stopped();
    return count > 0 || busy;
  }
  function close(force = false) {
    if (form.writer.busy() && !force) return false;
    if (dialog.open) {
      imageRequest?.abort();
      dialog.close();
      window.storyLayers.close(dialog);
      pendingIntent = null;
    }
    return true;
  }
  function review(intent, trigger) {
    if (form.writer.stopped() || form.writer.busy() || dialog.open || !form.reportValidity()) return;
    pendingIntent = intent;
    exclude.checked = false;
    error.textContent = '';
    confirm.value = intent;
    confirm.textContent = intent === 'draft' ? '确认存为草稿' : intent === 'withdraw' ? '确认撤回为草稿' : publishText;
    confirm.classList.toggle('btn-danger', intent === 'withdraw');
    const heading = $('#write-review-title');
    heading.textContent = intent === 'withdraw' ? '确认撤回' : intent === 'draft' ? '保存草稿' : '核对发布内容';
    $('[data-review-title]').textContent = input('Title').value;
    $('[data-visibility]').hidden = intent === 'withdraw' || intent === 'draft';
    $('[data-withdraw-note]').hidden = intent !== 'withdraw';
    $('[data-draft-note]').hidden = intent !== 'draft';
    photoPending();
    audience();
    dialog.showModal();
    window.storyLayers.open(dialog, () => close(), trigger);
    dialog.scrollTop = 0;
    heading.focus({ preventScroll: true });
    images();
    verifyImages();
  }
  function locate(control) {
    if (!control || typeof control.focus !== 'function') return;
    if (more.contains(control)) more.open = true;
    if (control === cover) showCover();
    if (control === editor && editor.closest('[hidden]')) $('[data-markdown-edit]').click();
    control.focus();
    control.scrollIntoView({ block: 'center' });
  }

  form.querySelectorAll('[data-next]').forEach(b => b.addEventListener('click', () => review(publishIntent, b)));
  $('[data-withdraw]')?.addEventListener('click', e => review('withdraw', e.currentTarget));
  $('[data-back]').addEventListener('click', () => close());
  dialog.addEventListener('cancel', e => { e.preventDefault(); close(); });
  form.addEventListener('invalid', e => locate(e.target), true);
  form.addEventListener('compositionstart', () => composing = true);
  form.addEventListener('compositionend', () => composing = false);
  form.addEventListener('keydown', e => {
    if (!e.isComposing && e.key === 'Enter' && e.target.matches('input:not([type=submit])')) e.preventDefault();
  });
  form.addEventListener('submit', event => {
    event.preventDefault();
    if (composing || form.writer.stopped() || form.writer.busy()) return;
    const button = event.submitter;
    if (button?.name !== 'Intent') return;
    const intent = button.value;
    const pending = photoPending();
    if (!dialog.open) {
      if (intent !== 'draft') return;
      if (pending) return review('draft', button);
    } else if (button !== confirm || pendingIntent !== intent || confirm.disabled) return;
    if (pending && !exclude.checked) return;
    error.textContent = '正在提交，请稍候…';
    form.writer.submit(intent);
  });
  form.querySelectorAll('[data-later]').forEach(b => b.addEventListener('click', () => {
    if (photoPending()) {
      form.querySelector('[data-write-return]').click();
      return;
    }
    form.writer.submit(null, true);
  }));
  form.addEventListener('write-error', e => {
    error.textContent = e.detail;
    audience();
    if (form.writer.stopped() || !$('[data-retry]').hidden) {
      close(true);
      $('[data-notice]').scrollIntoView({ block: 'center' });
    }
  });
  form.addEventListener('write-invalid', e => {
    const control = form.elements.namedItem(e.detail);
    if (!control) return;
    if (!dialog.contains(control)) close(true);
    requestAnimationFrame(() => locate(control));
  });
  form.addEventListener('write-complete', event => {
    close(true);
    if (exclude.checked) form.dispatchEvent(new Event('photo-exclude'));
    const result = event.detail;
    form.hidden = true;
    document.querySelector('[data-write-finished]').hidden = false;
    const heading = document.querySelector('[data-receipt]');
    heading.textContent = result.message;
    document.querySelector('[data-saved-title]').textContent = input('MomentDate').value + ' · ' + input('Title').value;
    const link = document.querySelector('[data-view-saved]');
    link.href = result.published ? result.view : result.path;
    link.textContent = result.published ? '查看日记' : '我的草稿';
    heading.focus();
    document.querySelector('.admin-main').scrollTop = 0;
    if (!result.published) location.replace(result.path);
    else {
      // 完成后刷新或再次打开当前地址应进入文章，不能再请求已移交的私人副本。
      const settled = () => history.replaceState(history.state, '', result.view);
      if (history.state?.storyLayer) window.addEventListener('popstate', settled, { once: true });
      else settled();
    }
  });

  form.addEventListener('photo-pending', () => { exclude.checked = false; photoPending(); });
  exclude.addEventListener('change', photoPending);
  $('[data-continue-photos]').addEventListener('click', () => { if (close()) canPick?.click(); });
  $('[data-cover-auto]').addEventListener('click', () => {
    cover.value = '';
    cover.closest('label').classList.remove('write-expanded');
    cover.dispatchEvent(new Event('input', { bubbles: true }));
  });
  $('[data-cover-change]').addEventListener('click', () => canPick ? canPick.click() : showCover());
  $('[data-cover-link]')?.addEventListener('click', showCover);
  cover.addEventListener('input', images);
  editor.addEventListener('input', () => {
    imageRequest?.abort();
    renderedImages = null;
    clearTimeout(imageTimer);
    imageTimer = setTimeout(images, 300);
  });
  more.addEventListener('input', summary);
  input('Password').addEventListener('input', audience);
  $('[data-select-text]').addEventListener('click', () => { locate(editor); editor.select(); });
  $('[data-action="photo"]').addEventListener('click', () => {
    if (canPick) { canPick.click(); return; }
    const at = editor.selectionEnd;
    editor.setRangeText('![图片](https://)', at, at, 'end');
    editor.dispatchEvent(new Event('input', { bubbles: true }));
    locate(editor);
    editor.setSelectionRange(at + 6, at + 14);
  });
  $('[data-action="more"]').addEventListener('click', () => {
    more.open = true;
    more.querySelector('summary').focus();
    more.scrollIntoView({ block: 'start' });
  });
  const preview = $('[data-markdown-preview-pane]');
  const toggle = $('[data-action="preview"]');
  toggle.addEventListener('click', () => {
    $(preview.hidden ? '[data-markdown-preview-button]' : '[data-markdown-edit]').click();
  });
  new MutationObserver(() => {
    toggle.querySelector('span').textContent = preview.hidden ? '预览' : '编辑';
    if (!preview.hidden) {
      acceptImages(preview);
      preview.scrollIntoView({ block: 'nearest' });
    }
  }).observe(preview, { attributes: true, attributeFilter: ['hidden'] });
  const viewport = window.visualViewport;
  function keyboard() {
    const covered = viewport && viewport.scale === 1 ? innerHeight - viewport.height - viewport.offsetTop : 0;
    form.classList.toggle('write-keyboard', covered > 120);
    form.style.setProperty('--write-keyboard', covered > 120 ? covered + 'px' : '0px');
  }
  viewport?.addEventListener('resize', keyboard);
  viewport?.addEventListener('scroll', keyboard);
  summary();
  images();
  if (form.dataset.conflict === '1') $('[data-notice]').hidden = false;
}());
