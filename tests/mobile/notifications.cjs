// Fake browser subscription and click events. Real local ASP.NET registration, no push provider.
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const { runInNewContext } = require('node:vm');
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.ok(/^http:\/\/127\.0\.0\.1:\d+$/.test(origin));
const account = readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').match(/登录名 (\w+)，初始口令 (\S+)/);

async function workerTests() {
  const events = {};
  const clients = [];
  const actions = [];
  let standalone = false;
  const self = {
    location: {origin},
    addEventListener(name, fn) { events[name] = fn; },
    clients: {
      matchAll: async () => clients,
      openWindow: async url => { actions.push(url); return {}; }
    },
    registration: { showNotification: async (title, options) => actions.push([title,options.body,options.data.url]) }
  };
  runInNewContext(readFileSync(__dirname + '/../../src/OurStory.Web/wwwroot/sw.js','utf8'),
    {self,URL,MessageChannel,setTimeout,clearTimeout});
  let task;
  const waitUntil = promise => { task = promise; };
  async function click(url) {
    actions.length = 0;
    events.notificationclick({notification:{close(){}, data:{url}}, waitUntil});
    await task;
    return actions;
  }
  const tab = path => ({
    url:origin + path,
    focus:async () => actions.push('focus ' + path),
    navigate:() => assert.fail('不应替换编辑窗口'),
    postMessage(msg, [port]) {
      if (standalone || msg.force) actions.push('offer ' + msg.target);
      port.postMessage(standalone || msg.force);
      port.close();
    }
  });
  clients.push(tab('/admin/moments/edit'),tab('/moments'));
  assert.deepEqual(await click('/moments'),['focus /moments']);
  assert.deepEqual(await click('/notice/view'),[origin + '/notice/view']);
  assert.deepEqual(await click('https://example.invalid'),[origin + '/']);
  standalone = true;
  assert.deepEqual(await click('/notice/view'),['offer ' + origin + '/notice/view','focus /admin/moments/edit']);
  standalone = false;
  self.clients.openWindow = async () => null;
  assert.deepEqual(await click('/notice/fallback'),['offer ' + origin + '/notice/fallback','focus /admin/moments/edit']);
  actions.length = 0;
  events.push({data:{json(){ throw new Error(); }},waitUntil});
  await task;
  assert.deepEqual(actions,[['CC Our Story','你有一条新动态',origin + '/']]);
}

async function run() {
  await workerTests();
  const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
  const browser = await engine.launch();
  try {
    const ctx = await browser.newContext({baseURL:origin, viewport:{width:320,height:568},
      isMobile:true,hasTouch:true,serviceWorkers:'block',reducedMotion:'reduce'});
    await ctx.addInitScript(() => {
      const store = sessionStorage;
      const item = {
        endpoint:'https://push.example.invalid/phone',
        unsubscribe:async () => { store.removeItem('active'); return true; },
        toJSON:() => ({keys:{p256dh:btoa(String.fromCharCode(4) + 'x'.repeat(64)), auth:btoa('x'.repeat(16))}})
      };
      const registration = {pushManager:{
        getSubscription:async () => store.active ? item : null,
        subscribe:async () => { store.active = '1'; return item; }
      }};
      const worker = Object.assign(new EventTarget(), {
        register:async () => Object.assign(new EventTarget(),registration), ready:Promise.resolve(registration),
        getRegistration:async () => registration
      });
      Object.defineProperty(navigator,'serviceWorker',{value:worker});
      Object.defineProperty(window,'PushManager',{value:class {}});
      Object.defineProperty(window,'Notification',{value:{
        permission:'granted',requestPermission:async () => {
          store.prompts=String(Number(store.prompts || 0)+1); return 'granted';
        }
      }});
    });
    await ctx.route('**/*', r => {
      const url = new URL(r.request().url());
      if (url.origin !== origin) return r.abort();
      if (url.pathname === '/api/push/test') return r.fulfill({json:{ok:true,message:'模拟投递完成'}});
      return r.continue();
    });
    const page = await ctx.newPage();
    page.setDefaultTimeout(7500);
    const errors = [];
    page.on('pageerror',err => errors.push(err.message));
    await page.goto('/admin/notifications');
    await page.fill('#UserName',account[1]);
    await page.fill('#Password',account[2]);
    await page.click('.auth-card button');
    const toggle = page.locator('[data-push-toggle]');
    await page.waitForSelector('[data-push-toggle][data-state=off]:enabled');
    assert.equal(await page.evaluate(() => sessionStorage.prompts),undefined);
    await toggle.tap();
    await page.waitForSelector('.device-card');
    assert.equal(await page.evaluate(() => sessionStorage.prompts),'1');
    assert.equal(await page.locator('.device-preview button').innerText(),'开启通知详情');
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    if (process.env.OURSTORY_TEST_SHOTS) {
      await page.locator('.device-card').scrollIntoViewIfNeeded();
      await page.screenshot({path:process.env.OURSTORY_TEST_SHOTS + '/12-device.png'});
    }
    await page.click('.device-preview button');
    await page.waitForSelector('.admin-dialog-actions [data-dialog-cancel]:focus');
    await page.click('[data-dialog-ok]');
    await page.getByText('隐藏通知详情',{exact:true}).waitFor();
    await page.click('.device-preview button');
    await page.getByRole('button',{name:'开启通知详情',exact:true}).waitFor();
    await page.click('[data-device-test]');
    await page.getByText('模拟投递完成',{exact:true}).waitFor();
    await page.waitForSelector('[data-push-toggle][data-state=on]');
    await toggle.tap();
    await page.waitForSelector('[data-push-toggle][data-state=off]');
    await page.waitForSelector('.device-card',{state:'detached'});
    assert.deepEqual(errors,[]);
    console.log('Worker navigation, simulated device registration, preview preference and cancellation passed');
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error); process.exitCode=1;});
