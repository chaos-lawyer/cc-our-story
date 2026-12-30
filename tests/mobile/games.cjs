// run.sh 创建的临时站点。两个独立手机会话靠站点同步，不共享 Cookie 或本地存储。
const { assert, engine, errors, open, fit } = require('./story-fixture.cjs');

const act = (page, action) => page.locator('[data-act="' + action + '"]').tap();
const cell = i => '[data-cell="' + i + '"]';
const round = status => '[data-round][data-status="' + status + '"]';
const turn = (page, mine) => page.locator(round('playing') + '[data-mine="' + mine + '"]').waitFor();

async function state(page, kind, mode = 'online') {
  const response = await page.request.get('/games?handler=State&mode=' + mode + '&kind=' + kind, {maxRedirects: 0});
  assert.equal(response.status(), 200);
  assert.match(response.headers()['cache-control'], /no-store/);
  return response.json();
}

async function homeInvite(page) {
  const home = await page.request.get('/', {maxRedirects: 0});
  assert.equal(home.status(), 200);
  const hint = await page.evaluate(html => {
    const doc = new DOMParser().parseFromString(html, 'text/html');
    return doc.querySelector('.home-actions a[href="/games"]')?.textContent;
  }, await home.text());
  assert.match(hint, /有 1 个游戏邀请/);
}

async function invite(a, b, kind) {
  const card = '[data-game="' + kind + '"]';
  for (const p of [a, b]) {
    await p.goto('/games');
    await p.locator(card + '[data-status=empty]').waitFor();
  }
  if (kind === 'three') await fit(a, 'games-lobby');
  await a.locator(card).tap();
  await act(a, 'start');
  await a.locator(round('waiting')).waitFor();
  if (kind === 'three') await homeInvite(b);
  // 对方停留在大厅，必须能自动看到邀请。加入后发起人也不需要刷新。
  await b.locator(card + '[data-status=waiting]').tap();
  await act(b, 'join');
  await Promise.all([turn(a, true), turn(b, kind === 'guess')]);
}

async function chess(a, b, kind, moves) {
  await invite(a, b, kind);
  const phones = [a, b];
  for (const [i, square] of moves.entries()) {
    const player = i % 2;
    const mine = phones[player], other = phones[1 - player];
    await turn(mine, true);
    await mine.locator(cell(square)).tap();
    if (kind === 'gomoku') await act(mine, 'place');
    const stone = cell(square) + '[data-stone="' + player + '"]';
    await other.locator(stone).waitFor();
    if (i === 0) {
      await other.reload();
      await other.locator(stone).waitFor();
      await turn(other, true);
      await fit(other, 'games-' + kind);
    }
  }
  for (const p of phones) {
    await p.locator(round('finished')).waitFor();
    await p.locator('[data-result]').waitFor();
    assert.equal((await state(p, kind)).winner, 0, kind + ' 发起人应获胜');
    if (kind === 'three') {
      assert.equal(await p.locator(cell(0) + '[data-stone="0"]').count(), 0, '第四子落下后应移除第一子');
    }
  }
}

async function rematch(a, b) {
  const old = await state(a, 'three');
  await b.goto('/games?mode=online&kind=three');
  await b.locator(round('finished')).waitFor();
  await act(a, 'again');
  await b.locator('[data-act=again]').filter({hasText:'接受邀请'}).tap();
  await Promise.all([turn(a, false), turn(b, true)]);
  const fresh = await state(b, 'three');
  assert.notEqual(fresh.roundId, old.roundId);
  assert.equal(fresh.first, 1 - old.first, '再来一局要换先手');
  assert.deepEqual(fresh.moves, []);

  // 只拦截第一台手机的同步请求，另一台照常落子。恢复后靠自动重试追上进度。
  const reads = url => url.pathname === '/games' && url.searchParams.get('handler') === 'State';
  const drop = route => route.abort('internetdisconnected');
  await a.route(reads, drop);
  let move;
  try {
    await a.locator('[data-connection]').filter({hasText:'正在重连'}).waitFor();
    const {roundId, version} = fresh;
    const token = await b.inputValue('[data-games] input[name=__RequestVerificationToken]');
    const play = (value, csrf = token) => b.request.post('/games?handler=Change&mode=online&kind=three', {
      headers: {RequestVerificationToken: csrf}, maxRedirects: 0, data: {action:'play', roundId, version, value}
    });
    assert.equal((await play(7, 'invalid')).status(), 400);
    const replies = await Promise.all([play(4), play(8)]);
    assert.deepEqual(replies.map(r => r.status()).sort(), [200, 409], '相同版本只应落下一颗棋');
    const current = await state(b, 'three');
    assert.equal(current.version, version + 1);
    move = replies[0].ok() ? 4 : 8;
    assert.deepEqual(current.moves, [move]);
    const stale = await replies.find(r => r.status() === 409).json();
    assert.deepEqual(stale.moves, [move], '过期请求应返回最新棋盘');
    assert.equal(await a.locator('[data-cell][data-stone]').count(), 0);
  } finally { await a.unroute(reads, drop); }

  await a.locator(cell(move) + '[data-stone="1"]').waitFor();
  await Promise.all([turn(a, true), turn(b, false)]);
  await act(a, 'confirm');
  await a.locator('.games-dialog[open] button[value=end]').tap();
  for (const p of [a, b]) await p.locator(round('empty')).waitFor();
}

