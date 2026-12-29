(function () {
  'use strict';

  const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  /* 导航栏滚动后加毛玻璃底 */
  const nav = document.getElementById('site-nav');
  const toTop = document.querySelector('.to-top');
  if (nav || toTop) {
    // 只读 scrollY，不触发重排，所以直接在滚动回调里做，不用 rAF 排队
    const onScroll = () => {
      const y = window.scrollY;
      if (nav) nav.classList.toggle('is-scrolled', y > 24);
      if (toTop) toTop.hidden = y < 600;
    };
    onScroll();
    window.addEventListener('scroll', onScroll, { passive: true });
  }

  if (toTop) {
    toTop.addEventListener('click', () => {
      window.scrollTo({ top: 0, behavior: reduceMotion ? 'auto' : 'smooth' });
    });
  }

  const watchCovers = (scope) => {
    (scope || document).querySelectorAll('[data-cover]:not([data-cover-ready])').forEach((cover) => {
      cover.dataset.coverReady = '1';

      const image = cover.querySelector('img');
      if (!image) {
        cover.classList.add('is-ready');
        return;
      }

      const mark = (state) => cover.classList.add(state);

      if (image.complete && (image.hasAttribute('src') || !image.dataset.photoSrc)) {
        mark(image.naturalWidth > 0 ? 'is-ready' : 'is-failed');
        return;
      }

      image.addEventListener('load', () => mark('is-ready'));
      image.addEventListener('error', () => {
        if (image.hasAttribute('src')) mark('is-failed');
      });
    });
  };

  window.ccWatchCovers = watchCovers;
  watchCovers(document);

/* 通用提示弹窗 */
  const modal = document.getElementById('feature-modal');
  if (!modal) {
    reveal();
    return;
  }

  const title = modal.querySelector('#modal-title');
  const message = modal.querySelector('#modal-message');
  const eyebrow = modal.querySelector('#modal-eyebrow');
  const iconUse = modal.querySelector('#modal-icon use');
  const okay = modal.querySelector('.modal-okay');
  let lastFocused = null;

  const close = () => {
    modal.hidden = true;
    window.storyLayers.close(modal);
    document.body.classList.remove('modal-open');
    if (lastFocused) lastFocused.focus();
  };

  const show = (options) => {
    lastFocused = document.activeElement;
    title.textContent = options.title || '温馨提示';
    message.textContent = options.message || '';
    eyebrow.textContent = options.eyebrow || 'OUR STORY';
    if (iconUse) iconUse.setAttribute('href', '#i-' + (options.icon || 'heart'));
    okay.textContent = options.button || '知道啦';
    modal.hidden = false;
    document.body.classList.add('modal-open');
    window.storyLayers.open(modal, close, lastFocused);
    okay.focus();
  };

  window.ccShowModal = show;

  document.querySelectorAll('[data-feature]').forEach((card) => card.addEventListener('click', () => show({
    title: card.dataset.feature,
    message: '这个入口会在后续功能中逐步开放',
    eyebrow: 'UI PREVIEW',
    icon: card.dataset.featureIcon || 'sparkles'
  })));

  modal.querySelector('.modal-close').addEventListener('click', close);
  okay.addEventListener('click', close);
  modal.addEventListener('click', (event) => { if (event.target === modal) close(); });
  document.addEventListener('keydown', (event) => { if (event.key === 'Escape' && !modal.hidden) close(); });

  function reveal() {
    const revealTargets = document.querySelectorAll('.feature-card, .moment-entry, .recent-card, .post-card');
    if (!revealTargets.length || reduceMotion || !('IntersectionObserver' in window)) return;

    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (entry.isIntersecting) {
          entry.target.classList.add('is-visible');
          observer.unobserve(entry.target);
        }
      });
    }, { rootMargin: '0px 0px -8% 0px' });

    revealTargets.forEach((el, index) => {
      el.classList.add('will-reveal');
      el.style.setProperty('--reveal-delay', Math.min(index % 6, 5) * 55 + 'ms');
      observer.observe(el);
    });

    window.setTimeout(() => {
      revealTargets.forEach((el) => el.classList.add('is-visible'));
      observer.disconnect();
    }, 2500);
  }

  reveal();
}());
