// 只在 run.sh 的临时回环实例中运行。访客测试会由两个测试账号共同开放这个空站。
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const log = readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8');
const users = [...log.matchAll(/登录名 (\w+)，初始口令 (\S+)/g)];
const shots = process.env.OURSTORY_TEST_SHOTS;
const list = '/checklist';
const ideas = '/checklist/ideas';
const trash = '/checklist?view=trash';
const errors = [];
const rows = page => page.locator('article.cl-item');
const item = (page, title) => rows(page).filter({ hasText: title });

async function openPage(browser, username) {
  const page = await browser.newPage({
    baseURL: origin, viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true,
    reducedMotion: 'reduce', serviceWorkers: 'block'
  });
  page.setDefaultTimeout(8000);
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/*', route => new URL(route.request().url()).origin === origin
    ? route.continue() : route.abort());
  if (!username) return page;
  const account = users.find(m => m[1] === username);
  assert.ok(account, '需要本次新建的测试账号');
  await page.goto('/login');
  await page.fill('#UserName', username);
  await page.fill('#Password', account[2]);
  await Promise.all([page.waitForURL('/'), page.click('.auth-card button[type=submit]')]);
  return page;
}

async function snapshot(page, name) {
  for (const width of [320, 390]) {
    await page.setViewportSize({ width, height: 844 });
    await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1),
      name + ' 横向溢出 ' + width);
  }
  if (shots) await page.screenshot({ path: shots + '/checklist-' + name + '.png', animations: 'disabled' });
}

// 编辑、排序和移除可能位于不同的折叠区，沿真实页面入口逐层打开。
async function reveal(control) {
  const closed = control.locator('xpath=ancestor::details[not(@open)]');
  while (await closed.count()) await closed.first().locator(':scope > summary').click();
}

async function submit(page, button) {
  await reveal(button);
  await Promise.all([page.waitForEvent('load'), button.click()]);
}

async function progress(page, done, total) {
  const text = await page.locator('[data-progress]').first().innerText();
  assert.deepEqual(text.match(/\d+/g)?.slice(0, 2).map(Number), [done, total], text);
  assert.equal(await rows(page).count(), total);
  assert.equal(await page.locator('article.cl-item.is-done').count(), done);
}

async function add(page, title) {
  const field = page.locator('.cl-new input[name=title]');
  await reveal(field);
  await field.fill(title);
  await submit(page, page.locator('.cl-new button[type=submit]'));
  await item(page, title).waitFor();
}

async function edit(page, title) {
  const row = item(page, title);
  const editor = row.locator('form.cl-editor');
  if (!await editor.isVisible()) await row.locator('details.cl-edit > summary').click();
  await editor.waitFor();
  return editor;
}

async function denied(page, path) {
  const target = new URL(path, origin);
  assert.equal(target.origin, origin);
  const response = await page.request.get(target.href, { maxRedirects: 0 });
  if (response.status() === 302) {
    assert.equal(new URL(response.headers().location, origin).pathname, '/login');
  } else {
    assert.ok([401, 403, 404].includes(response.status()), path + ' 访客请求返回 ' + response.status());
  }
}

async function run() {
  const browser = await engine.launch();
  try {
    const boy = await openPage(browser, 'boy');
    const girl = await openPage(browser, 'girl');
    const guest = await openPage(browser);
    const first = '穿着帆布鞋走过第一座桥', second = '给我们的阳台种一盆小薄荷';
    const updated = '穿着帆布鞋走过那座木桥', note = '你走到桥中间才发现，我们的鞋带系成了一样的蝴蝶结。';
    const earlier = new Date(Date.now() - 2 * 86400000).toISOString().slice(0, 10);

    await denied(guest, list);
    await boy.locator('#main a[href="/checklist"]:visible').first().click();
    await girl.click('[data-more-open]:visible');
    await girl.click('#more-places a[href="/checklist"]');
    await progress(boy, 0, 0);
    await snapshot(boy, 'empty');
    await add(boy, first);
    await girl.reload();
    await progress(girl, 0, 1);
    await add(girl, second);
    await add(girl, second);
    await progress(girl, 0, 2);
    await girl.locator('.cl-notice').first().waitFor();
    assert.ok(await item(girl, first).locator('button[data-up]').isDisabled());
    assert.ok(await item(girl, second).locator('button[data-down]').isDisabled());
    await submit(girl, item(girl, second).locator('button[data-up]'));
    await boy.goto(list);
    assert.match(await rows(boy).first().innerText(), new RegExp(second));
    await submit(boy, item(boy, second).locator('button[data-down]'));
    assert.match(await rows(boy).first().innerText(), new RegExp(first));

    // 同时打开两份编辑页。另一人打勾后，旧版本不能把新状态覆盖掉。
    await girl.goto(list);
    const stale = await edit(girl, first);
    await stale.locator('textarea[name=note]').fill('这是另一台设备的旧记录');
    await submit(boy, item(boy, first).locator('button[data-toggle]'));
    await progress(boy, 1, 2);
    await submit(girl, stale.locator('button[type=submit]'));
    await girl.locator('.cl-notice').first().waitFor();
    await girl.goto(list);
    await progress(girl, 1, 2);
    const editor = await edit(girl, first);
    assert.equal(await editor.locator('textarea[name=note]').inputValue(), '');
    await editor.locator('[name=title]').fill(updated);
    await editor.locator('textarea[name=note]').fill(note);
    await editor.locator('input[type=date][name=completedOn]').fill(earlier);
    await editor.locator('input[type=file][name=upload]').setInputFiles('src/OurStory.Web/wwwroot/assets/icons/icon-192.png');
    await snapshot(girl, 'edit');
    await submit(girl, editor.locator('button[type=submit]'));
    await boy.goto(list);
    await progress(boy, 1, 2);
    assert.equal(await item(boy, first).count(), 0);
    const picture = item(boy, updated).locator('.cl-photo img').first();
    await reveal(picture);
    await picture.scrollIntoViewIfNeeded();
    const photo = await picture.getAttribute('src');
    assert.ok(photo && new URL(photo, origin).origin === origin);
    const image = await boy.request.get(photo);
    assert.equal(image.status(), 200);
    assert.match(image.headers()['content-type'], /^image\//);
    await snapshot(boy, 'shared');
    const saved = await edit(boy, updated);
    assert.equal(await saved.locator('[name=completedOn]').inputValue(), earlier);
    assert.equal(await saved.locator('textarea[name=note]').inputValue(), note);

    // 打开访客访问后再测一次，防止仅靠全站私密开关保护清单与照片。
    for (const page of [boy, girl]) {
      await page.goto('/admin/settings');
      await page.click('.site-privacy button');
      await submit(page, page.locator('.admin-dialog-actions [data-dialog-ok]'));
    }
    await guest.goto('/');
    assert.equal(new URL(guest.url()).pathname, '/');
    assert.equal(await guest.locator('a[href^="/checklist"]').count(), 0);
    for (const url of [list, ideas, trash, photo]) await denied(guest, url);
    await girl.goto(list);
    await submit(girl, item(girl, updated).locator('button[data-toggle]'));
    await progress(girl, 0, 2);
    await submit(girl, item(girl, updated).locator('button[data-remove]'));
    await boy.goto(list);
    await progress(boy, 0, 1);
    assert.equal(await item(boy, updated).count(), 0);
    await boy.click('a[href="/checklist?view=trash"]');
    await submit(boy, item(boy, updated).locator('button[data-restore]'));
    await girl.goto(list);
    await progress(girl, 0, 2);
    assert.equal(await item(girl, updated).count(), 1);

    await girl.goto(ideas);
    const options = girl.locator('form.cl-ideas input[name=ideas]');
    assert.ok(await options.count() >= 100);
    for (const n of [0, 1]) {
      await reveal(options.nth(n));
      await options.nth(n).check();
    }
    await snapshot(girl, 'ideas');
    await submit(girl, girl.locator('form.cl-ideas button[type=submit]').first());
    await boy.goto(list);
    await progress(boy, 0, 4);
    await snapshot(boy, 'list');
    await boy.click('.cl-batch summary');
    await boy.fill('.cl-batch textarea', '- [x] 在旧相册里挑一张合影\n给对方写一张明信片\n'+second);
    await submit(boy, boy.locator('.cl-batch button[type=submit]'));
    await progress(boy, 1, 6);
    await submit(boy, boy.locator('.cl-tabs a').filter({ hasText: '已完成' }));
    assert.equal(await rows(boy).count(), 1);
    assert.ok((await rows(boy).first().innerText()).includes('在旧相册里'));
    await boy.goto('/');
    assert.match(await boy.locator('#main a[href="/checklist"]').first().innerText(), /1 \/ 6/);
    await girl.goto(ideas);
    const all = girl.locator('input[data-select-all]');
    await all.check();
    assert.equal(await girl.locator('[name=ideas]:checked').count(), 98);
    await submit(girl, girl.locator('form.cl-ideas button[type=submit]'));
    assert.match(await girl.locator('[data-progress]').innerText(), /1 \/ 104/);
    assert.equal(await rows(girl).count(),25);
    await submit(girl, girl.locator('.cl-pager a').filter({hasText:'下一页'}));
    assert.match(await girl.locator('.cl-pager span').innerText(), /2 \/ 5/);
    await girl.fill('.cl-search input[type=search]', '一样的蝴蝶结');
    await submit(girl,girl.locator('.cl-search button'));
    assert.equal(await rows(girl).count(), 1);
    assert.match(await rows(girl).first().innerText(), /木桥/);
    await girl.locator('.cl-photo').click();
    await girl.locator('[data-caption]').filter({hasText:'木桥'}).last().waitFor();
    await girl.keyboard.press('Escape');
    await girl.goto(list);
    await girl.setViewportSize({width: 1280, height: 940});
    assert.ok(await girl.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
    if (shots) await girl.screenshot({path:shots + '/checklist-wide.png', animations:'disabled'});
    await girl.goto(ideas);
    assert.equal(await girl.locator('[name=ideas]:disabled').count(),100);
    await boy.goto(list);
    await submit(boy,item(boy,updated).locator('button[data-remove]'));
    await boy.goto(trash);
    await submit(boy,item(boy,updated).locator('button[value=purge]'));
    await girl.goto(list);
    assert.equal(await item(girl,updated).count(),0);
    assert.equal((await girl.request.get(photo)).status(),404);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '恋爱清单双账号增改、排序、完成与撤销、过期编辑、私密照片、回收恢复和灵感选取通过');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
