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

async function snapshot(page, name) {
  for (const width of [320, 760, 1040, 390]) {
    await page.setViewportSize({ width, height: 844 });
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), name + ' 横向溢出 ' + width);
  }
  if (shots) await page.screenshot({path: shots + '/together-' + name + '.png', animations: 'disabled'});
}

async function submit(page, button) {
  await Promise.all([page.waitForEvent('load'), page.locator(button).first().tap()]);
  assert.equal(await page.locator('.admin-error, .shop-flash.is-bad').count(), 0);
}
const dayBefore = date => new Date(Date.parse(date + 'T12:00:00Z') - 86400000).toISOString().slice(0, 10);
async function habits(a, b) {
  await a.goto('/habits');
  const today = await a.inputValue('.tg-form [name=start]');
  const yesterday = dayBefore(today);
  await a.fill('.tg-form [name=title]', '睡前一起读书');
  await a.fill('.tg-form [name=start]', yesterday);
  await submit(a, '.tg-form button');
  await submit(a, '.tg-habit [value=mark]');
  assert.match(await a.innerText('.tg-pair'), /我 · 1 次/);
  await b.goto('/habits');
  assert.match(await b.innerText('.tg-pair'), /对方 · 1 次/);
  await submit(b, '.tg-habit [value=mark]');
  assert.match(await b.innerText('.tg-progress'), /连续\s*1\s*天/);
  await snapshot(b, 'habits');
  for (const p of [a, b]) {
    await p.goto('/habits?day=' + yesterday);
    assert.match(await p.innerText('.tg-habit [value=mark]'), /补记/);
    await submit(p, '.tg-habit [value=mark]');
  }
  assert.match(await b.innerText('.tg-progress'), /连续\s*2\s*天/);
  await submit(b, '.tg-habit [value=pause]');
  await a.goto('/habits');
  assert.equal(await a.locator('.tg-habit [value=mark], .tg-habit [value=undo]').count(), 0);
  await submit(a, '.tg-habit [value=resume]');
  await submit(a, '.tg-habit [value=undo]');
  assert.match(await a.innerText('.tg-pair'), /我 · 0 次/);
  await b.reload();
  assert.equal(await b.locator('.tg-days .tg-full').count(), 1);
}

async function vote(page, ids) {
  for (const id of ids) await page.tap('.tg-option:has([value="' + id + '"])');
  assert.equal(await page.locator('.tg-option input:disabled').count(), 7);
  await submit(page, '.tg-submit button');
}

async function weekend(a, b) {
  await a.goto('/weekend');
  await snapshot(a, 'vote');
  await vote(a, [1, 3, 5]);
  assert.match(await a.innerText('main'), /等对方选好/);
  await b.goto('/weekend');
  assert.equal(await b.locator('.tg-option input:checked, .tg-answers, .tg-results').count(), 0);
  assert.match(await b.innerText('.tg-sub'), /对方已经选好/);
  await vote(b, [2, 3, 4]);
  assert.equal(await b.locator('.tg-match').count(), 1);
  assert.ok(await b.locator('[data-match="3"]').isVisible());
  await snapshot(b, 'match');
  await submit(b, '.tg-match button');
  assert.equal(await b.locator('.tg-plan a[href*="warehouse"]').count(), 1);
  await a.goto('/shop/warehouse');
  await submit(a, '[value=accept]');
  assert.match(await a.innerText('.wish-date'), /说好了/);
  await a.tap('.shop-row-actions .shop-buy');
  await submit(a, '[data-dialog-ok]');
  await submit(a, '.wish-date a[href^="/weekend"]');
  await a.waitForSelector('.tg-plan a[href*="wishId"]');
  await submit(a, '.tg-plan button');
  assert.equal(new URL(a.url()).pathname, '/checklist');
  assert.equal(await a.locator('.cl-item.is-done').count(), 1);
  assert.equal(await a.locator('.cl-item input[name=upload]').count(), 1);
  await b.goto('/weekend');
  assert.ok(await b.locator('.tg-plan a[href^="/checklist"]').isVisible());
  await submit(b, '.tg-plan a[href*="wishId"]');
  assert.equal(await b.inputValue('#Input_Title'), '逛早市做顿饭');
  assert.ok(await b.isChecked('[name="Input.ChecklistItemId"]'));
}

async function coupons(a, b) {
  await b.goto('/shop/warehouse');
  const before = await b.innerText('.shop-balance strong');
  await a.goto('/shop#coupons');
  assert.equal(await a.locator('.coupon-sample').count(), 12);
  await snapshot(a, 'coupons');
  await submit(a, '[data-coupon=breakfast]');
  assert.equal(await a.inputValue('#Input_Title'), '睡懒觉早餐券');
  assert.match(await a.inputValue('#Input_Description'), /你多睡一会儿/);
  assert.ok(await a.isChecked('[name="Input.Gift"][value=true]'));
  await a.tap('[data-module-edit] button[type=submit]');
  await submit(a, '.admin-dialog-actions [data-dialog-ok]');
  await b.goto('/');
  assert.ok(!(await b.innerText('main')).includes('睡懒觉早餐券'));
  await submit(b,'.home-actions a[href^="/shop/warehouse?focus="]');
  assert.match(b.url(), /warehouse\?focus=\d+/);
  assert.equal(await b.innerText('.shop-balance strong'), before);
  assert.equal(await b.locator('.shop-row.is-gift').count(), 2);
  assert.match(await b.innerText('main'), /睡懒觉早餐券/);
  await snapshot(b, 'received');
}

async function run() {
  const browser = await engine.launch();
  try {
    const a = await account(browser, 'boy'), b = await account(browser, 'girl');
    await habits(a, b);
    await weekend(a, b);
    await coupons(a, b);
    await a.goto('/weekend');
    await submit(a, '.tg-weeks a[href^="/weekend?date="]');
    const next = new URL(a.url()).searchParams.get('date');
    await vote(a, [3, 4, 5]);
    await b.goto('/');
    const target = '.home-actions a[href="/weekend?date=' + next + '"]';
    if (!await b.isVisible(target)) await b.tap('.home-overflow summary');
    assert.match(await b.innerText(target), /下周末/);
    await submit(b, target);
    assert.equal(new URL(b.url()).searchParams.get('date'), next);
    assert.equal(await b.locator('.tg-option input:checked, .tg-answers, .tg-results').count(), 0);
    await vote(b, [1, 2, 3]);
    await b.goto('/');
    assert.equal(await b.locator(target).count(), 0);
    const guest = await account(browser);
    for (const path of ['/habits', '/weekend']) {
      await guest.goto(path);
      assert.equal(await guest.locator('.tg-page').count(), 0);
    }
    assert.deepEqual(errors, []);
    console.log(engine.name(), '两人习惯、补记和暂停、周末保密与约会、清单、日记和情侣券通过');
  } finally {
    await browser.close();
  }
}
run().catch(e => { console.error(e); process.exitCode = 1; });
