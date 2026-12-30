// 由 run.sh 建立两份独立会话与全新数据库。整个流程仅访问回环地址。
const assert = require('node:assert/strict');
assert.ok(['0', '1'].includes(process.env.OURSTORY_TEST_HAS_FONTS), '请通过 run.sh 设置 OURSTORY_TEST_HAS_FONTS 为 0 或 1');
const hasFonts = process.env.OURSTORY_TEST_HAS_FONTS === '1';
const { engine, account, snapshot, submit, errors, shots } = require('./pact-fixture.cjs');
const shot = (page, name) => snapshot(page, name, 'pacts');
const propose = p => submit(p, '[data-pact-write] button[type=submit]');
async function act(p, name) {
  const button = 'button[value="' + name + '"]';
  const fold = p.locator('details:not([open])').filter({ has:p.locator(button) });
  if (await fold.count()) await fold.locator('summary').first().tap();
  await submit(p, button);
}
async function run() {
  const browser = await engine.launch();
  try {
    const a = await account(browser, 'boy');
    const b = await account(browser, 'girl');
    const guest = await account(browser, null);
    for (const [page, name] of [[a,'阿澈'],[b,'小满']]) {
      await page.goto('/welcome');
      await page.fill('#Nickname',name);
      await submit(page, 'main button.primary');
    }
    await a.goto('/pacts');
    assert.equal(await a.locator('[data-pact]').count(), 0);
    await shot(a, 'empty');
    await a.goto('/pacts/ideas');
    assert.ok(await a.locator('[data-idea]').count() >= 35);
    const idea = '[data-idea=no-test]';
    await a.tap(idea + ' summary');
    await shot(a, 'ideas');
    await submit(a, idea + ' button');
    assert.equal(await a.locator(idea).count(), 0);
    await b.goto('/pacts/ideas');
    assert.equal(await b.locator(idea).count(), 1);
    await a.locator('main .pc-idea:not([data-idea]) summary').tap();
    await submit(a, 'button[value=no-test]');
    await a.tap(idea + ' summary');
    await a.tap(idea + ' .pc-primary');
    await a.waitForURL('**/pacts/write?*');
    const title = await a.inputValue('[name=title]');
    const reason = '我很在乎你，也想知道下一次好好说话是什么时候。';
    assert.ok(!await a.isVisible('[name=treat]'));
    await a.fill('[name=why]',reason);
    await shot(a,'write');
    await propose(a);
    const link = new URL(a.url());
    assert.equal(link.pathname, '/pacts/detail');
    const id = link.searchParams.get('id');
    assert.ok(id && !link.href.includes(title));
    assert.equal(await a.locator('button[value=sign]').count(),0);
    await b.goto('/');
    assert.match(await b.innerText('a[href="/pacts?view=mine"]'),/1 条/);
    assert.ok(!(await b.innerText('main')).includes(reason));
    await b.goto(link.href);
    await shot(b, 'invite');
    await b.locator('details:has([name=note]) summary').tap();
    await b.fill('[name=note]', '我也想先听听你的心情。');
    await act(b,'comment');
    await a.reload();
    assert.match(await a.innerText('.pc-comment'),/心情/);
    await a.goto('/pacts/write?id=' + id);
    await a.fill('[name=title]',title + '，好好说话');
    await propose(a);
    await act(b,'sign'); // 不能用旧表单签署刚改过的文本。
    await b.goto(link.href);
    assert.equal(await b.locator('[data-pact-signed]').count(),0);
    await act(b,'sign');
    assert.ok(await b.isVisible('[data-pact-signed]'));
    assert.equal(await b.locator('.pc-sign').count(),2);
    assert.deepEqual(await b.locator('.pc-sign').allTextContents(),['阿澈','小满']);
    assert.ok((await b.innerText('[data-pact-signed]')).includes(reason));
    assert.equal(await b.locator('link[rel="stylesheet"][href*="/assets/handwriting.css"]').count(), hasFonts ? 1 : 0);
    assert.equal(await b.evaluate(async () => { await document.fonts.ready;
      return [...document.fonts].some(f => f.family.includes('DFGirl') && f.status === 'loaded');
    }), hasFonts);
    await shot(b,'signed');
    await b.goto('/pacts/care?id='+id);
    assert.equal(await b.locator('[data-pact-offer]').count(),0);
    await b.goto('/pacts/write?id=' + id);
    await b.fill('[name=title]', '给彼此留一点安静的时间');
    await b.fill('[name=body]', '需要独处时，先告诉对方。等心情平静了，我们再接着聊。');
    await b.selectOption('[name=category]','custom');
    await b.fill('[name=custom]', '异地生活');
    await propose(b);
    await a.goto(link.href);
    assert.match(await a.innerText('#current'),/好好说话/);
    await act(a,'shelve');
    assert.equal(await a.locator('button[value=sign]').count(),0);
    await a.goto('/pacts/write?id=' + id);
    await propose(a);
    await b.goto(link.href);
    await act(b,'sign');
    assert.match(await b.innerText('#current'),/异地生活/);
    assert.equal(await b.locator('.pc-history').count(),1);
    await b.goto('/pacts');
    await shot(b,'index');
    if (shots) {
      await b.setViewportSize({ width:1366, height:930 });
      await b.screenshot({path:shots+'/pacts-wide.png'});
      await b.setViewportSize({ width:390, height:844 });
    }
    await b.tap('.site-nav [data-theme-toggle]');
    await b.tap('.site-nav [data-theme-toggle]');
    assert.equal(await b.getAttribute('html','data-theme'),'dark');
    await shot(b,'dark');
    await a.goto('/anniversaries');
    assert.ok(await a.isVisible('a[href="/pacts/review"]'));
    await a.goto('/pacts/review');
    await a.fill('[name=kept]', '每次都记得回来继续聊。');
    await act(a,'share');
    await b.goto('/pacts/review');
    assert.match(await b.innerText('[data-reflection]'),/继续聊/);
    assert.equal(await b.locator('button[value=remove]').count(),0);
    await shot(b,'review');
    await b.locator('.pc-review-row').last().tap();
    await b.waitForURL('**/pacts/detail?*');
    assert.match(await b.innerText('.pc-history[open]'), /好好说话/);
    await b.goto('/pacts/review');
    await act(a,'remove');
    await b.reload();
    assert.equal(await b.locator('[data-reflection]').count(),0);
    await a.goto(link.href);
    await act(a,'pause');
    assert.equal((await b.request.get('/pacts/care?id='+id)).status(),404);
    await b.goto(link.href);
    await act(b,'resume');
    await a.goto(link.href);
    await act(a,'sign');
    await act(a,'archive');
    await b.goto(link.href);
    await act(b,'cancelArchive');
    await act(b,'archive');
    await a.goto(link.href);
    await act(a,'archive');
    await a.goto('/pacts?view=archive');
    assert.equal(await a.locator('[data-pact]').count(),1);
    await a.goto('/pacts/write?idea=snack');
    await propose(a);
    await act(a,'withdraw');
    assert.equal(await a.locator('[data-pact]').count(),0);
    for (const url of [link.href, '/pacts', '/pacts/ideas', '/pacts/review', '/pacts/write?id='+id]) {
      await guest.goto(url);
      assert.equal(new URL(guest.url()).pathname,'/login');
      assert.ok(!(await guest.content()).includes(reason));
    }
    for (const page of [a,b]) {
      await page.goto('/admin/settings');
      await page.click('.site-privacy button');
      await Promise.all([page.waitForEvent('load'), page.click('[data-dialog-ok]')]);
    }
    await guest.goto('/');
    assert.equal(new URL(guest.url()).pathname,'/');
    assert.equal(await guest.locator('a[href^="/pacts"]').count(),0);
    for (const path of [link.href,'/pacts','/pacts/ideas','/pacts/review','/pacts/care','/pacts/write?id='+id]) {
      const response = await guest.request.get(path,{maxRedirects:0});
      assert.equal(response.status(),302);
      assert.equal(new URL(response.headers().location,guest.url()).pathname,'/login');
    }
    assert.deepEqual(errors,[]);
    console.log(engine.name(), 'pacts, revisions, stale signature, pause, review, joint archive and privacy passed');
  } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
