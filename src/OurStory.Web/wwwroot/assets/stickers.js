(() => {
  'use strict';
  const batch = document.querySelector('#sticker-batch');
  if (batch) {
    const drafts = batch.querySelector('[data-select-drafts]');
    const clear = batch.querySelector('[data-clear-selection]');
    drafts.hidden = clear.hidden = false;
    const select = wanted => {
      for (const box of document.querySelectorAll('input[form=sticker-batch]')) {
        box.checked = wanted && box.dataset.listed === 'false';
      }
    };
    drafts.addEventListener('click', () => select(true));
    clear.addEventListener('click', () => select(false));
  }
  const picker = document.querySelector('[data-sticker-picker]');
  if (picker) {
    const button = picker.querySelector('[data-sticker-toggle]');
    const panel = picker.querySelector('fieldset');
    const preview = picker.querySelector('[data-sticker-selection]');
    const choices = [...panel.querySelectorAll('[data-group]')];
    const tabs = [...panel.querySelectorAll('[data-filter]')];
    const toggle = show => {
      button.setAttribute('aria-expanded', String(show));
      panel.hidden = !show;
    };
    const showGroup = group => {
      for (const tab of tabs) tab.setAttribute('aria-pressed', String(tab.dataset.filter === group));
      for (const item of choices) {
        const recent = group === 'recent';
        item.hidden = recent ? Number(item.dataset.recent) < 0 : group !== item.dataset.group;
      }
      const grid = panel.querySelector('.sticker-grid');
      const visible = choices.filter(item => !item.hidden);
      if (group === 'recent') visible.sort((a, b) => a.dataset.recent - b.dataset.recent);
      for (const item of visible) grid.append(item);
    };
    const update = () => {
      const choice = panel.querySelector('input:checked')?.closest('.sticker-choice');
      const image = choice?.querySelector('img');
      preview.hidden = !image;
      if (image) {
        preview.alt = image.alt;
        preview.src = image.dataset.poster || image.getAttribute('src');
      } else {
        preview.removeAttribute('src');
        preview.alt = '';
      }
    };
    button.hidden = false;
    toggle(false);
    button.addEventListener('click', () => toggle(panel.hidden));
    panel.querySelector('.sticker-filters').hidden = !tabs.length;
    for (const tab of tabs) tab.addEventListener('click', () => showGroup(tab.dataset.filter));
    if (tabs.length) showGroup(panel.querySelector('input:checked')?.closest('[data-group]')?.dataset.group || tabs[0].dataset.filter);
    panel.addEventListener('change', update);
    update();
  }

  // 只有正在看的图片才加载动画。离屏或切换偏好时切回真正的静帧，禁用脚本时也只取静帧。
  const images = [...document.querySelectorAll('img[data-sticker-motion]')].filter(image => image.dataset.stickerMotion);
  if (!images.length || !('IntersectionObserver' in window)) return;
  const reduced = matchMedia('(prefers-reduced-motion: reduce)');
  const visible = new Set();
  const sync = () => {
    const still = document.hidden || reduced.matches || navigator.connection?.saveData ||
      document.documentElement.dataset.reduceMotion === 'true';
    for (const image of images) {
      const src = !still && visible.has(image) ? image.dataset.stickerMotion : image.dataset.poster;
      if (image.getAttribute('src') !== src) image.src = src;
    }
  };
  const observer = new IntersectionObserver(entries => {
    for (const entry of entries) {
      if (entry.isIntersecting) visible.add(entry.target);
      else visible.delete(entry.target);
    }
    sync();
  });
  for (const image of images) {
    image.dataset.poster = image.getAttribute('src');
    image.addEventListener('error', () => {
      if (image.getAttribute('src') !== image.dataset.poster) {
        image.dataset.stickerMotion = image.dataset.poster;
        image.src = image.dataset.poster;
      }
    });
    observer.observe(image);
  }
  reduced.addEventListener('change', sync);
  document.addEventListener('visibilitychange', sync);
  navigator.connection?.addEventListener('change', sync);
  new MutationObserver(sync).observe(document.documentElement, { attributes: true, attributeFilter: ['data-reduce-motion'] });
})();
