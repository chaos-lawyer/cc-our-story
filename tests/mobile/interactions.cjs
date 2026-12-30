// 仅面向临时的全新本地实例。样本通过页面创建，禁止向站外发出请求。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;

const instance = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(instance.hostname, '127.0.0.1');
const log = fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8');
const errors = [];
const visible = (page, selector) => page.locator(selector).first().waitFor({ state: 'visible' });
const hidden = (page, selector) => page.locator(selector).first().waitFor({ state: 'hidden' });
const tap = (page, selector) => page.locator(selector).first().tap();
const onlyLocal = route => new URL(route.request().url()).origin === instance.origin ? route.continue() : route.abort();

async function login(browser, username) {
  const credential = [...log.matchAll(/登录名 (\w+)，初始口令 (\S+)/g)].find(m => m[1] === username);
  assert.ok(credential, '请使用刚初始化的测试数据库');
  const context = await browser.newContext({
    baseURL: instance.origin, viewport: { width: 390, height: 844 },
    hasTouch: true, isMobile: true, reducedMotion: 'reduce', serviceWorkers: 'block'
  });
  await context.route('**/*', onlyLocal);
  const page = await context.newPage();
  page.setDefaultTimeout(8000);
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('/login');
  await page.fill('#UserName', username);
  await page.fill('#Password', credential[2]);
  await tap(page, 'button[type=submit]');
  await page.waitForURL(url => url.pathname !== '/login');
  return page;
}

async function homeOrder(page, guest) {
  const field = '#Input_HomeGirlOnLeft';
  const shots = process.env.OURSTORY_TEST_SHOTS;
  const people = async view => view.locator('.couple .person').evaluateAll(cards => cards.map(card => ({
    role: card.querySelector('[data-heart-count]').dataset.heartCount,
    avatar: card.querySelector('.avatar').className,
    label: card.querySelector('p').textContent,
    name: card.querySelector('h2').textContent,
    sentence: card.querySelector('.person-line').textContent
  })));
  async function saveOrder(value) {
    await page.selectOption(field, value);
    await Promise.all([page.waitForEvent('load'), tap(page, '[data-settings-form] button[type=submit]')]);
    await visible(page, '.admin-flash');
    assert.equal(await page.inputValue(field), value);
  }

  assert.equal(await page.inputValue(field), 'false');
  const [boy, girl] = await people(guest);
  assert.deepEqual([boy.role, girl.role], ['boy', 'girl']);
  // 同页其他设置校验失败时，不能让未保存的位置进入首页缓存。
  const previousMax = await page.inputValue('#Input_ShopPriceMax');
  await page.selectOption(field, 'true');
  await page.fill('#Input_ShopPriceMax', '1');
  await Promise.all([page.waitForEvent('load'), tap(page, '[data-settings-form] button[type=submit]')]);
  await visible(page, '.admin-error');
  await guest.reload();
  assert.deepEqual(await people(guest), [boy, girl]);
  await page.fill('#Input_ShopPriceMax', previousMax);
  await saveOrder('true');
  if (shots) {
    await tap(page, 'a[href="#settings-home"]');
    await page.screenshot({path: shots + '/home-order-setting.png', animations: 'disabled'});
  }
  await page.goto('/');
  await guest.reload();
  for (const view of [page, guest]) {
    assert.deepEqual(await people(view), [girl, boy]);
    const [left, heart, right] = await view.locator('.couple > *').evaluateAll(nodes =>
      nodes.map(node => node.getBoundingClientRect().x));
    assert.ok(left < heart && heart < right);
    if (shots) await view.screenshot({path: shots + '/home-girl-left-' + view.viewportSize().width + '.png'});
  }
  assert.equal(await page.getAttribute('.person-right .is-mine', 'data-heart-count'), 'boy');
  assert.equal(await guest.getAttribute('.love-mark .is-mine', 'data-heart-count'), 'guest');
  const [response] = await Promise.all([page.waitForResponse('**/api/heartbeat'), tap(page, '[data-heart]')]);
  assert.ok((await response.json()).ok);
  await guest.reload();
  assert.deepEqual(await guest.locator('.miss-count strong').allTextContents(), ['0', '1']);
  await page.goto('/admin/settings');
  await saveOrder('false');
  await guest.reload();
  assert.deepEqual(await people(guest), [boy, girl]);
  assert.deepEqual(await guest.locator('.miss-count strong').allTextContents(), ['1', '0']);
}

