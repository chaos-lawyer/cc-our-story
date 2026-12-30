// Simulate independent rollback flags and the standard HTML form with scripting disabled.
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
const base = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(base.protocol, 'http:');
assert.equal(base.hostname, '127.0.0.1');
const user = readFileSync(process.env.OURSTORY_TEST_LOG,'utf8').match(/登录名 (\w+)，初始口令 (\S+)/);

async function run() {
  const browser = await engine.launch();
  try {
    for (const scripts of [true,false]) {
      const context = await browser.newContext({ baseURL:base.origin, hasTouch:true, isMobile:true,
        viewport:{width:320,height:568}, javaScriptEnabled:scripts, serviceWorkers:'block' });
      await context.route('**/*', route => new URL(route.request().url()).origin === base.origin
        ? route.continue() : route.abort());
      const page = await context.newPage();
      page.setDefaultTimeout(6000);
      await page.goto('/login?returnUrl=https%3A%2F%2Fexample.invalid');
      await page.fill('#UserName',user[1]);
      await page.fill('#Password',user[2]);
      await page.click('.auth-card button[type=submit]');
      await page.waitForURL('/');
      assert.ok(await page.isVisible('.site-nav nav'));
      const logo = await page.locator('.site-nav .brand-name').boundingBox();
      const nav = await page.locator('.site-nav nav').boundingBox();
      assert.ok(logo && logo.width > 0 && logo.y + logo.height <= nav.y, '窄屏兼容导航应在站名下方');
      assert.ok(nav.x >= 0 && nav.x + nav.width <= 321, '兼容导航不应溢出窄屏');
      assert.equal(await page.locator('.site-nav nav > a:visible').count(), scripts ? 6 : 7);
      assert.equal(await page.locator('.site-nav nav a[href="/calendar"]:visible').count(), 1);
      assert.equal(await page.locator('.mobile-dock').count(),0);
      const more = page.locator('.site-nav nav [data-more-open]:visible');
      assert.equal(await more.count(), scripts ? 1 : 0, '仅在脚本可用时显示更多按钮');
      if (scripts) {
        await more.click();
        await page.waitForSelector('#more-places[open]');
        assert.equal(await page.locator('#more-places a[data-place]:visible').count(), 10);
        await page.click('#more-places [data-more-close]');
        await page.waitForFunction(() => !history.state?.storyLayer);
        assert.equal(await more.getAttribute('aria-expanded'), 'false');
      } else {
        assert.equal(await page.locator('.home-pins a:visible').count(), 2);
        await page.click('.fallback-more');
        await page.waitForURL('/navigation');
        assert.equal(await page.locator('main nav[aria-label="全部栏目"] a:visible').count(), 15);
        const list = await page.locator('main nav a[href="/checklist"]').boundingBox();
        const pact = await page.locator('main nav a[href="/pacts"]').boundingBox();
        assert.ok(Math.abs(pact.x - list.x) < 1 && pact.y >= list.y + list.height - 1, '无脚本时公约也应排在清单下方');
        assert.equal(await page.locator('main form[aria-label="桌面导航"] option[value=calendar]').count(), 0);
        const form = page.locator('main form[aria-label="首页常用入口"]');
        const slots = form.locator('select');
        assert.equal(await slots.nth(0).inputValue(), 'checklist');
        assert.equal(await slots.nth(1).inputValue(), 'plans');
        await slots.nth(0).selectOption('tree');
        await slots.nth(1).selectOption('none');
        await Promise.all([page.waitForEvent('load'), form.locator('button').click()]);
        assert.equal(await slots.nth(0).inputValue(), 'tree');
        assert.equal(await slots.nth(1).inputValue(), 'none');
        await page.goto('/');
        assert.equal(await page.locator('.home-pins a:visible').count(), 1);
        assert.equal(await page.getAttribute('.home-pins a', 'href'), '/tree');
      }
      await page.goto('/memories/calendar?year=2024&month=2');
      await page.click('.mem-day[data-day="29"]');
      await page.waitForSelector('#day-29 .day-write');
      assert.equal(await page.locator('.mem-day-list:visible').count(), 1);
      assert.match(await page.getAttribute('#day-29 .day-write', 'href'), /2024-02-29/);
      await page.goto('/admin/moments/edit');
      assert.equal(await page.getAttribute('[data-moment-editor]','data-mobile'),'0');
      assert.equal(await page.getAttribute('#synology-picker','data-enhanced'),'0');
      assert.ok(!await page.isVisible('.write-tools'));
      const title = '兼容模式草稿 ' + (scripts ? 'A' : 'B');
      await page.fill('[data-markdown-editor]', '只存草稿，不发布');
      await page.fill('#Input_Title',title);
      await page.press('#Input_Title','Enter');
      assert.equal(new URL(page.url()).pathname,'/admin/moments/edit');
      await page.click('.write-desktop [value=draft]');
      await page.waitForURL('**/admin/moments?filter=drafts');
      assert.ok((await page.textContent('body')).includes(title));
      await context.close();
    }
    console.log('Compatibility layout and script-free draft submission passed');
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error); process.exitCode=1;});
