// 仅使用 run.sh 的临时站点和伪凭证。对所有天气接口请求均在浏览器内响应。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');
const { generateKeyPairSync } = require('node:crypto');
const editor = '/admin/moments/edit';
const account = '/admin/account#weather';
const saveChoices = '#weather button[type=submit]';
const toggleWeather = '[data-weather-switch] button[type=submit]';
const settings = '/admin/settings#weather';
const credentials = '[data-weather-credentials]';
const fields = ['apiHost', 'developerId', 'projectId', 'keyId', 'privateKey'];
const attributions = ['https://developer.qweather.com/attribution.html', '天气来源 <b>模拟</b>'];

async function checkCredentials(page, source) {
  assert.equal(await page.getAttribute('#weather', 'data-credential-source'), source);
  assert.match(await page.innerText('#weather'), /已配置 JWT 凭证/);
  const forbidden = /mobiletest|QDEMO12345|fakeweather|QTEST12345|fakeProject|fakeKey|-----BEGIN (PRIVATE|PUBLIC) KEY-----|MC4CAQAwBQYDK2Vw/;
  assert.ok(!forbidden.test(await page.content()), '页面不能包含部署凭证、后台凭证或失败时的输入');
  assert.ok(!forbidden.test(decodeURIComponent(page.url())), '凭证不能出现在 URL 中');
  for (const name of fields) {
    assert.equal(await page.inputValue(credentials + ' [name=' + name + ']'), '');
  }
}

async function expandCredentials(page) {
  const details = page.locator('details[data-credential-editor]');
  if (!(await details.evaluate(el => el.open))) await details.locator('summary').first().click();
}

async function saveCredentials(page, overrides = {}) {
  await expandCredentials(page);
  const form = page.locator(credentials);
  const values = {
    apiHost: 'fakeweather.xy.qweatherapi.com', developerId: 'QTEST12345', projectId: 'fakeProject', keyId: 'fakeKey',
    privateKey: generateKeyPairSync('ed25519').privateKey.export({ type: 'pkcs8', format: 'pem' }), ...overrides
  };
  for (const name of fields) await form.locator('[name=' + name + ']').fill(values[name]);
  await submit(page, credentials + ' button[value=save]');
}

async function credentialFlow(girl, boy) {
  await girl.goto(settings);
  await checkCredentials(girl, 'deployment');
  await expandCredentials(girl);
  await fit(girl, 'weather-credentials');
  await saveCredentials(girl, { apiHost: 'fakeweather.qweatherapi.com.invalid' });
  assert.match(await girl.innerText('.weather-feedback'), /原配置未更改/);
  await checkCredentials(girl, 'deployment');
  await saveCredentials(girl, { privateKey: generateKeyPairSync('ed25519').publicKey.export({ type: 'spki', format: 'pem' }) });
  assert.match(await girl.innerText('.weather-feedback'), /原配置未更改/);
  await checkCredentials(girl, 'deployment');
  await saveCredentials(girl);
  await checkCredentials(girl, 'admin');
  await boy.goto(settings);
  await checkCredentials(boy, 'admin');
  await saveCredentials(boy, { keyId: 'fakeKeyTwo' });
  assert.match(await boy.innerText('.weather-feedback'), /已保存/);
  await checkCredentials(boy, 'admin');
  await girl.reload();
  await checkCredentials(girl, 'admin');
  await expandCredentials(girl);
  await girl.check(credentials + ' [name=confirmClear]');
  await submit(girl, credentials + ' button[value=clear]');
  await checkCredentials(girl, 'deployment');
  await boy.reload();
  await checkCredentials(boy, 'deployment');
  assert.match(await girl.innerText('#weather'), /请求 0 次/);
}