async function admin(page) {
  await page.goto('/admin/settings');
  await page.fill('#Input_SiteTitle', '测试站点');
  await tap(page, '.site-privacy button');
  await visible(page, '.admin-dialog.is-open');
  assert.match(await page.innerText('.admin-dialog-title'), /还没保存/);
  await tap(page, '.admin-dialog-actions [data-dialog-cancel]');
  assert.equal(await page.inputValue('#Input_SiteTitle'), '测试站点');
  await tap(page, '.site-privacy button');
  await Promise.all([
    page.waitForEvent('load'), tap(page, '.admin-dialog-actions [data-dialog-ok]')
  ]);
  assert.equal(await page.inputValue('#Input_SiteTitle'), '测试站点');
  await tap(page, '.site-privacy button');
  await visible(page, '.admin-dialog.is-open');
  assert.match(await page.innerText('.admin-dialog-title'), /允许访客访问/);
  assert.ok(await page.locator('.admin-dialog-actions [data-dialog-cancel]:focus').count());
  await tap(page, '.admin-dialog-actions [data-dialog-cancel]');
  // 模拟确认脚本未加载。复选框回退到浏览器校验，不能点一次就开放站点。
  await page.route('**/assets/admin-modules.js*', route => route.abort(), { times: 1 });
  await page.reload();
  await visible(page, '[data-privacy-consent]');
  await tap(page, '.site-privacy button');
  assert.equal(await page.locator('[name=confirmed]:invalid').count(), 1);
  await page.reload();
  // 只在隔离实例切换，并核对另一个未登录页面的实际访问权限。
  const guest = await page.context().browser().newPage({ baseURL: instance.origin, serviceWorkers: 'block' });
  await guest.route('**/*', onlyLocal);
  for (const allowed of [true, false]) {
    await tap(page, '.site-privacy button');
    await Promise.all([page.waitForEvent('load'), tap(page, '.admin-dialog-actions [data-dialog-ok]')]);
    if (allowed) {
      await visible(page, '.site-privacy button:disabled');
      await guest.goto('/');
      assert.equal(new URL(guest.url()).pathname, '/login');
      const partner = await login(page.context().browser(), 'girl');
      await partner.goto('/admin/settings');
      await tap(partner, '.site-privacy button');
      await Promise.all([partner.waitForEvent('load'), tap(partner, '.admin-dialog-actions [data-dialog-ok]')]);
      await partner.context().close();
      await page.reload();
    }
    await guest.goto('/');
    assert.equal(new URL(guest.url()).pathname, allowed ? '/' : '/login');
    if (allowed) {
      await homeOrder(page, guest);
      await guest.goto('/anniversaries');
      await visible(guest, '.memory-overview');
      assert.equal(await guest.locator('.overview-private').count(), 0);
    }
  }
  await guest.close();
  await page.goto('/admin/backups');
  await Promise.all([page.waitForEvent('load'), tap(page, '[data-request-backup] button')]);
  await visible(page, '.module-table td:has-text("手动")');
}

