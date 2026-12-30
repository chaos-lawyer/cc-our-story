// 网络、会话和主屏幕入口。任何离线操作都不写入浏览器持久存储。
(function () {
  'use strict';
  const standalone = () => !!navigator.standalone || matchMedia('(display-mode: standalone)').matches;
  const viewer = document.body.dataset.viewer;
  const note = document.createElement('div');
  note.className = 'net-note';
  note.setAttribute('role', 'status');
  note.hidden = true;
  document.body.append(note);
  let timer;
  let offered;
  function status(text, duration = 4000) {
    if (offered) return;
    clearTimeout(timer);
    note.textContent = text;
    note.hidden = false;
    timer = setTimeout(() => { note.hidden = true; }, duration);
  }
  function button(label, run) {
    const action = document.createElement('button');
    action.type = 'button';
    action.textContent = label;
    action.addEventListener('click', run);
    return action;
  }
  const offline = () => status('网络已断开，未保存的内容请保留在本页。', 5500);
  if (!navigator.onLine) offline();
  window.addEventListener('offline', offline);
  window.addEventListener('online', () => status('网络已恢复'));
  window.addEventListener('navigation-unsaved', () => status('入口尚未同步，请保留本页，在「更多 → 自定义入口」中重试。', 6500));

  // 隐藏前先遮住旧页。只有同一账号通过服务器校验后才恢复，失效时保留未提交的输入。
  let verifySession;
  if (viewer) {
    const root = document.documentElement;
    const locked = () => root.classList.contains('session-checking');
    const screen = document.createElement('dialog');
    screen.className = 'session-screen';
    screen.setAttribute('aria-labelledby', 'session-title');
    screen.addEventListener('cancel', event => event.preventDefault());
    document.body.append(screen);
    let serial = 0;
    const conceal = () => {
      ++serial;
      root.classList.add('session-checking');
    };
    function pause(message, signIn) {
      const heading = document.createElement('h2');
      heading.id = 'session-title';
      heading.textContent = message;
      const link = document.createElement('a');
      link.textContent = '在新窗口登录';
      link.href = '/login';
      link.target = '_blank';
      link.rel = 'noopener';
      screen.replaceChildren(heading, button('重新核对', verify));
      if (signIn) screen.append(link);
      if (!screen.open) {
        if (screen.showModal) screen.showModal();
        else screen.setAttribute('open', '');
      }
    }
    async function verify() {
      if (document.hidden) return;
      conceal();
      const id = serial;
      const controller = new AbortController();
      const timeout = setTimeout(() => controller.abort(), 7000);
      try {
        const response = await fetch('/api/session/viewer', { cache: 'no-store', redirect: 'error', signal: controller.signal });
        const info = response.ok ? await response.json() : null;
        if (id !== serial) return;
        if (String(info?.userId) === viewer) {
          if (screen.open) {
            if (screen.close) screen.close();
            else screen.removeAttribute('open');
          }
          root.classList.remove('session-checking');
        } else if (info?.userId) {
          pause('账号已切换，本页已锁定。切回原账号可继续。', false);
          const home = document.createElement('a');
          home.href = '/';
          home.textContent = '进入当前账号首页';
          screen.append(home);
        } else if ([401, 403, 404].includes(response.status)) {
          pause('请登录原账号，再回来继续。', true);
        } else throw new Error();
      } catch {
        if (id === serial) pause('暂时无法核对登录状态，请联网后重试。', false);
      } finally { clearTimeout(timeout); }
    }
    verifySession = verify;
    document.addEventListener('visibilitychange', () => document.hidden ? conceal() : verify());
    window.addEventListener('pagehide', conceal);
    window.addEventListener('pageshow', event => { if (event.persisted) verify(); });
    window.addEventListener('online', () => { if (locked()) verify(); });
    window.addEventListener('focus', () => { if (screen.open) verify(); });
  }
  // 其他标签页登录、退出或切换账号时，仅广播当前会话标记，不广播页面信息。
  if ('BroadcastChannel' in window) {
    const channel = new BroadcastChannel('story-session');
    channel.onmessage = event => {
      if (viewer && !document.hidden && (event.data !== viewer || document.documentElement.classList.contains('session-checking'))) verifySession();
    };
    window.addEventListener('pageshow', event => {
      if (!event.persisted) channel.postMessage(viewer || '');
    });
  }

  const install = document.querySelector('[data-install]');
  const help = document.querySelector('[data-install-note]');
  let prompt;
  function installed() {
    if (install) install.hidden = true;
    if (help) help.textContent = '已添加到主屏幕，可在本页开启通知并发送测试。';
  }
  if (standalone()) installed();
  if (install) {
    window.addEventListener('beforeinstallprompt', event => {
      event.preventDefault();
      prompt = event;
      install.hidden = false;
    });
    install.addEventListener('click', async () => {
      if (!prompt) return;
      install.hidden = true;
      try {
        await prompt.prompt();
        if ((await prompt.userChoice).outcome === 'accepted') installed();
      } catch { help.textContent = '请从浏览器菜单选择安装或添加到主屏幕。'; }
      prompt = null;
    });
    window.addEventListener('appinstalled', installed);
  }

  if (!('serviceWorker' in navigator)) return;
  navigator.serviceWorker.addEventListener('message', event => {
    if (event.data?.type !== 'story-notice') return;
    const target = new URL(event.data.target, location.origin);
    const accept = target.origin === location.origin && (standalone() || event.data.force);
    event.ports[0]?.postMessage(accept);
    if (!accept) return;
    clearTimeout(timer);
    offered = target.href;
    const link = document.createElement('a');
    link.href = offered;
    link.textContent = '查看';
    note.classList.remove('is-later');
    note.replaceChildren('你有一条新动态', link, button('稍后', () => {
      // 延后查看的入口只在当前页保留，不落盘。
      note.classList.add('is-later');
      link.textContent = '查看新动态';
      note.replaceChildren(link, button('关闭', () => {
        note.hidden = true;
        note.classList.remove('is-later');
        offered = null;
      }));
    }));
    note.hidden = false;
  });
  window.addEventListener('load', async () => {
    try {
      const worker = await navigator.serviceWorker.register('/sw.js', { scope: '/' });
      const update = () => status('更新已就绪，关闭所有本站页面后生效。');
      if (worker.waiting) update();
      worker.addEventListener('updatefound', () => {
        const next = worker.installing;
        next?.addEventListener('statechange', () => {
          if (next.state === 'installed' && navigator.serviceWorker.controller) update();
        });
      });
    } catch { /* 非安全上下文仍可正常使用站点 */ }
  });
}());
