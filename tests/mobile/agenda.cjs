// 只在 run.sh 的独立演示库操作，验证备婚分工、首页恢复及两位成员各自的第一件事。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');
const day = n => new Intl.DateTimeFormat('sv-SE', {timeZone:'Asia/Shanghai'}).format(new Date(Date.now()+86400000*n));

async function task(page, title, due, index) {
  if (!await page.isVisible('#add[open]')) await page.click('#add > summary');
  await page.fill('#add [name=title]', title);
  await page.fill('#add [name=due]', due);
  await page.selectOption('#add [name=assigned]', {index});
  await submit(page, '#add button.primary');
  await page.locator('article[id^=plan-]').filter({hasText:title}).waitFor();
}

async function run() {
  const browser = await engine.launch();
  try {
    const him = await open(browser, 'boy'), her = await open(browser, 'girl');
    for (const [owner, nickname] of [[him,'小川'], [her,'初初']]) {
      await owner.goto('/welcome');
      await owner.fill('#Nickname', nickname);
      await submit(owner, 'main button.primary');
    }
    await her.goto('/');
    assert.equal((await her.innerText('.home-hero .subtitle')).trim(), '', '没有合适的回忆时保留空白');
    await him.goto('/admin/moments/edit?from=moments&date=' + day(-1));
    await him.waitForSelector('.write-ready');
    await him.fill('#Input_Title','一起绕远路');
    await him.fill('#Input_Content','路过那家面包店，我们多走了一站。');
    await him.click('[data-next]');
    await him.click('[data-confirm-write]');
    await him.waitForSelector('[data-receipt]');
    await him.goto('/plans/new?kind=wedding');
    await him.fill('#new-plan [name=title]', '我们的春日婚礼');
    await submit(him, '#new-plan button.primary');
    const project = him.url();
    await task(him,'再问一次酒店档期',day(0),1);
    await task(him,'下班前确认试纱时间',day(0),2);
    await task(him,'把双方宾客名单对一下',day(-1),0);
    await her.goto('/');
    assert.match(await her.innerText('.home-hero .subtitle a'), /昨天.*一起绕远路/);
    assert.match(await her.innerText('.home-agenda > summary'), /今天 2 件 · 我负责 1 件[\s\S]*试纱时间.*1 件待改期/);
    await her.click('.home-agenda summary');
    const rows = her.locator('.home-agenda a');
    assert.deepEqual(await rows.locator('strong').allTextContents(), ['下班前确认试纱时间','再问一次酒店档期','把双方宾客名单对一下']);
    assert.match(await rows.last().innerText(), /换个时间/);
    await her.locator('.home-actions').evaluate(el => el.scrollIntoView({block:'center'}));
    await fit(her,'today-assigned');
    await him.goto('/');
    assert.match(await him.innerText('.home-agenda > summary'), /我负责 1 件[\s\S]*酒店档期/);
    await him.goto(project);
    await submit(him, 'article:has-text("再问一次酒店档期") [value=toggle]');
    // 模拟浏览器重新获得焦点，不能收起已经展开的分工。
    const request = her.waitForResponse(r => r.url().endsWith('/?handler=Today'));
    await her.evaluate(() => window.dispatchEvent(new Event('focus')));
    assert.equal((await request).status(), 200);
    await her.locator('.home-agenda[open] a:has-text("再问一次酒店档期")').waitFor({state:'detached'});
    await her.locator('.home-agenda[open] a:has-text("把双方宾客名单对一下")').waitFor();
    assert.equal(await rows.count(), 2);
    await rows.last().click();
    await her.locator('article:target').filter({hasText:'宾客名单'}).waitFor();
    const guest = await open(browser);
    const response = await guest.request.get('/?handler=Today',{maxRedirects:0});
    assert.notEqual(response.status(),200);
    assert.doesNotMatch(await response.text(), /试纱时间|宾客名单|一起绕远路/);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '首页昨日故事、两人分工、待改期、前台更新与访客隔离通过');
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error); process.exitCode=1;});
