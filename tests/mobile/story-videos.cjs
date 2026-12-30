// 单独执行 node tests/mobile/story-videos.cjs。使用 Release 构建、FFmpeg、Playwright Chromium。
// 仅在随机回环端口运行临时站点和模拟 DSM。无真实用户数据、群晖访问或外部音视频依赖。
const assert = require('node:assert/strict');
const { spawn, execFileSync } = require('node:child_process');
const { once } = require('node:events');
const { mkdtempSync, readFileSync, rmSync } = require('node:fs');
const { createServer } = require('node:http');
const { tmpdir } = require('node:os');
const { resolve, join } = require('node:path');
const { chromium } = require('playwright-core');

const web = resolve(__dirname, '../../src/OurStory.Web');
const movie = execFileSync('ffmpeg', ['-v', 'error', '-f', 'lavfi', '-i', 'testsrc2=size=240x144:rate=10',
  '-t', '4', '-an', '-c:v', 'libvpx', '-g', '10', '-f', 'webm', 'pipe:1']);
const poster = readFileSync(join(web, 'wwwroot/assets/icons/icon-192.png'));
const nas = createServer(async (req, res) => {
  let text = '';
  for await (const chunk of req) text += chunk;
  const data = new URLSearchParams(text);
  const item = { id: 12345, owner_user_id: 1, filename: '私人海边.webm', type: 'video',
    filesize: movie.length, additional: { thumbnail: { unit_id: 9901, cache_key: 'secret-thumb' } } };
  const ok = result => res.end(JSON.stringify({ success: true, data: result }));
  if (req.url !== '/webapi/entry.cgi') return res.writeHead(404).end();
  if (data.get('method') === 'login') return ok({ sid: 'secret-dsm-session' });
  if (data.get('_sid') !== 'secret-dsm-session') return res.writeHead(403).end();
  switch (data.get('api')) {
    case 'SYNO.Foto.UserInfo': return ok({ id: 1 });
    case 'SYNO.Foto.Browse.Item': return ok({ list: [item] });
    case 'SYNO.Foto.Browse.Album': return ok({ list: [] });
    case 'SYNO.Foto.Thumbnail': return res.end(poster);
    case 'SYNO.Foto.Download':
      // 模拟忽略 Range 的 NAS，验证本站按需输出。
      res.setHeader('Content-Type', 'application/octet-stream');
      res.setHeader('Content-Disposition', 'attachment; filename="secret-name.webm"');
      return res.end(movie);
    default: return res.writeHead(400).end();
  }
});

