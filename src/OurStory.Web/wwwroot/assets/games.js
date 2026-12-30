// 一起玩。服务器决定座位、可见牌面、有效落子和揭晓时机。浏览器只保留尚未提交的选择。
(() => {
  'use strict';
  const root = document.querySelector('[data-games]');
  if (!root) return;
  const find = selector => root.querySelector(selector);
  const lobby = find('[data-lobby]'), room = find('[data-round]'), stage = find('[data-stage]');
  const connection = find('[data-connection]'), message = find('.games-message'), dialog = find('dialog');
  const token = find('[name=__RequestVerificationToken]').value;
  const games = new Map([...root.querySelectorAll('[data-game]')].map(card => [card.dataset.game, {
    card, title: card.querySelector('strong').textContent, rule: card.dataset.rule,
    art: card.querySelector('img'), tag: card.querySelector('b').textContent
  }]));
  const faceNames = ['湖畔落日', '暖心双杯', '雪中小屋', '星空摩天轮', '草莓蛋糕', '海上帆船'];
  let local, kind, state, timer, request, saving = false, blocked = false;
  let choices = [], passed = false, selected = null, lastState = '', closing;
  let showRules = false, failedLast = false;
  const active = () => games.get(kind);
  function el(tag, css, text) {
    const item = document.createElement(tag);
    if (css) item.className = css;
    if (text != null) item.textContent = text;
    return item;
  }
  function action(name, label, css = 'games-primary') {
    const button = el('button', css, label);
    button.type = 'button';
    button.dataset.act = name;
    return button;
  }
  function art(id) {
    const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
    const use = document.createElementNS(svg.namespaceURI, 'use');
    use.setAttribute('href', '#game-' + id);
    svg.setAttribute('aria-hidden', 'true');
    svg.append(use);
    return svg;
  }
  function name(player) {
    if (local) return player === 0 ? '小太阳' : '小月亮';
    return player === state.player ? '你' : root.dataset.other;
  }
  function label(text, hint = '') {
    const row = el('div', 'games-turn');
    const title = el('strong', '', text);
    title.setAttribute('role', 'status');
    if (state.status === 'finished') title.dataset.result = '';
    row.append(title);
    if (hint) row.append(el('small', '', hint));
    stage.append(row);
  }
  function notice(text = '') {
    message.textContent = text;
    message.hidden = !text;
  }
  function controls(...items) {
    const row = el('div', 'games-actions');
    row.append(...items);
    stage.append(row);
  }

  function showLobby(rows) {
    for (const [key, {card, tag}] of games) {
      const item = rows.find(g => g.kind === key);
      card.disabled = false;
      card.dataset.status = item?.status || 'empty';
      const hint = !item ? tag : item.rematch === 1 ? '邀请你再玩' : item.rematch === 0 ? '等对方再玩'
        : item.status === 'waiting' ? (item.mine ? '邀请你加入' : '等对方加入')
        : item.status === 'finished' ? '查看结果' : local ? '继续游戏' : item.mine ? '轮到你了' : '等对方';
      card.querySelector('b').textContent = hint;
      card.classList.toggle('games-ready', !!item && (item.rematch === 1 || item.mine));
    }
  }

  function prepare() {
    const {art: image, title, rule} = active();
    const panel = el('div', 'games-start');
    const waiting = state.status === 'waiting';
    const intro = !waiting ? (local ? '在这台设备上轮流玩' : '邀请' + root.dataset.other + '一起玩')
      : state.mine ? root.dataset.other + '邀请你玩' + title : '等' + root.dataset.other + '加入';
    panel.append(image.cloneNode(), el('h2', '', intro), el('p', '', rule));
    if (waiting && !state.mine) {
      panel.append(el('p', 'games-tip', '对方用自己的账号打开「一起玩」即可加入。你可以先离开，稍后回来继续。'));
    }
    stage.append(panel);
    if (!waiting) controls(action('start', local ? '开始同屏游戏' : '发出邀请'));
    else if (state.mine) controls(action('close', '这次先不了', 'games-soft'), action('join', '加入游戏'));
    else controls(action('close', '撤回邀请', 'games-soft'));
  }

  function memory(previous) {
    const {cards, showingMiss, attempts, turn, mine} = state;
    const matches = Object.values(cards).filter(x => x.matched).length / 2;
    const open = Object.values(cards).some(x => !x.matched);
    const text = matches === 6 ? '六对回忆，找齐啦！' : showingMiss ? '没配上，再记一眼'
      : name(turn) + (open ? '翻第二张' : '翻第一张');
    label(text, '已配 ' + matches + '/6 对 · ' + attempts + ' 次');
    const field = el('div', 'games-memory');
    const diaries = new Map();
    for (let i = 0; i < 12; i++) {
      const tile = cards[i], photo = tile?.photo;
      const b = el('button', 'games-tile');
      b.dataset.cell = i;
      b.disabled = !!tile || !mine;
      b.dataset.open = !!tile;
      b.dataset.matched = !!tile?.matched;
      const caption = !tile ? '未翻开' : photo ? '日记照片 ' + (tile.face + 1) : faceNames[tile.face];
      b.setAttribute('aria-label', '第 ' + (i + 1) + ' 张，' + caption + (tile?.matched ? '，已配对' : ''));
      b.append(art(tile ? 'art' + tile.face : 'back'));
      if (photo) {
        // 已配对的照片继续用原来的节点，避免每翻一张都重新请求整盘群晖缩略图。
        const existing = previous.get(i);
        if (existing?.getAttribute('src') === photo.url) b.append(existing);
        else {
          const img = el('img');
          img.alt = '';
          img.addEventListener('error', () => img.remove(), {once:true});
          img.src = photo.url;
          b.append(img);
        }
        if (tile.matched && photo.diaryUrl) diaries.set(photo.diaryUrl, photo.title || '翻开那天的日记');
      }
      field.append(b);
    }
    stage.append(field);
    if (diaries.size) {
      const links = el('div', 'games-links');
      links.append(el('span', '', '回看日记'));
      for (const [url, title] of diaries) {
        const a = el('a', '', title);
        a.href = url;
        links.append(a);
      }
      stage.append(links);
    }
  }

  function guess() {
    const {answers, turn, options, question, mine, first, partnerAnswered} = state;
    if (answers) {
      const hits = answers.map((a, i) => a[1] === answers[1-i][0]);
      label(hits.every(Boolean) ? (answers[0][0] === answers[1][0] ? '选得一样，也都猜对了！' : '选得不同，却都猜对了！')
        : hits.includes(true) ? name(hits.indexOf(true)) + '猜中了！'
        : answers[0][0] === answers[1][0] ? '原来你们选得一样！' : '这次都出乎意料');
      stage.append(el('h2', 'games-question', question));
      for (const [i, [self, prediction]] of answers.entries()) {
        const result = el('div', 'games-reveal');
        result.append(art(i ? 'moon' : 'sun'), el('strong', '', name(i) + '选了「' + options[self] + '」'),
          el('p', '', '猜' + name(1-i) + '选「' + options[prediction] + '」' + (hits[i] ? ' ✓ 猜中了' : '')));
        stage.append(result);
      }
      return;
    }
    if (local && turn !== first && !passed) {
      label('请把手机交给' + name(turn));
      stage.append(el('p', 'games-tip', name(first) + '的回答已收好。'));
      controls(action('take', '我是' + name(turn) + '，开始选'));
      return;
    }
    label(local ? name(turn) + '来选' : mine ? '选两次，看看猜得准不准' : '已提交，等对方揭晓',
      !local && partnerAnswered ? '对方已选好' : '');
    stage.append(el('h2', 'games-question', question));
    if (!mine) {
      stage.append(el('p', 'games-tip', '两个人都提交后会自动揭晓。可以先离开，稍后回来查看。'));
      return;
    }
    const table = el('div', 'games-quiz');
    table.append(el('span'), el('span', '', '我会选'), el('span', '', '猜对方选'));
    options.forEach((text, index) => {
      table.append(el('span', '', text));
      for (const column of ['answer', 'guess']) {
        const input = el('button');
        input.dataset[column] = index;
        input.setAttribute('aria-label', (column === 'answer' ? '我会选' : '猜对方选') + text);
        table.append(input);
      }
    });
    stage.append(table);
    controls(action('answer', local ? turn === first ? '选好了，交给对方' : '一起揭晓' : '提交我的选择'));
    updateChoices();
  }

  function updateChoices() {
    for (const b of stage.querySelectorAll('[data-answer], [data-guess]')) {
      const col = b.dataset.answer != null ? 0 : 1;
      b.setAttribute('aria-pressed', String(choices[col] === Number(b.dataset.answer ?? b.dataset.guess)));
    }
    find('[data-act=answer]').disabled = choices[0] == null || choices[1] == null;
  }

  const coordinate = i => String.fromCharCode(65 + i % 15) + (15 - Math.floor(i / 15));
  function chess() {
    const three = kind === 'three';
    const {moves, winLine, winner, turn, first, mine} = state;
    const finished = state.status === 'finished', count = moves.length;
    const side = p => three ? (p ? '月亮' : '太阳') : (p === first ? '黑棋' : '白棋');
    const title = finished ? winner == null ? '这一局是和棋' : name(winner) + '赢了！'
      : '轮到' + name(turn) + ' · ' + side(turn);
    label(title, three ? count + ' / 30 步' : '第 ' + count + ' 手' + (count ? ' · ' + coordinate(moves.at(-1)) : ''));
    const grid = el('div', three ? 'games-three' : 'games-gomoku');
    const stones = new Map();
    for (let i = three ? Math.max(0, count - 6) : 0; i < count; i++) stones.set(moves[i], (i + first) % 2);
    for (let i = 0; i < (three ? 9 : 225); i++) {
      const seat = stones.get(i), cell = el('button', 'games-cell');
      cell.dataset.cell = i;
      cell.disabled = !mine || seat != null;
      const fading = three && count >= 6 && moves[count-6] === i && !finished;
      const pos = three ? '第 ' + (i+1) + ' 格' : coordinate(i);
      cell.setAttribute('aria-label', pos + '，' + (seat == null ? '空' : side(seat)) + (fading ? '，即将消失' : ''));
      if (seat != null) {
        cell.dataset.stone = seat;
        if (three) cell.append(art(seat ? 'moon' : 'sun'));
        else cell.append(el('span', seat === first ? 'games-black' : 'games-white'));
        if (winLine.includes(i)) cell.classList.add('games-win');
        if (fading) cell.classList.add('games-fade');
        if (!three && i === moves.at(-1)) cell.classList.add('games-last');
      } else if (!three && [48, 56, 112, 168, 176].includes(i)) {
        cell.classList.add('games-star');
      }
      grid.append(cell);
    }
    stage.append(grid);
    if (!three && mine) {
      controls(action('place', '点选棋盘上的位置'));
      updatePlacement();
    } else if (three && !finished && count >= 6) {
      stage.append(el('p', 'games-tip', '下一步落子后，虚线格里的棋子会消失。'));
    }
  }

  function updatePlacement() {
    const previous = find('.games-selected');
    if (previous) previous.classList.remove('games-selected');
    const place = find('[data-act=place]');
    place.disabled = selected == null;
    if (selected != null) {
      find('[data-cell="' + selected + '"]').classList.add('games-selected');
      place.textContent = '确认落子 · ' + coordinate(selected);
    }
  }

  function showRound(view) {
    if (view.roundId !== state?.roundId || (local && view.turn !== state?.turn) || view.status !== 'playing') {
      choices = [];
      passed = false;
    }
    if (view.version !== state?.version || view.roundId !== state?.roundId) selected = null;
    state = view;
    room.dataset.status = state.status;
    room.dataset.mine = state.mine;
    const previous = new Map();
    if (kind === 'memory') {
      for (const img of stage.querySelectorAll('.games-tile img')) previous.set(Number(img.parentElement.dataset.cell), img);
    }
    stage.replaceChildren();
    if (state.status === 'empty' || state.status === 'waiting') return prepare();
    if (kind === 'memory') memory(previous);
    else if (kind === 'guess') guess();
    else chess();

    if (state.status === 'finished') {
      if (state.rematch === 0) {
        stage.append(el('p', 'games-tip', '已邀请对方再玩一局。'));
        controls(action('decline', '撤回邀请', 'games-soft'));
      } else if (state.rematch === 1) {
        stage.append(el('p', 'games-tip', '对方邀请你再玩一局。'));
        controls(action('decline', '先不了', 'games-soft'), action('again', '接受邀请'));
      } else controls(action('again', local ? '再来一局' : '邀请再玩一局'));
    } else {
      const footer = el('div', 'games-foot');
      const rules = el('details');
      rules.open = showRules;
      rules.append(el('summary', '', '玩法说明'), el('p', '', active().rule));
      rules.ontoggle = () => { if (rules.isConnected) showRules = rules.open; };
      footer.append(rules, action('confirm', '结束本局', 'games-end'));
      stage.append(footer);
    }
  }

  // 同一时间最多一个读取请求。写入或切换页面时丢弃旧读请求，避免晚到的结果覆盖刚落下的棋。
  function schedule(failed) {
    clearTimeout(timer);
    if (blocked || document.hidden) return;
    if (local && !failed && !state?.showingMiss && !Object.values(state?.cards || {}).some(tile => tile.photo)) return;
    const delay = failed ? 3500 : state?.showingMiss ? 550 : local ? 5000 : !kind ? 2400
      : state?.status === 'playing' ? 1050 : 1900;
    timer = setTimeout(() => sync(), delay);
  }
  async function sync(command) {
    if (blocked || saving) return;
    clearTimeout(timer);
    request?.abort();
    const current = request = new AbortController();
    const timeout = setTimeout(() => current.abort(), 12000);
    const args = new URLSearchParams({handler: command ? 'Change' : 'State', mode: local ? 'local' : 'online'});
    if (kind) args.set('kind', kind);
    const options = {cache:'no-store', redirect:'manual', signal:current.signal, headers:{'X-Requested-With':'XMLHttpRequest'}};
    if (command) {
      saving = true;
      stage.setAttribute('aria-busy', 'true');
      options.method = 'POST';
      options.headers.RequestVerificationToken = token;
      options.headers['Content-Type'] = 'application/json';
      options.body = JSON.stringify(command);
    }
    let failed = false;
    try {
      const res = await fetch('/games?' + args, options);
      if (current !== request) return;
      if ([400, 401, 403, 404].includes(res.status) || res.type === 'opaqueredirect' ||
          ((res.ok || res.status === 409) && res.headers.get('X-Viewer-Id') !== document.body.dataset.viewer)) {
        blocked = true;
        stage.replaceChildren();
        room.hidden = lobby.hidden = true;
        notice('当前登录或对局权限已变化。');
        message.append(action('reload', '重新打开', 'games-soft'));
        connection.textContent = '';
        return;
      }
      if (!res.ok && res.status !== 409) throw new Error('sync');
      const data = await res.json();
      if (current !== request) return;
      const key = JSON.stringify(data);
      connection.textContent = local ? '已连接' : '已同步';
      if (res.status === 409) notice('这一步没有生效，已显示最新进度。');
      else if (command || failedLast || key !== lastState) notice();
      if (key !== lastState) {
        if (kind) showRound(data);
        else showLobby(data);
        lastState = key;
      }
    } catch {
      if (current !== request) return;
      failed = true;
      connection.textContent = '正在重连';
      notice(command ? '暂时无法确认这一步，恢复连接后会核对进度。' : '暂时连不上小窝，正在重试。');
    } finally {
      clearTimeout(timeout);
      if (current === request) {
        saving = false;
        failedLast = failed;
        stage.removeAttribute('aria-busy');
        schedule(failed);
      }
    }
  }

  function openGame(key, same, push = true) {
    clearTimeout(timer);
    request?.abort();
    request = null;
    saving = false;
    local = same;
    kind = games.has(key) ? key : '';
    if (push) {
      const url = '/games?mode=' + (local ? 'local' : 'online') + (kind ? '&kind=' + kind : '');
      history.pushState(null, '', url);
    }
    state = null;
    lastState = '';
    showRules = false;
    lobby.hidden = find('[data-home]').hidden = !!kind;
    room.hidden = find('[data-act=back]').hidden = !kind;
    delete room.dataset.status;
    delete room.dataset.mine;
    stage.replaceChildren();
    notice();
    connection.textContent = '读取中…';
    if (kind) {
      find('[data-round] h1').textContent = active().title;
      find('[data-play-mode]').textContent = local ? '同屏' : '双手机';
    } else {
      for (const game of games.values()) {
        game.card.disabled = true;
        delete game.card.dataset.status;
        game.card.classList.remove('games-ready');
        game.card.querySelector('b').textContent = game.tag;
      }
      for (const b of root.querySelectorAll('[data-mode]')) b.setAttribute('aria-pressed', String((b.dataset.mode === 'local') === local));
      find('.games-lead').textContent = local ? '共用一台设备，轮流操作。同屏进度和双手机分开保存。'
        : '各自登录小窝，一人发起邀请，另一人在这里加入。';
    }
    if (push) window.scrollTo({top:0, behavior:'instant'});
    sync();
  }
  function route() {
    const url = new URL(location.href);
    openGame(url.searchParams.get('kind'), url.searchParams.get('mode') === 'local', false);
  }
  function change(action, value, prediction) {
    if (!state || saving) return;
    sync({action, value, prediction, roundId:state.roundId, version:state.version});
  }
  dialog.onclose = () => {
    if (dialog.returnValue === 'end' && closing === state?.roundId && state.status === 'playing') change('close');
  };
  root.addEventListener('click', event => {
    const b = event.target.closest('button');
    if (!b || b.disabled || saving) return;
    const data = b.dataset;
    if (data.game) return openGame(data.game, local);
    if (data.mode) return openGame('', data.mode === 'local');
    if (data.act === 'back') return openGame('', local);
    if (data.act === 'reload') return location.reload();
    if (!state) return;
    if (data.cell != null) {
      if (kind !== 'gomoku') return change('play', Number(data.cell));
      selected = Number(data.cell);
      return updatePlacement();
    }
    if (data.answer != null || data.guess != null) {
      choices[data.answer != null ? 0 : 1] = Number(data.answer ?? data.guess);
      return updateChoices();
    }
    switch (data.act) {
      case 'confirm':
        closing = state.roundId;
        dialog.returnValue = '';
        dialog.showModal();
        break;
      case 'place': change('play', selected); break;
      case 'answer': change('play', ...choices); break;
      case 'take': passed = true; showRound(state); break;
      case 'start': case 'join': case 'close': case 'again': case 'decline': change(data.act); break;
    }
  });
  window.addEventListener('popstate', route);
  window.addEventListener('online', () => sync());
  window.addEventListener('pageshow', e => { if (e.persisted) sync(); });
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) clearTimeout(timer);
    else sync();
  });
  route();
})();
