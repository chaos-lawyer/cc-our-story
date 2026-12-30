// 仅供 run.sh 创建的空白回环测试站点。使用独立的两人上下文，禁止外部请求。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const log = fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8');
const errors = [];
const shots = process.env.OURSTORY_TEST_SHOTS;

async function account(browser, name) {
  const page = await browser.newPage({ baseURL: origin, viewport: { width: 390, height: 844 },
    hasTouch: true, isMobile: true, reducedMotion: 'reduce', serviceWorkers: 'block' });
  page.setDefaultTimeout(9000);
  await page.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
  page.on('pageerror', e => errors.push(e.message));
  if (name) {
    const match = [...log.matchAll(/登录名 (boy|girl)，初始口令 (\S+)/g)].find(m => m[1] === name);
    assert.ok(match);
    await page.goto('/login');
    await page.fill('#UserName', name);
    await page.fill('#Password', match[2]);
    await page.tap('.auth-card button[type=submit]');
    await page.waitForURL(url => url.pathname !== '/login');
  }
  return page;
}

async function snapshot(page, name, prefix = "pact-care") {
  for (const width of [320, 760, 1040, 1366, 390]) {
    await page.setViewportSize({ width, height: 844 });
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), name + ' 横向溢出 ' + width);
  }
  if (shots) await page.screenshot({path: shots + "/" + prefix + "-" + name + '.png', animations: 'disabled'});
}

async function submit(page, button) {
  await Promise.all([page.waitForEvent('load'), page.locator(button).first().tap()]);
  assert.equal(await page.locator('.admin-error, .shop-flash.is-bad').count(), 0);
}
module.exports = { engine, account, snapshot, submit, errors, shots };
