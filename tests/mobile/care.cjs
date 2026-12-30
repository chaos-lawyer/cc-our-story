// 在 run.sh 的独立空站点上，通过两个互不共享 Cookie 的页面验证花信隐私。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const credentials = [...fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8')
  .matchAll(/登录名 (\w+)，初始口令 (\S+)/g)];
const errors = [];
const shots = process.env.OURSTORY_TEST_SHOTS;
const tap = (page, selector) => page.locator(selector).first().tap();
const submit = (page, selector) => Promise.all([page.waitForEvent('load'), tap(page, selector)]);
const day = '[data-day-editor]';
const note = day + ' textarea[name=note]';
const visibility = day + ' select[name=visibility]';
const saveDay = day + ' button[type=submit]';
const log = '[data-agenda-body] .cycle-agenda-log';
const privateText = '只写给自己的心情';
const request = '今晚可以帮我洗碗吗？';

async function device(browser, account, width) {
  const page = await browser.newPage({
    baseURL: origin, viewport: { width, height: 840 }, hasTouch: true,
    isMobile: true, serviceWorkers: 'block', reducedMotion: 'reduce'
  });
  await page.route('**/*', route => new URL(route.request().url()).origin === origin
    ? route.continue() : route.abort());
  page.setDefaultTimeout(8000);
  page.on('pageerror', error => errors.push(error.message));
  page.on('response', response => {
    if (response.status() >= 500) errors.push(response.url());
  });
  await page.goto('/login');
  await page.fill('#UserName', account);
  await page.fill('#Password', credentials.find(user => user[1] === account)[2]);
  await submit(page, '.auth-card button[type=submit]');
  return page;
}

async function openCalendar(page) {
  await page.goto('/cycles');
  await page.locator('[data-agenda-edit]').waitFor();
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
}

async function homeStatus(page) {
  await page.goto('/');
  return await page.innerText('.home-pins a[href="/cycles"] em');
}

