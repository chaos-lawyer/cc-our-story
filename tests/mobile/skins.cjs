// 只使用随站点分发的节日插画，真实私有皮肤不应进入测试仓库。
const { assert, engine, errors, open, fit, submit } = require('./story-fixture.cjs');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const base = path.resolve(__dirname,'../../src/OurStory.Web');
const source = require(base + '/Infrastructure/Skins/Festivals.json').find(x => x.key === 'pumpkin');
const art = base + '/wwwroot/assets/season/pumpkin/';
function pack(version, name = '灯火', options = {}) {
  const dir = fs.mkdtempSync(process.env.OURSTORY_TEST_DATA + '/pkg-');
  const model = { ...source, key:'test', version, name, ...options };
  fs.writeFileSync(dir+'/manifest.json',JSON.stringify(model));
  for (const f of Object.values(model.art)) fs.copyFileSync(art+f,dir+'/'+f);
  execFileSync('zip',['-X','-0','skin.ccskin.zip','manifest.json', ...new Set(Object.values(model.art))],{cwd:dir});
  return dir+'/skin.ccskin.zip';
}
async function checkPinDirection(page, file) {
  const preview = await page.getAttribute('[data-edition] a[href^="/?trySkin="]', 'href');
  const order = async girlLeft => {
    await page.goto('/admin/settings');
    await page.selectOption('#Input_HomeGirlOnLeft',String(girlLeft));
    await submit(page,'[data-settings-form] button[type=submit]');
    await page.waitForSelector('.admin-flash');
  };
  const check = async (url,leftRole,mirrored) => {
    await page.goto(url);
    assert.equal(await page.locator('.season-pin:visible').count(),2);
    for (const role of ['boy','girl']) {
      const side = role === leftRole ? 'left' : 'right';
      const portrait = page.locator('.person-' + side + ' [data-person=' + role + ']');
      const result = await portrait.evaluate(el => {
        const pin = getComputedStyle(el.querySelector('.season-pin'));
        return {
          image:pin.backgroundImage,
          scale:pin.transform === 'none' ? 1 : new DOMMatrixReadOnly(pin.transform).a,
          wrapper:getComputedStyle(el).transform,
          avatar:getComputedStyle(el.querySelector('.avatar')).transform
        };
      });
      assert.ok(result.image.includes('/' + role + '.webp'),role);
      assert.equal(result.scale,mirrored ? -1 : 1,role);
      assert.equal(result.wrapper,'none');
      assert.equal(result.avatar,'none');
    }
  };
  await check(preview,'boy',false);
  try {
    await order(true);
    await check(preview,'girl',true);
    await check('/','girl',false); // 未声明镜像的内置皮肤保留原方向。
    await page.goto('/admin/skins');
    await page.setInputFiles('#skin-upload [name=package]',file);
    await page.waitForSelector('[data-import-preview] article');
    const rows = await page.locator('[data-import-preview] article').evaluateAll(articles =>
      articles.map(article => [...article.querySelectorAll('img')].map(img => {
        const transform = getComputedStyle(img).transform;
        return [img.alt,transform === 'none' ? 1 : new DOMMatrixReadOnly(transform).a];
      })));
    const expected = [['插画',1],['女生挂件',-1],['男生挂件',-1]];
    assert.deepEqual(rows,[expected,expected]);
    await page.setInputFiles('#skin-upload [name=package]',[]);
  } finally {
    await order(false);
  }
  await page.goto('/admin/skins');
}
async function run() {
  const browser = await engine.launch();
  try {
    const boy = await open(browser,'boy'), girl = await open(browser,'girl'), guest = await open(browser);
    const skin = async p => (await p.locator('html').getAttribute('data-skin')) || null;
    const data = (await girl.request.get('/api/appearance')).json();
    const before = (await data).id;
    await boy.goto('/appearance');
    await boy.waitForSelector('.outfits');
    await fit(boy,'skins-catalog');
    assert.equal(await boy.locator('.outfit').count(),9);
    await boy.click('[data-outfit="pumpkin"]');
    await boy.waitForSelector('[data-trying]');
    assert.equal(await skin(boy),'pumpkin');
    await boy.goto('/appearance');
    assert(await boy.isChecked('[name=scope][value=all]'));
    await boy.click('label:has([name=scope][value=self])');
    await boy.click('label:has([name=fixedSkin][value=pumpkin])');
    assert(await boy.isChecked('[name=mode][value=fixed]'));
    await submit(boy,'.outfits .primary');
    assert.equal(await skin(boy),'pumpkin');
    for (const [url,name] of [['/','home'],['/calendar','calendar'],['/moments','moments'],['/letters','letters']]) {
      await boy.goto(url);
      assert.equal(await skin(boy),'pumpkin',url);
      await fit(boy,'skins-'+name);
      if (url==='/') {
        for (const [who,file] of [['boy','boy.webp'],['girl','girl.webp']]) {
          assert.ok(await boy.locator('[data-person='+who+'] .season-pin').evaluate(el => getComputedStyle(el).backgroundImage.includes('/season/pumpkin/')));
          assert.ok(await boy.locator('[data-person='+who+'] .season-pin').evaluate((el,f) => getComputedStyle(el).backgroundImage.includes(f),file));
        }
        await boy.evaluate(() => { localStorage.setItem('cc-color-mode','dark'); });
        await boy.reload();
        assert.equal(await boy.evaluate(()=> getComputedStyle(document.documentElement).getPropertyValue('--paper').trim()),source.dark.paper);
        await fit(boy,'skins-night');
        await boy.evaluate(() => localStorage.removeItem('cc-color-mode'));
      }
    }
    await girl.goto('/');
    assert.equal(await skin(girl),before);
    await boy.goto('/appearance');
    assert(await boy.isChecked('[name=scope][value=self]'));
    await boy.click('label:has([name=scope][value=all])');
    await submit(boy,'.outfits .primary');
    await girl.reload();
    assert.equal(await skin(girl),'pumpkin');
    await boy.goto('/admin/skins');
    await fit(boy,'skins-admin');
    const push = async file => {
      await boy.setInputFiles('#skin-upload [name=package]',file);
      await boy.waitForSelector('[data-import-preview] article');
      await submit(boy,'#skin-upload button');
    };
    await push(pack(1));
    assert.equal(await boy.locator('[data-edition]').count(),1,await boy.innerText('main'));
    await push(pack(1));
    assert.match(await boy.innerText('main'),/已经安装/);
    await push(pack(1,'新名字'));
    assert.match(await boy.innerText('main'),/更高版本/);
    const directional = pack(2,'灯火',{mirrorPinsOnSwap:true});
    await push(directional);
    await checkPinDirection(boy,directional);
    await submit(boy,'[value=rollback]');
    assert.match(await boy.innerText('[data-edition] h3'),/v1/);
    const first = await boy.getAttribute('[data-edition]','data-edition');
    const img = '/private/skins/'+first.replaceAll('-','')+'/boy.webp';
    const check = async(p,ok) => {
      const response = await p.request.get(img,{maxRedirects:0});
      assert.equal(response.status(),ok ? 200 : 404);
      if(ok) { assert.match(response.headers()['cache-control'],/no-store/); assert.equal(response.headers()['content-type'],'image/webp'); }
    };
    await check(boy,true); await check(girl,false); await check(guest,false);
    await boy.check('[name=shared]');
    await submit(boy,'[value=update]');
    await check(girl,true);
    await girl.goto('/appearance');
    assert.equal(await girl.locator('.outfit').count(),10);
    await girl.click('label:has([name=scope][value=self])');
    await girl.click('label:has([name=fixedSkin][value^="p-"])');
    await girl.click('label:has([name=level][value=color])');
    await submit(girl,'.outfits .primary');
    assert.match(await skin(girl),/^p-/);
    await girl.goto('/');
    assert.equal(await girl.locator('.season-pin:visible').count(),0);
    assert.equal((await (await boy.request.get('/api/appearance')).json()).id,'pumpkin');
    await boy.uncheck('[name=shared]');
    await submit(boy,'[value=update]');
    await check(girl,false);
    await girl.reload();
    assert.equal(await skin(girl),null);
    await boy.uncheck('[name=enabled]');
    await submit(boy,'[value=update]');
    await check(boy,false);
    await boy.click('[data-edition] details summary');
    await boy.check('[name=confirm]');
    await submit(boy,'[value=remove]');
    assert.equal(await boy.locator('[data-edition]').count(),0);
    const single = async () => {
      await boy.setInputFiles('[name=package]',art+'hero.webp');
      await boy.fill('[name=title]','灯灯');
      await submit(boy,'#skin-upload button');
      assert.equal(await boy.locator('[data-edition]').count(),1,await boy.innerText('main'));
    };
    await single();
    await fit(boy,'skins-imported');
    assert.deepEqual(errors,[]);
    console.log('skins: catalog, night mode, private import, updates, sharing, revocation OK');
  } finally { await browser.close(); }
}
run().catch(e=>{console.error(e);process.exitCode=1;});
