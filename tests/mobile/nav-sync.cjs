// run.sh 的新建回环站点。每次 open 都使用独立的 Cookie 和 localStorage。
const { assert, engine, errors, open } = require('./story-fixture.cjs');
const api = '/api/navigation';
const fixed = ['home', 'moments', 'calendar', 'memories'];
const defaults = ['anniversaries', 'affinity'];
const homeDefaults = ['checklist', 'plans'];
const initial = { home: { keys: homeDefaults, version: 0 }, desktop: { keys: defaults, version: 0 } };
const shots = process.env.OURSTORY_TEST_SHOTS;
const desktop = { width: 1366, height: 844 };
const isWrite = request => request.method() === 'POST' && new URL(request.url()).pathname === api;

async function shot(page, name) {
  if (shots) await page.screenshot({path: shots + '/' + name + '.png', animations:'disabled'});
}

async function read(page) {
  const reply = await page.request.get(api, {maxRedirects: 0});
  assert.equal(reply.status(), 200);
  assert.match(reply.headers()['cache-control'], /no-store/);
  return reply.json();
}

async function post(page, data, status, withToken = true) {
  const headers = withToken ? {
    RequestVerificationToken: await page.inputValue('#more-places input[name="__RequestVerificationToken"]')
  } : {};
  const reply = await page.request.post(api, {data, headers, maxRedirects: 0});
  assert.equal(reply.status(), status, data.area + ' 接口返回状态');
  if (status === 409) return reply.json();
}

// 先监听再操作，等服务端确认版本后再从另一台设备读取。
async function save(page, before, area, keys, change) {
  const [reply] = await Promise.all([
    page.waitForResponse(r => isWrite(r.request())), change()
  ]);
  assert.equal(reply.status(), 200, area + ' 保存失败');
  const current = await reply.json();
  assert.equal(current[area].version, before[area].version + 1);
  assert.deepEqual(current[area].keys, keys, '按实际选择的顺序保存');
  const other = area === 'home' ? 'desktop' : 'home';
  assert.deepEqual(current[other], before[other], '不应改写另一组设置');
  return current;
}

async function legacy(page, keys) {
  await page.evaluate(value => {
    const id = document.body.dataset.viewer;
    if (!id) throw new Error('缺少当前账号');
    localStorage.setItem('cc-pins-' + id, JSON.stringify(value));
  }, keys);
}

async function choose(page, section) {
  await page.locator('[data-more-open]:visible').click();
  await page.click('#more-places [data-nav-edit]');
  await page.locator('#more-places .nav-picker[open]').first().waitFor();
  const details = page.locator('#more-places[open] details.' + section);
  await details.waitFor();
  if (!await details.evaluate(el => el.open)) await details.locator('summary').click();
}

async function closeMenu(page) {
  await page.click('#more-places [data-more-close]');
  await page.waitForFunction(() => !history.state?.storyLayer && !document.querySelector('#more-places[open]'));
}

async function checkDesktop(page, keys) {
  await page.locator('.site-nav nav:visible').waitFor();
  const links = page.locator('.site-nav nav > a[data-nav-key]:visible');
  assert.deepEqual(await links.evaluateAll(nodes => nodes.map(a => a.dataset.navKey)), [...fixed, ...keys]);
}

