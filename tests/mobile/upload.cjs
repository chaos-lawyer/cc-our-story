// 只替换 run.sh 配置的本机 DSM。浏览器走真实的绑定、目录、上传和防重流程。
const assert = require('node:assert/strict');
const { once } = require('node:events');
const fs = require('node:fs');
const http = require('node:http');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const login = fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').match(/登录名 (boy)，初始口令 (\S+)/);
assert.ok(login, '需要全新测试实例的初始化日志。');
const album = {
  id: 12, name: '日常', owner_user_id: 7, type: 'normal', shared: false, temporary_shared: false,
  passphrase: '', additional: { sharing_info: { privacy_type: 'private', passphrase: '', sharing_link: '', permission: [] } }
};
const albums = [album], files = [], additions = [], reads = [];
const sample = { id: 42, owner_user_id: 7, additional: { thumbnail: { unit_id: 43, cache_key: 'thumb' } } };
const dsm = http.createServer(async (req, res) => {
  const form = await new Response(req, { headers: req.headers }).formData();
  const reply = data => res.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({ success: true, data }));
  switch (form.get('api') + '.' + form.get('method')) {
    case 'SYNO.API.Auth.login': return reply({ sid: 'mock-session' });
    case 'SYNO.Foto.UserInfo.me': return reply({ id: 7, enabled: true });
    case 'SYNO.Foto.Browse.Album.list': {
      const offset = Number(form.get('offset'));
      return reply({ list: albums.slice(offset, offset + Number(form.get('limit'))) });
    }
    case 'SYNO.Foto.Browse.Album.get':
      return reply({ list: albums.filter(a => JSON.parse(form.get('id')).includes(a.id)) });
    case 'SYNO.Foto.Browse.Folder.get':
      return reply({ folder: { id: 31, owner_user_id: 7, name: JSON.parse(form.get('name')) } });
    case 'SYNO.Foto.Upload.Item.upload_to_folder': {
      const file = form.get('file');
      files.push({ folder: form.get('target_folder_id'), name: file.name, bytes: Buffer.from(await file.arrayBuffer()) });
      return reply({ action: 'new', id: 42, unit_id: 43 });
    }
    case 'SYNO.Foto.Browse.NormalAlbum.add_item':
      additions.push({ id: form.get('id'), items: JSON.parse(form.get('item')) });
      return reply({ error_list: [] });
    case 'SYNO.Foto.Browse.Item.list':
      if (!form.has('album_id')) return reply({ list: [] });
      reads.push(form.get('album_id'));
      return reply({ list: [{ id: 42 }] });
    case 'SYNO.Foto.Browse.Item.list_with_filter': return reply({ list: files.length ? [sample] : [] });
    case 'SYNO.Foto.Browse.Item.get':
      return reply({ list: [sample] });
    case 'SYNO.Foto.Thumbnail.get': return res.writeHead(200, { 'Content-Type': 'image/png' }).end(files[0].bytes);
    default: return res.writeHead(400).end();
  }
});

