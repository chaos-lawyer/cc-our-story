// 仅面向临时的全新本地实例。样本通过页面创建，禁止向站外发出请求。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;

const instance = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(instance.hostname, '127.0.0.1');
const log = fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8');
const errors = [];
const shots = process.env.OURSTORY_TEST_SHOTS;
async function snapshot(page, name) {
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), name + ' 不应横向溢出');
  if (shots) await page.screenshot({path: shots + '/couple-' + name + '.png', animations: 'disabled'});
}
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

// 所有文字均为临时样本。两人分别使用独立浏览器上下文。
async function saved(page, selector) {
  await Promise.all([page.waitForEvent('load'), tap(page, selector)]);
  assert.equal(await page.locator('.admin-error, .shop-flash.is-bad, .affinity-notice.is-error').count(), 0);
}
const confirmEdit = async page => {
  await tap(page, '[data-module-edit] button[type=submit]');
  await saved(page, '.admin-dialog-actions [data-dialog-ok]');
};
const tomorrow = date => {
  const value = new Date(date + 'T12:00:00Z');
  value.setUTCDate(value.getUTCDate() + 1);
  return value.toISOString().slice(0, 10);
};
async function answer(page, text) {
  await page.fill('[name=textAnswer]', text);
  await tap(page, '.answer-form [type=submit]');
  await saved(page, '[data-answer-submit]');
}

async function questions(first, other) {
  await first.goto('/affinity?talk=0');
  await snapshot(first, 'daily');
  const before = await first.innerText('#daily-question');
  await saved(first, 'form[action*="Defer"] button');
  const after = await first.innerText('#daily-question');
  assert.notEqual(after, before);
  await first.goto('/admin/affinity/create');
  await first.fill('#Input_Text', '暂时不让你知道的问题');
  await first.selectOption('#Input_Type', 'OpenEnded');
  await first.selectOption('#Input_When', 'date');
  const date = tomorrow(await first.getAttribute('#Input_OpenOn', 'min'));
  await first.fill('#Input_OpenOn', date);
  await confirmEdit(first);
  assert.match(await first.innerText('#waiting-questions'), new RegExp(date + ' 开启'));
  assert.ok(!(await first.content()).includes('暂时不让你知道的问题'));

  await first.goto('/admin/affinity/create');
  await first.fill('#Input_Text', '今晚想和我去哪里？');
  await first.selectOption('#Input_Type', 'OpenEnded');
  await first.selectOption('#Input_When', 'tonight');
  await hidden(first, '#Input_OpenOn');
  await confirmEdit(first);
  assert.equal(await first.innerText('#daily-question'), '今晚想和我去哪里？');
  const dailyId = await first.inputValue('[name=dailyQuestionId]');
  const write = '/pacts/write?affinity=' + dailyId;
  await snapshot(first, 'open');
  await answer(first, '去江边散步');
  await visible(first, '.waiting-state');
  await other.goto('/affinity');
  assert.ok(!(await other.content()).includes('去江边散步'));
  assert.ok(!(await other.content()).includes('暂时不让你知道的问题'));
  assert.equal(await other.locator('a[href^="/pacts/write?affinity="]').count(), 0);
  const sealed = await other.request.get(write);
  assert.equal(sealed.status(), 404);
  assert.ok(!(await sealed.text()).includes('去江边散步'));
  await answer(other, '去听音乐会');
  await visible(other, '.reveal-state');
  await snapshot(other, 'reveal');
  await first.bringToFront();
  await first.locator('.reveal-state').waitFor({ timeout: 15000 });
  assert.match(await first.innerText('.reveal-state'), /去听音乐会/);
  assert.match(await other.innerText('.reveal-state'), /去江边散步/);
  assert.equal(await other.getAttribute('.reveal-state a[href^="/pacts/"]', 'href'), write);
  await tap(other, '.reveal-state a[href^="/letters"]');
  assert.match(await other.inputValue('textarea[name=Text]'), /答案/);
  assert.ok(!other.url().includes(encodeURIComponent('去江边散步')));
  await other.goto('/affinity?talk=0');
  assert.equal(await other.innerText('#daily-question'), after);
  await tap(other, '.history-pact[href="' + write + '"]');
  await other.waitForURL(write);
  const prompt = await other.textContent('main');
  assert.match(prompt, /去听音乐会/);
  assert.match(prompt, /去江边散步/);
  assert.equal(await other.inputValue('[data-pact-write] input[name=title]'), '');
  assert.equal(await other.inputValue('[data-pact-write] textarea[name=body]'), '');
  const values = await other.locator('main input, main textarea').evaluateAll(nodes => nodes.map(n => n.value));
  assert.doesNotMatch(values.join(' '), /去听音乐会|去江边散步/);
  await snapshot(other, 'pact-from-answers');
  await other.goto('/wedding');
  await tap(other, 'a[href="/pacts/ideas?category=family"]');
  await other.waitForURL('/pacts/ideas?category=family');
  assert.match(await other.textContent('main'), /婚礼的大事由我们一起定/);
  await tap(other, '[data-idea=wedding] summary');
  await tap(other, '[data-idea=wedding] .pc-primary');
  await other.waitForURL('/pacts/write?idea=wedding');
  assert.equal(await other.inputValue('[data-pact-write] select[name=category]'), 'family');
  assert.equal(await other.inputValue('[data-pact-write] input[name=title]'), '婚礼的大事由我们一起定');
}

