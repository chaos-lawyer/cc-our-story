// 独立临时双账号站点，所有访问限定在回环地址。
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const users = [...readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').matchAll(/登录名 (boy|girl)，初始口令 (\S+)/g)];
const shots = process.env.OURSTORY_TEST_SHOTS;
const errors = [];
const submit = (page, button) => Promise.all([page.waitForEvent('load'), page.click(button)]);
async function open(browser, name) {
  const page = await browser.newPage({ baseURL: origin, viewport: { width: 390, height: 844 },
    hasTouch: true, isMobile: true, locale: 'zh-CN', serviceWorkers: 'block', reducedMotion: 'reduce' });
  await page.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
  page.setDefaultTimeout(9000);
  page.on('pageerror', error => errors.push(error.message));
  if (name) {
    const account = users.find(u => u[1] === name);
    assert.ok(account);
    await page.goto('/login');
    await page.fill('#UserName', name);
    await page.fill('#Password', account[2]);
    await page.click('.auth-card button[type=submit]');
    await page.waitForURL('/');
  }
  return page;
}
async function fit(page, prefix) {
  for (const width of [320, 761, 1200, 390]) {
    await page.setViewportSize({width, height: 844});
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), prefix + ' 横向溢出 ' + width);
    if (shots && width === 390) await page.screenshot({
      path: shots + '/' + prefix + '-screen.png', animations:'disabled'
    });
    if (shots && (width === 1200 || width === 390)) await page.screenshot({
      path: shots + '/' + prefix + '-' + width + '.png', fullPage:true, animations:'disabled'
    });
  }
}
module.exports = { assert, engine, errors, open, fit, submit };