async function answer(page, own, guess) {
  await page.locator('[data-answer="' + own + '"]').tap();
  await page.locator('[data-guess="' + guess + '"]').tap();
  await act(page, 'answer');
}

async function guess(a, b) {
  await invite(a, b, 'guess');
  await fit(a, 'games-guess');
  await answer(a, 1, 2);
  await turn(a, false);
  const hidden = await state(b, 'guess');
  assert.equal(hidden.status, 'playing');
  assert.equal(hidden.partnerAnswered, true);
  assert.equal(hidden.answers, null, '对方提交前，响应不可带出答案');
  assert.deepEqual(hidden.moves, []);
  assert.deepEqual(hidden.cards, {});
  assert.equal((await state(a, 'guess')).answers, null);
  await b.locator('.games-turn').filter({hasText:'对方已选好'}).waitFor();
  assert.equal(await b.locator('.games-quiz [aria-pressed=true], .games-reveal').count(), 0);
  assert.equal(await b.locator('[data-result]:visible').count(), 0);
  await answer(b, 2, 1);
  for (const p of [a, b]) {
    await p.locator(round('finished')).waitFor();
    await p.locator('[data-result]').waitFor();
    assert.deepEqual((await state(p, 'guess')).answers, [[1, 2], [2, 1]]);
  }
  await fit(b, 'games-reveal');
}

async function memory(a, b) {
  await invite(a, b, 'memory');
  assert.equal(await a.locator('[data-cell]').count(), 12);
  assert.ok(!(await state(b, 'memory')).deck, '不可把底牌发给玩家');
  await a.locator(cell(0)).tap();
  await b.locator(cell(0) + '[data-open=true]').waitFor();
  await turn(b, true);
  await turn(a, false);
  await fit(b, 'games-memory');
  await b.locator(cell(1)).tap();
  // 无论匹配与否，新一轮都换另一人先翻。
  await b.locator('.games-turn small').filter({hasText:'1 次'}).waitFor();
  await b.locator(cell(2) + ':enabled').waitFor();
  await b.locator(cell(2)).tap();
  await a.locator(cell(2) + '[data-open=true]').waitFor();
  await turn(a, true);
}

async function sameScreen(a) {
  await act(a, 'back');
  await a.locator('[data-mode=local]').tap();
  await a.locator('[data-game=three][data-status=empty]').tap();
  await act(a, 'start');
  await a.locator(round('playing')).waitFor();
  for (const [step, square] of [0, 3, 1, 4, 2].entries()) {
    await a.locator(cell(square)).tap();
    await a.locator(cell(square) + '[data-stone="' + step % 2 + '"]').waitFor();
  }
  await a.locator(round('finished')).waitFor();
  await act(a, 'back');
  await a.locator('[data-game=guess][data-status=empty]').tap();
  await act(a, 'start');
  await answer(a, 0, 1);
  await a.locator('[data-act=take]').waitFor();
  assert.equal(await a.locator('.games-quiz, .games-reveal, [data-result]').count(), 0);
  assert.equal((await state(a, 'guess', 'local')).answers, null);
  await act(a, 'take');
  await a.locator('[data-act=answer]:disabled').waitFor();
  assert.equal(await a.locator('.games-quiz [aria-pressed=true]').count(), 0);
  await answer(a, 1, 0);
  await a.locator(round('finished')).waitFor();
  assert.match(await a.innerText('[data-result]'), /选得不同，却都猜对了/);
  assert.deepEqual((await state(a, 'guess', 'local')).answers, [[0, 1], [1, 0]]);
  await act(a, 'back');
  await a.locator('[data-mode=online]').tap();
  await a.locator('[data-game=three][data-status=finished]').tap();
  await a.locator(cell(5) + '[data-stone="0"]').waitFor();
  await a.locator(round('finished')).waitFor();
}

async function run() {
  const browser = await engine.launch();
  try {
    const a = await open(browser, 'boy'), b = await open(browser, 'girl');
    assert.notEqual(a.context(), b.context());
    for (const phone of [a, b]) phone.setDefaultTimeout(15000);
    await chess(a, b, 'three', [0, 1, 3, 2, 4, 6, 5]);
    await chess(b, a, 'gomoku', [110, 125, 111, 126, 112, 127, 113, 128, 114]);
    await guess(a, b);
    await memory(a, b);
    await sameScreen(a);
    await rematch(a, b);
    const guest = await open(browser);
    await guest.goto('/games');
    assert.equal(new URL(guest.url()).pathname, '/login');
    assert.deepEqual(errors, []);
    console.log(engine.name(), '一起玩通过两端邀请、轮次同步、刷新续局、两种棋局、互猜保密、翻牌、同屏交接、再战、断网重连、防伪校验和并发落子');
  } finally { await browser.close(); }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