async function run() {
  const browser = await engine.launch();
  try {
    const phone = await open(browser, 'boy');
    const computer = await open(browser, 'boy');
    const partner = await open(browser, 'girl');
    assert.ok(phone.context() !== computer.context());
    await computer.setViewportSize(desktop);
    await partner.setViewportSize(desktop);
    assert.deepEqual(await read(phone), initial);
    await checkDesktop(computer, defaults);

    // 首次从旧设备迁移。另一设备在日记页修改首页设置，刷新原设备验证同步。
    await legacy(phone, ['shop']);
    let state = await save(phone, initial, 'home', ['shop'], () => phone.reload());
    assert.deepEqual(await read(computer), state);
    await computer.goto('/moments');
    await choose(computer, 'choose-pins');
    assert.ok(await computer.isChecked('[data-pin=shop]'));
    const oldVersion = state.home.version;
    state = await save(computer, state, 'home', ['shop', 'habits'], () => computer.check('[data-pin=habits]'));
    assert.ok(await computer.isDisabled('[data-pin=coupons]'), '首页最多固定两项');
    await closeMenu(computer);
    await phone.reload();
    for (const key of ['shop', 'habits']) await phone.locator('.home-pins a[href="/' + key + '"]').waitFor();
    assert.deepEqual(await read(phone), state);

    // 旧版本、超限、重复项、固定项及缺少防伪令牌的请求均不应覆盖现有配置。
    const stale = await post(phone, {area: 'home', keys: [], version: oldVersion}, 409);
    assert.deepEqual(stale, state);
    await post(phone, {area: 'home', keys: ['shop','habits','calendar'], version: state.home.version}, 400);
    for (const keys of [[...defaults, 'plans', 'cycles', 'tree'], ['plans','plans'], ['home'], ['calendar']]) {
      await post(phone, {area: 'desktop', keys, version: state.desktop.version}, 400);
    }
    await post(phone, {area: 'home', keys: [], version: state.home.version}, 403, false);
    assert.deepEqual(await read(computer), state);

    // 从手机调整桌面导航，电脑刷新后通过新入口打开日历。
    await choose(phone, 'choose-desktop');
    assert.equal(await phone.locator('[data-desktop-pin=calendar]').count(), 0, '固定的日历不可再次添加');
    const remaining = [...defaults, 'shop'];
    state = await save(phone, state, 'desktop', remaining, () => phone.check('[data-desktop-pin=shop]'));
    state = await save(phone, state, 'desktop', [...remaining, 'plans'], () => phone.check('[data-desktop-pin=plans]'));
    assert.ok(await phone.isDisabled('[data-desktop-pin=cycles]'), '桌面最多自选四项');
    const reordered = [...state.desktop.keys];
    const index = reordered.indexOf('plans');
    assert.ok(index > 0, '新选的一起计划应可前移');
    [reordered[index - 1], reordered[index]] = [reordered[index], reordered[index - 1]];
    const move = phone.locator('.choose-desktop .nav-order > div[data-key=plans] > button[data-step="-1"]');
    state = await save(phone, state, 'desktop', reordered, () => move.click());
    assert.deepEqual(state.desktop.keys, reordered, '一起计划应向前移动一位');
    await shot(phone, '03-nav-phone');
    await closeMenu(phone);
    await computer.reload();
    await checkDesktop(computer, state.desktop.keys);
    for (const width of [1041, 1141, 1366]) {
      await computer.setViewportSize({...desktop, width});
      assert.ok(await computer.locator('.site-nav').evaluate(bar => {
        const logo = bar.querySelector('.brand-name').getBoundingClientRect();
        const nav = bar.querySelector('nav').getBoundingClientRect();
        const actions = bar.querySelector('.nav-actions').getBoundingClientRect();
        return logo.width > 0 && logo.right <= nav.left && nav.right <= actions.left && actions.right <= innerWidth;
      }), '四个自选项也不应遮挡站名或操作区 ' + width);
    }
    await computer.click('.site-nav nav [data-nav-key=calendar]');
    await computer.waitForURL('/calendar');
    await computer.locator('.site-nav nav [data-nav-key=calendar][aria-current]:not([aria-current=false])').waitFor();
    await shot(computer, '03-nav-desktop');
    await partner.reload();
    assert.deepEqual(await read(partner), initial, '另一账号应保留独立偏好');
    await checkDesktop(partner, defaults);
    assert.deepEqual(await partner.locator('.home-pins a').evaluateAll(nodes => nodes.map(a => a.pathname)),
      ['/checklist', '/plans']);
    await legacy(partner, []);
    const blank = await save(partner, initial, 'home', [], () => partner.reload());
    assert.equal(await partner.locator('.home-pins a').count(), 0, '旧设备主动清空过的首页不能补上新的默认值');
    await choose(partner, 'choose-pins');
    await save(partner, blank, 'home', homeDefaults, () => partner.click('.choose-pins [data-nav-reset]'));
    await closeMenu(partner);

    // 明确清空的首页仍有版本。新设备残留的旧偏好不能在下次加载时复活。
    await choose(phone, 'choose-pins');
    state = await save(phone, state, 'home', ['shop'], () => phone.uncheck('[data-pin=habits]'));
    state = await save(phone, state, 'home', [], () => phone.uncheck('[data-pin=shop]'));
    await closeMenu(phone);
    await legacy(computer, ['habits']);
    const imports = [];
    computer.on('request', request => {
      if (isWrite(request) && request.postDataJSON().area === 'home') imports.push('home');
    });
    await computer.goto('/');
    await choose(computer, 'choose-desktop');
    await shot(computer, '03-nav-picker');
    assert.equal(await computer.locator('.home-pins a').count(), 0);
    state = await save(computer, state, 'desktop', defaults, () => computer.click('.choose-desktop [data-nav-reset]'));
    assert.deepEqual(state.desktop.keys, defaults, '重置应恢复默认顺序');
    await closeMenu(computer);
    await computer.reload();
    await checkDesktop(computer, defaults);
    assert.deepEqual(imports, [], '不能再次导入旧设备的首页偏好');
    await phone.reload();
    assert.deepEqual(await read(phone), state);
    assert.equal(await phone.locator('.home-pins a').count(), 0);
    await retryAndRefresh(phone, computer, state);
    await concurrentEdits(phone, computer);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '导航跨设备同步、旧偏好迁移、账号隔离、冲突校验、断网重试、入口高亮和恢复默认通过');
  } finally { await browser.close(); }
}