async function run(enabled) {
  const temp = mkdtempSync(join(tmpdir(), 'story-clips-'));
  let app, browser, log = '';
  try {
    if (enabled) {
      nas.listen(0, '127.0.0.1');
      await once(nas, 'listening');
    }
    const host = enabled ? 'http://127.0.0.1:' + nas.address().port : '';
    app = spawn('dotnet', ['bin/Release/net10.0/OurStory.Web.dll'], { cwd: web, env: {
      PATH: process.env.PATH, DOTNET_ROOT: process.env.DOTNET_ROOT, HOME: process.env.HOME,
      OURSTORY_SYNOLOGY_URL: host, OURSTORY_DATA_DIR: temp, OURSTORY_BACKUP_DIR: join(temp, 'backups'),
      ASPNETCORE_URLS: 'http://127.0.0.1:0'
    }});
    app.stdout.on('data', chunk => { log += chunk; });
    app.stderr.on('data', chunk => { log += chunk; });
    for (let i = 0; i < 150 && !log.includes('Now listening on:') && app.exitCode === null; i++)
      await new Promise(resolve => setTimeout(resolve, 100));
    const origin = log.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1];
    assert.ok(origin, '请先编译 Release 版本');
    const users = [...log.matchAll(/登录名 (\w+)，初始口令 (\S+)/g)];
    const errors = [];
    browser = await chromium.launch();
    async function device(name, width) {
      const page = await browser.newPage({ baseURL: origin, viewport: { width, height: 844 },
        hasTouch: true, isMobile: true, serviceWorkers: 'block', reducedMotion: 'reduce' });
      page.setDefaultTimeout(8000);
      page.on('pageerror', e => errors.push(e.message));
      await page.route('**/*', route => new URL(route.request().url()).origin === origin ?
        route.continue() : route.abort());
      if (name) {
        await page.goto('/login');
        await page.fill('#UserName', name);
        await page.fill('#Password', users.find(u => u[1] === name)[2]);
        await Promise.all([page.waitForURL('/'), page.click('.auth-card button[type=submit]')]);
      }
      return page;
    }
    const author = await device('boy', 320);
    const partner = await device('girl', 390);
    const visitor = await device(null, 390);
    if (enabled) {
      await author.goto('/admin/account');
      await author.fill('[data-synology-bind] [name=account]', 'fake');
      await author.fill('[data-synology-bind] [name=password]', 'dummy');
      await author.click('[data-synology-bind] button');
      await author.locator('[data-synology-unbind]').waitFor();
    }
    await author.goto('/collections');
    await author.fill('[name="Info.Title"]', '一起看海');
    await Promise.all([author.waitForURL(/\/collections\/\d+$/), author.click('.sc-editor form button')]);
    const album = new URL(author.url()).pathname;
    const tools = author.locator('#story-actions');
    assert.deepEqual(await tools.locator('a').evaluateAll(links => links.map(a => a.textContent.trim())),
      enabled ? ['选日记', '选照片', '选视频', '清单', '纪念日'] : ['选日记', '选照片', '清单', '纪念日']);
    for (const width of [1280, 768, 390, 320]) {
      await author.setViewportSize({ width, height: 844 });
      assert.ok(await tools.evaluate(nav => {
        const boxes = Array.from(nav.querySelectorAll('a'), a => a.getBoundingClientRect());
        return boxes.every(r => r.width >= 44 && r.height >= 44 && Math.abs(r.y - boxes[0].y) < 1) &&
          document.documentElement.scrollWidth <= innerWidth + 1;
      }), '故事集工具栏应保持单行且可点按，宽度 ' + width);
    }
    if (process.env.OURSTORY_TEST_SHOTS) {
      await tools.screenshot({ path: join(process.env.OURSTORY_TEST_SHOTS, enabled ? 'story-tools.png' : 'story-tools-no-nas.png') });
    }
    if (!enabled) {
      assert.equal(await author.locator('#videos').count(), 0);
      assert.equal((await author.request.get(album + '/videos?pick=true')).status(), 404);
      assert.deepEqual(errors, []);
      console.log('未启用群晖时隐藏选视频和视频管理，直接访问被拒绝');
      return;
    }
    const pickPath = album + '/videos?pick=true';
    assert.equal(await author.getAttribute('#videos a', 'href'), pickPath);
    const selectVideo = tools.getByRole('link', { name: '选视频' });
    assert.equal(await selectVideo.getAttribute('href'), pickPath);
    // 仍只连接本地测试端口，用非本机 Host 模拟未配置 HTTPS 的反代。
    const insecure = { headers: { Host: 'story.invalid' }, maxRedirects: 0 };
    const unsafePage = await author.request.get(album, insecure);
    assert.equal(unsafePage.status(), 200);
    const unsafeHtml = await unsafePage.text();
    assert.match(unsafeHtml, /请通过 HTTPS 查看或添加短视频/);
    assert.ok(!unsafeHtml.includes(pickPath));
    assert.equal((await author.request.get(pickPath, insecure)).status(), 404);
    await partner.goto(album);
    await partner.click('#story-actions a[href$="/videos?pick=true"]');
    assert.match(await partner.innerText('#choose [role=alert]'), /绑定/);
    assert.equal(await partner.getByRole('link', { name: '检查群晖绑定' }).getAttribute('href'), '/admin/account#synology');
    await partner.click('.clip-back');
    await partner.waitForURL(origin + album + '#story-actions');
    await partner.goto(album + '/book');
    assert.equal(await partner.locator('#story-actions,#videos').count(), 0);
    await selectVideo.click();
    await author.waitForURL(origin + pickPath);
    await author.locator('.clip-choice button').waitFor();
    assert.match(await author.innerText('#choose'), /拍摄位置/);
    const picker = await author.content();
    assert.ok(!picker.includes('secret-') && !picker.includes(host));
    assert.equal(await author.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), true);
    await Promise.all([author.waitForEvent('load'), author.click('.clip-choice button')]);
    await author.locator('#videos video').waitFor();
    await author.click('.clip-back');
    await author.waitForURL(origin + album + '#videos');
    assert.equal(await selectVideo.getAttribute('href'), pickPath);
    assert.equal(await author.getAttribute('#videos a', 'href'), album + '/videos');
    await author.click('#videos a');
    await author.waitForURL(origin + album + '/videos');
    assert.equal(await author.locator('#choose').count(), 0);
    await partner.goto(album);
    await partner.locator('#videos video').waitFor();
    const html = await partner.content();
    assert.ok(!html.includes('secret-') && !html.includes(host) && !html.includes('私人海边'));
    assert.equal(await partner.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), true);
    const path = await partner.locator('video').getAttribute('src');
    assert.match(path, /^\/private\/videos\/[0-9a-f]{32}$/);
    const slice = await partner.request.get(path, { headers: { Range: 'bytes=101-190' } });
    assert.equal(slice.status(), 206);
    assert.deepEqual(await slice.body(), movie.subarray(101, 191));
    assert.match(slice.headers()['cache-control'], /no-store/);
    assert.ok(!JSON.stringify(slice.headers()).includes('secret-'));
    assert.equal((await visitor.request.get(path)).status(), 404);
    assert.equal((await visitor.request.get(path + '/poster')).status(), 404);
    assert.equal((await partner.request.get(path + '/poster')).status(), 200);
    await partner.locator('video').evaluate(async video => { video.muted = true; await video.play(); });
    await partner.waitForFunction(() => document.querySelector('video').currentTime > 0.1);
    await partner.locator('video').evaluate(video => { video.currentTime = 2; });
    await partner.waitForFunction(() => document.querySelector('video').currentTime > 2.1);
    if (process.env.OURSTORY_TEST_SHOTS) {
      await partner.locator('#videos').screenshot({ path: join(process.env.OURSTORY_TEST_SHOTS, 'story-video.png') });
    }
    await author.click('.story-clips summary');
    await Promise.all([author.waitForEvent('load'), author.click('.story-clips button')]);
    assert.equal((await partner.request.get(path)).status(), 404);
    assert.equal((await partner.request.get(path + '/poster')).status(), 404);
    assert.deepEqual(errors, []);
    console.log('Chromium 模拟 DSM 选片、发布、双账号播放、拖动、字节范围、访客隔离及撤回通过');
  } finally {
    await browser?.close();
    if (app && app.exitCode === null) {
      app.kill();
      await once(app, 'exit');
    }
    if (enabled) nas.close();
    rmSync(temp, { recursive: true, force: true });
  }
}
run(false).then(() => run(true)).catch(error => { console.error(error); process.exitCode = 1; });
