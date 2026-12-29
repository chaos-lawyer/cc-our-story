// Run against a new, isolated database only. No network requests may leave this instance.
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
const instance = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(instance.protocol, 'http:');
assert.equal(instance.hostname, '127.0.0.1');
const login = readFileSync(process.env.OURSTORY_TEST_LOG, 'utf-8').match(/登录名 (\w+)，初始口令 (\S+)/);
if (!login) throw new Error('需要全新测试实例的初始化日志。');
const edit = '/admin/moments/edit';
const capture = process.env.OURSTORY_TEST_SHOTS;
const title = capture ? '一起等到山间的晚霞' : '日记交互测试 ' + Date.now();

async function run() {
  const browser = await engine.launch({ headless: true });
  try {
    const context = await browser.newContext({
      baseURL: instance.origin, viewport: { width: 390, height: 844 },
      isMobile: true, hasTouch: true, reducedMotion: 'reduce', serviceWorkers: 'block'
    });
    await context.route('**/*', route => new URL(route.request().url()).origin === instance.origin
      ? route.continue() : route.abort());
    const errors = [];
    context.on('page', page => {
      page.setDefaultTimeout(10000);
      page.on('pageerror', e => errors.push(e.message));
    });
    const page = await context.newPage();
    const shot = async (name, tab = page) => {
      if (capture) await tab.screenshot({ path: capture + '/' + name + '.png', animations: 'disabled' });
    };
    const field = selector => page.locator(selector).first();
    const visible = selector => field(selector).waitFor({ state: 'visible' });
    const saved = () => page.waitForFunction(() => document.querySelector('[data-draft-state]').textContent.includes('已保存'));
    const waitDrafts = () => page.waitForURL(url => url.searchParams.get('filter') === 'drafts');
    const fits = () => page.evaluate(() => {
      const panel = document.querySelector('.admin-main');
      return panel.scrollWidth <= panel.clientWidth && document.documentElement.scrollWidth <= innerWidth;
    });
    await page.goto('/login');
    await page.fill('#UserName', login[1]);
    await page.fill('#Password', login[2]);
    await page.locator('button[type=submit]').tap();
    await page.waitForURL(url => url.pathname !== '/login');
    await page.goto('/moments?year=2026&author=boy');
    await page.locator('a[href="/admin/moments/edit?from=moments"]').first().click();
    await visible('[data-moment-editor].write-ready');
    const from = new URL(await field('[data-write-return]').getAttribute('href'), instance);
    assert.equal(from.searchParams.get('author'), 'boy');
    assert.equal(from.searchParams.get('year'), '2026');
    await page.goto(edit + '?from=calendar&date=2024-02-29');
    assert.equal(await field('#Input_MomentDate').inputValue(), '2024-02-29');
    assert.match(await field('[data-write-return]').getAttribute('href'), /month=2#day-29/);
    assert(await fits());
    await page.fill('#Input_Title', title);
    await page.fill('#Input_Content', '雨停了。我们走到山坡上时，云的边缘刚刚染成了粉色。');
    await shot('07-editor');

    // The response for A arrives after the author has typed B.
    let release;
    const hold = new Promise(resolve => { release = resolve; });
    await page.route('**/admin/media?handler=Preview', async route => {
      const response = await route.fetch();
      await hold;
      await route.fulfill({ response }).catch(() => {});
    }, { times: 1 });
    const preview = page.waitForRequest('**/admin/media?handler=Preview');
    await field('[data-action=preview]').tap();
    await preview;
    await page.fill('#Input_Content', '雨停了。我们走到山坡上时，云的边缘刚刚染成了粉色。那天风很轻。');
    release();
    await field('[data-action=preview]').tap();
    await visible('[data-markdown-preview-pane]');
    assert.equal((await field('[data-markdown-preview-pane]').innerText()).trimEnd(), '雨停了。我们走到山坡上时，云的边缘刚刚染成了粉色。那天风很轻。');
    await field('[data-action=preview]').tap();
    await saved();
    // Lost private-copy response must reconcile the write ID before continuing.
    await page.route('**/edit?handler=Autosave', async route => {
      assert.equal((await route.fetch()).status(), 200);
      await route.abort();
    }, { times: 1 });
    await page.fill('#Input_Content', '那天风很轻。我们一起等到日落。');
    await visible('[data-retry]');
    await field('[data-retry]').click();
    await saved();
    const resumed = page.url();
    assert(new URL(resumed).searchParams.has('resume'));
    await page.goto(resumed);
    assert.equal(await field('#Input_Content').inputValue(), '那天风很轻。我们一起等到日落。');
    await field('[data-next]').tap();
    await visible('[data-confirm-write]');
    await shot('08-review');
    await page.goBack();
    await field('[data-review-dialog]').waitFor({ state: 'hidden' });
    assert.equal(await field('#Input_Title').inputValue(), title);
    await field('[data-next]').tap();
    await page.fill('[name="Input.Password"]', '1314');
    // Emulate the picker contract without needing a NAS or uploading any files.
    await page.locator('[data-moment-editor]').evaluate(form => {
      form.dataset.photoPending = '2';
      form.dispatchEvent(new Event('photo-pending'));
    });
    assert(await field('[data-confirm-write]').isDisabled());
    await field('[data-exclude]').check();
    assert(await field('[data-confirm-write]').isEnabled());

    // The server commits but the client loses the response. Check the receipt before retrying.
    let publishes = 0;
    await page.route(url => url.origin === instance.origin && url.pathname === edit && !url.search, async route => {
      if (route.request().method() !== 'POST') return route.continue();
      publishes++;
      const response = await route.fetch();
      assert.equal(response.status(), 200);
      return route.abort();
    }, { times: 1 });
    await field('[data-confirm-write]').tap();
    await visible('[data-receipt]');
    await shot('09-receipt');
    assert.equal(publishes, 1);
    assert.match(await field('[data-receipt]').innerText(), /已发布/);
    await page.goto('/admin/moments');
    const row = page.locator('.admin-moment-item').filter({ hasText: title });
    assert.equal(await row.count(), 1);
    await row.locator('a[title="编辑文章"]').tap();
    await visible('[data-moment-editor].write-ready');
    await page.fill('#Input_Content', '初次修改');
    await saved();

    // Two tabs share a private copy. The loser must retain its text without publishing.
    const second = await context.newPage();
    await second.goto(page.url());
    await second.waitForSelector("[data-moment-editor].write-ready");
    await page.fill('#Input_Content', '新版正文');
    await saved();
    await second.fill('#Input_Content', '旧版正文');
    await second.waitForSelector('[data-conflict-tools]');
    await shot('10-conflict', second);
    assert.equal(await second.locator('#Input_Content').inputValue(), '旧版正文');
    assert(await second.locator('[data-next]').first().isDisabled());
    await second.close();
    await field('[data-more]>summary').tap();
    await field('[data-withdraw]').tap();
    await field('[data-confirm-write]').tap();
    await waitDrafts();

    // A pending autosave must not turn the subsequent draft action into a publication.
    await page.setViewportSize({ width: 320, height: 568 });
    await page.goto(edit + '?from=home');
    await shot('11-editor-small');
    assert(await fits());
    let unlock;
    const blocked = new Promise(resolve => { unlock = resolve; });
    await page.route('**/edit?handler=Autosave', async route => {
      const response = await route.fetch();
      await blocked;
      await route.fulfill({ response });
    }, { times: 1 });
    const saving = page.waitForRequest('**/edit?handler=Autosave');
    await page.fill('#Input_Title', title + ' 草稿');
    await page.fill('#Input_Content', '回车不能发布');
    await field('#Input_Title').press('Enter');
    await saving;
    await page.fill('#Input_Content', '保存过程中继续输入');
    await page.locator('.write-tools [name=Intent]').tap();
    unlock();
    await waitDrafts();
    await page.getByRole('link', { name: title + ' 草稿', exact: true }).click();
    assert.equal(await field('#Input_Content').inputValue(), '保存过程中继续输入');

    // Reference-style Markdown counts rendered occurrences, not inline examples in code.
    await visible('[data-moment-editor].write-ready');
    await page.fill('#Input_Content', [
      '![山谷][晚霞]', '![山顶][晚霞]', '`![代码](/example.png)`', '[晚霞]: /assets/icons/icon-192.png'
    ].join('\n\n'));
    await field('[data-next]').tap();
    await page.locator('[data-review-date]').filter({ hasText: '正文 2 张图片' }).waitFor();
    await field('[data-back]').click();
    await page.waitForFunction(() => !history.state?.storyLayer);
    await saved();
    for (const width of [360, 375, 430, 760, 761, 1024, 1440]) {
      await page.setViewportSize({ width, height: 820 });
      assert(await fits(), '编辑页超宽 ' + width);
    }
    // Native fallback still requires a deliberate confirmation. Reuse the authenticated
    // cookies in memory so this suite never reads or persists an existing browser profile.
    const plain = await browser.newContext({
      baseURL: instance.origin, javaScriptEnabled: false, viewport: { width: 390, height: 844 },
      storageState: await context.storageState(), serviceWorkers: 'block'
    });
    await plain.route('**/*', route => new URL(route.request().url()).origin === instance.origin
      ? route.continue() : route.abort());
    const classic = await plain.newPage();
    classic.setDefaultTimeout(6000);
    await classic.goto(edit);
    const classicTitle = title + ' 无脚本';
    await classic.fill('#Input_Title', classicTitle);
    await classic.fill('#Input_Content', '不用脚本也能安全地保存和撤回');
    await classic.press('#Input_Title', 'Enter');
    assert.equal(new URL(classic.url()).pathname, edit);
    await classic.click('[data-fallback-publish] summary');
    await classic.click('[data-fallback-publish] [name=Intent]');
    await classic.waitForSelector('[data-write-error]');
    assert.match(await classic.innerText('[data-write-error]'), /尚未发布/);
    await classic.click('[data-fallback-publish] summary');
    await classic.check('[name=ConfirmAudience]');
    await classic.click('[data-fallback-publish] [name=Intent]');
    await classic.waitForURL('**/admin/moments');
    await classic.getByRole('link', { name: classicTitle, exact: true }).click();
    // WebKit reports non-empty boxes for descendants of closed details. Check the
    // disclosure itself, so the native control is opened before reaching its child.
    await classic.waitForLoadState('load');
    if (await classic.getAttribute('[data-more]', 'open') === null) await classic.click('[data-more] > summary');
    await classic.waitForSelector('[data-more][open]');
    await classic.click('[data-fallback-withdraw] summary');
    await classic.check('[name=ConfirmWithdrawal]');
    await classic.click('[data-fallback-withdraw] [name=Intent]');
    await classic.waitForURL(url => url.searchParams.get('filter') === 'drafts');
    await classic.getByRole('link', { name: classicTitle, exact: true }).waitFor();
    await plain.close();
    assert.deepEqual(errors, []);
    console.log('编辑器通过日期、预览、恢复、返回、发布回执、冲突、撤回、并发存草稿、无脚本确认及响应式布局测试');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
