// run.sh 为每轮创建独立的空站点，两位成员和访客各使用独立浏览器会话。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');

const bridal = 'main a[href="/pacts/ideas?category=family"]';
const after = days => new Intl.DateTimeFormat('sv-SE', {timeZone:'Asia/Shanghai'})
  .format(new Date(Date.now() + days * 86400000));
const tasks = 'article[id^=plan-]';

async function create(page, kind, title, date = '') {
  await page.goto('/plans');
  await page.click('main [data-plan-kind=' + kind + ']');
  await page.waitForURL('/plans/new?kind=' + kind);
  await page.fill('#new-plan [name=title]', title);
  await page.fill('#new-plan [name=date]', date);
  if (kind === 'travel' && date) await fit(page, 'plans-new');
  await submit(page, '#new-plan button.primary');
  const url = new URL(page.url());
  assert.equal(url.pathname, '/plans/detail');
  assert.match(url.searchParams.get('project'), /^[1-9]\d*$/);
  assert.equal((await page.innerText('main h1')).trim(), title);
  assert.equal(await page.isVisible(bridal), kind === 'wedding');
  return '/plans/detail?project=' + url.searchParams.get('project');
}

async function add(page, title, due) {
  if (await page.isVisible('#add:not([open])')) await page.click('#add > summary');
  await page.fill('#add [name=title]', title);
  await page.fill('#add [name=due]', due);
  await submit(page, '#add button.primary');
  const item = page.locator(tasks).filter({hasText: title});
  assert.equal(await item.count(), 1);
  return '#' + await item.getAttribute('id');
}

async function edit(page) {
  if (await page.isVisible('#edit-plan:not([open])')) await page.click('#edit-plan > summary');
}