async function concurrentEdits(phone, computer) {
  // 先打开手机上的编辑器，再由电脑修改同一组选项。旧页应提示并载入最新选择。
  await Promise.all([
    phone.waitForResponse(r => !isWrite(r.request()) && new URL(r.url()).pathname === api),
    choose(phone, 'choose-pins')
  ]);
  const before = await read(phone);
  await post(computer, {area:'home', keys:['calendar'], version:before.home.version}, 200);
  const [conflict] = await Promise.all([
    phone.waitForResponse(r => isWrite(r.request())),
    phone.check('[data-pin=tree]')
  ]);
  assert.equal(conflict.status(), 409);
  const latest = await conflict.json();
  await phone.locator('.choose-pins [data-sync-note]').filter({hasText:'另一台设备'}).waitFor();
  assert.ok(await phone.isChecked('[data-pin=calendar]'));
  assert.equal(await phone.isChecked('[data-pin=tree]'), false);
  assert.deepEqual(await read(computer), latest);

  // 第一个勾选的回包还在路上时又换了一项，最后一次选择也要送达。
  let release;
  const held = new Promise(resolve => { release = resolve; });
  const holdFirst = async route => {
    if (isWrite(route.request()) && route.request().postDataJSON().version === latest.home.version) await held;
    await route.fallback();
  };
  await phone.route('**/api/navigation', holdFirst);
  try {
    await phone.check('[data-pin=tree]');
    await phone.uncheck('[data-pin=calendar]');
    const final = phone.waitForResponse(r => isWrite(r.request()) &&
      r.request().postDataJSON().version === latest.home.version + 1);
    release();
    assert.equal((await final).status(), 200);
    const saved = await read(computer);
    assert.deepEqual(saved.home.keys, ['tree']);
    assert.deepEqual(saved.desktop, latest.desktop);
  } finally {
    release();
    await phone.unroute('**/api/navigation', holdFirst);
  }
  await closeMenu(phone);
}

