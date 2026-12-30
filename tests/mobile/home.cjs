// 仅面向临时的全新本地实例。样本通过页面创建，禁止向站外发出请求。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;

const instance = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(instance.hostname, '127.0.0.1');
const log = fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8');
const errors = [];
const visible = (page, selector) => page.locator(selector).first().waitFor({ state: 'visible' });
const hidden = (page, selector) => page.locator(selector).first().waitFor({ state: 'hidden' });
const tap = (page, selector) => page.locator(selector).first().tap();
const onlyLocal = route => new URL(route.request().url()).origin === instance.origin ? route.continue() : route.abort();

async function login(browser, username) {
  const credential = [...log.matchAll(/登录名 (\w+)，初始口令 (\S+)/g)].find(m => m[1] === username);
  assert.ok(credential, '请使用刚初始化的测试数据库');
  const context = await browser.newContext({
    baseURL: instance.origin, viewport: { width: 390, height: 844 },
    hasTouch: true, isMobile: true, reducedMotion: 'reduce', serviceWorkers: 'block'
  });
  await context.route('**/*', onlyLocal);
  const page = await context.newPage();
  page.setDefaultTimeout(8000);
  page.on('pageerror', error => errors.push(error.message));
  await page.goto('/login');
  await page.fill('#UserName', username);
  await page.fill('#Password', credential[2]);
  await tap(page, 'button[type=submit]');
  await page.waitForURL(url => url.pathname !== '/login');
  return page;
}

const shots = process.env.OURSTORY_TEST_SHOTS;
async function snapshot(page, name) {
  for (const width of [320,390]) {
    await page.setViewportSize({width,height:844});
    await page.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
    const layout = await page.evaluate(() => ({
      actual: document.documentElement.scrollWidth, viewport: innerWidth,
      outside: [...document.querySelectorAll('#main *')].filter(e => e.getBoundingClientRect().right > innerWidth + 1)
        .map(e => [e.tagName, e.className, Math.round(e.getBoundingClientRect().right)]).slice(0,5)
    }));
    const backLink = page.locator('.nest > header > a');
    if (await backLink.count() && await page.evaluate(() => window.scrollY === 0)) {
      const back = await backLink.boundingBox();
      const top = await page.locator('.site-nav').boundingBox();
      assert.ok(back.y >= top.y + top.height, name + ' 顶栏不能挡住返回');
    }
    assert.ok(layout.actual <= layout.viewport + 1, name + ' 溢出 ' + width + JSON.stringify(layout));
  }
  if (shots) await page.screenshot({path: shots + '/' + name + '.png', animations:'disabled'});
}
async function submit(page, selector) {
  await Promise.all([page.waitForEvent('load'), page.locator(selector).first().click()]);
}
async function dateAfter(page, offset) {
  return page.evaluate(days => {
    const fmt = new Intl.DateTimeFormat('sv-SE', {timeZone:'Asia/Shanghai'});
    return fmt.format(new Date(Date.now()+days*86400000));
  }, offset);
}
async function shortcuts(page) {
  assert.deepEqual(await page.locator('.home-pins a').evaluateAll(nodes => nodes.map(a => a.getAttribute('href'))),
    ['/checklist', '/plans']);
  assert.equal(await page.locator('.feature-grid, .home-together, .recent-wishes, .home-actions:visible').count(), 0);
  assert.equal(await page.locator('main a[href="/admin/moments/edit?from=home"]').count(), 1);
  // 已有设备上选过的组合和进度应覆盖默认。
  const hint = JSON.parse(await page.getAttribute('.home-pins', 'data-status')).affinity;
  assert.ok(hint);
  await page.evaluate(() => localStorage.setItem('cc-pins-' + document.body.dataset.viewer, JSON.stringify(['habits','affinity'])));
  await page.reload();
  for (const path of ['/habits', '/affinity']) {
    const selector = 'a[href="' + path + '"]';
    assert.equal(await page.locator('.home-pins ' + selector + ' small:visible').count(), 1);
    assert.equal(await page.locator('.home-links ' + selector + ':visible, .feature-grid ' + selector + ':visible').count(), 1);
  }
  assert.equal(await page.innerText('.home-pins a[href="/affinity"] em'), hint);
  assert.equal(await page.locator('.home-pins [id]').count(), 0, '固定入口不能重复菜单里的元素 ID');
  await snapshot(page, 'home-pinned');
  await tap(page, '.site-nav .mobile-more[data-more-open]');
  await tap(page, '#more-places [data-nav-edit]');
  await visible(page, '.choose-pins[open]');
  for (const key of ['affinity', 'habits']) await page.uncheck('[data-pin="' + key + '"]');
  await page.waitForSelector('.choose-pins[data-keys=""]', {state:'attached'});
  await tap(page, '[data-more-close]');
  await hidden(page, '#more-places');
  assert.equal(await page.locator('.home-pins a').count(), 0);
  await page.reload();
  assert.equal(await page.locator('.home-pins a, .feature-card, .home-together').count(), 0);
  assert.ok(!await page.isVisible('.home-pins'));
}
async function busyHome(boy, girl) {
  await girl.goto('/habits');
  await girl.fill('.tg-form [name=title]', '晚饭后一起散步');
  await submit(girl, '.tg-form button');
  for (const text of ['车票订好了', '晚点来接你']) {
    await girl.goto('/letters');
    await girl.fill('#Text',text);
    await submit(girl,'[data-send]');
  }
  await boy.goto('/');
  assert.equal(await boy.locator('.home-now a:visible').count(), 2);
  assert.equal(await boy.getAttribute('.home-today-link', 'href'), '/calendar');
  assert.match(await boy.innerText('.home-now a:first-child'), /2 封未读/);
  assert.match(await boy.innerText('.home-now a:last-child'), /把鞋带上/);
  assert.doesNotMatch(await boy.content(), /车票订好了|晚点来接你/);
  assert.match(await boy.innerText('.home-actions summary'), /还有 1 件事/);
  await snapshot(boy,'home-busy');
  await tap(boy, '.home-actions summary');
  assert.ok(await boy.isVisible('.home-later a[href="/habits"]'));
  async function selectPins(remove, add, expected) {
    await tap(boy, '.site-nav .mobile-more[data-more-open]');
    await tap(boy, '#more-places [data-nav-edit]');
    await boy.uncheck('[data-pin=' + remove + ']');
    await boy.check('[data-pin=' + add + ']');
    await boy.waitForSelector('.choose-pins[data-keys="' + expected + '"]', {state:'attached'});
    await tap(boy, '[data-more-close]');
    await hidden(boy, '#more-places');
  }
  await selectPins('checklist','habits','plans,habits');
  assert.equal(await boy.locator('.home-links a[href="/habits"]:visible').count(), 1);
  assert.match(await boy.innerText('.home-pins a[href="/habits"] em'), /可打卡/);
  assert.ok(!await boy.isVisible('.home-actions summary'));
  await selectPins('habits','checklist','plans,checklist');
  await tap(boy, '.home-actions summary');
  assert.ok(await boy.isVisible('.home-later a[href="/habits"]'));
  await submit(boy, '.home-now a[href^="/letters?focus="]');
  assert.doesNotMatch(await boy.innerText('main'), /车票订好了|晚点来接你/);
  await submit(boy, 'article:target [data-unseal]');
  assert.match(await boy.innerText('article:target'), /晚点来接你/);
  await submit(boy, 'article:target [data-later]');
  await boy.goto('/');
  assert.match(await boy.innerText('.home-now'), /有一封写给你的信/);
  assert.match(await boy.textContent('.home-actions'), /晚点回/);
  await submit(boy, '.home-now a[href^="/letters?focus="]');
  await submit(boy, 'article:target [data-unseal]');
  assert.match(await boy.innerText('article:target'), /车票订好了/);
  await boy.goto('/letters?view=later#inbox');
  await submit(boy, '[data-later]');
  await girl.goto('/habits');
  await submit(girl, '.tg-habit [value=pause]');
}

