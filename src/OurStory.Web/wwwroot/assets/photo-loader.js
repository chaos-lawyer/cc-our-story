/* 群晖的预览和缩略图共用队列。原图仅由查看器按需请求。 */
(function () {
  'use strict';

  const limit = 5;
  const selector = 'img[data-photo-src]';
  const nearby = new Set();
  const held = new Set(); // 查看器里正在用的正文预览，可能已经离开文档视口
  const active = new Set();

  const finish = (event) => {
    const image = event.currentTarget;
    if (!image.complete || !image.hasAttribute('src')) return;
    release(image);
    nearby.delete(image);
    viewport?.unobserve(image);
    schedule();
  };

  const release = (image) => {
    active.delete(image);
    image.removeEventListener('load', finish);
    image.removeEventListener('error', finish);
  };

  const cancel = (image) => {
    if (!active.has(image)) return;
    release(image);
    if (!image.complete) image.removeAttribute('src');
  };

  let scheduled = false;
  const schedule = () => {
    if (scheduled || (!nearby.size && !held.size)) return;
    scheduled = true;
    requestAnimationFrame(pump);
  };
  const pump = () => {
    scheduled = false;
    if (active.size >= limit) return;
    const candidates = new Set([...held, ...nearby]);
    const queue = [];
    for (const image of candidates) {
      if (image.hasAttribute('src') || !image.isConnected) continue;
      const rect = image.getBoundingClientRect();
      const pane = image.closest('.synology-scroll, [data-markdown-preview-pane]')?.getBoundingClientRect();
      const top = Math.max(0, pane?.top ?? 0);
      const bottom = Math.min(innerHeight, pane?.bottom ?? innerHeight);
      const distance = held.has(image) ? -1 : Math.max(0, top - rect.bottom, rect.top - bottom);
      queue.push({ image, distance });
    }
    queue.sort((a, b) => a.distance - b.distance);
    for (const { image } of queue) {
      if (active.size >= limit) break;
      active.add(image);
      image.addEventListener('load', finish);
      image.addEventListener('error', finish);
      image.src = image.dataset.photoSrc;
    }
  };

  const viewport = 'IntersectionObserver' in window ? new IntersectionObserver(entries => {
    for (const { target: image, isIntersecting } of entries) {
      if (isIntersecting) nearby.add(image);
      else {
        nearby.delete(image);
        if (!held.has(image)) cancel(image);
      }
    }
    schedule();
  }, { rootMargin: '320px 0px', scrollMargin: '160px 0px' }) : null;

  // 选图、Markdown 预览和时间轴会增删整组图片。
  const watch = image => {
    if (!image.isConnected) {
      viewport?.unobserve(image);
      nearby.delete(image);
      held.delete(image);
      cancel(image);
    } else if (!image.hasAttribute('src')) {
      if (viewport) viewport.observe(image);
      else image.src = image.dataset.photoSrc; // 旧浏览器仍可用原生 loading="lazy"
    }
  };
  const scan = node => {
    if (node.nodeType !== Node.ELEMENT_NODE) return;
    if (node.matches(selector)) watch(node);
    else node.querySelectorAll(selector).forEach(watch);
  };
  new MutationObserver(changes => {
    for (const change of changes) {
      change.removedNodes.forEach(scan);
      change.addedNodes.forEach(scan);
    }
    schedule();
  }).observe(document.body, { childList: true, subtree: true });
  document.querySelectorAll(selector).forEach(watch);

  window.ccPhotoLoader = {
    hold(image) {
      held.add(image);
      image.loading = 'eager';
      schedule();
      return () => {
        held.delete(image);
        if (!nearby.has(image)) cancel(image);
        image.loading = 'lazy';
        schedule();
      };
    }
  };
}());