async function anniversaries(page) {
  await page.goto('/admin/anniversaries/edit');
  await page.fill('#Input_Title', '临时纪念日');
  await tap(page, '[data-module-edit] button[type=submit]');
  await page.waitForURL('**/admin/anniversaries');
  const request = '**/anniversaries?handler=Calendar*';
  await page.route(request, route => route.abort(), { times: 1 });
  await page.goto('/anniversaries');
  await visible(page, '[data-calendar-status] button');
  assert.ok(await page.isDisabled('[data-calendar-next]'));
  await tap(page, '[data-calendar-status] button');
  await visible(page, '.calendar-day');
  // 只延迟请求来模拟慢网，断言按界面状态等待。
  await page.route(request, async route => {
    await new Promise(resolve => setTimeout(resolve, 250));
    await route.continue();
  });
  await tap(page, '[data-calendar-mode=lunar]');
  await tap(page, '[data-calendar-mode=solar]');
  await hidden(page, '[data-calendar-status]');
  assert.equal(await page.getAttribute('[data-calendar-mode=solar]', 'aria-pressed'), 'true');
  const month = Number(await page.inputValue('[data-calendar-month]'));
  await tap(page, '[data-calendar-next]');
  await tap(page, '[data-calendar-next]');
  await hidden(page, '[data-calendar-status]');
  assert.equal(Number(await page.inputValue('[data-calendar-month]')), (month + 1) % 12 + 1);
  await tap(page, '.calendar-day:not(.is-outside)');
  const selected = await page.getAttribute('.calendar-day.is-selected', 'aria-label');
  await tap(page, 'a[href="#timeline-title"]');
  await tap(page, 'a[href="#calendar-title"]');
  assert.equal(await page.getAttribute('.calendar-day[aria-selected=true]', 'aria-label'), selected);
}

async function cycles(page) {
  await page.goto('/cycles');
  const enable = '.is-daily label:has([data-module-toggle])';
  const note = '.is-daily textarea';
  await tap(page, '[data-agenda-edit]');
  await tap(page, enable);
  await page.fill(note, '测试补充');
  const date = await page.inputValue('[data-day-date]');
  await tap(page, '[data-calendar-previous]');
  await tap(page, '[data-day-discard] [value=keep]');
  await tap(page, '[data-agenda-edit]');
  assert.equal(await page.inputValue('[data-day-date]'), date);
  assert.equal(await page.inputValue(note), '测试补充');
  await tap(page, '[data-day-editor-cancel]');
  await tap(page, '[data-day-discard] [value=discard]');
  await hidden(page, '[data-day-editor]');
  await tap(page, '[data-agenda-edit]');
  await tap(page, enable);
  assert.equal(await page.inputValue(note), '');
  await page.fill(note, '保留本次补充');
  await tap(page, '.cycle-day-editor-actions button[type=submit]');
  await hidden(page, '[data-day-editor]');
  await visible(page, '[data-agenda-body] >> text=保留本次补充');
}

async function affinity(page) {
  await page.goto('/affinity');
  await visible(page, '[data-answer-form]');
  assert.ok(await page.locator('#daily-question').evaluate(el => el.getBoundingClientRect().top < innerHeight));
  assert.equal(await page.locator('.affinity-stats').isVisible(), false);
  const choice = await page.locator('.answer-option').count();
  if (choice) await tap(page, '.answer-option');
  else await page.fill('textarea[name=textAnswer]', '测试答案');
  await tap(page, '.answer-form [type=submit]');
  assert.ok((await page.innerText('[data-answer-summary]')).length);
  await tap(page, '[data-answer-back]');
  await page.route('**/affinity?handler=Answer*', route => route.abort(), { times: 1 });
  await tap(page, '.answer-form [type=submit]');
  await tap(page, '[data-answer-submit]');
  await visible(page, '[data-answer-error] a');
  if (choice) assert.ok(await page.locator('.answer-option input').first().isChecked());
  else assert.equal(await page.inputValue('textarea[name=textAnswer]'), '测试答案');
  await tap(page, '.answer-form [type=submit]');
  await tap(page, '[data-answer-submit]');
  await visible(page, '.waiting-state');
}

