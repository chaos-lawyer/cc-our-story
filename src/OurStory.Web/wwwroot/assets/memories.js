(function () {
  'use strict';
  const page = document.querySelector('.memory-page');
  if (!page) return;
  const fail = image => {
    const tile = image.closest('.mem-tile, .mem-day, .mem-story-pic, .mem-strip a');
    if (tile) tile.classList.add('mem-broken');
  };
  page.addEventListener('error', event => {
    if (event.target instanceof HTMLImageElement && event.target.hasAttribute('src')) fail(event.target);
  }, true);
  page.querySelectorAll('img[src]').forEach(img => { if (img.complete && !img.naturalWidth) fail(img); });

  // 同一篇只提交一次，等待 NAS 时提示进度。浏览器从历史缓存恢复后解除锁定。
  page.querySelectorAll('.map-choice form').forEach(form => {
    const button = form.querySelector('button');
    const text = button.textContent;
    form.addEventListener('submit', () => {
      button.disabled = true;
      button.textContent = form.elements.consent ? '正在读取位置…' : '正在撤回…';
    });
    window.addEventListener('pageshow', () => {
      button.disabled = false;
      button.textContent = text;
    });
  });
}());
