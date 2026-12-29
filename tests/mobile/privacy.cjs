// The test server was seeded with two independent synthetic owners. No request goes to a real NAS.
const { chromium, webkit } = require('playwright-core');
const { readFileSync } = require('node:fs');
const assert = require('node:assert/strict');
const origin = new URL(process.env.OURSTORY_TEST_URL).origin;
assert.ok(/^http:\/\/127\.0\.0\.1:\d+$/.test(origin));
const users = [...readFileSync(process.env.OURSTORY_TEST_LOG, 'utf8').matchAll(/登录名 (\w+)，初始口令 (\S+)/g)];
const engine = process.env.OURSTORY_TEST_ENGINE === 'webkit' ? webkit : chromium;
const story = '/moments/story-0', attachment = '/uploads/example.png', secret = '保留在日记里的正文';

async function run() {
  const browser = await engine.launch();
  const errors = [];
  const tab = async name => {
    const page = await browser.newPage({baseURL:origin, viewport:{width:390,height:844}, isMobile:true,
      hasTouch:true,serviceWorkers:'block',reducedMotion:'reduce'});
    page.setDefaultTimeout(7500);
    page.on('pageerror', e => errors.push(e.message));
    await page.route('**/*', route => {
      const url = new URL(route.request().url());
      if (url.origin !== origin) return route.abort();
      if (url.pathname.startsWith('/private/photos/')) return route.fulfill({status:404});
      return route.continue();
    });
    if (name) {
      const user = users.find(entry=>entry[1] === name);
      await page.goto('/login');
      await page.fill('#UserName',user[1]);
      await page.fill('#Password',user[2]);
      await page.click('.auth-card button');
      await page.waitForURL('/');
    }
    return page;
  };
  try {
    const boy = await tab('boy'), girl = await tab('girl'), guest = await tab();
    const edit = async () => {
      await boy.goto('/admin/moments');
      const row = boy.locator('.admin-moment-item').filter({hasText:'一起散步的日子 0'});
      await row.locator('[title="编辑文章"]').click();
      await boy.waitForSelector('[data-moment-editor].write-ready');
    };
    const update = async password => {
      await boy.click('[data-next]');
      await boy.fill('#Input_Password',password);
      await boy.click('[data-confirm-write]');
      await boy.waitForSelector('[data-receipt]');
    };
    await edit();
    const ref = (await boy.inputValue('#Input_Content')).match(/\/private\/photos\/[a-f0-9]{32}/)[0];
    const denied = async page => {
      // APIRequestContext bypasses the page interception. These are real application responses.
      for (const variant of ['','/cover','/preview','/original']) {
        const response = await page.request.get(ref+variant,{maxRedirects:0});
        assert.equal(response.status(),404);
        assert.match(response.headers()['cache-control'],/no-store/);
      }
    };
    const editor = boy.url();
    await boy.fill('#Input_Content',secret + '\n\n![旧附件](' + attachment + ')\n\n' + await boy.inputValue('#Input_Content'));
    await update('1314');
    await guest.goto(story);
    assert.equal(new URL(guest.url()).pathname,'/login');
    assert.equal((await guest.request.get(attachment)).status(),404);
    await denied(guest);
    for (const owner of [boy,girl]) {
      const body = await (await owner.request.get(story)).text();
      assert.ok(body.includes(secret) && body.includes(ref));
      assert.equal((await owner.request.get(attachment)).status(),200);
    }
    const partnerEdit = await girl.request.get(editor,{maxRedirects:0});
    assert.equal(partnerEdit.status(),302);
    assert.equal(partnerEdit.headers().location,story);
    await boy.goto('/admin/settings');
    await boy.click('.site-privacy button');
    await boy.click('[data-dialog-ok]');
    await boy.waitForSelector('[name=makePrivate][value=true]',{state:'attached'});
    await guest.goto(story);
    assert.ok(!(await guest.content()).includes(secret));
    assert.equal((await guest.request.get(attachment)).status(),200);
    await denied(guest);
    await guest.fill('[name=protectPassword]','1314');
    await guest.click('.protected [type=submit]');
    await guest.getByText(secret,{exact:false}).first().waitFor();
    assert.ok(!(await guest.content()).includes(ref));
    await denied(guest);
    await edit();
    await update('');
    const anonymous = await tab();
    const html = await (await anonymous.request.get(story)).text();
    assert.ok(html.includes(secret) && !html.includes(ref));
    await denied(anonymous);
    await edit();
    await boy.click('[data-action=more]');
    await boy.click('[data-withdraw]');
    await boy.click('[data-confirm-write]');
    await boy.waitForURL('**/admin/moments?filter=drafts');
    for (const viewer of [guest,girl]) {
      assert.equal((await viewer.request.get(story)).status(),404);
      await denied(viewer);
    }
    assert.deepEqual(errors,[]);
    console.log('Private site, visitor password, both owners, legacy attachments, photo variants and withdrawal passed');
  } finally { await browser.close(); }
}
run().catch(err => {console.error(err);process.exitCode=1;});
