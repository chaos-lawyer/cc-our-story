// run.sh 为这一组用例创建独立的虚构小窝。列表、定位、写信和预览都不能代替拆信。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');

async function send(page, text) {
  await page.goto('/letters');
  await page.fill('#Text', text);
  await submit(page, '[data-send]');
  return (await page.getAttribute('article:first-of-type', 'id')).slice('note-'.length);
}

async function run() {
  const browser = await engine.launch();
  try {
    const boy = await open(browser, 'boy');
    const girl = await open(browser, 'girl');
    const first = await send(boy, '那天你偷偷录下的海浪声，今晚一起听好吗？');
    const next = await send(boy, '婚纱店说可以带妈妈一起去，你问问她哪天有空？');
    await girl.goto('/letters');
    assert.doesNotMatch(await girl.content(), /海浪声|婚纱店/);
    assert.equal(await girl.locator('[data-unseal]').count(), 2);
    await fit(girl, 'letters-closed');
    await girl.goto('/letters?view=unread#inbox');
    assert.equal(await girl.locator('[data-unseal]').count(), 2);
    assert.equal((await girl.request.get('/letters?reply=' + first)).status(), 404);
    const focus = '/letters?focus=' + first + '#note-' + first;
    await girl.goto(focus);
    assert.doesNotMatch(await girl.content(), /海浪声|婚纱店/);
    await submit(girl, 'article:target [data-unseal]');
    assert.match(await girl.innerText('article:target'), /海浪声/);
    assert.doesNotMatch(await girl.content(), /婚纱店/);
    assert.equal(await girl.locator('[data-unseal]').count(), 1);
    await fit(girl, 'letters-open');
    await submit(girl, 'article:target [data-later]');
    assert.equal(await girl.innerText('article:target [data-later]'), '取消晚点回');
    await boy.goto('/letters?view=later#inbox');
    assert.equal(await boy.locator('article').count(), 0);
    await boy.goto(focus);
    assert.equal(await boy.locator('article:target [data-later]').count(), 0);
    assert.doesNotMatch(await boy.innerText('article:target'), /晚点回/);
    await girl.goto('/letters?view=later#inbox');
    assert.equal(await girl.locator('article').count(), 1);
    await fit(girl, 'letters-later');
    await submit(girl, '[data-later]');
    assert.equal(await girl.innerText('article:target [data-later]'), '晚点回');
    await submit(girl, 'article:target [data-later]');
    await girl.click('article:target [data-miss-reply]');
    await girl.waitForURL(url => url.searchParams.get('reply') === first && url.hash === '#write');
    assert.equal(await girl.inputValue('#Text'), '我也想你');
    assert.match(await girl.innerText('#write blockquote'), /海浪声/);
    await boy.goto('/letters');
    assert.equal(await boy.locator('article').count(), 2, '预填不应代替寄出');
    await girl.fill('#Text', '我也想你，晚点一起听。');
    await submit(girl, '[data-send]');
    await girl.goto('/letters?view=later');
    assert.equal(await girl.locator('article').count(), 0);
    await boy.goto('/letters');
    assert.equal(await boy.locator('[data-unseal]').count(), 1);
    await submit(boy, 'article:first-of-type [data-unseal]');
    assert.match(await boy.innerText('article:target'), /晚点一起听/);

    // 让第二封落到下一页，分别验证未拆筛选、翻页、首页直达和单封拆信。
    const token = await boy.inputValue('[data-letter] [name=__RequestVerificationToken]');
    for (let i = 1; i <= 30; i++) {
      const response = await boy.request.post('/letters', {
        form: { action: 'send', Text: '新来信 ' + i, __RequestVerificationToken: token }, maxRedirects: 0
      });
      assert.equal(response.status(), 302);
    }
    await girl.goto('/letters?view=unread#inbox');
    assert.equal(await girl.locator('[data-unseal]').count(), 30);
    assert.match(await girl.innerText('[href*="view=unread"]'), /31/);
    await girl.click('nav a[href*="batch=1"]');
    await girl.waitForURL(url => url.searchParams.get('batch') === '1');
    assert.equal(await girl.getAttribute('article [data-unseal]', 'value'), next);
    await girl.goto('/letters?focus=' + next + '#note-' + next);
    assert.doesNotMatch(await girl.content(), /婚纱店/);
    await submit(girl, 'article:target [data-unseal]');
    assert.match(await girl.innerText('article:target'), /婚纱店/);
    await girl.goto('/letters?view=unread');
    assert.equal(await girl.locator('[data-unseal]').count(), 30);
    assert.equal(await girl.locator('nav a[href*="batch=1"]').count(), 0);
    // 回信先封存、再撤回都不能清掉提醒，亲手寄出后才清除。
    await girl.goto('/letters?focus=' + next + '#note-' + next);
    await submit(girl, 'article:target [data-later]');
    for (const action of ['withdraw', 'deliver']) {
      await girl.goto('/letters?reply=' + next + '#write');
      await girl.fill('#Text', '留给今天傍晚的信');
      await girl.click('#write summary');
      await girl.fill('#OpenOn', await girl.getAttribute('#OpenOn', 'min'));
      await submit(girl, '#write button[value=seal]');
      const later = '.letter-filters [href*="view=later"]';
      assert.match(await girl.innerText(later), /1/);
      if (action === 'withdraw') await girl.click('section[id^=sealed-] summary');
      await submit(girl, 'section[id^=sealed-] button[value=' + action + ']');
      assert.match(await girl.innerText(later), action === 'withdraw' ? /1/ : /0/);
    }
    assert.deepEqual(errors, []);
    console.log(engine.name(), 'single-letter opening, private follow-up, editable reply and cross-page focus passed');
  } finally {
    await browser.close();
  }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
