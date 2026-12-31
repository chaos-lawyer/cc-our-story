// 使用独立站点和合成色块。私有包仅在显式提供测试路径时从仓库外导入。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');
const { copyFileSync } = require('node:fs');
const path = require('node:path');
const twoFrames = Buffer.from('47494638396101000100800000000000ffffff' +
  '21f90400080000002c0000000001000100000202440100' +
  '21f90400080000002c00000000010001000002024c01003b', 'hex');

async function add(page, variant, alt) {
  const form = page.locator('[data-sticker-import]');
  await form.locator('summary').click();
  await form.locator('[name=files]').setInputFiles({name: 'sample.gif', mimeType:'image/gif', buffer:twoFrames});
  await form.locator('[name=label]').fill(variant === 'couple' ? '共用' : '动作');
  await form.locator('[name=variant]').selectOption(variant);
  await form.locator('[name=alt]').fill(alt);
  await form.locator('[name=publish]').check();
  await submit(page, '[data-sticker-import] button');
  assert.match(await page.innerText('body'), /已添加 1 张表情/);
}

async function run() {
  const browser = await engine.launch();
  try {
    const boy = await open(browser, 'boy');
    const girl = await open(browser, 'girl');
    const guest = await open(browser);
    const motions = [];
    boy.on('request', r => { if (/\/private\/stickers\/.*\/motion$/.test(r.url())) motions.push(r.url()); });
    await boy.goto('/admin/stickers');
    assert.equal(await boy.locator('[data-sticker-import]').count(), 1);
    await add(boy, 'boy', '圆形');
    await add(boy, 'girl', '方形');
    await add(boy, 'couple', '三角形');
    await boy.click('[data-version=boy] > details > summary');
    await fit(boy, 'sticker-admin');
    assert.equal(motions.length, 0);
    await girl.goto('/admin/stickers?preview=boy');
    assert.equal(await girl.locator('[data-preview] img').count(), 2);
    await boy.goto('/letters');
    await girl.goto('/letters');
    const mine = '[data-group=mine]';
    const img = mine + ' img';
    assert.equal(await girl.getAttribute(img, 'alt'), '方形');
    assert.equal(await boy.getAttribute(img, 'alt'), '圆形');
    assert.equal(await boy.locator('[data-group=couple]').count(), 1);
    assert.doesNotMatch(await girl.content(), /圆形/);
    const url = await boy.getAttribute(img, 'src');
    assert.equal((await girl.request.get(url)).status(), 404);
    assert.equal((await guest.request.get(url)).status(), 404);
    const asset = await boy.request.get(url);
    assert.match(asset.headers()['cache-control'], /no-store/);
    assert.equal(asset.headers()['content-type'], 'image/webp');
    const token = await boy.getAttribute(mine + ' input', 'value');
    const csrf = await girl.getAttribute('#write [name=__RequestVerificationToken]', 'value');
    const injection = await girl.request.post('/letters', { form: {
      action: 'send', Sticker: token, __RequestVerificationToken: csrf }, maxRedirects: 0 });
    assert.equal(injection.status(), 200);
    assert.match(await injection.text(), /这张表情已变动/);
    await boy.click('[data-sticker-toggle]');
    await boy.click(mine);
    await fit(boy, 'sticker-picker');
    assert.equal(motions.length, 0);
    await submit(boy, '[data-send]');
    const posted = 'article .letter-sticker';
    const note = await boy.getAttribute(posted, 'src');
    assert.match(note, /\/private\/stickers\/note\//);
    await girl.reload();
    assert.equal(await girl.locator(posted).count(), 0);
    assert.doesNotMatch(await girl.content(), /圆形|\/private\/stickers\/note\//);
    assert.equal((await girl.request.get(note)).status(), 404);
    await submit(girl, '[data-unseal]');
    assert.equal(await girl.getAttribute(posted, 'alt'), '圆形');
    assert.equal((await girl.request.get(note)).status(), 200);
    await girl.click('[data-miss-reply]');
    await girl.waitForURL(/reply=/);
    assert.equal(await girl.getAttribute('blockquote img', 'alt'), '圆形');
    assert.equal(await girl.getAttribute(img, 'alt'), '方形');
    await boy.emulateMedia({reducedMotion: 'no-preference'});
    await boy.locator(posted).scrollIntoViewIfNeeded();
    await boy.waitForFunction(() => document.querySelector('article .letter-sticker')?.src.endsWith('/motion'));
    await boy.evaluate(() => { document.documentElement.dataset.reduceMotion = 'true'; });
    await boy.waitForFunction(() => document.querySelector('article .letter-sticker')?.src.endsWith('/poster'));
    assert.ok(motions.length > 0);
    await boy.goto('/admin/stickers');
    await boy.click('[data-version=boy] > details > summary');
    await boy.uncheck('[data-version=boy] [name=publish]');
    await submit(boy, '[data-version=boy] .sticker-form button');
    await boy.goto('/letters');
    assert.equal(await boy.locator(mine).count(), 0);
    assert.equal(await boy.getAttribute(posted, 'alt'), '圆形');
    assert.equal((await boy.request.get(url)).status(), 404);
    await girl.goto('/admin/stickers');
    await girl.click('[data-select-drafts]');
    assert.equal(await girl.locator('[form=sticker-batch]:checked').count(), 1);
    await submit(girl, '#sticker-batch [value=true]');
    assert.match(await girl.innerText('body'), /已上架 1 张表情/);
    await boy.reload();
    assert.equal(await boy.locator(mine).count(), 1);
    await girl.goto('/letters');
    await girl.click('[data-sticker-toggle]');
    await girl.click('[data-filter=couple]');
    await girl.click('[data-group=couple]');
    await girl.click('#write summary');
    await girl.fill('#OpenOn', await girl.getAttribute('#OpenOn', 'min'));
    await submit(girl, '#write button[value=seal]');
    const sealed = 'section[id^=sealed-]';
    const pending = await girl.getAttribute(sealed + ' img', 'src');
    assert.equal((await boy.request.get(pending)).status(), 404);
    await girl.click(sealed + ' a[href*="edit="]');
    assert.equal(await girl.isChecked('input[value=keep]'), true);
    await girl.fill('#Text', '给今天的你');
    await submit(girl, '#write button[value=seal]');
    assert.equal(await girl.getAttribute(sealed + ' img', 'src'), pending);
    await submit(girl, sealed + ' button[value=deliver]');
    assert.equal((await boy.request.get(pending)).status(), 404);
    await boy.reload();
    await submit(boy, '[data-unseal]');
    assert.equal(await boy.getAttribute('article:target .letter-sticker', 'alt'), '三角形');
    assert.match(await boy.innerText('article:target'), /给今天的你/);
    const plain = await browser.newPage({
      baseURL: process.env.OURSTORY_TEST_URL, javaScriptEnabled:false,
      storageState:await boy.context().storageState(), serviceWorkers:'block'
    });
    await plain.route('**/*', route => new URL(route.request().url()).origin === new URL(process.env.OURSTORY_TEST_URL).origin ? route.continue() : route.abort());
    await plain.goto('/letters');
    assert.ok(await plain.isVisible('.sticker-choice'));
    assert.match(await plain.locator('article .letter-sticker').first().getAttribute('src'), /poster$/);
    await plain.close();
    if (process.env.OURSTORY_TEST_STICKER_PACK) {
      copyFileSync(process.env.OURSTORY_TEST_STICKER_PACK, path.join(process.env.OURSTORY_TEST_DATA, 'stickers.ccstickers.zip'));
      await girl.goto('/admin/stickers');
      await submit(girl, 'form[action*="handler=Local"] button');
      assert.match(await girl.innerText('body'), /已添加 4 张预置表情/);
      assert.equal(await girl.locator('[data-version] img[data-sticker-motion]').count(), 7);
      const input = girl.locator('[data-sticker-import] [name=files]');
      await input.setInputFiles(process.env.OURSTORY_TEST_STICKER_PACK);
      await submit(girl, '[data-sticker-import] button');
      assert.match(await girl.innerText('body'), /这些版本已经导入/);
      await girl.click('[data-select-drafts]');
      await submit(girl, '#sticker-batch [value=true]');
      assert.match(await girl.innerText('body'), /已上架 4 张表情/);
      for (const page of [boy, girl]) {
        await page.goto('/letters');
        assert.equal(await page.locator('[data-group]').count(), 5);
      }
    }
    assert.deepEqual(errors, []);
    console.log('stickers passed');
  } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
