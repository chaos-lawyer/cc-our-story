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
async function almanac(a, b) {
  const target = '/calendar?period=2027-02&day=14';
  const cell = '.mem-day[data-date="2027-02-14"]';
  const week = '.moment-day[data-date="2027-02-14"]';
  await a.goto(target);
  assert.match(await a.getAttribute(cell, 'aria-label'), /正月初九.*情人节.*春节调休补班/);
  assert.equal(await a.innerText(cell + ' .date-badge'), '班');
  assert.equal(await a.innerText('.mem-day[data-day="5"] .date-badge'), '休');
  assert.match(await a.getAttribute('.mem-day[data-day="6"]', 'title'), /正月初一.*春节/);
  assert.match(await a.innerText(shown), /正月初九.*情人节.*补班/);
  assert.equal(await a.locator('.mem-day .day-marks i, .day-event').count(), 0);
  await fit(a, 'calendar-festivals');
  const checkBadges = async (page, grid) => {
    for (const width of [320, 390, 905, 1200]) {
      await page.setViewportSize({width, height: 844});
      assert.ok(await page.locator(grid + ' .date-badge').evaluateAll(tags => tags.length > 0 && tags.every(tag => {
        const cell = tag.parentElement;
        const n = cell.querySelector('b,time').getBoundingClientRect();
        const b = tag.getBoundingClientRect();
        return (n.right <= b.left || n.top >= b.bottom) && cell.scrollWidth <= cell.clientWidth + 1;
      })), '休班角标避开日期 ' + grid + ' ' + width);
    }
    await page.setViewportSize({width:390, height:844});
  };
  await checkBadges(a, '.days-grid');
  await a.click('.mem-day[data-day="20"]');
  await a.click('.day-display summary');
  for (const name of ['lunar', 'festivals', 'schedule']) await a.uncheck('.day-display [name=' + name + ']');
  await submit(a, '.day-display button');
  assert.equal(await a.getAttribute('.mem-day.picked', 'data-day'), '20');
  assert.equal(await a.locator('.date-caption, .date-badge, .date-details').count(), 0);
  await a.goto('/moments?date=2027-02-14');
  assert.equal(await a.locator(week + ' .date-caption,' + week + ' .date-badge').count(), 0);
  await b.goto('/moments?date=2027-02-14&author=girl&tag=日常&q=晚餐');
  assert.match(await b.getAttribute(week, 'aria-label'), /情人节.*补班.*0 篇日记/);
  await checkBadges(b, '.moment-days');
  await b.fill('.moment-filters [name=q]', '保留搜索内容');
  await b.evaluate(() => {
    document.querySelector('.moment-calendar').dataset.before = 'yes';
    window.dispatchEvent(new Event('site-day-changed'));
  });
  await b.waitForSelector('.moment-calendar:not([data-before])');
  assert.equal(await b.inputValue('.moment-filters [name=q]'), '保留搜索内容');
  await b.click('.calendar-toggle');
  assert.equal(await b.innerText(cell + ' .date-badge'), '班');
  await b.click('.day-display summary');
  await b.uncheck('.day-display [name=schedule]');
  await submit(b, '.day-display button');
  assert.equal(await b.locator('.date-badge').count(), 0);
  assert.match(await b.getAttribute(cell, 'title'), /正月初九.*情人节/);
  await b.click('.days-back');
  const query = new URL(b.url()).searchParams;
  for (const [key,value] of Object.entries({author:'girl', tag:'日常', q:'晚餐', date:'2027-02-14'}))
    assert.equal(query.get(key), value);
  await b.goto('/calendar?year=2020&month=10');
  assert.match(await b.getAttribute('.mem-day[data-day="1"]', 'aria-label'), /中秋节.*国庆节/);
  await b.click('.day-display summary');
  await b.check('.day-display [name=schedule]');
  await submit(b, '.day-display button');
  assert.equal(await b.innerText('.date-unavailable'), '本年度调休安排暂未收录');
  await b.goto('/calendar?year=9998&month=12');
  assert.equal(await b.locator('.mem-day').count(), 31);
  assert.equal(await b.locator('.date-caption, .date-badge').count(), 0);
}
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
    await almanac(a, b);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '双人日历选日、确认改期、分工、纪念日、跨月、旧链接、补记以及周历筛选往返通过');
  } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