async function run() {
  const browser = await engine.launch();
  try {
    const girl = await open(browser, 'girl'), boy = await open(browser, 'boy'), guest = await open(browser);
    const queries = [];
    let effect = 'rain', wait;
    for (const page of [girl, boy, guest]) {
      await page.route('**/api/weather*', async route => {
        const request = route.request();
        assert.equal(new URL(request.url()).search, '');
        assert.equal(request.method(), 'POST');
        assert.ok(request.headers().requestverificationtoken);
        const data = request.postDataJSON();
        queries.push(data);
        if (data.purpose === 'date') return route.abort();
        if (wait) await wait;
        const json = data.purpose === 'home' ?
          { viewer: data.viewer, effect, strength: 3, validFor: 300 } :
          { viewer: data.viewer, today: data.day, city: data.city || '太原', label: '雪', description: '小雪',
            celsius: -1.5, time: '17:58', validFor: 300 };
        await route.fulfill({ json: { ...json, attributions } }).catch(() => {});
      });
    }
    assert.ok([401, 403, 404].includes((await guest.request.post('/api/weather', { data: {} })).status()));
    assert.equal((await girl.request.post('/api/weather', { data: {} })).status(), 403);
    await girl.goto(editor);
    assert.equal(await girl.locator('[data-weather-diary]').count(), 0);
    await credentialFlow(girl, boy);
    await submit(girl, toggleWeather);
    assert.match(await girl.innerText('#weather'), /已开启/);
    await girl.goto(account);
    await girl.selectOption('#weather [name=city]', '太原');
    await girl.check('#weather [name=suggest]');
    await girl.check('#weather [name=effects]');
    await submit(girl, saveChoices);
    assert.equal(await girl.inputValue('#weather [name=city]'), '太原');
    await fit(girl, 'weather-account');
    await boy.goto(account);
    assert.equal(await boy.inputValue('#weather [name=city]'), '');
    await boy.selectOption('#weather [name=city]', 'custom');
    await boy.click('#weather summary');
    await boy.fill('#weather [name=customName]', '某区');
    await boy.fill('#weather [name=longitude]', '112.5637');
    await boy.fill('#weather [name=latitude]', '37.8778');
    await submit(boy, saveChoices);
    assert.equal(await boy.inputValue('#weather [name=longitude]'), '112.56');
    assert.equal(await boy.inputValue('#weather [name=latitude]'), '37.88');
    assert.equal(await boy.inputValue('#weather [name=city]'), 'custom');
    await boy.goto(editor);
    assert.equal(await boy.locator('[data-weather-diary]').count(), 0);
    await girl.goto(editor + '?from=calendar&date=2024-01-19');
    await girl.waitForSelector('.write-ready');
    assert.equal(await girl.isVisible('[data-weather-diary]'), false);
    assert.equal(queries.length, 0);
    await girl.goto(editor);
    await girl.waitForSelector('[data-weather-use]');
    assert.match(await girl.innerText('[data-weather-result]'), /太原.*小雪.*-1.5°C.*记为雪.*和风天气/);
    assert.ok((await girl.innerText('[data-weather-result]')).endsWith(attributions.join(' · ')));
    assert.equal(await girl.locator('[data-weather-result] b').count(), 0);
    assert.equal(await girl.inputValue('#Input_Weather'), '');
    await girl.click('[data-weather-diary] summary');
    await girl.selectOption('[data-weather-city]', '上海');
    await girl.click('[data-weather-query]');
    await girl.waitForFunction(() => document.querySelector('[data-weather-result]').textContent.includes('上海'));
    await fit(girl, 'weather-diary');
    await girl.click('[data-weather-use]');
    assert.equal(await girl.inputValue('#Input_Weather'), '雪');
    assert.equal(await girl.inputValue('#Input_Location'), '');
    const today = await girl.inputValue('#Input_MomentDate');
    await girl.fill('#Input_MomentDate', '2024-01-20');
    await girl.waitForSelector('[data-weather-notice]');
    assert.equal(await girl.inputValue('#Input_Weather'), '雪');
    await girl.click('[data-weather-clear]');
    assert.equal(await girl.inputValue('#Input_Weather'), '');
    await girl.fill('#Input_MomentDate', today);
    await girl.waitForSelector('[data-weather-use]');
    await girl.evaluate(() => Object.defineProperty(navigator, 'geolocation', {
      configurable: true, value: { getCurrentPosition: (_, reject) => reject() }
    }));
    await girl.click('[data-weather-locate]');
    assert.match(await girl.innerText('[data-weather-result]'), /无法定位/);
    await girl.evaluate(() => Object.defineProperty(navigator, 'geolocation', {
      value: { getCurrentPosition: resolve => resolve({ coords: { longitude: 123.456789, latitude: 34.123456 } }) }
    }));
    await girl.click('[data-weather-locate]');
    await girl.waitForSelector('[data-weather-use]');
    assert.equal(queries.at(-1).longitude, 123.46);
    assert.equal(queries.at(-1).latitude, 34.12);
    let release;
    wait = new Promise(resolve => { release = resolve; });
    const request = girl.waitForRequest('**/api/weather');
    await girl.click('[data-weather-query]');
    await request;
    await girl.selectOption('#Input_Weather', '晴');
    release();
    wait = null;
    await girl.fill('#Input_Title', '晴天');
    await girl.fill('#Input_Content', '雨过天晴');
    await girl.locator('#Input_Content').blur();
    await girl.waitForFunction(() => document.querySelector('[data-draft-state]').textContent.includes('已保存'));
    assert.equal(await girl.isVisible('[data-weather-use]'), false);
    assert.equal(await girl.inputValue('#Input_Weather'), '晴');
    await girl.click('[data-next]');
    await girl.waitForSelector('[data-review-scene]');
    assert.match(await girl.innerText('[data-review-scene]'), /晴/);
    await girl.waitForSelector('[data-moment-editor][data-unsaved="0"]', { state: 'attached' });
    await girl.reload();
    assert.equal(await girl.inputValue('#Input_Weather'), '晴');
    assert.equal(await girl.locator('[data-weather-diary]').count(), 0);
    await girl.goto('/');
    assert.equal(await girl.isVisible('[data-weather-home]'), false);
    assert.equal(queries.filter(q => q.purpose === 'home').length, 0);
    await girl.emulateMedia({ reducedMotion: 'no-preference' });
    await girl.waitForSelector('html[data-weather-active=rain]');
    assert.equal(await girl.innerText('[data-weather-source]'), '数据来自和风天气 · ' + attributions.join(' · '));
    assert.equal(await girl.locator('[data-weather-source] b').count(), 0);
    await fit(girl, 'weather-rain');
    await girl.evaluate(() => { document.documentElement.dataset.reduceMotion = 'true'; });
    await girl.waitForSelector('html[data-weather-active]', { state: 'detached' });
    await girl.evaluate(() => { delete document.documentElement.dataset.reduceMotion; });
    await girl.waitForSelector('html[data-weather-active=rain]');
    await girl.evaluate(() => {
      Object.defineProperty(document, 'hidden', { value: true, configurable: true });
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await girl.waitForSelector('html[data-weather-active]', { state: 'detached' });
    await girl.evaluate(() => {
      delete document.hidden;
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await girl.waitForSelector('html[data-weather-active=rain]');
    await girl.emulateMedia({ reducedMotion: 'reduce' });
    await girl.waitForSelector('html[data-weather-active]', { state: 'detached' });
    effect = 'snow';
    await girl.emulateMedia({ reducedMotion: 'no-preference', colorScheme: 'dark' });
    await girl.reload();
    await girl.waitForSelector('html[data-weather-active=snow]');
    await girl.goto(account);
    await girl.check('#weather [name=reduceMotion]');
    await submit(girl, saveChoices);
    const beforeQuiet = queries.filter(q => q.purpose === 'home').length;
    await girl.goto('/');
    assert.equal(await girl.getAttribute('html', 'data-reduce-motion'), 'true');
    assert.equal(await girl.isVisible('[data-weather-home]'), false);
    assert.equal(queries.filter(q => q.purpose === 'home').length, beforeQuiet);
    await girl.goto(editor);
    await girl.waitForSelector('[data-weather-use]');
    await girl.goto(settings);
    assert.match(await girl.innerText('#weather'), /请求 0 次/);
    await submit(girl, toggleWeather);
    await girl.goto(editor);
    assert.equal(await girl.locator('[data-weather-diary]').count(), 0);
    assert.deepEqual(errors, []);
    console.log(engine.name(), '凭证更新与清除、部署回退、天气授权、偏好隔离、补记、临时城市、位置降精度、采纳改期、手选、草稿与雨雪切换通过');
  } finally { await browser.close(); }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