async function wishes(sender, receiver) {
  await receiver.goto('/shop/warehouse');
  const balance = await receiver.innerText('.shop-balance strong');
  await tap(sender, '.reveal-state a[href*="gift=true"]');
  await hidden(sender, '#Input_Price');
  await sender.fill('#Input_Title', '今晚只约会');
  const today = await sender.getAttribute('#Input_OfferedDate', 'min');
  await sender.fill('#Input_OfferedDate', today);
  await snapshot(sender, 'gift');
  await confirmEdit(sender);
  await visible(sender, '.wish-date');
  await receiver.reload();
  assert.equal(await receiver.innerText('.shop-balance strong'), balance);
  assert.equal(await receiver.innerText('[value=accept]'), '今晚好呀');
  await snapshot(receiver, 'respond');
  await saved(receiver, '[value=accept]');
  await tap(receiver, '.wish-date summary');
  const next = tomorrow(today);
  await receiver.fill('.wish-date input[type=date]', next);
  await saved(receiver, '[value=propose]');
  await sender.reload();
  assert.match(await sender.innerText('.wish-date'), /说好了/);
  await saved(sender, '[value=decline]');
  assert.match(await sender.innerText('.wish-date'), /说好了/);
  await tap(sender, '.wish-date summary');
  await sender.fill('.wish-date input[type=date]', next);
  await saved(sender, '[value=propose]');
  await receiver.reload();
  await saved(receiver, '[value=accept]');
  assert.ok((await receiver.innerText('.wish-date')).includes(new Date(next).getUTCDate() + '日'));
  await tap(receiver, '.shop-row-actions button.shop-buy');
  await saved(receiver, '[data-dialog-ok]');
  assert.equal(await receiver.innerText('.shop-balance strong'), balance);
  await snapshot(receiver, 'complete');
  for (const person of [sender, receiver]) {
    await person.goto('/shop/warehouse');
    const row = person.locator('.shop-row').filter({ hasText:'今晚只约会' });
    assert.match(await row.innerText(), /已完成/);
    assert.ok(await row.locator('a[href*="wishId"]').isVisible());
  }
  await sender.goto('/');
  assert.doesNotMatch(await sender.innerText('main'), /今晚只约会|挂上第一件心愿/);
  await tap(receiver, '.wish-date a[href*="wishId"]');
  assert.ok((await receiver.inputValue('#Input_Title')).includes('今晚只约会'));

  await sender.goto('/admin/shop/publish');
  assert.ok(await sender.isChecked('[name="Input.IsPrivate"][value="true"]'));
  await sender.fill('#Input_Title', '可以收回的心愿');
  await tap(sender, 'label:has([name="Input.IsPrivate"][value=false])');
  await confirmEdit(sender);
  await sender.goto('/shop');
  await saved(sender, '.wish-controls button[value=private]');
  await hidden(sender, '.wish-controls button[value=private]');
  await tap(sender, '.wish-controls button[type=submit]');
  await saved(sender, '[data-dialog-ok]');
  await receiver.goto('/shop');
  assert.ok(!(await receiver.innerText('main')).includes('可以收回的心愿'));
}
async function main() {
  const browser = await engine.launch();
  try {
    const first = await login(browser, 'girl');
    const other = await login(browser, 'boy');
    await questions(first, other);
    await wishes(first, other);
    assert.deepEqual(errors, []);
    console.log('通过 双人手写题、封存和自动揭晓、从答案和备婚商量公约、免费赠送、约会改期、日记、转私密和收回');
  } finally {
    await browser.close();
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
