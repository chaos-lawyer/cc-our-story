// 两组入口分别保存。服务端按登录账号校验版本，页面只迁移一次旧的本机选择。
(function () {
  'use strict';
  const menu = document.getElementById('more-places');
  const edit = menu?.querySelector('[data-nav-edit]');
  const viewer = document.body.dataset.viewer;
  if (!viewer || !edit) return;
  const token = menu.querySelector('[name=__RequestVerificationToken]').value;
  // 选择器列出完整目录，包括挪到父页面的四项。精简「更多」不会使已选入口失效。
  const places = new Map([...menu.querySelectorAll('input[data-pin]')].map(input =>
    [input.dataset.pin, input.closest('label')]));
  const name = key => places.get(key).querySelector('b').textContent;
  const split = value => value ? value.split(',') : [];
  const nav = document.querySelector('.site-nav nav');
  const more = nav.querySelector('[data-more-open]');
  const tray = document.querySelector('.home-pins');
  let statuses = JSON.parse(tray?.dataset.status || '{}');
  if (tray) document.addEventListener('home-status-change', () => {
    statuses = JSON.parse(tray.dataset.status);
    renderHome(sections.home.keys);
  });

  function linkFor(key, desktop) {
    const source = places.get(key);
    const link = document.createElement('a');
    const path = source.dataset.url;
    const hint = source.querySelector('small').textContent;
    link.setAttribute('href', path);
    link.append(source.querySelector('template').content.cloneNode(true));
    const text = document.createElement('span');
    link.append(text);
    if (desktop) {
      link.dataset.navKey = key;
      link.title = hint;
      link.setAttribute('aria-label', name(key));
      link.setAttribute('aria-description', hint);
      text.textContent = name(key);
    } else {
      const progress = statuses[key];
      for (const [tag, value] of [['strong', name(key)], ['small', hint], ['em', progress !== hint && progress]]) {
        if (value) {
          const part = document.createElement(tag);
          part.textContent = value;
          text.append(part);
        }
      }
    }
    return link;
  }

  function renderHome(keys) {
    if (!tray) return;
    const paths = keys.map(key => places.get(key).dataset.url);
    tray.replaceChildren(...keys.map(key => linkFor(key, false)));
    tray.hidden = !keys.length;
    document.dispatchEvent(new CustomEvent('home-pins-change', { detail: { paths } }));
  }

  function highlight() {
    // 细分入口优先，其次是上级入口（例如周末默契对应一起计划）。菜单始终高亮上级。
    const place = nav.dataset.activePlace === 'shop' && document.getElementById('coupons') &&
      location.hash === '#coupons' ? 'coupons' : nav.dataset.activePlace;
    const links = [...nav.querySelectorAll('[data-nav-key]')];
    const active = links.find(a => a.dataset.navKey === place) || links.find(a => a.dataset.navKey === nav.dataset.activeNav);
    for (const link of links) {
      link.classList.toggle('active', link === active);
      if (link === active) link.setAttribute('aria-current', 'page');
      else link.removeAttribute('aria-current');
    }
    more.classList.toggle('active', places.has(place) && !active);
  }
  window.addEventListener('hashchange', highlight);

  function renderDesktop(keys) {
    const custom = [...nav.querySelectorAll('[data-nav-key]')].filter(a => sections.desktop.inputs.has(a.dataset.navKey));
    if (custom.map(a => a.dataset.navKey).join() !== keys.join()) {
      const focused = custom.find(a => a === document.activeElement)?.dataset.navKey;
      custom.forEach(link => link.remove());
      const next = keys.map(key => linkFor(key, true));
      more.before(...next);
      if (focused) (next.find(a => a.dataset.navKey === focused) || more).focus({preventScroll:true});
    }
    highlight();
  }

  const move = menu.querySelector('#nav-move').content.firstElementChild;
  function render(state) {
    const { panel, keys, limit, inputs } = state;
    panel.querySelector('summary span').textContent = '已选 ' + keys.length + ' / ' + limit;
    for (const [key, input] of inputs) {
      input.checked = keys.includes(key);
      input.disabled = !input.checked && keys.length >= limit;
    }
    panel.querySelector('.nav-order').replaceChildren(...keys.map((key, index) => {
      const item = move.cloneNode(true);
      item.dataset.key = key;
      item.querySelector('span').textContent = name(key);
      for (const button of item.querySelectorAll('button')) {
        const step = Number(button.dataset.step);
        const target = index + step;
        button.disabled = target < 0 || target >= keys.length;
        button.title = (step < 0 ? '前移' : '后移') + name(key);
        button.setAttribute('aria-label', button.title);
        button.onclick = () => {
          const next = [...keys];
          [next[index], next[target]] = [next[target], next[index]];
          change(state, next);
          const current = panel.querySelector('.nav-order').children[target];
          (current.querySelector('[data-step="' + step + '"]:enabled') || current.querySelector(':enabled')).focus({preventScroll:true});
        };
      }
      return item;
    }));
    if (state.area === 'home') renderHome(keys);
    else renderDesktop(keys);
  }

  const sections = {};
  const legacyKey = 'cc-pins-' + viewer;
  const channel = 'BroadcastChannel' in window ? new BroadcastChannel('story-navigation') : null;
  function status(state, text, retry = false) {
    state.panel.querySelector('[data-sync-note]').textContent = text;
    state.panel.querySelector('[data-nav-retry]').hidden = !retry;
    state.panel.toggleAttribute('data-warning', retry);
    const failed = !!menu.querySelector('.nav-picker[data-warning]');
    edit.toggleAttribute('data-warning', failed);
    edit.querySelector('span').textContent = failed ? '入口未同步' : '自定义入口';
    if (retry && !menu.open) window.dispatchEvent(new Event('navigation-unsaved'));
  }

  async function request(change) {
    const options = { cache: 'no-store', redirect: 'error', credentials: 'same-origin' };
    if (change) Object.assign(options, {
      method: 'POST', keepalive: true,
      headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
      body: JSON.stringify(change)
    });
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), 10000);
    try {
      const response = await fetch('/api/navigation', { ...options, signal: controller.signal });
      if ((!response.ok && response.status !== 409) || response.headers.get('X-Viewer-Id') !== viewer) throw new Error();
      return { snapshot: await response.json(), conflict: response.status === 409 };
    } finally { clearTimeout(timeout); }
  }

  function accept(state, saved) {
    state.version = saved.version;
    state.panel.dataset.version = saved.version;
    state.panel.dataset.keys = saved.keys.join();
    if (state.area === 'home' && saved.version > 0) {
      try { localStorage.removeItem(legacyKey); } catch { /* 禁用本机存储时照常同步 */ }
    }
    if (state.keys.join() !== saved.keys.join()) {
      state.keys = saved.keys;
      render(state);
    }
  }

  // 两组各自排队。连续勾选只补发最新选择，后台读取不能覆盖正在保存的内容。
  async function save(state) {
    if (state.saving) return;
    state.saving = true;
    status(state, '正在同步…');
    try {
      while (state.pending) {
        const { area, keys, version } = state;
        const { snapshot, conflict } = await request({ area, keys, version });
        const saved = snapshot[area];
        if (conflict && saved.keys.join() !== keys.join()) {
          state.pending = false;
          accept(state, saved);
          status(state, '另一台设备已修改，已载入最新选择。请核对后再调整。');
          return;
        }
        channel?.postMessage(viewer);
        state.pending = state.keys.join() !== saved.keys.join();
        if (state.pending) state.version = saved.version;
        else accept(state, saved);
      }
      status(state, '已同步到本账号');
    } catch {
      status(state, '未同步，请保留本页并重试。', true);
    } finally { state.saving = false; }
  }

  function change(state, keys) {
    state.keys = keys;
    state.pending = true;
    render(state);
    save(state);
  }

  for (const panel of menu.querySelectorAll('.nav-picker')) {
    const {area, keys, version, limit} = panel.dataset;
    const inputs = new Map([...panel.querySelectorAll('input')].map(input =>
      [input.dataset.pin || input.dataset.desktopPin, input]));
    const state = sections[area] = { area, panel, inputs, keys: split(keys), limit: Number(limit), version: Number(version) };
    for (const [key, input] of inputs) input.onchange = () => {
      const next = state.keys.filter(k => k !== key);
      if (input.checked && next.length < state.limit) next.push(key);
      change(state, next);
    };
    panel.querySelector('[data-nav-retry]').onclick = () => save(state);
    panel.querySelector('[data-nav-reset]').addEventListener('click', () => change(state, split(panel.dataset.default)));
    panel.addEventListener('toggle', updateEditor);
    render(state);
  }
  function updateEditor() {
    const editing = !!menu.querySelector('.nav-picker[open]');
    menu.classList.toggle('editing-nav', editing);
    menu.querySelector('h2').textContent = editing ? '自定义入口' : '更多';
    menu.scrollTop = 0;
    if (!editing && menu.open) edit.focus({preventScroll:true});
  }
  function closeEditor() {
    for (const state of Object.values(sections)) state.panel.open = false;
  }
  const settings = menu.querySelector('.more-settings');
  settings.addEventListener('toggle', () => {
    if (settings.open && menu.open) settings.scrollIntoView({ block: 'nearest' });
  });
  menu.addEventListener('close', () => {
    closeEditor();
    settings.open = false;
    if (edit.hasAttribute('data-warning')) window.dispatchEvent(new Event('navigation-unsaved'));
  });
  menu.querySelector('[data-nav-back]').addEventListener('click', closeEditor);
  edit.addEventListener('click', () => {
    const panel = menu.querySelector('.nav-picker[data-warning]') ||
      (nav.getClientRects().length ? sections.desktop : sections.home).panel;
    panel.open = true;
    updateEditor();
    panel.querySelector('summary').focus({preventScroll:true});
  });

  const home = sections.home;
  if (!home.version) {
    let legacy;
    try { legacy = JSON.parse(localStorage.getItem(legacyKey)); } catch { /* 忽略损坏的旧值 */ }
    if (Array.isArray(legacy)) {
      const valid = [...new Set(legacy.filter(key => home.inputs.has(key)))].slice(0, home.limit);
      if (valid.length || !legacy.length) change(home, valid);
    }
  }

  let refreshing = false;
  async function refresh() {
    if (document.hidden || refreshing) return;
    refreshing = true;
    try {
      const { snapshot } = await request();
      for (const state of Object.values(sections)) {
        const saved = snapshot[state.area];
        if (!state.pending && saved.version > state.version) {
          accept(state, saved);
          status(state, '已载入其他设备的选择');
        }
      }
    } catch { /* 保留服务端渲染的入口，下一次唤醒时再取 */ }
    finally { refreshing = false; }
  }
  channel?.addEventListener('message', event => { if (event.data === viewer) refresh(); });
  for (const button of document.querySelectorAll('[data-more-open]')) button.addEventListener('click', refresh);
  window.addEventListener('pageshow', event => { if (event.persisted) refresh(); });
  window.addEventListener('focus', refresh);
  window.addEventListener('online', () => {
    for (const state of Object.values(sections)) if (state.pending) save(state);
    refresh();
  });
  document.addEventListener('visibilitychange', refresh);
  setInterval(refresh, 60000);
}());
