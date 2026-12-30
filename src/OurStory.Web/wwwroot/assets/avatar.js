(function () {
  'use strict';

  const panel = document.getElementById('avatar');
  if (!panel) return;
  const local = panel.querySelector('[data-avatar-local]');
  const files = panel.querySelector('[data-avatar-file]');
  const synology = panel.querySelector('[data-synology-open]');
  const status = panel.querySelector('[data-avatar-status]');
  const current = panel.querySelector('[data-avatar-current]');
  const dialog = panel.querySelector('#avatar-cropper');
  const canvas = dialog.querySelector('canvas');
  const context = canvas.getContext('2d');
  const zoom = dialog.querySelector('[type=range]');
  const sync = dialog.querySelector('[data-avatar-sync]');
  const album = dialog.querySelector('select');
  const notice = dialog.querySelector('[data-crop-status]');
  const startNotice = notice.textContent;
  const size = canvas.width;
  let image, original, centerX, centerY, edge, drag, busy = false;

  current.addEventListener('error', () => current.removeAttribute('src'));

  const setBusy = value => {
    busy = value;
    local.disabled = value;
    if (synology) synology.disabled = value;
    dialog.querySelectorAll('button, input, select').forEach(node => { node.disabled = value; });
  };

  // 所有坐标按源图像像素计算。圆外像素直接清除，导出的 PNG 与预览相同。
  const draw = () => {
    edge = Math.min(image.naturalWidth, image.naturalHeight) / Number(zoom.value);
    centerX = Math.max(edge / 2, Math.min(centerX, image.naturalWidth - edge / 2));
    centerY = Math.max(edge / 2, Math.min(centerY, image.naturalHeight - edge / 2));
    context.clearRect(0, 0, size, size);
    context.save();
    context.beginPath();
    context.arc(size / 2, size / 2, size / 2, 0, Math.PI * 2);
    context.clip();
    context.imageSmoothingQuality = 'high';
    context.drawImage(image, centerX - edge / 2, centerY - edge / 2, edge, edge, 0, 0, size, size);
    context.restore();
  };

  const reset = () => {
    zoom.value = 1;
    centerX = image.naturalWidth / 2;
    centerY = image.naturalHeight / 2;
    draw();
  };

  const prepare = async (file, token) => {
    setBusy(true);
    status.textContent = '正在读取照片…';
    const url = file ? URL.createObjectURL(file)
      : '/admin/synology?handler=Preview&token=' + encodeURIComponent(token);
    try {
      image = new Image();
      image.src = url;
      await image.decode();
      original = file;
      if (sync) {
        sync.checked = false;
        sync.closest('label').hidden = !file || !window.isSecureContext;
        dialog.querySelector('[data-sync-options]').hidden = true;
      }
      notice.textContent = startNotice;
      status.textContent = '';
      reset();
      dialog.showModal();
      window.storyLayers?.open(dialog, () => {
        if (busy) return false;
        close();
      }, file ? local : synology);
    } catch {
      status.textContent = file
        ? (synology ? '浏览器无法打开这张照片，请从群晖选择预览图，或换用 JPEG、PNG。' : '浏览器无法打开这张照片，请换用 JPEG 或 PNG。')
        : '无法读取照片，请检查群晖登录状态和访问权限。';
      image = original = null;
    } finally {
      if (file) URL.revokeObjectURL(url);
      setBusy(false);
    }
  };

  local.addEventListener('click', () => files.click());
  files.addEventListener('change', () => {
    const file = files.files[0];
    files.value = '';
    if (file) prepare(file);
  });
  synology?.addEventListener('avatar-pick', event => prepare(null, event.detail));
  dialog.querySelector('[data-avatar-reset]').addEventListener('click', reset);
  const close = () => {
    dialog.close();
    window.storyLayers?.close(dialog);
    image = original = drag = null;
    context.clearRect(0, 0, size, size);
  };
  dialog.querySelector('[data-avatar-cancel]').addEventListener('click', close);
  dialog.querySelector('[data-avatar-again]').addEventListener('click', () => {
    const opener = original ? local : synology;
    close();
    opener?.click();
  });
  dialog.addEventListener('cancel', event => {
    event.preventDefault();
    if (!busy) close();
  });

  zoom.addEventListener('input', draw);
  for (const [name, delta] of [['in', 0.25], ['out', -0.25]]) {
    dialog.querySelector('[data-zoom-' + name + ']').addEventListener('click', () => {
      zoom.value = Number(zoom.value) + delta;
      draw();
    });
  }
  canvas.addEventListener('pointerdown', event => {
    if (busy || !event.isPrimary || event.button !== 0) return;
    canvas.setPointerCapture(event.pointerId);
    drag = { x: event.clientX, y: event.clientY, id: event.pointerId };
  });
  canvas.addEventListener('pointermove', event => {
    if (busy || drag?.id !== event.pointerId) return;
    const scale = edge / canvas.getBoundingClientRect().width;
    centerX -= (event.clientX - drag.x) * scale;
    centerY -= (event.clientY - drag.y) * scale;
    drag.x = event.clientX;
    drag.y = event.clientY;
    draw();
  });
  canvas.addEventListener('lostpointercapture', () => { drag = null; });
  canvas.addEventListener('keydown', event => {
    const offset = { ArrowLeft: [1, 0], ArrowRight: [-1, 0], ArrowUp: [0, 1], ArrowDown: [0, -1] }[event.key];
    if (!offset || busy) return;
    event.preventDefault();
    centerX += offset[0] * edge / 100;
    centerY += offset[1] * edge / 100;
    draw();
  });

  const post = async (url, body) => {
    body.append('__RequestVerificationToken', panel.querySelector('[name=__RequestVerificationToken]').value);
    const response = await fetch(url, { method: 'POST', body, redirect: 'error' });
    const data = await response.json();
    if (!response.ok || data.error) throw new Error(data.error || '请稍后再试。');
    return data;
  };

  dialog.querySelector('[data-avatar-save]').addEventListener('click', async () => {
    const archive = original && sync?.checked ? original : null;
    const albumId = album?.value;
    if (archive && archive.size > 20 * 1024 * 1024) {
      notice.textContent = '原图超过 20 MB，请取消上传原图后再保存头像。';
      return;
    }
    if (archive && (album.disabled || album.selectedIndex < 0)) {
      notice.textContent = album.disabled ? '请等相册列表读取完毕。' : '请重新选择目标相册或仅存入个人图库。';
      return;
    }
    setBusy(true);
    notice.textContent = '正在保存头像…';
    try {
      let target;
      if (archive) {
        const result = await fetch('/admin/synology?handler=Picker', { cache: 'no-store', redirect: 'error' });
        target = await result.json();
        if (!result.ok || !target.scope) throw new Error(target.warning || target.error || '请先确认群晖绑定。');
        if (target.user !== Number(document.getElementById('synology-picker')?.dataset.owner)) {
          throw new Error('站内账号已切换，请刷新后重新核对账号。');
        }
        if (!confirm('同时将原图上传到 ' + target.account + ' · ' + album.selectedOptions[0].textContent + '？原图可能含拍摄位置，取消勾选可仅保存头像。')) {
          notice.textContent = startNotice;
          return;
        }
      }
      const cropped = await new Promise(resolve => canvas.toBlob(resolve, 'image/png'));
      if (!cropped) throw new Error('无法裁剪这张照片，请重新选择。');
      const body = new FormData();
      body.append('avatar', cropped, 'avatar.png');
      const data = await post('/admin/avatar?handler=Save', body);
      current.src = data.url;
      const link = panel.querySelector('[data-avatar-link]');
      if (link) link.value = '';
      close();
      status.textContent = '头像已保存。';
      if (archive) {
        status.textContent = '头像已保存，正在上传原图到群晖…';
        const upload = new FormData();
        upload.append('file', archive);
        upload.append('scope', target.scope);
        if (albumId) upload.append('albumId', albumId);
        const result = await post('/admin/synology?handler=Upload', upload);
        status.textContent = '头像已保存。' + (result.message || '原图已上传到群晖个人空间。');
      }
    } catch (error) {
      const message = error instanceof TypeError || error instanceof SyntaxError ? '请检查网络和登录状态。' : error.message;
      if (dialog.open) notice.textContent = '头像未能保存。' + message;
      else status.textContent = '头像已保存。原图上传未确认，请先检查群晖个人空间。' + message;
    } finally {
      setBusy(false);
    }
  });
}());