async function run() {
  const browser = await engine.launch();
  try {
    const boy = await login(browser, 'boy'), girl = await login(browser, 'girl');
    const guest = await browser.newPage({baseURL:instance.origin, serviceWorkers:'block'});
    await guest.route('**/*',onlyLocal);
    const today = await dateAfter(girl, 0), next = await dateAfter(girl, 21);
    assert.equal(await girl.locator('.timer').count(),0);
    await snapshot(girl, 'home-intro');
    await shortcuts(girl);
    await girl.goto('/welcome');
    await girl.fill('#Nickname','小满');
    await girl.fill('#FirstDay',today);
    await girl.fill('#FirstTime','00:00');
    await girl.fill('#Greeting','你的鞋在门口。');
    await submit(girl,'.nest-card button.primary');
    assert.equal((await girl.innerText('.avatar-girl')).trim(),'小');
    assert.equal(await girl.innerText('[data-total-days]'),'1');
    assert.equal(await girl.locator('.person-right .home-me').count(),1);
    await boy.reload();
    assert.match(await boy.innerText('.home-actions'), /有一封写给你的信/);
    assert.ok(!(await boy.content()).includes('你的鞋在门口'));
    assert.deepEqual(await boy.locator('.home-pins strong').allTextContents(), ['恋爱清单', '一起计划']);
    await submit(boy,'.home-welcome button');
    assert.equal(await boy.locator('.home-welcome').count(),0);
    await boy.goto('/welcome');
    assert.equal(await boy.locator('#FirstDay').count(),0);
    await boy.fill('#Nickname','阿澈');
    await submit(boy,'.nest-card button.primary');
    await snapshot(boy,'home-one-letter');
    await submit(boy,'.home-now a[href^="/letters?focus="]');
    await submit(boy,'article:target [data-unseal]');
    assert.match(await boy.innerText('article:target'), /你的鞋在门口/);
    await submit(boy,'article:target [data-miss-reply]');
    assert.equal(await boy.inputValue('#Text'),'我也想你');
    await submit(boy,'[data-send]');
    await girl.goto('/letters');
    await submit(girl,'article [data-unseal]');
    assert.match(await girl.innerText('#main'),/我也想你/);
    await girl.goto('/admin/anniversaries/edit?mode=plan');
    assert.ok(await girl.isChecked('[name="Input.IsPrivate"][value=true]'));
    assert.ok(!await girl.isChecked('[name="Input.RepeatYearly"][type=checkbox]'));
    await girl.goto('/wedding');
    await snapshot(girl,'wedding-empty');
    await girl.fill('#new-plan [name=title]','一起去领证');
    await girl.fill('[name=date]',next);
    await girl.check('#new-plan [name=remember]');
    await submit(girl,'#new-plan button.primary');
    await visible(girl,'.nest-date');
    const dayUrl = girl.url();
    assert.equal(new URL(dayUrl).pathname, '/plans/detail');
    const dayId = (await girl.getAttribute('.nest-date a[href^="/anniversaries/"]','href')).split('/').at(-1);
    await girl.goto('/wedding?day=' + dayId);
    assert.equal(girl.url(), dayUrl);
    await girl.fill('#add [name=title]','把鞋带上');
    await girl.fill('#add [name=due]',next);
    await submit(girl,'#add button.primary');
    await boy.goto(dayUrl);
    await boy.click('article details summary');
    await submit(boy,'button[value=claim]');
    assert.match(await boy.innerText('article small'),/我来/);
    await boy.click('article details summary');
    await boy.fill('article input[name=due]',today);
    await submit(boy,'button[value=move]');
    await girl.goto('/');
    assert.match(await girl.innerText('.home-links'),/把鞋带上/);
    await busyHome(boy, girl);
    await boy.goto('/');
    assert.ok(await boy.isVisible('.home-pins a[href="/plans"]'));
    await submit(boy,'.home-now a[href^="/plans/detail?"][href*="#plan-"]');
    assert.match(await boy.innerText('article:target'), /把鞋带上/);
    await girl.goto(dayUrl);
    await submit(girl,'button[value=toggle]');
    await snapshot(girl,'wedding-countdown');
    assert.match(await girl.innerText('.nest-date'), /还有 21 天/);
    await girl.goto('/');
    assert.equal(await girl.locator('.home-actions:visible, .home-links:visible').count(), 0);
    await girl.goto('/anniversaries');
    assert.match(await girl.innerText('.timeline-day'),/还有 21 天/);
    assert.match(await girl.innerText('.upcoming-card'),/一起去领证/);
    await girl.locator('.timeline-card a, a[href^="/anniversaries/"]').first().click();
    await visible(girl,'.anniversary-story');
    assert.doesNotMatch(await girl.innerText('#main'),/已经走过|第 1 天/);
    await girl.click('main a[href^="/plans/detail?day="]');
    await girl.waitForURL(dayUrl);
    await girl.click('#add > summary');
    await girl.fill('#add [name=title]','试裙子');
    await girl.fill('#add [name=due]',next);
    await girl.click('#add details summary');
    await girl.fill('[name=A]','帆布鞋');
    await girl.fill('[name=B]','高跟鞋');
    await submit(girl,'#add button.primary');
    await visible(girl,'article.nest-card');
    await girl.check('[name=choice][value=A]');
    await girl.fill('[name=reason]','想和你走很远');
    await submit(girl,'button[value=choose]');
    await boy.goto(dayUrl);
    await boy.check('[name=choice][value=A]');
    await boy.fill('[name=reason]','那样舒服');
    await submit(boy,'button[value=choose]');
    assert.match(await boy.innerText('#main'),/商量好了/);
    await snapshot(boy,'wedding-decision');
    await girl.goto(dayUrl);
    await girl.click('.nest-date a[href^="/letters"]');
    assert.equal(await girl.inputValue('#OpenOn'),next);
    const secret = '提着裙摆跳了两下';
    await girl.fill('#Text',secret);
    await girl.click('button[value=seal]');
    await visible(girl,'a[href^="/letters?edit="]');
    const edit = await girl.getAttribute('a[href^="/letters?edit="]','href');
    for (const url of ['/','/letters',dayUrl]) {
      await boy.goto(url);
      assert.ok(!(await boy.content()).includes(secret));
    }
    assert.equal((await boy.request.get(edit)).status(),404);
    await girl.goto(edit);
    await girl.fill('#OpenOn',today);
    await girl.click('button[value=seal]');
    await visible(girl,'button[value=deliver]');
    await snapshot(girl,'letter-sealed');
    await girl.goto('/');
    await submit(girl,'.home-now a[href^="/letters#sealed-"]');
    await submit(girl,'section:target button[value=deliver]');
    await boy.goto('/letters');
    await submit(boy, 'article [data-unseal]');
    assert.ok((await boy.innerText('#main')).includes(secret));
    await boy.fill('#Text','网络不好时留下这句');
    await boy.route('**/letters', route => route.abort(), {times:1});
    await boy.click('[value=send]');
    await boy.getByText(/没能确认保存/).waitFor();
    assert.equal(await boy.inputValue('#Text'),'网络不好时留下这句');
    await girl.goto('/letters?date='+next);
    await girl.fill('#Text','先不寄的信');
    await girl.click('button[value=seal]');
    await visible(girl,'a[href^="/letters?edit="]');
    await girl.click('form.nest-row details summary');
    await submit(girl,'button[value=withdraw]');
    assert.ok(!(await girl.content()).includes('先不寄的信'));
    await girl.goto('/family');
    await girl.fill('[name=title]','婚礼相册');
    await girl.setInputFiles('[name=photos]','src/OurStory.Web/wwwroot/assets/icons/icon-192.png');
    await submit(girl,'form[enctype] button');
    assert.equal(await girl.locator('[data-share],button[value=approve]').count(),0);
    await boy.goto('/');
    const pending = '.home-actions a[href^="/family#album-"]';
    assert.match(await boy.innerText(pending), /有一组照片等你确认/);
    assert.doesNotMatch(await boy.innerText('main'), /婚礼相册/);
    await submit(boy, pending);
    assert.match(await boy.innerText('article:target'), /确认后可看 7 天/);
    await submit(boy,'button[value=approve]');
    const url = await boy.inputValue('[aria-label=家庭相册链接]');
    assert.equal(new URL(url).origin,instance.origin);
    await guest.goto(url);
    assert.ok(!(await guest.content()).includes(secret));
    const photo = await guest.getAttribute('img','src');
    const img = await guest.request.get(photo);
    assert.equal(img.status(),200);
    assert.equal(img.headers()['content-type'],'image/webp');
    assert.match(img.headers()['cache-control'],/no-store/);
    await guest.goto('/');
    assert.equal(new URL(guest.url()).pathname,'/login');
    await snapshot(boy,'family-review');
    await boy.click('article details summary');
    await submit(boy,'button[value=revoke]');
    for (const target of [url,photo]) assert.equal((await guest.request.get(target,{maxRedirects:0})).status(),404);
    await girl.goto('/');
    await girl.click('.mobile-dock .dock-compose');
    await girl.waitForSelector('.write-ready');
    await girl.fill('#Input_Title', '一起绕远路');
    await girl.fill('#Input_Content', '原来你早就知道那家面包店还亮着灯。');
    await girl.click('[data-next]');
    await girl.click('[data-confirm-write]');
    await visible(girl,'[data-receipt]');
    await boy.goto('/');
    assert.equal(await boy.locator('.home-first, .home-actions:visible, .feature-grid, .recent-wishes').count(), 0);
    assert.match(await boy.innerText('.home-links + .recent-moments'), /一起绕远路/);
    assert.equal(await boy.locator('.home-pins a:visible').count(), 2);
    for (const width of [320,390,761,1366]) {
      await boy.setViewportSize({width, height:844});
      await boy.evaluate(() => document.fonts.ready);
      assert.ok(await boy.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
      assert.ok(!await boy.isVisible('#heart-details'));
      if (width === 320) {
        // 模拟放大文字，常用项和日记标题仍能换行。
        await boy.evaluate(() => document.querySelectorAll('.home-pins strong, .home-pins small, .recent-moments h2')
          .forEach(el => { el.style.fontSize = '24px'; }));
        assert.ok(await boy.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
        await boy.evaluate(() => document.querySelectorAll('.home-pins strong, .home-pins small, .recent-moments h2')
          .forEach(el => { el.style.fontSize = ''; }));
      }
      if (shots) {
        if (width === 390) await boy.setViewportSize({width, height:1010});
        await boy.screenshot({path:shots + '/home-diary-' + width + '.png', animations:'disabled',fullPage:width > 760});
      }
    }
    await boy.click('.heart-summary');
    assert.ok(await boy.isVisible('#heart-details'));
    await boy.click('.heart-summary');
    await boy.click('.recent-moments .recent-card');
    assert.match(await boy.innerText('main'),/原来你早就知道/);
    assert.deepEqual(errors,[]);
    console.log(engine.name(), 'onboarding, letters, anniversary, decisions, family sharing and revocation passed');
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error); process.exitCode=1;});
