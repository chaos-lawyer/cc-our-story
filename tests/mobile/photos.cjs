// 仅对全新本地合成站点运行。群晖接口、图片和上传结果均由测试替身提供。
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const fs = require('node:fs');
const assert = require('node:assert/strict');
const base = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(base.protocol, 'http:');
assert.equal(base.hostname, '127.0.0.1');
const login = fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').match(/登录名 (boy)，初始口令 (\S+)/);
assert.ok(login, '需要全新测试实例的初始化日志。');
const image = fs.readFileSync(__dirname + '/../../src/OurStory.Web/wwwroot/assets/icons/icon-192.png');
const imageUrl = letter => '/private/photos/' + letter.charCodeAt(0).toString(16).padStart(32, '0');
const picture = id => ({ id, token: 'token' + id, thumbUrl: '/admin/synology?handler=Thumb&i=' + id, name: id + '.jpg' });
const errors = [];
const uploads = [];
let requests = 0, comments = 0, order = [], scope = 'demo', broken = false;
let delayFirstOriginal;

async function substitute(route) {
  const req = route.request();
  const url = new URL(req.url());
  if (url.origin !== base.origin) return route.abort();
  if (url.pathname === '/admin/synology') {
    const handler = url.searchParams.get('handler');
    if (['Picker', 'Status'].includes(handler)) {
      return route.fulfill({ json: { user: 1, account: 'tester', scope, warning: null } });
    }
    if (handler === 'Photos') {
      const items = Array.from({ length: 33 }, (_, i) => picture('F' + i));
      return route.fulfill({ json: { items, hasMore: false } });
    }
    if (handler === 'Albums' || handler === 'UploadAlbums') {
      return route.fulfill({ json: { items: [{ id: 32, name: '测试相册' }], hasMore: false, scope } });
    }
    if (handler === 'Thumb' || handler === 'Preview') return route.fulfill({ contentType: 'image/png', body: image });
    if (handler === 'Upload') {
      const content = req.postDataBuffer().toString('latin1');
      const name = content.match(/filename="(\w+)\.png"/)[1];
      assert.match(content, /name="scope"\r\n\r\ndemo/);
      uploads.push(name);
      if (name === 'B' && uploads.filter(x => x === 'B').length === 1) {
        return route.fulfill({ status: 400, json: { error: '暂时失败' } });
      }
      if (name === 'D') return route.abort();
      return route.fulfill({ json: { item: picture(name), message: '已上传', partial: false } });
    }
    if (handler === 'Select') {
      order = [...req.postDataBuffer().toString('latin1').matchAll(/token([A-Z]+)/g)].map(s => s[1]);
      return route.fulfill({ json: { urls: order.map(imageUrl) } });
    }
    return route.abort();
  }
  if (url.pathname.startsWith('/private/photos/')) {
    if (url.pathname.endsWith('/original')) {
      requests++;
      if (broken) return route.fulfill({ status: 404, headers: { 'Server-Timing': 'photo-denied' } });
      if (delayFirstOriginal) {
        const wait = delayFirstOriginal;
        delayFirstOriginal = null;
        await wait;
      }
    }
    return route.fulfill({ contentType: 'image/png', body: image });
  }
  if (url.searchParams.get('handler') === 'Comment') {
    comments++;
    if (broken) return route.abort();
  }
  return route.continue();
}

