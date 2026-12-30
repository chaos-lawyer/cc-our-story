// Isolated, empty loopback instance with two synthetic users and one sample attachment.
const { chromium, webkit } = require('playwright-core');
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const users = [...readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').matchAll(/登录名 (\w+)，初始口令 (\S+)/g)];
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const sample = '/uploads/example.png';
const day = '2026-08-01';
const annual = '/memories/year?year=2026';
const read = '/memories/book?year=2026';
const edit = '/admin/moments/edit';
const manage = '/admin/moments';
const drafts = manage + '?filter=drafts';
const trash = manage + '?filter=trash';
const saved = page => page.waitForFunction(() => document.querySelector('[data-draft-state]').textContent.includes('已保存'));
const capture = async (page, name, selector) => {
  const folder = process.env.OURSTORY_TEST_SHOTS;
  if (!folder) return;
  const old = page.viewportSize();
  await page.setViewportSize({width:390,height:844});
  await page.locator(selector).screenshot({path:folder + '/' + name + '.png',animations:'disabled'});
  await page.setViewportSize(old);
};
const fits = async page => {
  for (const width of [320, 390, 761, 1040]) {
    await page.setViewportSize({ width, height: 820 });
    assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), page.url() + ' at ' + width);
  }
  await page.setViewportSize({ width: 390, height: 844 });
};
const publish = async page => {
  await page.click('[data-next]');
  await page.click('[data-confirm-write]');
  await page.waitForSelector('[data-receipt]');
  const path = await page.getAttribute('[data-view-saved]', 'href');
  assert.match(path, /^\/moments\//);
  return path;
};
const row = (page, title) => page.locator('.admin-moment-item').filter({ hasText: title });
const submit = async (page, button) => {
  await Promise.all([page.waitForEvent('load'), button.click()]);
};
async function run() {
  const browser = await engine.launch();
  const errors = [];
  async function login(name) {
    const user = users.find(match => match[1] === name);
    const context = await browser.newContext({ baseURL: origin, viewport: { width: 390, height: 844 },
      isMobile: true, hasTouch: true, serviceWorkers: 'block', reducedMotion: 'reduce' });
    await context.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
    context.on('page', tab => {
      tab.setDefaultTimeout(9000);
      tab.on('pageerror', error => errors.push(error.message));
    });
    const page = await context.newPage();
    await page.goto('/login');
    await page.fill('#UserName', user[1]);
    await page.fill('#Password', user[2]);
    await page.click('.auth-card button');
    await page.waitForURL('/');
    return page;
  }
  try {
    const a = await login('boy'), b = await login('girl');
    const first = '送到脚边的鞋子', second = '裙摆扬了起来', reply = '那双帆布鞋';
    await a.goto(edit + '?from=plans&project=24&date=' + day);
    await a.waitForSelector('.write-ready');
    assert.equal(await a.inputValue('#Input_MomentDate'), day);
    assert.equal(await a.inputValue('input[name=project]'), '24');
    assert.equal(await a.getAttribute('[data-write-return]', 'href'), '/plans/detail?project=24');
    assert.equal(await a.getAttribute('[data-write-finished] .btn-ghost', 'href'), '/plans/detail?project=24');
    await a.goto(edit + '?from=calendar&date=' + day);
    await a.fill('#Input_Title', first);
    await a.fill('#Input_Content', '那一刻我们都笑了。');
    await a.click('.write-tools [name=Intent]');
    await a.waitForURL('**' + drafts);
    const preview = await row(a, first).locator('[title="查看文章"]').getAttribute('href');
    assert.equal((await b.request.get(preview)).status(), 404);
    for (const url of ['/', '/moments', '/memories', read]) {
      await a.goto(url);
      assert.ok(!(await a.innerText('body')).includes(first));
    }
    await a.goto(preview);
    assert.match(await a.innerText('main'), /仅我可见/);
    assert.equal(await a.locator('#respond').count(), 0);
    await a.click('.article-byline a');
    await a.waitForSelector('.write-ready');
    const originalEditor = new URL(a.url()).pathname;
    const left = await publish(a);
    await b.goto('/memories');
    assert.equal(await b.locator('.mem-latest, .mem-story').count(), 0);
    await b.goto('/calendar?year=2026&month=8#day-1');
    assert.equal(await b.locator('#day-1 .mem-story').getAttribute('href'), left);
    await fits(b);
    await b.click('#day-1 .mem-story');
    assert.equal((await b.request.get(originalEditor, { maxRedirects: 0 })).status(), 302);
    await b.fill('#comment-form textarea', reply);
    await b.click('#comment-form button');
    await b.waitForSelector('.comment-actions [href^="/plans/detail?comment="]');
    const plan = await b.getAttribute('.comment-actions [href^="/plans/detail?comment="]', 'href');
    await b.goto(plan);
    assert.equal(await b.inputValue('#add [name=memo]'),reply);
    await b.goto(left);
    await b.click('#day-stories a[href^="/admin/moments/edit"]');
    assert.equal(await b.inputValue('#Input_MomentDate'), day);
    await b.fill('#Input_Title', second);
    await b.fill('#Input_Content', '提着裙摆蹦了两下。\n\n![我们](' + sample + ')');
    const right = await publish(b);
    await a.goto(left);
    assert.equal(await a.getAttribute('[rel=next]', 'href'), right);
    await submit(a, a.locator('.day-story button'));
    await a.getByRole('button', { name: '解除配对' }).waitFor();
    await capture(a,'two-stories','#day-stories');
    await b.goto(right);
    assert.equal(await b.getAttribute('[rel=prev]', 'href'), left);
    await submit(b, b.getByRole('button', { name: '解除配对' }));
    await submit(b, b.getByRole('button', { name: '配成一对' }));
    await fits(b);
    for (const [query, match] of [['鞋子', first], ['蹦了两下', second], [reply, first]]) {
      await a.goto('/moments?year=2026&q=' + encodeURIComponent(query));
      assert.equal(await a.locator('.moment-content h2').innerText(), match);
    }
    await a.goto('/calendar?year=2026&month=8#day-1');
    await a.click('#day-1 .day-photos');
    assert.equal(new URL(a.url()).searchParams.get('date'), day);
    await a.waitForSelector('.mem-card');
    assert.equal(await a.locator('.mem-card').count(), 1);
    await fits(a);
    await capture(a, 'calendar-album', '.memory-page');
    await a.click('a[href^="/calendar?year=2026"]');
    assert.equal(new URL(a.url()).hash, '#day-1');
    for (const [page, text] of [[a, '他眼中的照片'], [b, '她眼中的照片']]) {
      await page.goto(page === a ? '/memories?date=' + day : '/memories');
      await page.click('.mem-note-editor summary');
      await page.fill('.mem-note-editor textarea', text);
      await submit(page, page.locator('.mem-note-editor button'));
      await page.getByText(text, { exact: false }).first().waitFor();
      if (page === a) assert.equal(new URL(page.url()).searchParams.get('date'), day);
      await fits(page);
    }
    assert.equal(await b.locator('.mem-note').count(), 2);
    for (const [page, words] of [[a, '今年最好的事'], [b, '明年再来']]) {
      await page.goto(annual);
      await page.click('.mem-sign summary');
      await page.fill('[name=words]', words);
      const photo = page.locator('.mem-choices input');
      if (page === a) assert.equal(await photo.count(), 0);
      else await photo.check();
      await submit(page, page.locator('.mem-sign button'));
      await page.locator('.mem-signatures').getByText(words, { exact: true }).waitFor();
      await fits(page);
    }
    await a.goto(read);
    assert.equal(await a.locator('.mem-signatures img').count(), 1);
    assert.equal(await a.locator('.mem-reading article').count(), 2);
    assert.match(await a.innerText('.mem-signatures'), /明年再来/);
    await fits(a);
    await capture(a,'our-year','.mem-reading');
    await a.emulateMedia({ media: 'print' });
    assert.ok(await a.locator('.mem-chapter').isVisible());
    assert.ok(!(await a.locator('.site-nav').isVisible()));
    await a.emulateMedia({ media: 'screen' });

    // Concurrent edits remain recoverable without publishing, overwriting or sharing.
    await a.goto(originalEditor);
    await a.fill('#Input_Content', '初稿');
    await saved(a);
    const old = await a.context().newPage();
    await old.goto(a.url());
    await old.waitForSelector('.write-ready');
    await a.fill('#Input_Content', '已在另一台设备修改');
    await saved(a);
    await old.fill('#Input_Content', '仍想保留的话');
    await old.click('[data-compare]');
    await old.waitForSelector('[data-comparison]');
    assert.match(await old.innerText('[data-latest-text]'), /另一台设备/);
    assert.match(await old.innerText('[data-local-text]'), /仍想保留/);
    await old.click('[data-fork]');
    await old.waitForSelector('[data-fork-link]');
    const fork = await old.getAttribute('[data-fork-link]', 'href');
    assert.equal((await b.request.get(fork)).status(), 404);
    await old.close();
    await a.goto(fork);
    assert.equal(await a.inputValue('#Input_Content'), '仍想保留的话');
    await a.goto(manage);
    assert.equal(await row(a, second).locator('form').count(), 0);
    await row(a, first).locator('form button').click();
    await submit(a, a.locator('[data-dialog-ok]'));
    await a.goto(trash);
    assert.equal(await row(a, first).count(), 1);
    await b.goto(right);
    assert.ok(!(await b.innerText('main')).includes(first));
    await b.goto(trash);
    assert.equal(await row(b, first).count(), 0);
    await submit(a, row(a, first).locator('button'));
    assert.equal((await b.request.get(left)).status(), 404);
    await a.goto(originalEditor);
    assert.equal(await publish(a), left);
    await b.goto(left);
    assert.match(await b.innerText('.comment-content'), /帆布鞋/);
    await b.goto(manage);
    await row(b, second).locator('[title="编辑文章"]').click();
    await b.click('[data-action=more]');
    await b.click('[data-withdraw]');
    await b.click('[data-confirm-write]');
    await b.waitForURL('**' + drafts);
    for (const path of [left, '/memories', annual, read]) {
      await a.goto(path);
      assert.ok(!(await a.innerText('main')).includes(second));
      assert.equal(await a.locator('.mem-signatures img, .mem-note').count(), 0);
    }
    assert.deepEqual(errors, []);
    console.log('两账号日记通过草稿、同日互写、配对、全文搜索、注解、年册、冲突、回收恢复与撤回检查');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
