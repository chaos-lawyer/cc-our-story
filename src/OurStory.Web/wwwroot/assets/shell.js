// 站内弹层按打开顺序管理。地址栏和 history.state 不保存输入或私人内容。
(function () {
  'use strict';
  const root = document.documentElement;
  const stack = [];
  const top = () => stack.at(-1);
  const tabbable = 'button:not(:disabled), a[href], input:not(:disabled), summary, select:not(:disabled), textarea:not(:disabled), [tabindex="0"]';
  const focusable = (node) => [...node.querySelectorAll(tabbable)].filter(item =>
    item.tabIndex >= 0 && item.getClientRects().length && !item.closest('[inert]'));
  let sequence = 0;
  let popping = false;
  let removing = false;
  const owned = new Set();
  function isolate() {
    for (const node of owned) node.inert = false;
    owned.clear();
    const active = top()?.node;
    root.classList.toggle('layer-open', !!active);
    if (!active) return;
    // 非原生弹窗也要让读屏和键盘离开背景页面，保留蒙层供点击。
    for (let el = active; el && el !== document.body; el = el.parentElement) {
      for (const sibling of el.parentElement?.children || []) {
        if (sibling === el || sibling.inert || sibling.matches('script, link, style, [data-sheet-close], [data-dialog-cancel], .cycle-dialog-mask, .session-screen')) continue;
        if (sibling instanceof HTMLElement) {
          sibling.inert = true;
          owned.add(sibling);
        }
      }
    }
  }

  function mark(entry) {
    try {
      history.pushState({ ...history.state, storyLayer: entry.id }, '');
      entry.marked = true;
    } catch { entry.marked = false; }
  }
  function open(node, requestClose, trigger = document.activeElement) {
    if (!node || stack.some(e => e.node === node)) return;
    const entry = { id: ++sequence, node, trigger, requestClose };
    stack.push(entry);
    if (!removing) mark(entry);
    isolate();
    queueMicrotask(() => {
      if (top() !== entry || node.contains(document.activeElement)) return;
      const candidate = node.querySelector('[autofocus]') || focusable(node)[0] || node;
      if (candidate === node && !node.hasAttribute('tabindex')) node.tabIndex = -1;
      candidate.focus({ preventScroll: true });
    });
  }
  function close(node) {
    const index = stack.findIndex(e => e.node === node);
    if (index < 0) return;
    const [entry] = stack.splice(index, 1);
    isolate();
    if (entry.trigger?.isConnected && (!top() || top().node.contains(entry.trigger))) {
      entry.trigger.focus?.({ preventScroll: true });
    }
    if (!popping && !removing && entry.marked && history.state?.storyLayer === entry.id) {
      removing = true;
      history.back();
    }
  }
  function dismiss(entry) {
    if (entry.requestClose() === false) return false;
    if (top() === entry) close(entry.node);
    return true;
  }
  // 导航菜单用目标页替换自己的临时历史，返回一次即可回到来处。
  // 点击同页锚点时，先关闭弹层并解除滚动锁。
  function followMenuLink(event) {
    const link = event.target.closest('a[href]');
    const entry = top();
    if (!link || entry?.node !== event.currentTarget || event.defaultPrevented || event.button !== 0 ||
        event.metaKey || event.ctrlKey || event.shiftKey || event.altKey || link.target) return;
    if (!entry.marked || history.state?.storyLayer !== entry.id) {
      dismiss(entry);
      return;
    }
    event.preventDefault();
    // WebKit 替换片段时可能沿用原状态，先移除菜单自己的标记。
    const { storyLayer, ...pageState } = history.state;
    history.replaceState(pageState, '');
    if (dismiss(entry)) location.replace(link.href);
  }
  window.storyLayers = { open, close, followMenuLink };
  window.addEventListener('popstate', () => {
    if (removing) {
      removing = false;
      for (const pending of stack) if (!pending.marked) mark(pending);
      return;
    }
    const entry = top();
    if (!entry || !entry.marked || history.state?.storyLayer === entry.id) return;
    if (root.classList.contains('session-checking')) {
      mark(entry);
      return;
    }
    popping = true;
    try {
      if (!dismiss(entry) && top() === entry) mark(entry);
    } finally { popping = false; }
  });
  document.addEventListener('keydown', event => {
    const entry = top();
    if (!entry || event.isComposing || root.classList.contains('session-checking')) return;
    if (event.key === 'Escape') {
      event.preventDefault();
      event.stopImmediatePropagation();
      dismiss(entry);
    } else if (event.key === 'Tab') {
      const items = focusable(entry.node);
      const i = items.indexOf(document.activeElement);
      if (i < 0 || (event.shiftKey ? i === 0 : i === items.length - 1)) {
        event.preventDefault();
        (event.shiftKey ? items.at(-1) : items[0])?.focus();
      } else if (entry.node === menu) {
        // WebKit 默认的 Tab 行为可能跳过链接。菜单内按可见项顺序移动，折叠区不参与。
        event.preventDefault();
        items[i + (event.shiftKey ? -1 : 1)].focus();
      }
    }
  }, true);

  const menu = document.getElementById('more-places');
  const triggers = [...document.querySelectorAll('[data-more-open]')];
  if (menu?.showModal && triggers.length) {
    root.classList.add('dock-ready');
    const expanded = value => triggers.forEach(button => button.setAttribute('aria-expanded', value));
    const hide = () => {
      menu.close();
      expanded('false');
      close(menu);
      // 打开期间旋转设备或跨过桌面断点时，原按钮可能已隐藏。
      if (document.activeElement === document.body) {
        triggers.find(button => button.getClientRects().length)?.focus({ preventScroll: true });
      }
    };
    for (const trigger of triggers) {
      trigger.addEventListener('click', () => {
        menu.showModal();
        menu.scrollTop = 0;
        expanded('true');
        open(menu, hide, trigger);
      });
    }
    menu.querySelector('[data-more-close]').addEventListener('click', hide);
    menu.addEventListener('cancel', event => { event.preventDefault(); hide(); });
    menu.addEventListener('click', followMenuLink);
    menu.addEventListener('click', event => {
      if (event.target === menu) {
        const rect = menu.getBoundingClientRect();
        if (event.clientY < rect.top || event.clientY > rect.bottom ||
            event.clientX < rect.left || event.clientX > rect.right) hide();
      }
    });
  }

  // 在前后台使用同一选择，自动模式继续跟随系统。
  const modes = { auto: '跟随系统', light: '浅色', dark: '深色' };
  const order = Object.keys(modes);
  const system = matchMedia('(prefers-color-scheme: dark)');
  const bars = [...document.querySelectorAll('meta[name="theme-color"]')];
  const colors = bars.map(m => m.content);
  const buttons = document.querySelectorAll('[data-theme-toggle]');
  const apply = value => {
    const mode = order.includes(value) ? value : 'auto';
    const next = order[(order.indexOf(mode) + 1) % order.length];
    const theme = mode === 'auto' ? (system.matches ? 'dark' : 'light') : mode;
    root.dataset.themeMode = mode;
    root.dataset.theme = theme;
    bars.forEach((bar, i) => { bar.content = colors[mode === 'auto' ? i : theme === 'dark' ? 1 : 0]; });
    buttons.forEach(button => {
      const label = (button.closest('.more-utils') ? '外观：' : '配色：') + modes[mode] + '，点击切换到' + modes[next];
      button.setAttribute('aria-label', label);
      button.title = label;
      const text = button.querySelector('[data-mode-label]');
      if (text) text.textContent = modes[mode];
    });
  };
  buttons.forEach(button => button.addEventListener('click', () => {
    apply(order[(order.indexOf(root.dataset.themeMode) + 1) % order.length]);
    try { localStorage.setItem('cc-color-mode', root.dataset.themeMode); } catch { /* 本页有效 */ }
  }));
  system.addEventListener('change', () => apply(root.dataset.themeMode));
  window.addEventListener('storage', e => { if (e.key === 'cc-color-mode') apply(e.newValue); });
  apply(root.dataset.themeMode);

  // 键盘打开时为输入让出底部空间，桌面及使用独立工具栏的编辑页不受影响。
  function inputMode() {
    root.classList.toggle('text-entry', !!document.activeElement?.matches(
      'textarea, [contenteditable="true"], input:not([type=checkbox],[type=radio],[type=button],[type=submit],[type=file])'));
  }
  document.addEventListener('focusin', inputMode);
  document.addEventListener('focusout', () => queueMicrotask(inputMode));
  inputMode();
}());