async function shop(buyer, seller) {
  await seller.goto('/admin/shop/publish');
  await seller.fill('#Input_Title', '测试心愿');
  assert.equal(await seller.isChecked('[name="Input.IsPrivate"][value="true"]'), true);
  assert.equal(await seller.isChecked('[name="Input.Gift"][value="false"]'), true);
  for (const [field, value] of [['Price', '5'], ['ListingDays', '2'], ['ValidDays', '15']]) {
    await seller.fill('#Input_' + field, value);
    const slider = seller.locator('#Input_' + field);
    assert.match(await slider.getAttribute('aria-label'), /兑换价格|上架期限|使用期限/);
    assert.equal(await slider.getAttribute('aria-valuetext'), value + (field === 'Price' ? ' 心意' : ' 天'));
  }
  await tap(seller, '[data-shop-form] button[type=submit]');
  await tap(seller, '.admin-dialog-actions [data-dialog-ok]');
  await seller.waitForURL('**/admin/shop');
  await buyer.goto('/shop');
  await tap(buyer, '[data-help-open]');
  await visible(buyer, '.shop-dialog-card.is-help');
  await buyer.goBack();
  await hidden(buyer, '.shop-dialog-card.is-help');
  const before = Number(await buyer.innerText('.shop-balance strong'));
  assert.ok(before >= 5);
  let purchases = 0;
  buyer.on('request', request => {
    if (request.url().includes('handler=Buy') && request.method() === 'POST') purchases++;
  });
  await tap(buyer, '.shop-foot button[type=submit]');
  const message = await buyer.innerText('#shop-dialog-text');
  assert.match(message, /兑换后 15 天内有效/);
  assert.ok(message.includes('预计剩余 ' + (before - 5)));
  await Promise.all([
    buyer.waitForEvent('load'),
    buyer.locator('[data-dialog-ok]').evaluate(button => { button.click(); button.click(); })
  ]);
  assert.equal(purchases, 1);
  assert.equal(Number(await buyer.innerText('.shop-balance strong')), before - 5);
  await buyer.goto('/shop/warehouse');
  await tap(buyer, '.shop-row-actions .shop-buy');
  await tap(buyer, '[data-dialog-ok]');
  await visible(buyer, '.shop-status.is-pending');
  await seller.goto('/shop/warehouse');
  await tap(seller, '.shop-row-actions .shop-buy');
  await Promise.all([seller.waitForEvent('load'), tap(seller, '[data-dialog-ok]')]);
  await buyer.reload();
  await visible(buyer, '.shop-status.is-used');
  await visible(buyer, '.wish-date a[href*="wishId"]');
  assert.equal(Number(await buyer.innerText('.shop-balance strong')), before - 5);
}

async function atmosphere(page) {
  // 禁用角色，并拦截所有手动调用，不访问真实模型。
  await page.goto('/admin/atmosphere/edit');
  await page.fill('#Input_Name', '临时角色');
  await page.fill('#Input_BaseUrl', instance.origin + '/test-only');
  await page.fill('#Input_Model', 'test-only');
  await page.fill('#Input_ApiKey', 'test-only');
  await page.uncheck('#Input_Enabled');
  await tap(page, '[data-module-edit] button[type=submit]');
  await page.waitForURL('**/admin/atmosphere');
  let calls = 0;
  await page.route('**/api/atmosphere/test', route => {
    calls++;
    return route.fulfill({ json: { ok: true, saved: false, text: '模拟回复' } });
  });
  await tap(page, '.atmosphere-try [value=true]');
  await visible(page, '.admin-dialog.is-open');
  assert.match(await page.innerText('.admin-dialog-text'), /临时角色.*评论区/);
  await tap(page, '.admin-dialog-actions [data-dialog-cancel]');
  assert.equal(calls, 0);
  await tap(page, '.atmosphere-try [value=false]');
  await tap(page, '.admin-dialog-actions [data-dialog-ok]');
  await visible(page, '.atmosphere-probe');
  assert.equal(calls, 1);
  await page.fill('#Input_QuietMinutes', '11');
  await tap(page, '.atmosphere-actions .btn-danger');
  await visible(page, '.admin-dialog.is-open');
  assert.match(await page.innerText('.admin-dialog-title'), /还没保存/);
  await tap(page, '.admin-dialog-actions [data-dialog-cancel]');
  assert.equal(await page.inputValue('#Input_QuietMinutes'), '11');
}

async function main() {
  const browser = await engine.launch();
  try {
    const page = await login(browser, 'boy');
    await admin(page);
    await anniversaries(page);
    await cycles(page);
    await affinity(page);
    await shop(page, await login(browser, 'girl'));
    await atmosphere(page);
    assert.deepEqual(errors, []);
    console.log('通过：设置、备份、纪念日、花信、答题、双账号兑换和履约、氛围组');
  } finally {
    await browser.close();
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
