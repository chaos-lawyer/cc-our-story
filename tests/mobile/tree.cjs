const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');

async function run() {
  const browser = await engine.launch();
  try {
    const a = await open(browser, 'boy'), b = await open(browser, 'girl'), guest = await open(browser);
    for (const path of ['/tree', '/memories/calendar']) {
      await guest.goto(path);
      assert.equal(new URL(guest.url()).pathname, '/login');
    }
    await a.goto('/memories');
    await fit(a, 'memory-places');
    assert.match(await a.innerText('.mem-more'), /故事集.*爱情树/);
    assert.equal(await a.locator('.mem-tools a[href="/tree"]:visible').count(), 0);
    await a.click('.mem-more');
    assert.ok(await a.isVisible('#mem-view-choice a[href="/collections"]'));
    await a.click('#mem-view-choice a[href="/tree"]');
    await a.waitForURL('/tree');
    assert.equal(await a.innerText('[data-water]'), '0');
    await submit(a, '.garden-water button');
    assert.equal(await a.innerText('[data-water]'), '1');
    await a.reload();
    assert.equal(await a.innerText('[data-water]'), '1');
    await b.goto('/checklist');
    const title = '一起坐上开往春天的列车';
    await b.fill('.cl-new input[name=title]', title);
    await submit(b, '.cl-new button[type=submit]');
    await submit(b, '.cl-item [data-toggle]');
    await b.waitForSelector('.cl-item.is-done');
    await a.goto('/admin/moments/edit');
    await a.waitForSelector('.write-ready');
    const date = await a.inputValue('#Input_MomentDate');
    await a.fill('#Input_Title', '小站的晚风');
    await a.fill('#Input_Content', '路过长长的站台，车窗外都是油菜花。');
    await a.click('[data-next]');
    await a.click('[data-confirm-write]');
    await a.waitForSelector('[data-receipt]');
    const diary = await a.getAttribute('[data-view-saved]', 'href');
    await b.goto('/tree');
    assert.equal(await b.innerText('[data-water]'), '1');
    assert.equal(await b.innerText('[data-blooms]'), '1');
    assert.equal(await b.innerText('[data-fruits]'), '1');
    await fit(b, 'tree');
    await b.locator('svg a.garden-flower').click();
    await b.waitForURL(diary);
    await b.goto('/tree');
    await b.fill('.garden-filter input', '2001-01');
    await submit(b, '.garden-filter button');
    assert.equal(await b.innerText('[data-blooms]'), '0');
    assert.equal(await b.innerText('[data-fruits]'), '0');
    await b.goto('/tree?period=' + date.slice(0,7));
    await b.click('.garden-head a[href^="/memories/calendar"]');
    const day = '#day-' + Number(date.slice(-2));
    await b.waitForSelector(day + ' .mem-agenda');
    assert.ok((await b.innerText(day + ' .mem-agenda')).includes(title));
    assert.equal(await b.getAttribute(day + ' .mem-story','href'), diary);
    await fit(b, 'couple-calendar');
    await b.click('.mem-scope summary');
    const directory = await b.locator('.mem-scope section').evaluateAll(groups => groups.map(group =>
      [...group.querySelectorAll('a')].map(a => a.getAttribute('href')).sort()));
    const sources = ['/moments', '/anniversaries', '/checklist', '/plans', '/shop', '/shop#coupons', '/habits', '/weekend'];
    // 日历展示完整目录，含「更多」默认收起的四个入口。
    const others = ['/pacts', '/games', '/affinity', '/letters', '/cycles', '/collections', '/tree'];
    assert.deepEqual(directory, [sources.sort(), others.sort()]);
    assert.equal(await b.locator('.mem-scope a small:visible').count(), sources.length + others.length);
    await fit(b, 'calendar-directory');
    await b.click('.mem-scope summary');
    await b.click(day + ' .mem-agenda a[href^="/checklist?focus="]');
    await b.waitForSelector('.cl-item.is-done[data-selected=true]');
    await a.goto('/tree');
    await a.locator('svg a.garden-fruit').click();
    await a.waitForSelector('.cl-item.is-done[data-selected=true]');
    await submit(a, '.cl-item [data-toggle]');
    await b.goto('/tree');
    assert.equal(await b.innerText('[data-fruits]'), '0');
    await b.goto('/memories/calendar');
    assert.equal(await b.locator('.mem-agenda a[href^="/checklist"]').count(), 0);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '双人日历、爱情树、浇水、按月回看、花果定位与撤回通过');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
