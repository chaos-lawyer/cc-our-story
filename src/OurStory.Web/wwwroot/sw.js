// 仅处理导航断网与通知。私人页面、照片和表单均不写入 Cache Storage。
(function () {
  'use strict';

  self.addEventListener('activate', event => event.waitUntil(self.clients.claim()));
  self.addEventListener('fetch', event => {
    const request = event.request;
    if (request.method !== 'GET' || request.mode !== 'navigate' ||
        new URL(request.url).origin !== self.location.origin) return;
    event.respondWith(fetch(request).catch(() => new Response(
      '<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">' +
      '<title>暂时无法连接</title><style>body{color-scheme:light dark;font:18px/1.8 system-ui;text-align:center;margin:25vh 1em}a{display:inline-block;padding:12px}</style>' +
      '<main><h1>暂时无法连接</h1><p>请检查网络并稍后重试。</p><a href="">重新加载</a></main></html>',
      { status: 503, headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store',
        'Content-Security-Policy': "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; frame-ancestors 'none'" } }
    )));
  });

  function localTarget(path) {
    try {
      const url = new URL(path || '/', self.location.origin);
      if (url.origin === self.location.origin && !url.username && !url.password) return url.href;
    } catch { /* 旧通知或不完整的地址回首页 */ }
    return self.location.origin + '/';
  }

  self.addEventListener('push', event => {
    let data;
    try { data = event.data?.json(); } catch { /* 不回显未解析的载荷 */ }
    event.waitUntil(self.registration.showNotification(data?.title || 'CC Our Story', {
      body: data?.body || '你有一条新动态',
      tag: data?.tag || 'ourstory',
      icon: '/assets/icons/icon-192.png',
      badge: '/assets/icons/icon-192.png',
      renotify: true,
      data: { url: localTarget(data?.url) }
    }));
  });

  // 不对任意一个窗口调用 navigate。独立窗口可能被系统复用，先交给页面确认。
  function offer(client, target, force) {
    return new Promise(resolve => {
      const channel = new MessageChannel();
      const end = result => { clearTimeout(timeout); channel.port1.close(); resolve(result); };
      const timeout = setTimeout(() => end(false), 600);
      channel.port1.onmessage = event => end(event.data === true);
      try { client.postMessage({ type: 'story-notice', target, force }, [channel.port2]); }
      catch { end(false); }
    });
  }
  self.addEventListener('notificationclick', event => {
    event.notification.close();
    const target = localTarget(event.notification.data?.url);
    event.waitUntil((async () => {
      const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
      const existing = windows.find(client => client.url === target);
      if (existing) return existing.focus();
      const front = windows.find(client => client.focused) || windows[0];
      if (front && await offer(front, target, false)) return front.focus();
      try {
        if (self.clients.openWindow && await self.clients.openWindow(target)) return;
      } catch { /* 独立窗口可能不允许另开页面 */ }
      if (front && await offer(front, target, true)) return front.focus();
    })());
  });

  self.addEventListener('pushsubscriptionchange', (event) => {
    event.waitUntil((async () => {
      const key = event.oldSubscription && event.oldSubscription.options
        ? event.oldSubscription.options.applicationServerKey
        : null;

      const fresh = event.newSubscription || (key
        ? await self.registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key })
        : null);

      if (!fresh) return;

      const json = fresh.toJSON();
      await fetch('/api/push/subscribe', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        credentials: 'include',
        body: JSON.stringify({
          endpoint: fresh.endpoint,
          p256dh: json.keys.p256dh,
          auth: json.keys.auth,
          previousEndpoint: event.oldSubscription ? event.oldSubscription.endpoint : null
        })
      });
    })());
  });
}());
