// New isolated loopback instance only. No real devices, credentials, messages or photos.
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
const base = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(base.protocol, 'http:');
assert.equal(base.hostname, '127.0.0.1');
const users = Array.from(readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').matchAll(/登录名 (\w+)，初始口令 (\S+)/g));
const capture = process.env.OURSTORY_TEST_SHOTS;
const options = { baseURL: base.origin, viewport: {width:390, height:844},
  isMobile: true, hasTouch: true, reducedMotion:'reduce' };

async function run() {
  const browser = await engine.launch(engine === webkit ? {} : { args: ['--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1'] });
  try {
    const errors = [];
    const context = await browser.newContext(options);
    context.on('page', page => {
      page.on('pageerror', err => errors.push(err.message));
      page.setDefaultTimeout(6500);
    });
    const page = await context.newPage();
    const shot = async name => {
      if (capture) await page.screenshot({path: capture + '/' + name + '.png', animations: 'disabled'});
    };
    const login = async (tab, idx, url = '/') => {
      await tab.fill('#UserName', users[idx][1]);
      await tab.fill('#Password', users[idx][2]);
      await Promise.all([tab.waitForURL(url), tab.click('.auth-card button[type=submit]')]);
    };
    const resize = async (width, height) => {
      await page.setViewportSize({width, height});
      await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
        '整页越界 ' + new URL(page.url()).pathname + ' ' + width);
    };
    const calendar = '/memories/calendar?year=2024&month=2';
    await page.goto(calendar + '&draft=secret');
    assert.equal(new URL(page.url()).searchParams.get('returnUrl'), calendar);
    assert.equal(await page.isChecked('#RememberMe'), false);
    await shot('01-login');
    await login(page, 0, calendar);
    for (const [path, source] of [[calendar, 'memories'], ['/moments', 'moments'], ['/', 'home']]) {
      await page.goto(path);
      assert.ok((await page.getAttribute('.dock-compose','href')).endsWith('from=' + source));
      await page.click('.dock-compose');
      await page.waitForURL('**/admin/moments/edit?*');
      assert.equal(await page.locator('.mobile-dock:visible').count(), 0);
      await page.goto(path);
    }
    for (const width of [320,360,390,430,760,761,800,801,1040,1041,1366]) {
      await resize(width, width === 320 ? 568 : 844);
      assert.equal(await page.isVisible('.mobile-dock'), width <= 1040);
      assert.equal(await page.isVisible('.site-nav nav'), width > 1040);
      const items = await page.locator('nav:visible > :is(a,button)').evaluateAll(nodes =>
        nodes.map(n => [n.getAttribute('aria-label') || n.innerText, n.offsetWidth, n.offsetHeight]));
      assert.ok(items.length === (width <= 1040 ? 5 : 7) && items.every(([name,w,h]) =>
        name.trim() && (width > 1040 || (w >= 44 && h >= 44))), '导航 ' + width + ' ' + JSON.stringify(items));
      if ([320,390,761,1366].includes(width)) await shot('02-home-' + width);
    }
    await resize(390,844);
    await page.click('[data-more-open]');
    const inMenu = selector => page.evaluate(s => document.activeElement.closest(s) !== null,selector);
    assert.ok(await inMenu('#more-places'));
    await shot('03-more');
    await page.click('.choose-pins summary');
    await page.check('[data-pin="shop"]');
    await page.keyboard.press('Shift+Tab');
    assert.ok(await inMenu('#more-places'));
    await page.goBack();
    await page.waitForSelector('[data-more-open][aria-expanded=false]');
    assert.ok(await inMenu('[data-more-open]'));
    assert.ok(await page.isVisible('.home-pins a[href="/shop"]'));
    for (const mode of ['light','dark','auto']) {
      await page.click('.site-nav [data-theme-toggle]');
      assert.equal(await page.getAttribute('html','data-theme-mode'),mode);
      if (mode === 'dark') await shot('04-dark');
    }
    await resize(667,320);
    await page.click('[data-more-open]');
    await page.locator('#more-places [data-theme-toggle]').scrollIntoViewIfNeeded();
    await page.keyboard.press('Escape');
    await page.waitForFunction(() => !history.state?.storyLayer);
    await page.goto('/admin/notifications');
    await resize(320,568);
    await page.click('[data-sheet-open]');
    await page.waitForSelector('.admin-sheet.is-open');
    assert.ok(await inMenu('.admin-sheet-card'));
    assert.equal(await page.locator('.admin-sheet-links a').count(),15);
    await shot('05-admin');
    await page.locator('.admin-sheet-dismiss').click();
    await page.waitForFunction(() => !history.state?.storyLayer);
    assert.ok(await inMenu('[data-sheet-open]'));
    await page.click('.install-help summary');
    await shot('06-notify');
    if (engine === chromium) {
      await page.evaluate(() => navigator.serviceWorker.ready.then(() => true));
      await context.setOffline(true);
      const offline = await page.goto('/moments');
      assert.equal(offline.status(),503);
      assert.equal(offline.headers()['cache-control'], 'no-store');
      assert.equal(await page.textContent('h1'),'暂时无法连接');
      await context.setOffline(false);
      await page.click('a');
      await page.waitForSelector('.mobile-dock');
      assert.deepEqual(await page.evaluate(() => caches.keys()), []);
    }
    await page.goto('/admin/moments/edit');
    const title = page.locator('input[name="Input.Title"]');
    await title.fill('保持本页');
    if (engine === chromium) {
      await page.evaluate(() => navigator.serviceWorker.dispatchEvent(new MessageEvent('message', {
        data: {type:'story-notice',target:'/notice/test',force:true}
      })));
      await page.click('.net-note button');
    }
    assert.equal(await title.inputValue(), '保持本页');
    const second = await context.newPage();
    await second.goto('/logout');
    await page.waitForSelector('.session-screen[open]');
    assert.ok(!await title.isVisible());
    await login(second, 1);
    await page.waitForSelector('.session-screen[open] a[href="/"]');
    assert.ok(!await title.isVisible());
    await second.goto('/logout');
    await login(second, 0);
    await title.waitFor({state:'visible'});
    assert.equal(await title.inputValue(), '保持本页');
    await page.close();
    await second.goto('/admin/settings');
    await second.click('.site-privacy button');
    await second.waitForSelector('.admin-dialog-actions [data-dialog-cancel]:focus');
    await second.click('[data-dialog-ok]');
    await second.waitForSelector('.site-privacy [name=makePrivate][value=true]',{state:'attached'});
    const guest = await browser.newPage(options);
    await guest.goto('/');
    assert.equal(await guest.locator('.mobile-dock > *').count(),4);
    assert.equal(await guest.locator('a[href^="/admin/moments/edit"],a[href^="/memories"],a[href="/affinity"],a[href="/cycles"]').count(),0);
    const denied = await guest.request.get('/memories?year=2025&token=private', {maxRedirects:0});
    assert.equal(denied.status(),302);
    const target = new URL(denied.headers().location, base);
    assert.equal(target.pathname, '/login');
    assert.equal(target.searchParams.get('returnUrl'), '/memories?year=2025');
    await guest.goto('/admin/moments/edit');
    assert.ok(new URL(guest.url()).pathname === '/login');
    assert.deepEqual(errors,[]);
    console.log(engine.name(), 'navigation, privacy, browser history and session switching passed');
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error); process.exitCode=1;});
