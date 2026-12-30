// 每组使用本地空站点，模拟两人同时从同一份清单出发。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');

const row = id => 'article#item-' + id;
const wish = id => '[data-wish="' + id + '"]';
const draft = id => '/plans/new?item=' + id;
const create = id => row(id) + ' .cl-links a[data-plan-new]';
const linked = id => row(id) + ' .cl-links a[data-plan-linked]';

async function addWish(page, title) {
  await page.goto('/checklist');
  await page.fill('.cl-new [name=title]', title);
  await submit(page, '.cl-new button[type=submit]');
  const card = page.locator('article.cl-item').filter({has: page.getByRole('heading', {name: title, exact: true})});
  const key = await card.getAttribute('id');
  assert.match(key, /^item-[1-9]\d*$/);
  const id = key.slice(5);
  assert.equal(await page.getAttribute(create(id), 'href'), draft(id));
  return id;
}

async function openDraft(page, id) {
  await page.click(create(id));
  await page.waitForURL(draft(id));
  return page.locator('#new-plan');
}

async function run() {
  const browser = await engine.launch();
  try {
    const a = await open(browser, 'girl'), b = await open(browser, 'boy'), guest = await open(browser);
    const first = '一起去大理看洱海', second = '在喜洲骑双人自行车', title = '大理的春天，环洱海慢慢走';
    const lake = await addWish(a, first);
    await b.goto('/checklist');
    assert.match(await b.innerText(create(lake)), /转为旅行计划/);
    await fit(b, 'wish-start');
    // 两人各自在创建页修改标题，同时提交，同一条心愿只建一份计划。
    for (const page of [a, b]) {
      const form = await openDraft(page, lake);
      assert.equal(await form.locator('[name=title]').inputValue(), first);
      const type = form.locator('select[name=kind]');
      assert.equal(await type.inputValue(), 'travel');
      const start = form.locator('[name=date]'), end = form.locator('[name=returnDate]');
      assert.equal(await start.inputValue(), '');
      assert.ok(await end.isVisible());
      await end.fill('2028-05-02');
      assert.ok(await start.evaluate(el => el.required && !el.checkValidity()));
      await start.fill('2028-04-30');
      assert.equal(await end.getAttribute('min'), '2028-04-30');
      if (page === a) {
        await fit(page, 'wish-draft');
        await type.selectOption('custom');
        assert.equal(await type.inputValue(), 'custom');
        assert.ok(!await end.isVisible() && await end.isDisabled());
        await type.selectOption('travel');
        assert.equal(await end.inputValue(), '2028-05-02');
      }
      await form.locator('[name=title]').fill(title);
    }
    await Promise.all([a, b].map(page => submit(page, '#new-plan button.primary')));
    const id = new URL(a.url()).searchParams.get('project');
    assert.match(id, /^[1-9]\d*$/);
    const trip = '/plans/detail?project=' + id;
    for (const page of [a, b]) {
      const url = new URL(page.url());
      assert.equal(url.pathname + url.search, trip);
      assert.equal((await page.innerText('main h1')).trim(), title);
      assert.ok((await page.innerText(wish(lake))).includes(first));
      assert.match(await page.innerText('.nest-date'), /返程日 · 2028\.05\.02/);
      assert.equal(await page.getAttribute('.nest-date a[href*="#day-2"]', 'href'), '/calendar?year=2028&month=5#day-2');
    }
    await b.click('#edit-plan > summary');
    await b.fill('#edit-plan [name=returnDate]', '2028-04-30');
    await submit(b, '#edit-plan [value=save]');
    assert.match(await b.innerText('.nest-date'), /当日往返/);
    await b.goto('/plans');
    assert.equal(await b.locator('main .plan-card').count(), 1);

    // 订好车票只完成准备工作，真正去过以后再由两个人自己勾选。
    if (await a.isVisible('#add:not([open])')) await a.click('#add > summary');
    await a.fill('#add [name=title]', '订好去大理的车票');
    await submit(a, '#add button.primary');
    await submit(a, 'article[id^=plan-] button[value=toggle]');
    assert.match(await a.innerText('article[id^=plan-] small'), /已完成/);
    await a.click(wish(lake) + ' a[href^="/checklist?focus="]');
    assert.equal(new URL(a.url()).searchParams.get('focus'), lake);
    assert.equal(await a.getAttribute(row(lake) + ' [data-toggle]', 'aria-pressed'), 'false');
    assert.equal(await a.getAttribute(linked(lake), 'href'), trip);
    assert.equal(await a.locator(create(lake)).count(), 0);
    await a.click(linked(lake));
    await a.waitForURL(trip);

    const bike = await addWish(b, second);
    await b.goto('/checklist');
    await fit(b, 'wish-list');
    await openDraft(b, bike);
    if (await b.isVisible('#link-plan:not([open])')) await b.click('#link-plan > summary');
    await b.selectOption('#link-plan select[name=project]', id);
    await fit(b, 'wish-join');
    await submit(b, '#link-plan button');
    await b.waitForURL(trip);
    assert.equal(await b.locator('main [data-wish]').count(), 2);
    assert.ok((await b.innerText(wish(bike))).includes(second));
    await b.goto(trip);
    await fit(b, 'wish-trip');
    await submit(b, wish(lake) + ' button[value=complete]');
    await a.goto('/checklist');
    assert.equal(await a.getAttribute(row(lake) + ' [data-toggle]', 'aria-pressed'), 'true');
    assert.equal(await a.getAttribute(row(bike) + ' [data-toggle]', 'aria-pressed'), 'false');
    assert.equal(await a.getAttribute(linked(bike), 'href'), trip);
    await a.goto('/plans');
    assert.match(await a.innerText('.plan-wish-count'), /已实现 1 \/ 2 个心愿/);

    // 只解除其中一条，保留心愿、计划和已完成的事项。
    await b.goto(trip);
    await b.click(wish(bike) + ' details.wish-unlink > summary');
    await submit(b, wish(bike) + ' button[value=unlink]');
    await a.goto(trip);
    assert.ok(await a.isVisible(wish(lake)));
    assert.equal(await a.locator(wish(bike)).count(), 0);
    assert.match(await a.innerText('article[id^=plan-] small'), /已完成/);
    await a.goto('/checklist');
    assert.equal(await a.getAttribute(create(bike), 'href'), draft(bike));
    assert.equal(await a.getAttribute(linked(lake), 'href'), trip);
    assert.equal(await a.innerText(row(bike) + ' h2'), second);
    for (const url of [draft(bike), trip]) {
      await guest.goto(url);
      assert.equal(new URL(guest.url()).pathname, '/login');
      assert.doesNotMatch(await guest.content(), /洱海|双人自行车/);
    }
    assert.deepEqual(errors, []);
    console.log(engine.name(), '通过清单转旅行计划、并发去重、双向跳转、手动完成、合并心愿与解除关联、访客隔离');
  } finally { await browser.close(); }
}
run().catch(e => { console.error(e); process.exitCode = 1; });
