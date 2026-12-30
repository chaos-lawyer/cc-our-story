// 仅在本地临时站点测试，两个独立账号。没有脚本也能按年月和片段地址查看。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');
const confirm = async page => {
  await page.click('[data-module-edit] button[type=submit]');
  await submit(page, '.admin-dialog-actions [data-dialog-ok]');
};
const addDays = (iso, n) => {
  const date = new Date(iso + 'T00:00:00Z');
  date.setUTCDate(date.getUTCDate() + n);
  return date.toISOString().slice(0, 10);
};
const address = iso => {
  const [year, month, day] = iso.split('-').map(Number);
  return '/calendar?year=' + year + '&month=' + month + '#day-' + day;
};
const shown = '.mem-day-list:visible';
async function run() {
  const browser = await engine.launch();
  try {
    const a = await open(browser, 'girl'), b = await open(browser, 'boy'), guest = await open(browser);
    for (const path of ['/calendar', '/calendar?view=next', '/memories/calendar?year=2024&month=2']) {
      await guest.goto(path);
      assert.equal(new URL(guest.url()).pathname, '/login');
    }
    const response = await a.goto('/calendar');
    assert.match(response.headers()['cache-control'], /no-store/);
    const today = await a.getAttribute('.mem-day[aria-current=date]', 'data-date');
    const future = addDays(today, 5);
    const other = addDays(today, 6);
    const target = address(future);
    const original = new URL(a.url()).origin;
    await a.goto(target);
    await a.click('.mem-day[data-date="' + other + '"]');
    await a.waitForSelector('.mem-day.picked[data-date="' + other + '"]');
    assert.match(await a.getAttribute('.dock-compose', 'href'), new RegExp('date=' + other));
    await a.goBack();
    await a.waitForSelector('.mem-day.picked[data-date="' + future + '"]');
    assert.equal(await a.locator(shown).count(), 1);
    await a.click(shown + ' a[href^="/plans/detail"]');
    assert.equal(await a.inputValue('#add [name=due]'), future);
    await a.fill('#add [name=title]', '挑两张靠窗的车票');
    await a.selectOption('#add [name=assigned]', { index: 1 });
    await submit(a, '#add button.primary');
    assert.equal(a.url(), original + target);
    assert.match(await a.innerText(shown + ' .day-event'), /我负责/);
    await b.goto(target);
    assert.match(await b.innerText(shown + ' .day-event'), /对方负责/);
    await b.click(shown + ' a[href^="/admin/anniversaries/edit"]');
    assert.equal(await b.inputValue('[name="Input.AnniversaryDate"]'), future);
    await b.fill('#Input_Title', '第一次一起去看海');
    await submit(b, '[data-module-edit] button[type=submit]');
    assert.equal(b.url(), original + target);
    await b.waitForSelector(shown + ' [data-group=important]');
    assert.equal(await b.locator(shown + ' [data-group=important]').count(), 1);
    await a.reload();
    await a.click(shown + ' a[href^="/admin/shop/publish"]');
    assert.equal(await a.inputValue('#Input_OfferedDate'), future);
    await a.fill('#Input_Title', '去灯塔旁等一场日落');
    await confirm(a);
    assert.equal(a.url(), original + target);
    assert.match(await a.innerText(shown + ' [data-group=pending]'), /等对方回应/);
    await b.reload();
    assert.match(await b.innerText(shown + ' [data-group=pending]'), /等我回应/);
    await b.evaluate(() => window.scrollTo(0,0));
    await fit(b, 'calendar-invite');
    await b.emulateMedia({ colorScheme: 'dark' });
    await b.waitForSelector('html[data-theme=dark]');
    await fit(b, 'calendar-dark');
    await b.emulateMedia({ colorScheme: 'light' });
    await b.click(shown + ' [data-group=pending] a');
    await submit(b, '[value=accept]');
    await b.click('.wish-date summary');
    await b.fill('.wish-date input[type=date]', other);
    await submit(b, '[value=propose]');
    await a.goto('/calendar?view=next');
    assert.equal(await a.locator('.days-list article').count(), 2);
    assert.match(await a.innerText('.days-list'), /原约.*仍保留/);
    await fit(a, 'calendar-next');
    await a.click('.days-list [data-group=pending] a');
    await submit(a, '[value=accept]');
    await b.goto('/calendar?view=next');
    assert.equal(await b.locator('.days-list [data-group=pending]').count(), 0);
    assert.equal(await b.locator('.days-list .day-event').count(), 3);
    await b.click('.days-list article:last-child h2 a');
    assert.equal(b.url(), original + address(other));
    await a.goto('/memories/calendar?year=2024&month=2#day-29');
    assert.equal(await a.locator('.mem-day').count(), 29);
    await a.click('#day-29 .day-write');
    assert.equal(await a.inputValue('#Input_MomentDate'), '2024-02-29');
    await a.fill('#Input_Title', '窗边的月亮');
    await a.fill('#Input_Content', '在这个二月多出来的一天，和你散步回家。');
    await a.click('[data-next]');
    await a.click('[data-confirm-write]');
    await a.waitForSelector('[data-receipt]');
    await a.click('[data-write-finished] a.btn-ghost');
    assert.equal(a.url(), original + address('2024-02-29'));
    assert.match(await a.innerText('#day-29'), /窗边的月亮/);
    await b.goto('/moments?author=girl&year=2024&q=月亮&date=2024-02-29&from=timeline');
    await b.click('.calendar-toggle');
    assert.equal(await b.getAttribute('.days-week [data-day="29"]', 'data-count'), '1');
    await b.click('.days-back');
    const query = new URL(b.url()).searchParams;
    for (const [key,value] of Object.entries({ author:'girl', year:'2024', q:'月亮', date:'2024-02-29', from:'timeline' }))
      assert.equal(query.get(key), value);
    await b.goto('/moments?author=boy&year=2024&q=月亮&date=2024-02-29');
    await b.click('.calendar-toggle');
    assert.equal(await b.getAttribute('.days-week [data-day="29"]', 'data-count'), '0');
    await b.goto('/calendar?year=2024&month=2');
    await b.fill('[name=period]', '2025-02');
    await submit(b, '.month-picker button');
    assert.equal(await b.locator('.mem-day').count(), 28);
    assert.equal((await b.request.get('/calendar?year=9999&month=12')).status(), 400);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '双人日历选日、确认改期、分工、纪念日、跨月、旧链接、补记以及周历筛选往返通过');
  } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
