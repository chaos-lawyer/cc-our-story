const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');

async function run() {
  const browser = await engine.launch();
  try {
    const a = await open(browser, 'boy'), b = await open(browser, 'girl'), guest = await open(browser);
    for (const p of [a, b]) p.on('response', res => {
      if (res.status() >= 500) errors.push(res.status() + ' ' + res.url().split('?')[0]);
    });
    await b.goto('/checklist');
    await b.fill('.cl-new input[name=title]', '去洱海边看日出');
    await submit(b, '.cl-new button[type=submit]');
    await submit(b, '.cl-links [data-plan-new]');
    await b.selectOption('#new-plan [name=kind]', 'travel');
    await b.fill('#new-plan [name=title]', '一路向洱海');
    await submit(b, '#new-plan button.primary');
    const trip = new URL(b.url()).search;
    await b.goto('/checklist');
    await submit(b, '.cl-item [data-toggle]');
    await a.goto('/checklist');
    await submit(a, '.cl-links a[href^="/admin/moments/edit"]');
    await a.waitForSelector('.write-ready');
    assert.ok(await a.isChecked('[name="Input.ChecklistItemId"]'));
    const date = await a.inputValue('#Input_MomentDate');
    const title = '早起的两个人';
    await a.fill('#Input_Title', title);
    await a.fill('#Input_Content', '风把云吹走，我们也等到了第一束光。\n\n![车票](/uploads/example.png)');
    await a.fill('[name="Input.Tags"]', '云南');
    await a.click('[data-next]');
    await a.click('[data-confirm-write]');
    await a.waitForSelector('[data-receipt]');
    const href = await a.getAttribute('[data-view-saved]', 'href');
    await b.goto('/checklist');
    assert.equal(await b.getAttribute('.cl-links a[href^="/moments/"]','href'), href);
    await submit(b, '.cl-links button');
    assert.equal(await b.locator('.cl-links a[href^="/moments/"]').count(), 0);
    await submit(b, '.cl-links a[href^="/collections/pick"]');
    await b.check('.sc-options input');
    await submit(b, '.sc-save button');
    await b.goto(href);
    assert.match(await b.innerText('nav.moment-tags'), /洱海/);
    await b.setViewportSize({ width: 1200, height: 844 });
    await b.goto('/memories');
    assert.ok(await b.isVisible('.mem-tools a[href="/tree"]'));
    assert.ok(!await b.isVisible('.mem-more'));
    await b.click('.mem-tools a[href="/collections"]');
    await b.waitForURL('/collections');
    await b.setViewportSize({ width: 390, height: 844 });
    await b.fill('[name="Info.Title"]', '我们在云南旅行的这几天'.repeat(6));
    await b.fill('[name="Info.StartDate"]', '2026-12-30');
    await b.fill('[name="Info.EndDate"]', '2026-12-29');
    await submit(b, '.sc-editor form button');
    assert.match(await b.innerText('.sc-warning'), /结束日/);
    assert.equal(await b.locator('.sc-spine').count(), 0);
    await b.fill('[name="Info.EndDate"]', '2026-12-31');
    await submit(b, '.sc-editor form button');
    await fit(b, 'story-long-title');
    await b.goto('/collections');
    await b.click('.sc-editor > summary');
    await b.fill('[name="Info.Title"]', '在大理的日子');
    await b.check('[name="Info.IsTrip"]');
    await b.fill('[name="Info.StartDate"]', date);
    await b.fill('[name="Info.EndDate"]', date);
    await b.fill('[name="Info.Description"]', '记得风吹过稻田，也记得你递来的那杯热豆浆。');
    await submit(b, '.sc-editor form button');
    const path = new URL(b.url()).pathname;
    assert.match(path, /^\/collections\/\d+$/);
    await a.goto(path);
    for (const kind of ['diary', 'check', 'photo']) {
      await submit(a, '.sc-actions [href$="kind=' + kind + '"]');
      if (kind === 'diary') {
        await a.fill('.sc-search input[type=search]', '云南');
        await submit(a, '.sc-search button');
      }
      await a.check('.sc-options input');
      await submit(a, '.sc-save button');
      assert.equal(new URL(a.url()).pathname, path);
      assert.equal(await a.locator('.sc-' + kind).count(), 1);
    }
    assert.equal(await a.locator('.sc-delete').count(), 0);
    await fit(a, 'stories');
    await b.reload();
    await b.click('.sc-editor > summary');
    await b.fill('[name="Info.Title"]', '苍山和洱海');
    await submit(b, 'button[value=update]');
    assert.match(await b.innerText('.sc-cover'), /苍山和洱海/);
    await submit(a, '.sc-diary button[value=remove]');
    assert.match(await a.innerText('.sc-confirm'), /核对/);
    assert.equal(await a.locator('.sc-diary').count(), 1);
    await submit(a, '.sc-top [href$="/book"]');
    assert.match(await a.innerText('.sc-reading'), /第一束光/);
    assert.equal(await a.locator('.sc-print-photo').count(), 1);
    await fit(a, 'story-book');
    if (engine.name() === 'chromium') {
      const shots = process.env.OURSTORY_TEST_SHOTS;
      const pdf = await a.pdf({format: 'A4', printBackground:true, path: shots ? shots + '/story-book.pdf' : undefined});
      assert.ok(pdf.length > 5000);
    }
    await a.goto(href);
    assert.match(await a.innerText('nav.moment-tags'), /苍山和洱海/);
    // 同一天双方都写过日记，支持先整组取消，再单独补选。
    await b.goto('/admin/moments/edit?quick=true&from=plans&date=' + date);
    await b.waitForSelector('.write-ready');
    await b.fill('#Input_Content', '想再来一次。');
    await b.click('[data-next]');
    await b.click('[data-confirm-write]');
    await b.waitForSelector('[data-receipt]');
    const tripPage = '/plans/detail' + trip;
    await a.goto(tripPage);
    const preview = await a.getAttribute('[data-trip-book]', 'href');
    assert.match(preview, /^\/collections\/trip\/\d+$/);
    await submit(a, '[data-trip-book]');
    assert.equal(await a.inputValue('[name=from]'), date);
    await fit(a, 'story-trip-dates');
    await a.fill('[name=to]', '2000-02-10');
    await submit(a, '[data-trip-range] button');
    assert.match(await a.innerText('.sc-warning'), /早于/);
    await a.fill('[name=to]', date);
    await submit(a, '[data-trip-range] button');
    await b.goto(tripPage);
    assert.equal(await b.getAttribute('[data-trip-book]', 'href'), preview);
    await b.goto(a.url());
    await fit(a, 'story-trip-preview');
    for (const page of [a, b]) {
      assert.match(await page.innerText('.sc-pick'), /本次计划/);
      assert.equal(await page.locator('[name=picked]:checked').count(), 4);
      await page.click('[data-trip-select]');
      assert.equal(await page.locator('[name=picked]:checked').count(), 2);
      await page.locator('.sc-options:not(.sc-images) label').filter({hasText: title}).locator('input').check();
      await page.uncheck('.sc-images [name=picked]');
      await page.fill('[name="Info.Title"]', '两个人的日出');
    }
    await Promise.all([a,b].map(p => submit(p, '.sc-save button')));
    const made = new URL(a.url()).pathname;
    assert.match(made, /^\/collections\/\d+$/);
    assert.equal(new URL(b.url()).pathname, made);
    assert.equal(await a.locator('.sc-photo').count(), 0);
    assert.equal(await a.locator('.sc-diary,.sc-check').count(), 2);
    await submit(a, '[data-trip-plan]');
    assert.equal(await a.getAttribute('[data-trip-book]', 'href'), made);
    await a.goto(preview);
    assert.equal(new URL(a.url()).pathname, made);
    await submit(a, '.sc-actions [href$="kind=photo"]');
    await a.fill('.sc-search input[type=search]', '云南');
    await a.check('[name=all][type=checkbox]');
    await submit(a, '.sc-search button');
    await a.check('.sc-images [name=picked]');
    await submit(a, '[data-pick-write]');
    await a.waitForSelector('.write-ready[data-quick="1"]');
    const back = await a.getAttribute('[data-write-return]', 'href');
    await a.fill('#Input_Content', '还记得洱海边的风。');
    await a.click('[data-next]');
    await a.click('[data-confirm-write]');
    await a.waitForSelector('[data-receipt]');
    assert.equal(await a.getAttribute('[data-write-finished] .btn-ghost', 'href'), back);
    await submit(a, '[data-write-finished] .btn-ghost');
    assert.equal(new URL(a.url()).pathname, '/collections/pick/' + made.split('/').pop());
    assert.equal(new URL(a.url()).searchParams.get('kind'), 'photo');
    assert.equal(new URL(a.url()).searchParams.get('p'), '1');
    assert.equal(await a.inputValue('.sc-search input[type=search]'), '云南');
    assert.ok(await a.isChecked('[name=all][type=checkbox]'));
    assert.ok(await a.isChecked('.sc-images [name=picked]'), '补写回来仍能接着挑照片');
    await submit(a, '.sc-save button');
    assert.equal(new URL(a.url()).pathname, made);
    assert.equal(await a.locator('.sc-photo').count(), 1);
    await a.goto(href);
    await submit(a, '.article-byline [href^="/admin/moments/edit"]');
    await a.click('[data-action=more]');
    await a.click('[data-withdraw]');
    await a.click('[data-confirm-write]');
    await a.waitForURL('**/admin/moments?filter=drafts');
    for (const p of [path, made, path + '/book', '/checklist']) {
      await b.goto(p);
      assert.doesNotMatch(await b.innerText('main'), /早起的两个人|第一束光/);
      assert.equal(await b.locator('.sc-photo,.sc-diary,.sc-print-photo').count(), 0);
    }
    for (const owner of [a,b]) {
      await owner.goto('/admin/settings');
      await owner.click('.site-privacy button');
      await submit(owner, '[data-dialog-ok]');
    }
    for (const p of ['/collections', preview, made, path, path + '/book', '/collections/pick/1', '/collections/pick?item=1', '/tree', '/habits', '/weekend']) {
      await guest.goto(p);
      assert.equal(new URL(guest.url()).pathname, '/login', p);
    }
    await b.goto(path);
    await b.click('.sc-editor > summary');
    await b.click('.sc-delete summary');
    await b.check('.sc-delete input[name=confirm]');
    await submit(b, '.sc-delete button');
    assert.equal(new URL(b.url()).pathname, '/collections');
    assert.equal((await a.request.get(path)).status(), 404);
    await b.goto('/checklist');
    assert.match(await b.innerText('main'), /洱海边/);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '双人故事集、旅行预览、关联心愿、补写返回、主题纪念册、撤回、并发和访客权限通过');
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
