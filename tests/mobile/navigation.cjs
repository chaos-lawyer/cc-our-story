// New isolated loopback instance only. No real devices, credentials, messages or photos.
const { chromium, webkit } = require('playwright-core');
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
assert.ok(['0', '1'].includes(process.env.OURSTORY_TEST_HAS_FONTS), '请通过 run.sh 设置 OURSTORY_TEST_HAS_FONTS 为 0 或 1');
const hasFonts = process.env.OURSTORY_TEST_HAS_FONTS === '1';
const handwritingStyle = 'link[rel="stylesheet"][href*="/assets/handwriting.css"]';
const base = new URL(process.env.OURSTORY_TEST_URL);
assert.equal(base.protocol, 'http:');
assert.equal(base.hostname, '127.0.0.1');
const users = Array.from(readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').matchAll(/登录名 (\w+)，初始口令 (\S+)/g));
const capture = process.env.OURSTORY_TEST_SHOTS;
const options = { baseURL: base.origin, viewport: {width:390, height:844},
  isMobile: true, hasTouch: true, reducedMotion:'reduce' };
const more = '[data-more-open]:visible';
const places = {
  checklist: '/checklist', pacts: '/pacts', habits: '/habits', weekend: '/weekend',
  games: '/games', affinity: '/affinity', letters: '/letters', coupons: '/shop#coupons', shop: '/shop',
  calendar: '/calendar', anniversaries: '/anniversaries', cycles: '/cycles',
  plans: '/plans', collections: '/collections', tree: '/tree'
};

async function openMore(tab) {
  const button = tab.locator(more);
  assert.equal(await button.count(), 1, '只应有一个可见的更多按钮');
  await button.click();
  const menu = tab.locator('#more-places[open]');
  await menu.waitFor();
  // 展开弹层后手机底栏被隐藏，检查控制同一对话框的两处按钮。
  assert.ok(await tab.locator('[data-more-open]').evaluateAll(nodes => nodes.every(n => n.getAttribute('aria-expanded') === 'true')));
  assert.ok(await menu.evaluate(el => el.contains(document.activeElement)), '焦点应进入更多菜单');
  assert.ok(await menu.evaluate(el => el.scrollWidth <= el.clientWidth + 1), '更多菜单横向越界');
  return menu;
}

async function waitClosed(tab) {
  await tab.locator('#more-places').waitFor({state:'hidden'});
  await tab.waitForFunction(() => !history.state?.storyLayer && !document.documentElement.classList.contains('layer-open'));
  assert.equal(await tab.getAttribute(more, 'aria-expanded'), 'false');
}

async function checkPactPosition(grid) {
  const [list, pact] = await grid.locator('a[data-place=checklist], a[data-place=pacts]').evaluateAll(
    links => links.map(link => link.getBoundingClientRect().toJSON()));
  assert.ok(Math.abs(pact.left - list.left) < 1 && pact.top >= list.bottom && pact.top - list.bottom < 10,
    '恋爱公约应紧挨在恋爱清单正下方');
}

async function ownerMenu(tab) {
  const menu = await openMore(tab);
  const sections = await menu.locator('h3').evaluateAll(headings => headings.map(title => [
    title.innerText.trim(), ...Array.from(title.closest('section').querySelectorAll('a[data-place]'), link => link.dataset.place)
  ]));
  assert.deepEqual(sections, [
    ['一起做', 'checklist', 'pacts', 'plans', 'habits'],
    ['互动与心意', 'letters', 'affinity', 'games', 'shop'],
    ['重要日子', 'anniversaries', 'cycles']
  ]);
  await checkPactPosition(menu);
  const items = await menu.locator('a[data-place]:visible').evaluateAll(links => links.map(link => ({
    key: link.dataset.place, href: link.getAttribute('href'),
    name: link.querySelector('strong')?.innerText.trim(),
    description: link.querySelector('small')?.innerText.trim()
  })));
  assert.equal(items.length, 10);
  assert.equal(await menu.locator('.nav-picker:visible').count(), 0, '自定义只保留一个入口');
  for (const key of ['pin', 'desktop-pin']) {
    const options = await menu.locator('[data-' + key + ']').evaluateAll((inputs, attr) =>
      inputs.map(input => input.getAttribute(attr)).sort(), 'data-' + key);
    assert.deepEqual(options, Object.keys(places).filter(k => key === 'pin' || k !== 'calendar').sort(), '固定的日历不再占用桌面自选名额');
  }
  for (const {key, href, name, description} of items) {
    assert.equal(href, places[key], key);
    assert.ok(name && description, key + ' 缺少名称或说明');
    if (key === 'games') assert.equal(name, '一起玩');
    if (key === 'plans') {
      assert.equal(name, '一起计划');
      assert.doesNotMatch(description, /婚/);
    }
  }
  const settings = menu.locator('.more-settings summary');
  assert.equal(await menu.locator('.more-utils').isVisible(), false);
  await settings.click();
  assert.equal(await menu.locator('.more-utils > :visible').count(), 5);
  assert.ok(await menu.locator('.more-utils').evaluate(el => [...el.querySelectorAll('a,button')].every(item =>
    item.querySelector('strong')?.innerText.trim() && item.querySelector('small')?.innerText.trim())), '管理入口需说明用途');
  await settings.click();
  await menu.evaluate(el => { el.scrollTop = 0; });
  return items;
}

// 同页定位不能留下模态层或把标题挡在顶栏后面。不要用 scrollIntoView 帮页面修正滚动位置。
async function followCoupons(tab) {
  await tab.goto('/');
  await tab.locator('.home-pins a[href="/shop#coupons"]').click();
  await tab.waitForURL(places.coupons);
  await tab.goto('/shop');
  await tab.locator('main header a[href="#coupons"]').click();
  await tab.waitForURL(places.coupons);
  await waitClosed(tab);
  await tab.waitForFunction(() => {
    const heading = document.querySelector('#coupons h2');
    if (!heading) return false;
    const box = heading.getBoundingClientRect();
    return box.top >= 0 && box.bottom <= innerHeight &&
      heading.contains(document.elementFromPoint(box.left + box.width / 2, box.top + box.height / 2));
  });
  const menu = await openMore(tab);
  await menu.locator('a[data-place=shop][aria-current]:not([aria-current=false])').waitFor();
  await menu.locator('[data-more-close]').click();
  await waitClosed(tab);
  const calendar = tab.locator(':is(.mobile-dock,.site-nav nav) a[href="/calendar"]:visible');
  await calendar.click();
  await tab.waitForURL(places.calendar);
  assert.equal(await calendar.getAttribute('aria-current'), 'page');
  assert.equal(await tab.locator('#more-places [data-place][aria-current]').count(), 0);
}

// 在真实页面之间连续切换，检查路由、菜单高亮以及返回时是否多出一层。
async function visitPlaces(tab) {
  await tab.goto('/');
  const parents = {weekend:'plans', coupons:'shop', collections:'memories', tree:'memories'};
  for (const [key, path] of Object.entries(places)) {
    const parent = parents[key] || key;
    if (parent === 'calendar') {
      await tab.click('.mobile-dock a[href="/calendar"]');
    } else if (parent === 'memories') {
      await tab.click('.mobile-dock a[href="/memories"]');
      await tab.waitForURL('/memories');
      await tab.click('.mem-more');
      await tab.click('#mem-view-choice a[href="' + path + '"]');
    } else {
      const menu = await openMore(tab);
      await menu.locator('a[data-place="' + parent + '"]').click();
      if (key === 'weekend') await tab.click('main header a[href="/weekend"]');
      if (key === 'coupons') await tab.click('main header a[href="#coupons"]');
    }
    await tab.waitForURL(path);
    await waitClosed(tab);
    assert.ok(await tab.isVisible('main h1'), path + ' 没有页面标题');
    assert.deepEqual(await tab.locator('#more-places [data-place][aria-current]').evaluateAll(
      links => links.map(a => a.dataset.place)), ['memories','calendar'].includes(parent) ? [] : [parent], path + ' 高亮应与实际入口一致');
    if (['memories','calendar'].includes(parent)) {
      assert.ok(await tab.isVisible('.mobile-dock a[href="/' + parent + '"][aria-current]'));
    } else {
      assert.ok(await tab.isVisible('.mobile-more.is-active'));
    }
  }
  await tab.goBack();
  await tab.waitForURL('/memories');
  await waitClosed(tab);
}

async function guestMenu(tab) {
  const menu = await openMore(tab);
  assert.deepEqual((await menu.locator('a[href]').evaluateAll(links => links.map(a => new URL(a.href).pathname))).sort(),
    ['/login', '/shop']);
  assert.ok(await menu.locator('[data-theme-toggle]').isVisible());
  assert.equal(await tab.locator('[data-pin], [data-desktop-pin], [data-nav-edit], .nav-picker, .home-pins, .dock-compose').count(), 0);
  assert.ok([401, 403, 404].includes((await tab.request.get('/api/navigation', {maxRedirects:0})).status()));
  const privateLinks = await tab.locator('a[href]').evaluateAll(links => links.flatMap(a => {
    const { pathname, hash } = new URL(a.href);
    const path = pathname.split('/')[1];
    return ['admin','calendar','memories','games','affinity','cycles','letters','checklist','pacts','habits','weekend','wedding','plans','collections','tree','welcome'].includes(path)
      || pathname.startsWith('/shop/') || hash === '#coupons' ? [pathname + hash] : [];
  }));
  assert.deepEqual(privateLinks, [], '访客页面不应包含双人入口');
  await menu.locator('[data-more-close]').click();
  await waitClosed(tab);
}

async function run() {
  const browser = await engine.launch(engine === webkit ? {} : { args: ['--host-resolver-rules=MAP * ~NOTFOUND, EXCLUDE 127.0.0.1'] });
  try {
    const errors = [];
    const context = await browser.newContext(options);
    context.on('page', page => {
      page.on('pageerror', err => errors.push(err.message));
      page.setDefaultTimeout(6500);
    });
    const page = await context.newPage();
    const shot = async name => {
      if (capture) await page.screenshot({path: capture + '/' + name + '.png', animations: 'disabled'});
    };
    const login = async (tab, idx, url = '/') => {
      await tab.fill('#UserName', users[idx][1]);
      await tab.fill('#Password', users[idx][2]);
      await Promise.all([tab.waitForURL(url), tab.click('.auth-card button[type=submit]')]);
    };
    const resize = async (width, height, tab = page) => {
      await tab.setViewportSize({width, height});
      await tab.evaluate(() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done))));
      assert.ok(await tab.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
        '整页越界 ' + new URL(tab.url()).pathname + ' ' + width);
    };
    const calendar = '/calendar?year=2024&month=2';
    await page.goto(calendar + '&draft=secret');
    assert.equal(new URL(page.url()).searchParams.get('returnUrl'), calendar);
    assert.equal(await page.isChecked('#RememberMe'), false);
    await shot('01-login');
    await login(page, 0, calendar);
    for (const [path, source] of [[calendar, 'calendar'], ['/memories', 'memories'], ['/moments', 'moments'], ['/', 'home']]) {
      await page.goto(path);
      const writeUrl = new URL(await page.getAttribute('.dock-compose','href'), base);
      assert.equal(writeUrl.searchParams.get('from'), source);
      await page.click('.dock-compose');
      await page.waitForURL('**/admin/moments/edit?*');
      assert.equal(await page.locator('.mobile-dock:visible').count(), 0);
      await page.goto(path);
    }
    for (const width of [320,360,390,430,760,761,800,801,1040,1041,1366]) {
      await resize(width, width === 320 ? 568 : 844);
      assert.equal(await page.isVisible('.mobile-dock'), width <= 1040);
      assert.equal(await page.isVisible('.site-nav nav'), width > 1040);
      const items = await page.locator(':is(.mobile-dock,.site-nav nav):visible > :is(a,button):visible').evaluateAll(nodes =>
        nodes.map(n => [n.getAttribute('aria-label') || n.innerText, n.offsetWidth, n.offsetHeight]));
      assert.ok(items.length === (width <= 1040 ? 5 : 7) && items.every(([name,w,h]) =>
        name.trim() && (width > 1040 || (w >= 44 && h >= 44))), '导航 ' + width + ' ' + JSON.stringify(items));
      assert.ok(await page.isVisible((width <= 1040 ? '.nav-actions ' : '.site-nav nav ') + more));
      assert.equal(await page.isVisible('.nav-actions .admin-link'), width > 1040);
      if (width > 1040) {
        assert.deepEqual(await page.locator('.site-nav nav > a:visible').evaluateAll(nodes => nodes.map(a => a.pathname)),
          ['/', '/moments', '/calendar', '/memories', '/anniversaries', '/affinity']);
      } else {
        assert.deepEqual(items.map(([name]) => name.trim()), ['首页', '日记', '写一篇', '日历', '回忆']);
        const button = await page.locator(more).boundingBox();
        assert.ok(button.width >= 44 && button.height >= 44 && button.y < 74, '更多应固定在顶栏');
      }
      if ([320,390,761,1366].includes(width)) await shot('02-home-' + width);
    }
    const desktop = await ownerMenu(page);
    await shot('03-more-desktop');
    await page.click('#more-places [data-more-close]');
    await waitClosed(page);
    await resize(390,844);
    assert.deepEqual(await ownerMenu(page), desktop, '两种导航应提供相同的更多入口');
    const inMenu = selector => page.evaluate(s => document.activeElement.closest(s) !== null,selector);
    await shot('03-more');
    await page.click('[data-nav-edit]');
    await page.waitForSelector('.choose-pins[open]');
    const option = key => page.locator('.choose-pins label:has([data-pin="' + key + '"])').boundingBox();
    const list = await option('checklist'), pact = await option('pacts');
    assert.ok(Math.abs(pact.x - list.x) < 1 && pact.y >= list.y + list.height - 1, '常用入口选择顺序应与菜单一致');
    for (const key of ['checklist', 'plans']) {
      assert.ok(await page.isChecked('[data-pin=' + key + ']'));
      await page.uncheck('[data-pin=' + key + ']');
    }
    await page.check('[data-pin="shop"]');
    await page.check('[data-pin="coupons"]');
    assert.equal(await page.innerText('[data-pin-count]'), '已选 2 / 2');
    assert.ok(await page.isDisabled('[data-pin=habits]'));
    await shot('03-more-pins');
    await page.keyboard.press('Shift+Tab');
    assert.ok(await inMenu('#more-places'));
    await page.goBack();
    await waitClosed(page);
    assert.ok(await inMenu('[data-more-open]'));
    const checkPins = async () => {
      for (const key of ['shop', 'coupons']) {
        assert.ok(await page.isChecked('[data-pin=' + key + ']'), key + ' 未保留勾选');
        assert.ok(await page.isVisible('.home-pins a[href="' + places[key] + '"]'), key + ' 未固定到首页');
      }
    };
    await checkPins();
    await page.reload();
    await checkPins();
    for (const mode of ['light','dark','auto']) {
      await page.click('.site-nav [data-theme-toggle]');
      assert.equal(await page.getAttribute('html','data-theme-mode'),mode);
      if (mode === 'dark') {
        await shot('04-dark');
        await openMore(page);
        await shot('04-more-dark');
        await page.keyboard.press('Escape');
        await waitClosed(page);
        await resize(1366,844);
        await openMore(page);
        await shot('04-more-desktop-dark');
        await page.keyboard.press('Escape');
        await waitClosed(page);
      }
    }
    await followCoupons(page);
    await resize(390,844);
    await followCoupons(page);
    await resize(320,568);
    await page.goto('/');
    await ownerMenu(page);
    await shot('03-more-compact');
    const largePrint = await page.addStyleTag({content:'html {font-size:24px!important}'});
    await checkPactPosition(page.locator('#more-places'));
    assert.ok(await page.locator('#more-places').evaluate(menu =>
      menu.scrollWidth <= menu.clientWidth + 1 && [...menu.querySelectorAll('.more-grid a')].every(link =>
        link.clientHeight >= 44 && link.scrollWidth <= link.clientWidth + 1 &&
        link.querySelector('small').getBoundingClientRect().bottom <= link.getBoundingClientRect().bottom + 1)),
      '320 像素宽、大号文字下说明要完整换行，每项都能点击');
    await shot('03-more-large');
    await largePrint.evaluate(style => style.remove());
    const settings = page.locator('#more-places .more-settings summary');
    await settings.focus();
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => {
      const last = document.querySelector('#more-places .more-utils > :last-child').getBoundingClientRect();
      return last.height >= 44 && last.bottom <= innerHeight;
    });
    await page.keyboard.press('Tab');
    assert.ok(await inMenu('.more-utils'), '展开设置后可用键盘进入');
    await page.keyboard.press('Escape');
    await waitClosed(page);
    await visitPlaces(page);
    await page.goto('/memories');
    await page.click('.mem-more');
    assert.equal(await page.locator('#mem-view-choice a small:visible').count(), 5);
    await shot('03-memory-views');
    await page.click('#mem-view-choice a[href="/memories/today"]');
    await page.waitForURL('/memories/today');
    await page.goBack();
    await page.waitForURL('/memories');
    await page.waitForSelector('#mem-view-choice', {state:'hidden'});
    await waitClosed(page);
    await page.goto('/');
    await resize(667,320);
    await openMore(page);
    await page.click('#more-places .more-settings summary');
    await page.locator('#more-places [data-theme-toggle]').scrollIntoViewIfNeeded();
    await page.keyboard.press('Escape');
    await waitClosed(page);
    await page.goto('/admin/notifications');
    await resize(1280,844);
    const sidebar = page.locator('.admin-side nav');
    const adminGroups = ['内容','互动','管理'];
    assert.deepEqual(await sidebar.locator('h2').allInnerTexts(), adminGroups);
    const adminLinks = await sidebar.locator('a').evaluateAll(nodes => nodes.map(a => [a.pathname, a.querySelector('small')?.textContent]));
    assert.equal(adminLinks.length, 15);
    assert.ok(['/admin/skins','/admin/stickers'].every(path => adminLinks.some(([url]) => url === path)));
    assert.ok(adminLinks.every(([,hint]) => hint));
    await shot('05-admin-desktop');
    await resize(320,568);
    await page.click('[data-sheet-open]');
    await page.waitForSelector('.admin-sheet.is-open');
    assert.ok(await inMenu('.admin-sheet-card'));
    assert.equal(await page.locator('.admin-sheet-links a').count(),17);
    assert.deepEqual(await page.locator('.admin-sheet h2.sheet-group').allInnerTexts(), adminGroups);
    assert.deepEqual(await page.locator('.admin-sheet-links:not(.sheet-end) a').evaluateAll(nodes =>
      nodes.map(a => [a.pathname, a.querySelector('small')?.textContent])), adminLinks);
    await shot('05-admin');
    await page.locator('.admin-sheet-dismiss').click();
    await page.waitForFunction(() => !history.state?.storyLayer);
    assert.ok(await inMenu('[data-sheet-open]'));
    await page.click('.install-help summary');
    await shot('06-notify');
    if (engine === chromium) {
      await page.evaluate(() => navigator.serviceWorker.ready.then(() => true));
      await context.setOffline(true);
      const offline = await page.goto('/moments');
      assert.equal(offline.status(),503);
      assert.equal(offline.headers()['cache-control'], 'no-store');
      assert.equal(await page.textContent('h1'),'暂时无法连接');
      await context.setOffline(false);
      await page.click('a');
      await page.waitForSelector('.mobile-dock');
      assert.deepEqual(await page.evaluate(() => caches.keys()), []);
    }
    await page.goto('/admin/moments/edit');
    const title = page.locator('input[name="Input.Title"]');
    await title.fill('保持本页');
    if (engine === chromium) {
      await page.evaluate(() => navigator.serviceWorker.dispatchEvent(new MessageEvent('message', {
        data: {type:'story-notice',target:'/notice/test',force:true}
      })));
      await page.click('.net-note button');
    }
    assert.equal(await title.inputValue(), '保持本页');
    const second = await context.newPage();
    await second.goto('/logout');
    await page.waitForSelector('.session-screen[open]');
    assert.ok(!await title.isVisible());
    await login(second, 1);
    await page.waitForSelector('.session-screen[open] a[href="/"]');
    assert.ok(!await title.isVisible());
    await second.goto('/logout');
    await login(second, 0);
    await title.waitFor({state:'visible'});
    assert.equal(await title.inputValue(), '保持本页');
    await page.close();
    await second.goto('/admin/settings');
    await second.click('.site-privacy button');
    await second.waitForSelector('.admin-dialog-actions [data-dialog-cancel]:focus');
    await second.click('[data-dialog-ok]');
    await second.waitForSelector('.site-privacy button:disabled');
    const partner = await browser.newPage(options);
    await partner.goto('/login');
    await login(partner, 1);
    await partner.goto('/admin/settings');
    await partner.click('.site-privacy button');
    await partner.click('[data-dialog-ok]');
    await partner.waitForSelector('.site-privacy [name=makePrivate][value=true]', {state:'attached'});
    const guest = await browser.newPage(options);
    await guest.goto('/');
    const defaultHeading = '两个人的小宇宙';
    assert.equal(await guest.textContent('.home-hero h1'), defaultHeading);
    const usesHandwriting = (tab, selector) => tab.locator(selector).first().evaluate(
      el => getComputedStyle(el).fontFamily.includes('DFGirl'));
    assert.equal(await usesHandwriting(guest,'.brand-name'), false);
    assert.equal(await usesHandwriting(guest,'.together-letter span'), false);
    assert.equal(await guest.locator(handwritingStyle).count(), 0);
    assert.equal((await guest.request.get('/private/fonts/heart.woff2', {maxRedirects:0})).status(),404);
    assert.equal((await second.request.get('/private/fonts/heart.woff2', {maxRedirects:0})).status(), hasFonts ? 200 : 404);
    assert.equal(await guest.locator('.mobile-dock > *').count(),4);
    await guestMenu(guest);
    await resize(1366,844,guest);
    await guestMenu(guest);
    const denied = await guest.request.get('/memories?year=2025&token=private', {maxRedirects:0});
    assert.equal(denied.status(),302);
    const target = new URL(denied.headers().location, base);
    assert.equal(target.pathname, '/login');
    assert.equal(target.searchParams.get('returnUrl'), '/memories?year=2025');
    await guest.goto('/admin/moments/edit');
    assert.ok(new URL(guest.url()).pathname === '/login');
    const brand = second.locator('.site-nav .logo .brand-name');
    const shortName = '两个人的小窝';
    const heading = '小川和初初的家';
    const letter = '遇见你以后，连平凡的日子也开始闪闪发光。';
    const loadedFonts = () => second.evaluate(async () => {
      await document.fonts.ready;
      return [...document.fonts].filter(face => face.status === 'loaded').map(face => face.family);
    });
    const saveSiteTitle = async (name, description) => {
      await second.goto('/admin/settings');
      await second.fill('#Input_SiteTitle', name);
      await second.fill('#Input_SiteDescription', description);
      await second.fill('#Input_LoveLetters', name === shortName ? letter : letter.repeat(3));
      await Promise.all([second.waitForEvent('load'), second.click('[data-settings-form] button[type=submit]')]);
      await second.waitForSelector('.admin-flash');
      assert.equal(await second.inputValue('#Input_SiteTitle'), name);
      const expected = description.trim() || defaultHeading;
      assert.equal(await second.inputValue('#Input_SiteDescription'), expected);
      assert.deepEqual(await second.locator('.logo .brand-name').allTextContents(), [name, name]);
      assert.equal(await second.locator(handwritingStyle).count(), hasFonts ? 1 : 0);
      assert.equal((await loadedFonts()).includes('DFGirl'), hasFonts);
      for (const width of [320,350,390,1280]) {
        await resize(width,844,second);
        const logo = second.locator('.logo:visible .brand-name');
        assert.ok(await logo.isVisible(), '后台站名不可见 ' + width);
        const rect = await logo.boundingBox();
        const bar = await second.locator('.admin-bar-nav').boundingBox();
        if (bar) assert.ok(rect.x + rect.width <= bar.x, '站名遮挡后台导航 ' + width);
        if (name === shortName) {
          assert.ok(await logo.evaluate(el => el.scrollWidth <= el.clientWidth && el.scrollHeight <= el.clientHeight),
            '后台短站名应完整显示 ' + width);
          if (capture && width < 400) await second.locator('.admin-bar').screenshot({path: capture + '/admin-title-' + width + '.png'});
        }
      }
      await second.goto('/');
      assert.equal(await second.textContent('.home-hero h1'), expected);
      assert.equal(await second.locator('.home-hero h1 img').count(), 0, '站点描述只以文字显示');
      await guest.goto('/');
      assert.equal(await guest.textContent('.home-hero h1'), expected);
      const fonts = await loadedFonts();
      assert.equal(await second.locator(handwritingStyle).count(), hasFonts ? 1 : 0);
      assert.equal(fonts.includes('DFGirl'), hasFonts);
      assert.equal(fonts.includes('DFGirlExtra'), hasFonts && name !== shortName, '按需加载自定义站名的扩展字');
      assert.ok(await usesHandwriting(second,'.site-nav .brand-name'));
      assert.equal(await usesHandwriting(second,'.together-letter span'), name === shortName);
      assert.equal(await usesHandwriting(second,'.home-hero h1'), false);
      assert.equal(await usesHandwriting(second,'.subtitle'), false);
      assert.equal(await brand.textContent(), name);
      assert.equal(await second.getAttribute('.site-nav .logo','title'), name);
      assert.equal(await second.textContent('.site-footer .logo .brand-name'), name);
    };
    await saveSiteTitle(shortName, heading);
    for (const width of [320,390,761,1041,1141,1366]) {
      await resize(width,844,second);
      assert.ok(await brand.evaluate(el => el.scrollWidth <= el.clientWidth), '短站名应完整显示 ' + width);
      if (capture) await second.screenshot({path: capture + '/site-title-' + width + '.png', animations:'disabled'});
    }
    await saveSiteTitle('栀' + shortName.repeat(2).slice(1) + 'Together'.repeat(6), '想把每一个平常的日子，都留在这里。');
    for (const width of [320,390,760,761,820,1040,1041,1141,1280,1440]) {
      await resize(width,844,second);
      assert.ok(await brand.isVisible(), '站名不可见 ' + width);
      const rect = await brand.boundingBox();
      assert.ok(rect.x >= 0 && rect.x + rect.width <= width, '站名越界 ' + width);
      for (const selector of ['.site-nav nav', '.mobile-dock', '.site-nav .nav-actions']) {
        const control = await second.locator(selector).boundingBox();
        if (!control || control.y >= rect.y + rect.height || control.y + control.height <= rect.y) continue;
        assert.ok(rect.x + rect.width <= control.x, '站名遮挡 ' + selector + ' ' + width);
      }
      if (width > 1040) {
        const nav = await second.locator('.site-nav nav').boundingBox();
        const button = await second.locator(more).boundingBox();
        const actions = await second.locator('.site-nav .nav-actions').boundingBox();
        assert.ok(button.width && button.x >= nav.x && button.x + button.width <= actions.x + 1 &&
          nav.x + nav.width <= actions.x + 1, '长站名时更多按钮与右侧操作区重叠 ' + width);
        if (capture && [1041,1280].includes(width)) await second.locator('.site-nav').screenshot({
          path: capture + '/site-title-long-' + width + '.png', animations:'disabled'
        });
      }
    }
    for (const description of ['我们 & <img> 🍰', '约'.repeat(120), 'Together'.repeat(15), '']) {
      await saveSiteTitle(shortName, description);
      for (const width of [320,390,1366]) {
        await resize(width,844,second);
        assert.ok(await second.locator('.home-hero h1').evaluate(el =>
          el.scrollWidth <= el.clientWidth + 1 && el.scrollHeight <= el.clientHeight + 1), '首页标题被截断 ' + width);
      }
    }
    assert.deepEqual(errors,[]);
    console.log(engine.name(), 'navigation, privacy, browser history, session switching and site title passed');
  } finally { await browser.close(); }
}
run().catch(error => {console.error(error); process.exitCode=1;});