async function run() {
  const browser = await engine.launch();
  try {
    const a = await open(browser, 'boy'), b = await open(browser, 'girl'), guest = await open(browser);
    for (const [owner, nickname] of [[a,'阿澈'], [b,'小满']]) {
      await owner.goto('/welcome');
      await owner.fill('#Nickname', nickname);
      await submit(owner, 'main button.primary');
    }
    await a.goto('/plans');
    assert.equal((await a.innerText('main h1')).trim(), '一起计划');
    for (const kind of ['travel','study','wedding','custom']) {
      assert.ok(await a.isVisible('main [data-plan-kind=' + kind + ']'), kind);
    }
    await fit(a, 'plans-empty');
    const weekend = 'main header a[href="/weekend"]';
    await a.click(weekend);
    await a.waitForURL('/weekend');

    const trip = await create(a, 'travel', '去大理看海', after(45));
    await a.locator('#add [data-plan-idea]').first().click();
    assert.equal(await a.inputValue('#add [name=title]'), '各选一个最想去的地方');
    const reminder = '#add input[type=checkbox][name=remind]';
    assert.ok(!await a.isVisible(reminder));
    assert.match(await a.innerText('#add [data-week-from]'), /不足一周/);
    await a.fill('#add [name=due]', after(7));
    assert.ok(await a.isVisible(reminder));
    assert.match(await a.innerText('#add [data-week-from]'), /不会补发/);
    await a.fill('#add [name=due]', after(10));
    assert.ok(await a.isChecked(reminder));
    const ticket = await add(a, '订好去大理的车票', after(3));
    const stay = await add(a, '挑一家能看见洱海的民宿', after(6));
    await add(a, '在地图上标出想去的小店', after(12));
    await b.goto('/anniversaries');
    assert.doesNotMatch(await b.innerText('main'), /去大理看海/);
    await b.goto(trip);
    await b.click(stay + ' details > summary');
    await submit(b, stay + ' button[value=claim]');
    assert.match(await b.innerText(stay + ' small'), /我来/);
    await submit(b, ticket + ' button[value=toggle]');
    await a.reload();
    assert.match(await a.innerText(stay + ' small'), /小满/);
    assert.match(await a.innerText(ticket + ' small'), /已完成/);

    const study = await create(b, 'study', '一起准备英语考试');
    assert.notEqual(study, trip);
    assert.equal(await b.locator(tasks).count(), 0);
    await edit(b);
    assert.equal(await b.inputValue('#edit-plan [name=date]'), '');
    await add(b, '挑一套真题，周末一起做', after(4));
    await b.goto(trip);
    assert.doesNotMatch(await b.innerText('main'), /挑一套真题/);
    await edit(b);
    const newTitle = '去大理，住在洱海边';
    const newDate = after(52);
    await b.fill('#edit-plan [name=title]', newTitle);
    await b.fill('#edit-plan [name=date]', newDate);
    await submit(b, '#edit-plan button[value=save]');
    await a.goto('/plans');
    const link = 'a[href="' + trip + '"]';
    assert.ok((await a.innerText('main ' + link)).includes(newTitle));
    assert.ok(await a.isVisible('main a[href="' + study + '"]'));
    assert.ok(await a.isVisible(weekend), '创建计划后仍能进入周末默契');
    await fit(a, 'plans-index');
    await a.click('main ' + link);
    await a.waitForURL(trip);
    await fit(a, 'plans-trip');
    await edit(a);
    assert.equal(await a.inputValue('#edit-plan [name=date]'), newDate);
    if (!await a.isVisible('button[value=archive]')) {
      await a.click('#edit-plan details:has(button[value=archive]) > summary');
    }
    await submit(a, 'button[value=archive]');
    await a.waitForURL('/plans');
    assert.equal(await a.locator('main ' + link).count(), 1);
    if (!await a.isVisible('#archived ' + link)) await a.click('#archived > summary');
    await a.click('#archived ' + link);
    await a.waitForURL(trip);
    assert.ok(!await a.isVisible('#add'));
    await submit(a, 'button[value=restore]');
    await b.goto(trip);
    assert.ok(await b.isVisible('#add'));
    assert.match(await b.innerText(ticket + ' small'), /已完成/);
    assert.match(await b.innerText(stay + ' small'), /我来/);
    await b.goto(study);
    assert.equal(await b.locator(tasks).count(), 1);
    assert.match(await b.innerText(tasks), /挑一套真题/);

    // 定好日期后补记为一次性纪念日，另一方的未读信不能在计划详情提前展开。
    await edit(b);
    await b.fill('#edit-plan [name=date]', after(0));
    await b.check('#edit-plan [name=remember]');
    await submit(b, '#edit-plan button[value=save]');
    const studyDay = await b.getAttribute('.nest-date a[href^="/anniversaries/"]', 'href');
    await b.goto(studyDay);
    assert.equal(await b.locator('.anniversary-years').count(), 0);
    await submit(b, '.anniversary-story-facts a[href^="/plans/detail?day="]');
    await b.waitForURL(study);
    await a.goto('/letters');
    await a.fill('#Text', '我们一起加油 ExamSecretLetter');
    await submit(a, '[data-send]');
    await b.goto(study);
    assert.doesNotMatch(await b.content(), /ExamSecretLetter/);
    await submit(b, '.nest-date a[href^="/letters?focus="]');
    await submit(b, 'article:target [data-unseal]');
    await b.goto(study);
    assert.match(await b.content(), /ExamSecretLetter/);

    // 每年重复的纪念日从本次重逢开始准备，两人同时打开也只生成一份。
    await b.goto('/admin/anniversaries/edit');
    await b.fill('#Input_Title', '牵手的日子');
    await b.fill('[name="Input.AnniversaryDate"]', '2020-02-29');
    await b.check('[name="Input.RepeatYearly"][type=checkbox]');
    await submit(b, '[data-module-edit] button[type=submit]');
    await b.goto('/anniversaries');
    await submit(b, '.timeline-item a:has-text("牵手的日子")');
    const history = new URL(b.url()).pathname;
    const thisYear = await b.getAttribute('.anniversary-story-facts time', 'datetime');
    assert.ok(thisYear >= after(0));
    assert.equal(await b.getAttribute('#year-1 time', 'datetime'), '2021-02-28');
    assert.equal(await b.getAttribute('.anniversary-story-facts a[href^="/letters"]', 'href'), '/letters?date=' + thisYear);
    await fit(b, 'plans-anniversary');
    await b.click('.anniversary-origin');
    await b.locator('#year-0:target').waitFor();
    assert.equal(await b.getAttribute('#year-0 time', 'datetime'), '2020-02-29');
    for (const page of [a,b]) {
      await page.goto(history);
      await submit(page, '.anniversary-story-facts a[href^="/plans/detail?day="]');
      assert.match(await page.innerText('#new-plan'), new RegExp(thisYear.replaceAll('-', '[.]')));
    }
    await a.fill('#new-plan [name=title]', '今年去湖边');
    await submit(a, '#new-plan button.primary');
    await submit(b, '#new-plan button.primary');
    assert.equal(a.url(), b.url());
    assert.match(await b.innerText('main h1'), /今年去湖边/);
    await b.goto(history);
    assert.match(await b.innerText('.anniversary-years'), /今年去湖边/);
    await submit(b, '.anniversary-story-facts a[href^="/plans/detail?day="]');
    assert.equal(a.url(), b.url());

    // 同一类别也能为两次不同的出行分别准备。
    await create(b, 'travel', '去青岛过周末');
    assert.equal(await b.locator(tasks).count(), 0);
    const wedding = await create(a, 'wedding', '我们的婚礼', after(120));
    await create(a, 'custom', '布置我们的书房');
    for (const owner of [a,b]) {
      await owner.goto('/admin/settings');
      await owner.click('.site-privacy button');
      await submit(owner, '[data-dialog-ok]');
    }
    await guest.goto('/');
    assert.equal(new URL(guest.url()).pathname, '/');
    assert.equal(await guest.locator('a[href^="/plans"]').count(), 0);
    for (const url of ['/plans','/plans/new?kind=travel',trip,study,wedding,'/wedding']) {
      await guest.goto(url);
      assert.equal(new URL(guest.url()).pathname, '/login', url);
      assert.doesNotMatch(await guest.content(), /洱海|准备英语考试|挑一套真题/);
    }
    assert.deepEqual(errors, []);
    console.log(engine.name(), '通过计划入口、周年分期、补记纪念日、未拆信保护、临期提示、跨账号分工、改期、归档和访客权限');
  } finally { await browser.close(); }
}
run().catch(e => { console.error(e); process.exitCode = 1; });