async function checkLayout(page, width) {
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  const problems = await page.evaluate(() => {
    const menu = document.querySelector('#more-places[open]');
    const panel = menu.querySelector('.nav-picker[open]');
    const issues = [];
    if (menu.querySelectorAll('.nav-picker[open]').length !== 1) issues.push('只能展开一组设置');
    for (const item of [document.documentElement, menu, panel]) {
      if (item.scrollWidth > item.clientWidth + 1) issues.push(item.tagName + ' 横向溢出');
    }
    // 设置区允许纵向滚动。分别检查同一层级控件的左右边界和相互遮挡。
    function check(root, selector) {
      const boxes = [...root.querySelectorAll(selector)].map(el => el.getBoundingClientRect())
        .filter(b => b.width && b.height);
      for (const [i, a] of boxes.entries()) {
        if (a.left < -1 || a.right > innerWidth + 1) issues.push(selector + ' 越界');
        if (boxes.slice(i + 1).some(b => Math.min(a.right, b.right) - Math.max(a.left, b.left) > 1 &&
          Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) > 1)) issues.push(selector + ' 重叠');
      }
    }
    check(document, '.site-nav .nav-inner > *');
    check(menu, 'header > *');
    check(panel, 'summary, .nav-options label, .nav-order > div, .nav-save > *');
    return issues;
  });
  assert.deepEqual(problems, [], width + 'px 导航与自定义面板');
  await shot(page, '03-nav-picker-' + width);
}

async function retryAndRefresh(phone, computer, state) {
  await phone.setViewportSize({width: 320, height: 568});
  await computer.setViewportSize({width: 1041, height: 844});
  const original = await computer.evaluateHandle(() => document);
  await choose(phone, 'choose-pins');

  // 只让这一次保存断网，读取和其他请求仍经过临时站点的回环限制。
  const failWrite = route => isWrite(route.request()) ? route.abort('internetdisconnected') : route.fallback();
  const retry = phone.locator('.choose-pins [data-nav-retry]');
  await phone.route('**/api/navigation', failWrite);
  try {
    await phone.check('[data-pin=habits]');
    await retry.waitFor();
    await shot(phone, '03-nav-retry');
    assert.deepEqual(await read(computer), state, '保存失败时不能修改服务端');
  } finally {
    await phone.unroute('**/api/navigation', failWrite);
  }
  state = await save(phone, state, 'home', ['habits'], () => retry.click());
  await retry.waitFor({state: 'hidden'});
  await phone.click('.choose-desktop > summary');
  state = await save(phone, state, 'desktop', [...defaults, 'shop'], () => phone.check('[data-desktop-pin=shop]'));
  state = await save(phone, state, 'desktop', [...defaults, 'shop', 'coupons'], () => phone.check('[data-desktop-pin=coupons]'));
  await checkLayout(phone, 320);
  await closeMenu(phone);
  await phone.waitForFunction(() => !document.querySelector('.nav-picker[open]'));

  // 电脑仍停留在原来的首页。打开更多时主动读取另一台设备的新配置。
  const [fresh] = await Promise.all([
    computer.waitForResponse(r => r.request().method() === 'GET' && new URL(r.url()).pathname === api),
    choose(computer, 'choose-desktop')
  ]);
  assert.equal(fresh.status(), 200);
  assert.deepEqual(await fresh.json(), state);
  await computer.locator('[data-desktop-pin=coupons]:checked').waitFor();
  await checkLayout(computer, 1041);
  await computer.click('#more-places [data-nav-back]');
  await computer.locator('#more-places[open] [data-place=shop]').waitFor();
  assert.equal(await computer.locator('.nav-picker[open]').count(), 0);
  await closeMenu(computer);
  await computer.locator('.home-pins a[href="/habits"]').waitFor();
  await checkDesktop(computer, state.desktop.keys);
  assert.ok(await original.evaluate(doc => doc === document), '同步时不应刷新页面');
  await original.dispose();

  for (const key of ['shop', 'coupons', 'shop']) {
    await computer.locator('.site-nav nav [data-nav-key=' + key + ']').click();
    await computer.waitForURL(key === 'coupons' ? '/shop#coupons' : '/shop');
    await computer.waitForFunction(expected => {
      const selected = document.querySelectorAll('.site-nav nav a[aria-current]');
      return selected.length === 1 && selected[0].dataset.navKey === expected &&
        selected[0].classList.contains('active') &&
        document.querySelector('#more-places a[data-place][aria-current]')?.dataset.place === 'shop';
    }, key);
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
