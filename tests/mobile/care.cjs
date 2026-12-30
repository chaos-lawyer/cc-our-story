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
  assert.equal(await page.locator('.cycle-privacy form[action*="handler=Calendar"]').count(), 0);
}

async function checkCoupleCalendar(page, audience) {
  const response = await page.goto('/calendar');
  assert.match(response.headers()['cache-control'], /no-store/);
  const selected = page.locator('.mem-day-list:visible');
  await selected.waitFor();
  const events = selected.locator('.day-event:has(a[href^="/cycles"])');
  assert.doesNotMatch(await page.content(), /只写给自己的心情|今晚可以帮我洗碗吗|这段备注留在花信里/);
  if (audience === 'hidden') {
    assert.equal(await events.count(), 0);
    assert.equal(await page.locator('.mem-day[aria-current=date] .mark-cycle').count(), 0);
    return;
  }
  assert.equal(await events.count(), 1);
  assert.ok(await page.isVisible('.mem-day[aria-current=date] .mark-cycle'));
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
  assert.match(await events.innerText(), /花信开始/);
  if (audience === 'private') {
    assert.match(await events.innerText(), /仅自己/);
  } else {
    assert.equal(await events.getAttribute('data-group'), 'cycle');
    assert.doesNotMatch(await events.innerText(), /仅自己/);
  }
}

// 主页面、日历、表单、弹层在手机和桌面都应保持与小窝其余页面相近的阅读字号。
async function checkType(page, groups) {
  for (const [size, selector] of Object.entries(groups)) {
    for (const name of selector.split(',')) {
      const measured = await page.locator(name.trim()).first().evaluate(el => parseFloat(getComputedStyle(el).fontSize));
      assert.ok(measured >= Number(size), name + ' 字号过小 ' + measured);
    }
  }
  const overflow = await page.evaluate(() => [...document.querySelectorAll(
    'html, .cycle-shell, .cycle-heading-actions, .cycle-calendar, .calendar-stepper, .cycle-calendar-actions, ' +
    '.cycle-dialog.is-open .cycle-dialog-card, .cycle-day-editor.is-open, .cycle-timeline-card, .cycle-log-module-body'
  )].filter(el => el.scrollWidth > el.clientWidth + 1).map(el => el.className || el.tagName));
  assert.deepEqual(overflow, [], '花信界面横向溢出');
}

async function checkViews(page) {
  for (const width of [320, 601, 1200, 390]) {
    await page.setViewportSize({width, height: 840});
    await checkType(page, {
      13: '.cycle-calendar-legend, .cycle-stats p',
      14: '.cycle-heading-tags .cycle-phase, .cycle-stats article > span, .cycle-disclaimer span',
      15: '.cycle-heading > span, .cycle-action, .cycle-status-copy > span, .cycle-calendar-help, .calendar-today, .calendar-day-number'
    });
    assert.ok(await page.locator('.calendar-day.is-today .calendar-day-number').evaluate(el => {
      const style = getComputedStyle(el);
      return style.color !== style.backgroundColor;
    }), '经期与今天同时标记时数字仍可读');
    await page.waitForFunction(() => [...document.querySelectorAll('[data-summary-text]')].every(text =>
      text.scrollHeight <= text.clientHeight + 1 || !text.parentElement.querySelector('button').hidden));
    if (shots && [320, 1200, 390].includes(width)) {
      await page.evaluate(() => { document.activeElement.blur(); scrollTo({top:0, behavior:'instant'}); });
      await page.screenshot({path: shots + '/cycle-' + width + '.png', animations:'disabled'});
      await page.locator('.cycle-calendar-header').scrollIntoViewIfNeeded();
      await page.locator('.cycle-calendar-header').evaluate(el => el.scrollIntoView({block:'start',behavior:'instant'}));
      if (width === 1200) await page.locator('.cycle-calendar').screenshot({path: shots + '/calendar-' + width + '.png', animations:'disabled'});
      else await page.screenshot({path: shots + '/calendar-' + width + '.png', animations:'disabled'});
      await page.locator('.cycle-history').screenshot({path: shots + '/history-' + width + '.png', animations:'disabled'});
      await page.evaluate(() => scrollTo({top:0, behavior:'instant'}));
    }
    if (width === 320) {
      const today = page.locator('.calendar-day.is-today .calendar-day-number');
      const lightText = await today.evaluate(el => getComputedStyle(el).color);
      await page.emulateMedia({colorScheme: 'dark'});
      await page.waitForSelector('html[data-theme=dark]');
      assert.notEqual(await today.evaluate(el => getComputedStyle(el).color), lightText, '深色模式下今日数字应反色');
      if (shots) {
        await page.locator('.cycle-calendar-header').evaluate(el => el.scrollIntoView({block:'start',behavior:'instant'}));
        await page.screenshot({path: shots + '/calendar-dark-320.png', animations:'disabled'});
      }
      await page.emulateMedia({colorScheme: 'light'});
      await page.waitForSelector('html[data-theme=light]');
      await page.evaluate(() => scrollTo({top:0, behavior:'instant'}));
      await tap(page, '[data-cycle-open=create-record]');
      await checkType(page, {
        14: '.cycle-dialog.is-open .date-field > label, .cycle-dialog.is-open .cycle-visibility small',
        16: '.cycle-dialog.is-open textarea, .cycle-dialog.is-open input[type=date], .cycle-dialog.is-open select'
      });
      if (shots) await page.screenshot({path: shots + '/record-320.png'});
      await tap(page, '.cycle-dialog.is-open .cycle-dialog-close');
      await page.locator('.cycle-dialog.is-open').waitFor({state:'hidden'});
    }
  }
}