async function run() {
  const browser = await engine.launch({ headless: true });
  try {
    const context = await browser.newContext({
      baseURL: base.origin, viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true,
      reducedMotion: 'reduce', serviceWorkers: 'block'
    });
    await context.route('**/*', substitute);
    const page = await context.newPage();
    const shot = async name => {
      if (process.env.OURSTORY_TEST_SHOTS) {
        await page.screenshot({path: process.env.OURSTORY_TEST_SHOTS + '/' + name + '.png', animations:'disabled'});
      }
    };
    const pick = selector => page.locator(selector);
    const tap = selector => pick(selector).first().tap();
    const hidden = selector => pick(selector).waitFor({ state: 'hidden' });
    const visible = selector => pick(selector).first().waitFor({ state: 'visible' });
    const backFinished = () => page.waitForFunction(() => !history.state?.storyLayer);
    const shown = selector => pick(selector).filter({ visible: true }).first();
    page.setDefaultTimeout(8000);
    page.on('pageerror', error => errors.push(error.message));
    page.on('dialog', dialog => dialog.accept());
    await page.goto('/login');
    await page.fill('#UserName', login[1]);
    await page.fill('#Password', login[2]);
    await tap('button[type=submit]');
    await page.waitForURL(url => url.pathname !== '/login');
    const paths = ['/moments?author=girl&year=2026', '/memories', '/memories/timeline',
      '/calendar?year=2024&month=2', '/memories/map', '/memories/today',
      '/memories/year?year=2026', '/moments/story-0'];
    for (const path of paths) {
      const result = await page.goto(path);
      assert.equal(result.status(), 200, path);
      for (const width of [320, 390, 760, 761, 1040]) {
        await page.setViewportSize({ width, height: width === 320 ? 568 : 844 });
        const [total, client] = await page.evaluate(() => [document.documentElement.scrollWidth, document.documentElement.clientWidth]);
        assert.equal(total, client, path + ' at ' + width);
        if (path.startsWith('/calendar')) {
          assert.ok(await page.evaluate(() => document.querySelector('.days-title').getBoundingClientRect().top >=
            document.querySelector('.site-nav').getBoundingClientRect().bottom), '日历标题被站点导航遮挡 ' + width);
          if (width === 390) await shot('13-calendar');
        }
        if (width === 390 && path === '/memories') {
          await page.waitForFunction(() => {
            const first = [...document.querySelectorAll('.mem-gallery img')].slice(0,4);
            return first.length === 4 && first.every(image => image.complete && image.naturalWidth > 0);
          });
          await shot('14-album');
        }
      }
    }
    assert.equal(requests, 0, '列表与正文不应预取原图');
    await page.setViewportSize({ width: 390, height: 844 });
    // 两种排列共用相册入口，按月地址兼容已有链接，年份、页码和注解在往返间保持。
    await page.goto('/memories?year=2026');
    assert.equal(await pick('.mem-nav a[aria-current]').innerText(), '共同相册');
    assert.equal(await pick('.mem-nav a[href*="timeline"], .mem-nav a[href*="calendar"]').count(), 0);
    assert.equal(await pick('.mem-display a[aria-current]').innerText(), '全部照片');
    assert.equal(await pick('.mem-month').count(), 0);
    await tap('.mem-display a[href^="/memories/timeline"]');
    await page.waitForURL('/memories/timeline?year=2026');
    assert.equal(await pick('.mem-nav a[aria-current]').innerText(), '共同相册');
    assert.equal(await pick('.mem-display a[aria-current]').innerText(), '按月');
    assert.equal(await pick('.mem-filter select').inputValue(), '2026');
    assert.equal(await pick('.mem-month h2 a').first().getAttribute('href'), '/calendar?year=2026&month=12');
    await shot('14-album-month');
    await tap('.mem-pager a');
    await page.waitForURL('/memories/timeline?p=2&year=2026');
    await tap('.mem-note-editor summary');
    await pick('.mem-note-editor textarea').first().fill('那天湖边的夕阳');
    await tap('.mem-note-editor button');
    await page.waitForURL('/memories/timeline?p=2&year=2026#photo-1');
    assert.match(await pick('#photo-1 .mem-note').innerText(), /湖边的夕阳/);
    await tap('.mem-display a[href^="/memories?"]');
    await page.waitForURL('/memories?year=2026');
    assert.equal(await pick('.mem-filter select').inputValue(), '2026');
    await page.goto('/memories/timeline?year=2025');
    await visible('.mem-empty');
    assert.equal(await pick('.mem-story, .mem-month, .mem-gallery').count(), 0);
    await tap('.mem-empty a[href="/memories/timeline"]');
    await page.waitForURL('/memories/timeline');
    await visible('.mem-month');
    await page.goto('/memories/map');
    await visible('.mm-interact');
    assert.match(await pick('.mm-frame canvas').evaluate(el => getComputedStyle(el).touchAction), /pan-y/);
    await tap('.mm-interact');
    await visible('.mm-frame.is-interactive');
    assert.equal(await pick('.mm-frame canvas').evaluate(el => getComputedStyle(el).touchAction), 'none');
    await tap('.mm-zoom [data-zoom=in]');
    await page.goBack();
    await hidden('.mm-frame.is-interactive');
    await page.waitForFunction(() => {
      const canvas = document.querySelector('.mm-frame canvas');
      return canvas.width === Math.round(canvas.clientWidth * Math.min(devicePixelRatio, 2))
        && document.querySelectorAll('.mm-pin').length === 4;
    });
    await shot('15-map');
    await tap('.mm-place button');
    await visible('.mm-selection a');
    await page.route('**/maps/earth.json*', route => route.abort());
    await page.reload();
    await pick('.mm-note').filter({ hasText: '仍可从地点列表' }).waitFor();
    await visible('.mm-panel li a');
    await page.goto('/memories/calendar?year=2024&month=2');
    assert.equal(await pick('.mem-day').count(), 29);
    assert.ok(await pick('.mobile-dock a[href="/calendar"][aria-current]').isVisible());
    await tap('a.mem-day[href="#day-29"]');
    await visible('#day-29 header');
    assert.match(await pick('#day-29 header').innerText(), /周四/);
    await tap('#day-29 a[href^="/admin/moments/edit?date="]');
    await page.waitForURL('**/admin/moments/edit?*');
    assert.equal(await pick('[name="Input.MomentDate"]').inputValue(), '2024-02-29');
    const editor = pick('[data-markdown-editor]');
    await editor.fill('前文后文');
    await editor.evaluate(input => input.setSelectionRange(2, 2));
    await page.setViewportSize({ width: 320, height: 568 });
    await tap('[data-action=photo]');
    await visible('.synology-grid .synology-photo');
    await tap('.picker-preview');
    await tap('[data-zoom-select]');
    await hidden('#picker-zoom');
    await tap('[data-picker-close]');
    await backFinished();
    assert.equal(await pick('[data-moment-editor]').getAttribute('data-photo-pending'), '1');
    await tap('[data-action=photo]');
    await visible('.synology-grid .synology-photo');
    assert.equal(await pick('.picker-thumbs button').count(), 1);
    await tap('.synology-grid [data-photo-id=F1]');
    await tap('[data-order=cover]');
    await shot('16-picker');
    await tap('[data-select-cover]');
    await hidden('#synology-picker');
    await backFinished();
    assert.equal(await editor.inputValue(), '前文后文');
    assert.equal(await pick('[data-moment-editor]').getAttribute('data-photo-pending'), '1');
    await tap('[data-action=photo]');
    await visible('.synology-grid .synology-photo');
    assert.equal(await pick('.picker-thumbs button').getAttribute('data-id'), 'F0');
    await tap('[data-order=remove]');
    // 检查前端跨 30 张边界，缩略条不应挤出整个页面。
    await pick('.synology-grid .synology-photo').evaluateAll(buttons => buttons.slice(0, 31).forEach(button => button.click()));
    assert.equal(await pick('.picker-thumbs button').count(), 30);
    assert.match(await pick('[data-selection-count]').textContent(), /最多/);
    await tap('[data-selection-clear]');
    await tap('[data-source=upload]');
    const files = async names => pick('[data-picker-upload] input[type=file]').setInputFiles(
      names.map(name => ({ name: name + '.png', mimeType: 'image/png', buffer: image })));
    await files(['A', 'B', 'C']);
    await tap('[data-upload-confirm]');
    await pick('[data-upload-status]').filter({ hasText: '项需要处理' }).waitFor();
    await shown('[data-job-action]').tap();
    await pick('[data-upload-status]').filter({ hasText: '已选 3' }).waitFor();
    assert.deepEqual(uploads, ['A', 'B', 'C', 'B']);
    const names = () => pick('.picker-thumbs button').evaluateAll(nodes => nodes.map(e => e.dataset.id));
    assert.deepEqual(await names(), ['A', 'B', 'C']);
    await tap('.picker-thumbs button[data-id=C]');
    await tap('[data-order=earlier]');
    await tap('[data-order=earlier]');
    assert.deepEqual(await names(), ['C', 'A', 'B']);
    await tap('.picker-thumbs button[data-id=B]');
    await tap('[data-order=cover]');
    await shot('17-upload');
    await tap('[data-select-insert]');
    await hidden('#synology-picker');
    await backFinished();
    assert.deepEqual(order, ['C', 'A', 'B']);
    const markdown = order.map(id => '![照片](' + imageUrl(id) + ')').join('\n\n');
    assert.equal(await editor.inputValue(), '前文\n\n' + markdown + '\n\n后文');
    assert.equal(await pick('[name="Input.CoverUrl"]').inputValue(), imageUrl('B'));
    assert.equal(await pick('[data-moment-editor]').getAttribute('data-photo-pending'), '0');
    await page.setViewportSize({ width: 390, height: 844 });
    await tap('[data-action=photo]');
    await tap('[data-source=upload]');
    await files(['D', 'E']);
    await tap('[data-upload-confirm]');
    await pick('[data-upload-status]').filter({ hasText: '已暂停' }).waitFor();
    await tap('[data-transfer-stop]');
    assert.deepEqual(uploads, ['A', 'B', 'C', 'B', 'D']);
    await tap('[data-selection-clear]');
    await visible('.synology-grid .synology-photo');
    await tap('.synology-grid .synology-photo');
    await tap('[data-picker-close]');
    await backFinished();
    scope = 'new-session';
    await tap('[data-action=photo]');
    await pick('[data-picker-status]').filter({ hasText: '会话已变更' }).waitFor();
    assert.equal(await pick('[data-moment-editor]').getAttribute('data-photo-pending'), '0');
    await tap('[data-picker-close]');
    await backFinished();
    // 让真实的私人副本请求完整结束，避免强制跳页打断 WebKit 的保存。
    await page.waitForFunction(() =>
      document.querySelector('[data-moment-editor]').dataset.unsaved === '0' &&
      Number(document.querySelector('[name=DraftRevision]').value) > 0);

    await page.goto('/memories?p=2');
    await tap('.mem-card-copy a');
    await visible('.back-moments');
    await tap('.back-moments');
    await page.waitForURL('**/memories?p=2');
    await page.goto('/memories');
    await tap('[data-preview-only]');
    await tap('.mem-tile');
    await visible('#lightbox [data-act=retry]');
    await visible('.lightbox-slide.is-ready');
    assert.equal(requests, 0);
    broken = true;
    await tap('[data-act=retry]');
    await pick('#lightbox [data-status]').filter({ hasText: '保留预览' }).waitFor();
    broken = false;
    await tap('[data-act=retry]');
    await visible('.lightbox-slide.is-full');
    for (let i = 0; i < 10; i++) await tap('[data-act=next]');
    assert.match(await pick('.lightbox-count').textContent(), /^11 /);
    await page.goBack();
    await hidden('#lightbox');
    assert.equal(new URL(page.url()).pathname, '/memories');

    // 故意延迟第一张原图，快速翻过十张后让旧响应到达，验证不会替换当前图片。
    await tap('[data-preview-only]');
    let release;
    delayFirstOriginal = new Promise(done => { release = done; });
    const firstRequest = page.waitForRequest('**/original');
    await tap('.mem-tile');
    await firstRequest;
    for (let i = 0; i < 10; i++) await tap('[data-act=next]');
    release();
    await visible('.lightbox-slide:nth-child(11).is-full');
    assert.equal(await pick('.lightbox-slide:first-child .lightbox-full[src]').count(), 0);
    await tap('#lightbox [data-act=close]');
    await backFinished();

    // 连续打开、快速翻阅 30 张并关闭三次。记录回收后的堆和节点数，不以单次堆浮动判断泄漏。
    const cdp = engine === chromium ? await context.newCDPSession(page) : null;
    const samples = [];
    for (let round = 0; round < 3; round++) {
      const before = requests;
      await tap('.mem-tile');
      for (let i = 1; i < 30; i++) await tap('[data-act=next]');
      await visible('.lightbox-slide:nth-child(30).is-full');
      assert.ok(requests - before <= 30, '不能预取其他原图或重复请求');
      await tap('#lightbox [data-act=close]');
      await backFinished();
      assert.equal(await pick('#lightbox .lightbox-slide').count(), 0);
      if (cdp) {
        await cdp.send('HeapProfiler.collectGarbage');
        const { usedSize } = await cdp.send('Runtime.getHeapUsage');
        const { nodes } = await cdp.send('Memory.getDOMCounters');
        samples.push({ round: round + 1, originals: requests - before, heapKiB: Math.round(usedSize / 1024), nodes });
      }
    }
    if (samples.length) console.log('查看器关闭后采样', JSON.stringify(samples));

    await page.goto('/moments/story-0');
    await pick('[name=text]').fill('虚构留言，测试发送失败');
    broken = true;
    await tap('#comment-form button');
    await pick('.comment-feedback').filter({ hasText: '未确认' }).waitFor();
    assert.equal(await pick('[name=text]').inputValue(), '虚构留言，测试发送失败');
    broken = false;
    await tap('#comment-form button');
    await page.waitForURL(/#comment-/);
    assert.equal(comments, 2);
    assert.deepEqual(errors, []);
    console.log('相册、日历补写、筛选、跨层返回、模拟选图上传和留言恢复通过。');
  } finally {
    await browser.close();
  }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
