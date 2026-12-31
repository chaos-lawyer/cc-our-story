// 仅供 run.sh 的独立回环站点使用。访客测试在这个临时站点由两个模拟账号共同确认。
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const users = [...readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').matchAll(/登录名 (boy|girl)，初始口令 (\S+)/g)];
const photos = process.env.OURSTORY_TEST_SHOTS;
const errors = [];
const query = (page, key) => new URL(page.url()).searchParams.get(key);
const day = date => `.moment-day[data-date="${date}"]`;
const content = '[data-markdown-editor]';
const tags = '[name="Input.Tags"]';
const weather = '[name="Input.Weather"]';

async function openPage(browser, name) {
  const page = await browser.newPage({ baseURL: origin, viewport: { width: 390, height: 844 },
    isMobile: true, hasTouch: true, locale: 'zh-CN', serviceWorkers: 'block', reducedMotion: 'reduce' });
  page.setDefaultTimeout(9000);
  page.on('pageerror', error => errors.push(error.message));
  await page.route('**/*', route => new URL(route.request().url()).origin === origin ? route.continue() : route.abort());
  if (name) {
    const account = users.find(user => user[1] === name);
    assert.ok(account, '需要新建的临时测试账号');
    await page.goto('/login');
    await page.fill('#UserName', account[1]);
    await page.fill('#Password', account[2]);
    await page.click('.auth-card button[type=submit]');
    await page.waitForURL('/');
  }
  return page;
}

async function checkLayout(page, name) {
  for (const width of [320, 761, 1040, 390]) {
    await page.setViewportSize({ width, height: 844 });
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    assert.ok(await page.evaluate(() => {
      const panel = document.querySelector('.admin-main');
      return document.documentElement.scrollWidth <= innerWidth + 1 && (!panel || panel.scrollWidth <= panel.clientWidth + 1);
    }), name + ' 横向溢出 ' + width);
  }
  if (photos) await page.screenshot({ path: photos + '/moment-' + name + '.png', animations: 'disabled' });
}

// URL 可能在新文档的日历和条目出现前改变。等本次页面加载完成再检查元素数量。
async function navigate(page, target) {
  const link = typeof target === 'string' ? page.locator(target) : target;
  await Promise.all([page.waitForEvent('load'), link.click()]);
}

async function startQuick(page, date) {
  await page.locator('.quick-moment:visible').first().click();
  await page.waitForSelector('[data-moment-editor].write-ready');
  assert.equal(query(page, 'quick'), 'true');
  assert.equal(query(page, 'from'), 'moments');
  assert.equal(await page.inputValue('#Input_MomentDate'), date);
  assert.equal(await page.inputValue('#Input_Title'), '');
  assert.equal(await page.getAttribute('[data-mode=quick]', 'aria-pressed'), 'true');
}

async function publish(page, locked = false) {
  await page.click('[data-next]');
  if (locked) await page.fill('[name="Input.Password"]', '1314');
  await page.click('[data-confirm-write]');
  await page.waitForSelector('[data-receipt]');
  const url = await page.getAttribute('[data-view-saved]', 'href');
  assert.match(url, /^\/moments\//);
  return url;
}

async function metadata(page, parent) {
  assert.match(await page.innerText(parent + ' .moment-weather'), /晴/);
  const labels = await page.locator(parent + ' .moment-tag').allTextContents();
  assert.deepEqual(labels.map(s => s.replace(/^\s*#\s*/, '').trim()).sort(), ['周末', '散步']);
}

async function run() {
  const browser = await engine.launch();
  try {
    const a = await openPage(browser, 'boy'), b = await openPage(browser, 'girl');
    await a.goto('/moments');
    assert.equal(await a.locator('.moment-calendar .moment-day').count(), 7);
    const toggle = a.locator('.moment-period .calendar-toggle');
    assert.equal((await toggle.innerText()).trim(), '展开整月');
    assert.ok(await toggle.locator('svg.icon:has(use[href="#i-chevron-down"])').isVisible());
    const today = await a.getAttribute('.moment-day.is-today', 'data-date');
    const line = '我们一路走到河边，刚好赶上最后一班渡船。';
    await startQuick(a, today);
    await a.fill(content, line);
    await a.selectOption(weather, '晴');
    await a.fill(tags, '周末、散步');
    await a.locator('[data-draft-state]').filter({ hasText: '已保存' }).waitFor();
    await checkLayout(a, 'quick');
    await a.fill(tags, '周末，散步 周末');
    await a.click('[data-mode=full]');
    await a.waitForSelector('#Input_Title');
    assert.equal(await a.inputValue(content), line);
    assert.equal(await a.inputValue(weather), '晴');
    assert.equal(await a.inputValue(tags), '周末，散步 周末');
    await a.click('[data-mode=quick]');
    await a.waitForSelector('#Input_Title', { state: 'hidden' });
    await a.locator('[data-draft-state]').filter({ hasText: '已保存' }).waitFor();
    await a.reload();
    await a.waitForSelector('[data-moment-editor].write-ready');
    assert.equal(await a.getAttribute('[data-mode=quick]', 'aria-pressed'), 'true');
    assert.equal(await a.inputValue(content), line);
    assert.equal(await a.inputValue(weather), '晴');
    assert.match(await a.inputValue(tags), /周末.*散步/);
    await b.goto('/moments');
    assert.equal(await b.locator('.moment-day.has-entries, .moment-entry').count(), 0, '私人副本不进入日历');
    const note = await publish(a, true);
    await b.goto(note);
    assert.ok((await b.innerText('.moment-article h1')).trim());
    assert.ok((await b.innerText('.article-body')).includes(line));
    await metadata(b, '.moment-article');
    await b.goto('/moments');
    await metadata(b, '.moment-entry');
    assert.equal(await b.locator(day(today) + '.has-entries').count(), 1);
    await checkLayout(b, 'week');
    await navigate(b, '.calendar-toggle');
    await b.waitForSelector('.days-week');
    assert.equal(query(b, 'scope'), 'diary');
    await checkLayout(b, 'month');
    await navigate(b, '.mem-day[data-date="' + today + '"]');
    assert.equal(query(b, 'date'), today);
    assert.equal(await b.locator(day(today) + '.is-selected').count(), 1);
    assert.equal(await b.locator('.moment-entry').count(), 1);
    await navigate(b, '.calendar-all');
    assert.equal(query(b, 'date'), null);
    await b.goto('/moments?view=month&focus=2024-02-29');
    await b.waitForSelector('.days-week');
    assert.equal(await b.locator('.mem-day').count(), 29);
    await navigate(b, '.mem-day[data-date="2024-02-29"]');
    assert.equal(query(b, 'date'), '2024-02-29');
    await navigate(b, '.calendar-agenda');
    assert.equal(new URL(b.url()).pathname, '/calendar');
    assert.equal(query(b, 'year'), '2024');
    assert.equal(query(b, 'month'), '2');
    assert.equal(new URL(b.url()).hash, '#day-29');
    assert.ok(await b.isVisible('#day-29'));
    await b.goBack();
    assert.equal(await b.locator(day('2024-03-01')).count(), 1);
    await navigate(b, '.calendar-next');
    assert.equal(await b.locator(day('2024-03-07')).count(), 1);
    await navigate(b, '.calendar-prev');
    assert.equal(await b.locator(day('2024-02-29') + '.is-selected').count(), 1);
    await b.goto('/moments?date=2027-01-01');
    assert.equal(await b.innerText(day('2026-12-28') + ' time'), '12/28');
    assert.equal(await b.innerText(day('2027-01-01') + ' time'), '1/1');

    // 从前一周的空白日补一张图，不手写标题或图注。
    await b.goto('/moments');
    await navigate(b, '.calendar-prev');
    const earlier = await b.locator('.moment-day').first().getAttribute('data-date');
    assert.ok(earlier < today);
    await navigate(b, '.calendar-next');
    assert.equal(await b.locator(day(today)).count(), 1);
    await navigate(b, '.calendar-prev');
    await navigate(b, day(earlier));
    assert.equal(query(b, 'date'), earlier);
    assert.equal(await b.locator('.moment-entry').count(), 0);
    const dock = new URL(await b.getAttribute('.dock-compose', 'href'), origin);
    assert.equal(dock.searchParams.get('date'), earlier);
    await startQuick(b, earlier);
    const back = new URL(await b.getAttribute('[data-write-return]', 'href'), origin);
    assert.equal(back.searchParams.get('date'), earlier);
    await b.fill(content, '![照片](/uploads/example.png)');
    const photo = await publish(b);
    await a.goto(photo);
    await a.waitForSelector('.article-body img');
    assert.equal((await a.getAttribute('.moment-article header time', 'datetime')).slice(0, 10), earlier);
    await a.goto('/moments?date=' + earlier);
    assert.equal(await a.locator(day(earlier) + '.has-entries.is-selected').count(), 1);
    assert.equal(await a.getAttribute('.moment-entry .moment-card', 'href'), photo);
    await navigate(a, '.calendar-today');
    assert.equal(query(a, 'date'), today);
    assert.equal(await a.getAttribute('.moment-entry .moment-card', 'href'), note);

    await a.goto('/moments');
    assert.equal(await a.locator('.moment-entry').count(), 2);
    await navigate(a, a.locator('.moment-entry .moment-tag').filter({ hasText: '散步' }));
    assert.equal(query(a, 'tag'), '散步');
    assert.equal(await a.locator('.moment-entry').count(), 1);
    await navigate(a, day(today));
    await navigate(a, '.calendar-all');
    assert.equal(query(a, 'tag'), '散步');
    await navigate(a, '.moment-clear-tag');
    assert.equal(query(a, 'tag'), null);
    assert.equal(await a.locator('.moment-entry').count(), 2);
    for (const term of ['晴', '周末']) {
      const disclosure = a.locator('.moment-filters:not([open]) > summary');
      if (await disclosure.count()) await disclosure.click();
      await a.fill('.moment-filters [name=q]', term);
      await navigate(a, '.moment-filters button[type=submit]');
      assert.equal(query(a, 'q'), term);
      assert.equal(await a.locator('.moment-entry').count(), 1, '搜索 ' + term);
      assert.equal(await a.getAttribute('.moment-entry .moment-card', 'href'), note);
    }
    for (const source of ['/memories', '/memories/timeline']) {
      for (const year of [null, today.slice(0,4)]) {
        await a.goto(source + (year ? '?year=' + year : ''));
        await navigate(a, '.mem-shortcuts a[href^="/moments"]');
        assert.equal(new URL(a.url()).pathname, '/moments');
        assert.equal(query(a, 'year'), year);
        assert.ok(await a.isVisible('.moment-filters [name=q]'));
        await a.fill('.moment-filters [name=q]', '渡船');
        await navigate(a, '.moment-filters button[type=submit]');
        assert.equal(await a.getAttribute('.moment-entry .moment-card', 'href'), note);
        if (year && source === '/memories') await checkLayout(a, 'album-search');
        await navigate(a, '[data-return-album]');
        assert.equal(new URL(a.url()).pathname, source);
        assert.equal(query(a, 'year'), year);
      }
    }
    await a.goto('/moments?tag=' + encodeURIComponent('散'));
    assert.equal(await a.locator('.moment-entry, .moment-day.has-entries').count(), 0, '精确标签不匹配子串');
    await a.goto('/moments?author=girl&tag=' + encodeURIComponent('散步'));
    assert.equal(await a.locator('.moment-entry, .moment-day.has-entries').count(), 0);

    await a.goto('/moments');
    await startQuick(a, today);
    await a.fill(content, '在船上看了一场日落。');
    await a.click('[data-mode=full]');
    await a.waitForSelector('#Input_Title');
    assert.equal(await a.inputValue(content), '在船上看了一场日落。');
    await a.fill('#Input_Title', '坐船回家');
    await publish(a);
    await b.goto('/moments');
    assert.equal(await b.getAttribute(day(today), 'data-count'), '2');

    for (const owner of [a, b]) {
      await owner.goto('/admin/settings');
      await owner.click('.site-privacy button');
      await owner.click('[data-dialog-ok]');
      await owner.waitForSelector(owner === a ? '.site-privacy button:disabled' : '.site-privacy [name=makePrivate][value=true]',
        { state: 'attached' });
    }
    const guest = await openPage(browser);
    await guest.goto('/moments');
    await guest.waitForSelector('.moment-entry .is-locked');
    assert.equal(await guest.locator('.moment-calendar, .quick-moment, .moment-entry .moment-tag, .moment-entry .moment-weather').count(), 0);
    assert.doesNotMatch(await guest.innerText('.moment-entry .is-locked'), /最后一班渡船|河边|散步|周末|晴/);
    await guest.goto(note);
    await guest.waitForSelector('[name=protectPassword]');
    assert.equal(await guest.locator('.moment-article .moment-tag, .moment-article .moment-weather').count(), 0);
    assert.doesNotMatch(await guest.innerText('.moment-article article'), /最后一班渡船|河边|散步|周末|晴/);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '随手记、私人副本恢复、整月与周历、空日补图、标签筛选、天气检索、切换完整编辑器和访客检查通过');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
