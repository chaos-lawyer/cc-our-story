// 仅连接 run.sh 为本组启动的空站点。每个页面使用独立的 Cookie。
const assert = require('node:assert/strict');
const fs = require('node:fs');
const { chromium, webkit } = require('playwright-core');
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.match(origin, /^http:\/\/127\.0\.0\.1:\d+$/);
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const credentials = [...fs.readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8')
  .matchAll(/登录名 (\w+)，初始口令 (\S+)/g)];
const submit = (page, panel) => Promise.all([
  page.waitForEvent('load'), page.locator(panel + ' button[type=submit]').click()
]);
async function login(page, name, password, remember = false) {
  await page.goto('/login');
  await page.fill('#UserName', name);
  await page.fill('#Password', password);
  if (remember) await page.check('#RememberMe');
  await submit(page, '.auth-card');
}
async function account(page) {
  await page.goto('/admin/account');
  assert.equal(new URL(page.url()).pathname, '/admin/account');
  assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1));
}
async function run() {
  const browser = await engine.launch();
  const errors = [];
  async function device(name, remember, width) {
    const page = await browser.newPage({baseURL: origin, viewport: {width, height: 844},
      isMobile: width < 800, hasTouch: true, serviceWorkers: 'block', reducedMotion: 'reduce'});
    page.setDefaultTimeout(8000);
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/*', route => new URL(route.request().url()).origin === origin
      ? route.continue() : route.abort());
    await login(page, name, credentials.find(user => user[1] === name)[2], remember);
    await account(page);
    return page;
  }
  const nickname = '[name=Nickname]';
  const newName = '[name=NewUserName]';
  const password = '[name=CurrentPassword]';
  try {
    const boy = await device('boy', false, 320), otherBoy = await device('boy', true, 1280);
    const girl = await device('girl', true, 390), otherGirl = await device('girl', false, 768);
    const shots = process.env.OURSTORY_TEST_SHOTS;
    if (shots) {
      fs.mkdirSync(shots, {recursive:true});
      await boy.screenshot({path:shots+'/account-mobile.png'});
      await otherBoy.screenshot({path:shots+'/account-desktop.png'});
    }
    await otherBoy.goto('/admin/settings');
    assert.equal(await otherBoy.locator('[name="Input.BoyName"], [name="Input.GirlName"]').count(), 0);
    await otherBoy.locator('a[href="/admin/account#nickname"]').waitFor();
    await boy.fill(nickname,'   ');
    await submit(boy, '#nickname');
    await boy.locator('#nickname [role=alert]').waitFor();

    for (const [me, nick, role] of [[boy,'星 河','Girl'], [girl,'小雨','Boy']]) {
      // 额外伪造的对方角色和 ID 不能改变表单的操作对象。
      await me.locator('#nickname form').evaluate((form, target) => {
        for (const [name,value] of Object.entries({role:target, id:target==='Boy'?'1':'2'}))
          form.insertAdjacentHTML('beforeend','<input type="hidden" name="'+name+'" value="'+value+'">');
      }, role);
      await me.fill(nickname,' '+nick+' ');
      await submit(me, '#nickname');
      assert.equal(await me.inputValue(nickname),nick);
      assert.match(await me.innerText('.admin-flash'), /昵称已更新/);
    }
    // 模拟修改昵称前就打开的旧版站点设置页。
    await otherBoy.locator('[data-settings-form]').evaluate(form => {
      form.insertAdjacentHTML('beforeend','<input type="hidden" name="Input.BoyName" value="old1"><input type="hidden" name="Input.GirlName" value="old2">');
    });
    await otherBoy.fill('#Input_SiteTitle', '测试站点');
    await submit(otherBoy,'[data-settings-form]');
    assert.equal(await otherBoy.inputValue('#Input_SiteTitle'),'测试站点');
    for (const page of [otherBoy, otherGirl]) {
      await page.goto('/');
      const home = await page.innerText('body');
      assert.ok(home.includes('星 河') && home.includes('小雨'));
      await account(page);
    }

    const boyPassword = credentials.find(u=>u[1]==='boy')[2];
    for (const [name, current, message] of [['新名字', 'wrong-password', /口令不对/],
      ['GIRL',boyPassword,/已被使用/],[' bOy ',boyPassword,/相同/],['a b',boyPassword,/空白/]]) {
      await boy.fill(newName, name);
      await boy.fill(password,current);
      await submit(boy,'#username');
      assert.match(await boy.innerText('#username [role=alert]'),message);
      assert.equal(await boy.inputValue(password),'');
      assert.ok(!(await boy.content()).includes(current));
      await account(otherBoy);
    }

    for (const [me, second, partner, old, next, nick] of [
      [boy,otherBoy,girl,'boy','星河-A','星 河'], [girl,otherGirl,boy,'girl','雨点_B','小雨']
    ]) {
      const current = credentials.find(user => user[1] === old)[2];
      await me.locator('#username form').evaluate((form,id) => {
        form.insertAdjacentHTML('beforeend','<input type="hidden" name="userId" value="'+id+'">');
      },old==='boy'?'2':'1');
      await me.fill(newName, next);
      await me.fill(password, current);
      await submit(me,'#username');
      assert.equal(new URL(me.url()).pathname,'/login');
      assert.match(await me.innerText('.auth-card'),/所有设备上的旧登录已失效/);
      await second.goto('/admin/account');
      assert.equal(new URL(second.url()).pathname,'/login');
      await account(partner);
      await login(second,old,current);
      await second.locator('.auth-error').waitFor();
      await login(me,next,current);
      await account(me);
      assert.equal(await me.innerText('#username strong'),next);
      assert.equal(await me.inputValue(nickname),nick);
    }

    // 既有口令表单仍独立校验、保存，且不会把口令回填到页面。
    await girl.fill('#Password_CurrentPassword',credentials.find(u=>u[1]==='girl')[2]);
    await girl.fill('#Password_NewPassword','isolated-new-2026');
    await girl.fill('#Password_ConfirmPassword','isolated-new-2026');
    await submit(girl,'#password');
    assert.equal(new URL(girl.url()).pathname,'/login');
    await login(girl,'雨点_B','isolated-new-2026');
    await account(girl);
    await account(boy);
    assert.deepEqual(errors,[]);
    console.log('Account forms, per-owner nicknames and login names, session revocation and password change passed');
  } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode=1; });
