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

(function () {
  'use strict';
  const page = document.querySelector('.memory-page');
  if (!page) return;
  const views = page.querySelector('#mem-view-choice');
  const button = page.querySelector('.mem-more');
  if (button && views?.showModal) {
    page.classList.add('views-ready');
    if (views.querySelector('[aria-current]')) button.classList.add('is-current');
    const close = () => {
      views.close();
      button.setAttribute('aria-expanded', 'false');
      window.storyLayers?.close(views);
    };
    button.addEventListener('click', () => {
      views.showModal();
      button.setAttribute('aria-expanded', 'true');
      window.storyLayers?.open(views, close, button);
    });
    views.querySelector('[data-close-views]').addEventListener('click', close);
    views.addEventListener('cancel', event => { event.preventDefault(); close(); });
    if (window.storyLayers) views.addEventListener('click', window.storyLayers.followMenuLink);
    views.addEventListener('click', event => { if (event.target === views) close(); });
  }
  const month = page.querySelector('.mem-period input');
  if (month?.type === 'month') {
    month.closest('nav').classList.add('js-period');
    month.addEventListener('change', () => {
      if (!month.checkValidity()) return;
      const [year, number] = month.value.split('-').map(Number);
      location.assign('/memories/calendar?year=' + year + '&month=' + number);
    });
  }
  const highlightDay = () => page.querySelectorAll('.mem-day').forEach(day => {
    day.classList.toggle('is-selected', day.hash === location.hash);
  });
  highlightDay();
  window.addEventListener('hashchange', highlightDay);

  const related = [...page.querySelectorAll('.mem-card-copy details')];
  page.addEventListener('click', event => {
    if (!event.target.closest('a[href^="/moments/"],a[href^="/admin/moments/edit"]')) return;
    const expanded = related.flatMap((details, index) => details.open ? [index] : []);
    history.replaceState({ ...history.state, memories: { expanded, y: scrollY } }, '');
  });
  window.addEventListener('pageshow', () => {
    const saved = history.state?.memories;
    if (!saved || !Array.isArray(saved.expanded)) return;
    saved.expanded.forEach(index => { if (related[index]) related[index].open = true; });
    if (Number.isFinite(saved.y)) window.scrollTo({ top: saved.y, behavior: 'instant' });
    history.replaceState({ ...history.state, memories: null }, '');
  });
}());

const printBook = document.querySelector('[data-print-book]');
if (printBook) {
  printBook.hidden = false;
  printBook.addEventListener('click', () => window.print());
}