async function run() {
  // 若该端口已被占用，在输入模拟凭据前停止。
  dsm.listen(19999, '127.0.0.1');
  await once(dsm, 'listening');
  let browser;
  try {
    browser = await engine.launch();
    const page = await browser.newPage({ baseURL: origin, viewport: { width: 390, height: 844 },
      isMobile: true, hasTouch: true, reducedMotion: 'reduce', serviceWorkers: 'block' });
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    page.setDefaultTimeout(8000);
    await page.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
    await page.goto('/login');
    await page.fill('#UserName', login[1]);
    await page.fill('#Password', login[2]);
    await page.tap('button[type=submit]');
    await page.waitForURL(url => url.pathname !== '/login');
    await page.goto('/admin/account#synology');
    await page.fill('[data-synology-bind] [name=account]', 'tester');
    await page.fill('[data-synology-bind] [name=password]', 'mock-password');
    await page.tap('[data-synology-bind] button[type=submit]');
    await page.waitForSelector('[data-synology-unbind]');

    const select = page.locator('[data-upload-album] select');
    const save = page.locator('[data-album-save]');
    const input = page.locator('[data-picker-upload] input[type=file]');
    const confirm = page.locator('[data-upload-confirm]');
    const hint = page.locator('[data-upload-album] small');
    const open = async () => {
      await page.tap('[data-action=photo]');
      await page.tap('[data-source=upload]');
      await select.locator('option[value="12"]').waitFor({ state: 'attached' });
    };
    await page.goto('/admin/moments/edit');
    await open();
    assert.equal(await select.inputValue(), '');
    albums.push({ ...album, id: 28, name: '日记' });
    await page.tap('[data-album-refresh]');
    await select.selectOption('28');
    if (process.env.OURSTORY_TEST_SHOTS) {
      await page.screenshot({ path: process.env.OURSTORY_TEST_SHOTS + '/upload-album.png', animations: 'disabled' });
    }
    await save.tap();
    await save.waitFor({ state: 'hidden' });

    // 头像原件可以单次选相册，不自动归到日记相册，也不能改写日记默认。
    await page.goto('/admin/account#avatar');
    await page.locator('[data-avatar-file]').setInputFiles(__dirname + '/../../src/OurStory.Web/wwwroot/assets/icons/icon-192.png');
    await page.locator('[data-avatar-sync]').check();
    await select.locator('option[value="28"]').waitFor({ state: 'attached' });
    assert.equal(await select.inputValue(), '');
    assert.equal(await save.count(), 0);
    await page.tap('[data-avatar-cancel]');
    await page.goto('/admin/moments/edit');
    await open();
    assert.equal(await select.inputValue(), '28');

    // 现场截取模拟站点，原文件的 PNG 结束块后仍有附加数据。
    const png = await page.screenshot({ animations: 'disabled' });
    if (process.env.OURSTORY_TEST_SHOTS) fs.writeFileSync(process.env.OURSTORY_TEST_SHOTS + '/ourstory-upload-checked.png', png);
    const screenshot = Buffer.concat([png, Buffer.from('screenshot metadata')]);
    await input.setInputFiles(
      ['screen.png', 'copy.png'].map(name => ({ name, mimeType: 'image/png', buffer: screenshot })));
    assert.equal(files.length, 0);
    await confirm.tap();
    const queue = page.locator('[data-upload-queue] li');
    await queue.nth(1).filter({ hasText: '本次已跳过' }).waitFor();
    assert.match(await queue.first().innerText(), /已上传并加入所选相册/);
    assert.equal(await page.locator('.picker-thumbs button').count(), 1);
    assert.equal(files.length, 1);
    assert.equal(files[0].folder, '31');
    assert.match(files[0].name, /\.png$/);
    assert.ok(files[0].bytes.equals(screenshot), 'DSM 应收到包含尾部附加数据的原始 PNG');
    assert.deepEqual(additions, [{ id: '28', items: [42] }]);
    assert.deepEqual(reads, ['28']);

    // 已设为默认的相册后来被共享，不能静默改成仅存图库。
    albums[1].shared = true;
    albums.push(...Array.from({ length: 47 }, (_, i) => ({ ...album, id: 100 + i, name: '相册 ' + i })));
    await page.tap('[data-album-refresh]');
    await hint.filter({ hasText: '请重新选择' }).waitFor();
    assert.equal(await select.locator('option[value="28"]').count(), 0);
    assert.equal(await select.locator('option:checked').count(), 0);
    await input.setInputFiles({ name: 'different.png', mimeType: 'image/png', buffer: png });
    assert.ok(await confirm.isDisabled());
    // 浏览器追加 option 时会自行选中第一项，翻页后仍须等待用户明确选择。
    await page.tap('[data-album-more]');
    await select.locator('option[value="146"]').waitFor({ state: 'attached' });
    assert.equal(await select.locator('option:checked').count(), 0);
    assert.ok(await confirm.isDisabled());
    await select.selectOption('');
    assert.ok(await confirm.isEnabled());
    assert.match(await save.innerText(), /清除日记默认/);
    await save.tap();
    await hint.filter({ hasText: '已清除默认相册' }).waitFor();
    page.once('dialog', dialog => dialog.accept());
    await page.tap('[data-selection-clear]');
    await page.reload();
    await open();
    assert.equal(await select.locator('option:checked').getAttribute('value'), '');
    assert.ok(await save.isHidden());
    assert.equal(files.length, 1);

    // 用刚才上传的原片发一篇纯图随手记，重新选图不产生第二次上传。
    await page.goto('/admin/moments/edit?quick=true&from=moments');
    await page.tap('[data-action=photo]');
    await page.tap('.synology-grid .synology-photo');
    await page.locator('.picker-thumbs button').waitFor();
    await page.tap('[data-select-cover]');
    await page.locator('[data-cover-image]').waitFor();
    assert.equal(await page.inputValue('#Input_Content'), '');
    assert.equal(await page.inputValue('#Input_Title'), '');
    await page.tap('[data-next]');
    await page.locator('[data-shared-photos]').filter({ hasText: '1 张群晖照片' }).waitFor();
    await page.tap('[data-confirm-write]');
    await page.waitForSelector('[data-receipt]');
    await page.click('[data-view-saved]');
    await page.waitForSelector('.article-body img');
    assert.match(await page.innerText('.moment-article h1'), /随手记/);
    assert.equal(files.length, 1);
    assert.deepEqual(errors, []);
    console.log('群晖绑定、日记默认相册、截图原样上传、相册回读、同图防重、共享后重选、清除默认和纯图随手记通过。');
  } finally {
    await browser?.close();
    dsm.close();
  }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