async function run() {
  const browser = await engine.launch();
  try {
    const girl = await device(browser, 'girl', 390);
    const boy = await device(browser, 'boy', 320);
    for (const page of [boy, girl]) {
      await page.goto('/');
      assert.equal(await page.locator('main a[href="/cycles"]').count(), 0);
      await tap(page, '.mobile-dock [data-more-open]');
      await tap(page, '#more-places [data-nav-edit]');
      await page.uncheck('[data-pin=plans]');
      await page.check('[data-pin=cycles]');
      await page.waitForSelector('.choose-pins[data-keys="checklist,cycles"]', {state:'attached'});
      await tap(page, '[data-more-close]');
    }
    await openCalendar(girl);
    await tap(girl, '[data-cycle-open=start-record]');
    const start = '[data-cycle-dialog=start-record]';
    assert.equal(await girl.inputValue(start + ' select[name=visibility]'), 'Private');
    await submit(girl, start + ' button[type=submit]');
    await girl.locator('[data-cycle-open=end-record]').waitFor();
    assert.match(await homeStatus(girl), /点击查看/);
    await openCalendar(girl);
    await submit(girl, 'button[name=show]');
    assert.match(await homeStatus(girl), /第 1 天/);
    assert.match(await homeStatus(boy), /点击查看/);
    await openCalendar(boy);
    assert.equal(await boy.locator('[data-cycle-open=end-record]').count(), 0);
    await openCalendar(girl);
    await submit(girl, 'button[name=show]');
    assert.match(await homeStatus(girl), /点击查看/);

    await openCalendar(girl);
    await tap(girl, '[data-agenda-edit]');
    assert.equal(await girl.inputValue(visibility), '1');
    await tap(girl, '.is-daily label:has([data-module-toggle])');
    await girl.fill(note, privateText);
    await tap(girl, saveDay);
    await girl.locator(log).filter({ hasText: privateText }).waitFor();
    await openCalendar(boy);
    assert.equal(await boy.locator(log).count(), 0);
    assert.equal(await boy.locator('.cycle-care').count(), 0);

    await tap(girl, log + ' .cycle-log-actions button');
    assert.equal(await girl.inputValue(note), privateText);
    await girl.selectOption(visibility, '2');
    await girl.fill(day + ' textarea[name=careRequest]', request);
    if (shots) {
      fs.mkdirSync(shots, { recursive: true });
      await girl.locator(day).screenshot({ path: shots + '/care-editor.png' });
    }
    await submit(girl, saveDay);
    await girl.locator('.cycle-care').waitFor();
    await openCalendar(boy);
    assert.equal(await boy.locator(log).count(), 0);
    assert.ok(!(await boy.content()).includes(privateText));
    assert.equal(await boy.innerText('.cycle-care p'), request);
    if (shots) await boy.locator('.cycle-care').screenshot({ path: shots + '/care-request.png' });
    assert.deepEqual(await boy.locator('.cycle-care button[name=reply]').allTextContents(),
      ['我在', '回来抱抱你', '好，今晚我来', '想听你慢慢说']);
    await submit(boy, '.cycle-care button[value="好，今晚我来"]');
    await openCalendar(girl);
    assert.match(await girl.innerText('.cycle-care'), /好，今晚我来/);
    await submit(boy, '.cycle-care button[name=withdraw]');
    await openCalendar(girl);
    assert.equal(await girl.locator('.cycle-care strong').count(), 0);
    await tap(boy, '.cycle-care summary');
    await boy.fill('.cycle-care textarea[name=reply]', '你去休息吧，碗已经洗好了。');
    await submit(boy, '.cycle-care details button');
    await openCalendar(girl);
    assert.match(await girl.innerText('.cycle-care'), /碗已经洗好了/);
    assert.equal(await girl.locator('.cycle-care form').count(), 0);
    assert.equal(await girl.locator(log).count(), 1);

    await tap(girl, log + ' .cycle-log-actions button');
    await girl.fill(note, '改好后的心情');
    await girl.selectOption(visibility, '0');
    await submit(girl, saveDay);
    await openCalendar(boy);
    assert.match(await boy.innerText(log), /改好后的心情/);
    assert.equal(await boy.locator(log + ' .cycle-log-actions').count(), 0);
    await openCalendar(girl);
    await tap(girl, log + ' summary');
    await submit(girl, log + ' details button');
    await openCalendar(boy);
    assert.equal(await boy.locator(log).count(), 0);
    assert.equal(await boy.locator('.cycle-care').count(), 0);

    await openCalendar(girl);
    await tap(girl, '#history .cycle-correction > summary');
    await tap(girl, '#history .cycle-correction details > summary');
    await submit(girl, '#history .cycle-correction details button');
    await girl.locator('[data-cycle-open=start-record]').waitFor();
    await girl.goto('/admin/cycles');
    assert.match(await girl.innerText('[data-cycle-insight-actions]'), /测试只用虚构记录/);
    // 空站点只写入回环地址和假密钥，不发起模型请求。
    await tap(girl, 'label.panel-switch');
    await girl.fill('#Input_BaseUrl', 'http://127.0.0.1:1/v1');
    await girl.fill('#Input_Model', 'demo');
    await girl.fill('#Input_ApiKey', 'demo-key');
    await submit(girl, '[data-module-edit] button[type=submit]');
    const consent = '#cycle-consent';
    assert.match(await girl.innerText(consent), /我未同意 · 对方未同意/);
    await submit(girl, consent + ' button[name=granted]');
    assert.match(await girl.innerText(consent), /我已同意 · 对方未同意/);
    await boy.goto('/admin/cycles');
    assert.match(await boy.innerText(consent), /我未同意 · 对方已同意/);
    await submit(boy, consent + ' button[name=granted]');
    assert.match(await boy.innerText(consent), /我已同意 · 对方已同意/);
    await submit(boy, consent + ' button[name=granted]');
    assert.match(await boy.innerText(consent), /我未同意 · 对方已同意/);
    await boy.fill('#Input_Model', 'demo2');
    await submit(boy, '[data-module-edit] button[type=submit]');
    assert.match(await boy.innerText(consent), /我未同意 · 对方未同意/);
    assert.deepEqual(errors, []);
    console.log('通过：双账号花信默认私密、收起首页、只分享照顾、独立回应、更正撤回与模型分别同意');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