async function homeStatus(page) {
  await page.goto('/');
  return await page.innerText('.home-pins a[href="/cycles"] em');
}

async function run() {
  const browser = await engine.launch();
  try {
    if (shots) fs.mkdirSync(shots, {recursive: true});
    const girl = await device(browser, 'girl', 390);
    const boy = await device(browser, 'boy', 320);
    for (const page of [boy, girl]) {
      await page.goto('/');
      assert.equal(await page.locator('main a[href="/cycles"]').count(), 0);
      await tap(page, '.site-nav .mobile-more[data-more-open]');
      await tap(page, '#more-places [data-nav-edit]');
      await page.uncheck('[data-pin=plans]');
      await page.check('[data-pin=cycles]');
      await page.waitForSelector('.choose-pins[data-keys="checklist,cycles"]', {state:'attached'});
      await tap(page, '[data-more-close]');
    }
    await openCalendar(girl);
    await tap(girl, '[data-cycle-open=start-record]');
    const start = '[data-cycle-dialog=start-record]';
    assert.equal(await girl.inputValue(start + ' select[name=visibility]'), 'Shared');
    assert.equal(await girl.inputValue('[data-cycle-dialog=create-record] select[name=visibility]'), 'Shared');
    await girl.selectOption(start + ' select[name=visibility]', 'Private');
    await submit(girl, start + ' button[type=submit]');
    await girl.locator('[data-cycle-open=end-record]').waitFor();
    await girl.locator('.calendar-day-number').first().waitFor();
    await checkViews(girl);
    await checkCoupleCalendar(girl, 'private');
    await checkCoupleCalendar(boy, 'hidden');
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
    await checkType(girl, {
      14: '.cycle-day-editor-head div > span, .cycle-log-module-head small, [data-audience]',
      15: '.cycle-day-editor-actions .cycle-action, .cycle-log-module-head h4',
      16: note + ', ' + visibility
    });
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
      await girl.locator(day).screenshot({ path: shots + '/care-editor.png' });
    }
    await submit(girl, saveDay);
    await girl.locator('.cycle-care').waitFor();
    await checkCoupleCalendar(boy, 'hidden');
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

    // 只修改源记录的可见范围，两人日历随之变化，备注始终留在花信里。
    await openCalendar(girl);
    await tap(girl, '#history .cycle-correction > summary');
    await girl.selectOption('#history .cycle-correction select[name=visibility]', 'Shared');
    await girl.fill('#history .cycle-correction textarea[name=note]', '这段备注留在花信里');
    await submit(girl, '#history .cycle-correction > form button[type=submit]');
    for (const page of [girl, boy]) await checkCoupleCalendar(page, 'shared');
    await openCalendar(girl);
    await tap(girl, '#history .cycle-correction > summary');
    await tap(girl, '#history .cycle-correction details > summary');
    await submit(girl, '#history .cycle-correction details button');
    await girl.locator('[data-cycle-open=start-record]').waitFor();
    for (const page of [girl, boy]) await checkCoupleCalendar(page, 'hidden');

    // 不改任何选项，直接记下开始日期。另一半还能按花信筛选，当天不出现在仅自己列表中。
    await openCalendar(girl);
    await tap(girl, '[data-cycle-open=start-record]');
    await submit(girl, start + ' button[type=submit]');
    for (const page of [girl, boy]) await checkCoupleCalendar(page, 'shared');
    await boy.goto('/calendar?scope=cycle');
    assert.equal(await boy.inputValue('.day-scope select'), 'cycle');
    assert.match(await boy.innerText('.mem-day-list:visible'), /花信开始/);
    assert.ok(await boy.isVisible('a[href*="view=next"][href*="scope=cycle"]'));
    await boy.goto('/calendar?scope=personal');
    assert.equal(await boy.locator('.day-event a[href^="/cycles"]').count(), 0);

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
    console.log('通过：花信自动进入双人日历、私密与共享范围、收起首页、只分享照顾、独立回应、更正撤回与模型分别同意');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
