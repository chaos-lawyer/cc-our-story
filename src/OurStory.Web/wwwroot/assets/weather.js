/* 天气只服务当前页面。查询不携带日记内容，当前位置不写入表单、URL 或本机存储。 */
(function () {
  'use strict';
  const root = document.documentElement;
  const viewer = Number(document.body.dataset.viewer);
  const home = document.querySelector('[data-weather-home]');
  const diary = document.querySelector('[data-weather-diary]');
  if (!viewer || !(home || diary)) return;
  const scope = home || diary.closest('form');
  // 来源中可能包含 URL 和声明，按原文显示，不解析成 HTML 或主动访问外站。
  const source = data => ['数据来自和风天气', ...(data.attributions ?? [])].join(' · ');
  let request;
  async function query(body) {
    request?.abort();
    const controller = request = new AbortController();
    const timeout = setTimeout(() => controller.abort(), 5000);
    try {
      const token = scope.querySelector('[name="__RequestVerificationToken"]').value;
      const response = await fetch('/api/weather', {
        method: 'POST', cache: 'no-store', redirect: 'error', signal: controller.signal,
        headers: { 'Content-Type': 'application/json', RequestVerificationToken: token },
        body: JSON.stringify({ ...body, viewer })
      });
      if (response.status !== 200) return null;
      const data = await response.json();
      if (controller.signal.aborted || (body.purpose !== 'date' && (data.viewer !== viewer || !(data.validFor > 0)))) return null;
      return data;
    } catch { return null; }
    finally { clearTimeout(timeout); }
  }

  if (diary) {
    const $ = key => diary.querySelector('[data-weather-' + key + ']');
    const date = scope.elements.namedItem('Input.MomentDate');
    const weather = scope.elements.namedItem('Input.Weather');
    const tools = $('tools'), result = $('result'), use = $('use'), notice = $('notice');
    const city = $('city'), region = $('region');
    const manual = '暂时没有实况，可以手选天气。';
    let today = diary.dataset.today, midnight = Date.parse(diary.dataset.midnight);
    let version = 0, applied, proposal, changing = false, previous, expiry, rollover;
    const invalidate = () => {
      version++;
      request?.abort();
      clearTimeout(expiry);
      proposal = null;
      use.hidden = true;
    };
    const canOffer = () => today === date.value && Date.now() < midnight && !document.hidden;
    const validity = () => {
      if (applied === date.value) notice.hidden = true;
      else if (applied) {
        $('notice-text').textContent = '已采用的天气属于 ' + applied + '，要留在这篇日记里吗？';
        notice.hidden = false;
      } else notice.hidden = true;
      tools.hidden = !canOffer();
      diary.hidden = tools.hidden && notice.hidden;
    };
    async function suggest(place) {
      if (!canOffer()) return;
      invalidate();
      const job = version, day = date.value;
      result.textContent = '正在查询天气…';
      const data = await query({ purpose: 'diary', day, ...place });
      if (job !== version || !canOffer() || day !== date.value) return;
      if (!data || data.today !== day) { result.textContent = manual; return; }
      const temp = Number.isFinite(data.celsius) ? data.celsius + '°C' : null;
      const suffix = !data.label ? '请手选天气' : data.label === data.description ? null : '记为' + data.label;
      result.textContent = [data.city, data.description, temp, data.time + ' 取得', suffix, source(data)].filter(Boolean).join(' · ');
      if (data.label && Array.from(weather.options).some(option => option.value === data.label)) {
        proposal = { day, label: data.label, until: Date.now() + data.validFor * 1000 };
        use.hidden = false;
      }
      expiry = setTimeout(() => {
        invalidate();
        result.textContent = '实况已过期，可重新查询或手选。';
      }, data.validFor * 1000);
    }
    function choose(label) {
      changing = true;
      weather.value = label;
      for (const type of ['input', 'change']) weather.dispatchEvent(new Event(type, { bubbles: true }));
      changing = false;
    }
    use.addEventListener('click', () => {
      if (!proposal || !canOffer() || proposal.day !== date.value || Date.now() >= proposal.until) return;
      applied = proposal.day;
      choose(proposal.label);
      invalidate();
      validity();
      result.textContent = '已采用' + weather.value + '，仍可手选或选择不记录。';
    });
    $('keep').addEventListener('click', () => { applied = null; validity(); });
    $('clear').addEventListener('click', () => {
      applied = null;
      choose('');
      validity();
      result.textContent = '已清除天气。';
    });
    $('query').addEventListener('click', () => {
      if (city.value || diary.dataset.default === '1') suggest(city.value ? { city: city.value } : {});
      else result.textContent = '请先选择城市。';
    });
    city.addEventListener('change', () => { invalidate(); result.textContent = '点查询实况查看本次城市天气。'; });
    region.addEventListener('change', () => { invalidate(); result.textContent = '请核对定位区域后再查询。'; });
    $('locate').addEventListener('click', () => {
      invalidate();
      const job = version;
      const denied = () => {
        if (version === job) result.textContent = '无法定位，可换城市查询或手选天气。';
      };
      if (!window.isSecureContext || !navigator.geolocation || !canOffer()) return denied();
      result.textContent = '正在获取大致位置…';
      navigator.geolocation.getCurrentPosition(({ coords }) => {
        if (version !== job || !canOffer()) return;
        const coarse = n => Math.round(n * 100) / 100;
        suggest({ region: region.value, longitude: coarse(coords.longitude), latitude: coarse(coords.latitude) });
      }, denied, { enableHighAccuracy: false, maximumAge: 0, timeout: 8000 });
    });
    function manualChange() {
      if (changing) return;
      applied = null;
      invalidate();
      validity();
      result.textContent = '已手选。需要时可再次查询。';
    }
    function onDate() {
      if (date.value === previous) return;
      previous = date.value;
      invalidate();
      validity();
      if (tools.hidden) return;
      city.value = '';
      if (!weather.value && diary.dataset.default === '1') suggest({});
      else result.textContent = '可按本次城市或当前位置查询今天的天气。';
    }
    for (const type of ['input', 'change']) {
      date.addEventListener(type, onDate);
      weather.addEventListener(type, manualChange);
    }
    function scheduleDate() {
      clearTimeout(rollover);
      rollover = setTimeout(refreshDate, Math.max(1000, midnight - Date.now() + 300));
    }
    async function refreshDate() {
      if (document.hidden) return;
      invalidate();
      const job = version;
      result.textContent = '可以重新查询今天的天气。';
      validity();
      const data = await query({ purpose: 'date' });
      if (job !== version || !data) return;
      today = data.today;
      midnight = Date.parse(data.midnight);
      scheduleDate();
      if (canOffer() && tools.hidden) { previous = undefined; onDate(); }
      else validity();
    }
    window.addEventListener('pagehide', () => { invalidate(); clearTimeout(rollover); diary.hidden = true; });
    window.addEventListener('pageshow', e => { if (e.persisted) refreshDate(); });
    document.addEventListener('visibilitychange', () => {
      if (document.hidden) { invalidate(); validity(); }
      else refreshDate();
    });
    window.addEventListener('online', refreshDate);
    scope.addEventListener('write-complete', () => { invalidate(); clearTimeout(rollover); });
    onDate();
    scheduleDate();
  }
  if (!home) return;

  const hero = home.closest('.home-hero');
  const canvas = home.querySelector('canvas');
  const ctx = canvas.getContext('2d');
  if (!ctx || !window.IntersectionObserver) return;
  const reduce = matchMedia('(prefers-reduced-motion: reduce)');
  let visible = false, frame = 0, timer, reading, until = 0, version = 0, loading = false;
  let width = 0, height = 0, drops = [], last = 0;
  const allowed = () => visible && !document.hidden && !reduce.matches &&
    root.dataset.reduceMotion !== 'true' && !navigator.connection?.saveData && navigator.onLine;
  function stop() {
    cancelAnimationFrame(frame);
    frame = 0;
    home.hidden = true;
    delete root.dataset.weatherActive;
  }
  function size() {
    width = hero.clientWidth;
    height = hero.clientHeight;
    const scale = Math.min(devicePixelRatio || 1, 2);
    canvas.width = width * scale;
    canvas.height = height * scale;
    ctx.setTransform(scale, 0, 0, scale, 0, 0);
    const count = (width < 760 ? 6 : 12) * (1 + reading.strength);
    drops = Array.from({ length: count }, (_, i) => ({
      x: Math.random() * width, y: Math.random() * height,
      near: i % 2 === 0, seed: Math.random() * 6.28
    }));
  }
  function draw(now) {
    if (!allowed() || Date.now() >= until) { stop(); return; }
    frame = requestAnimationFrame(draw);
    if (now - last < 1000 / 24) return;
    const delta = Math.min(80, now - last) / 1000;
    last = now;
    if (hero.clientWidth !== width || hero.clientHeight !== height) size();
    const rain = reading.effect === 'rain';
    const dark = root.dataset.theme === 'dark';
    ctx.clearRect(0, 0, width, height);
    ctx.strokeStyle = dark ? '#bde9ff' : '#416d8e';
    ctx.fillStyle = dark ? '#fffaff' : '#789acb';
    for (const d of drops) {
      const speed = d.near ? 1 : .58;
      d.y += (rain ? 240 + 48 * reading.strength : 37) * speed * delta;
      d.x += (rain ? -45 : 12 * Math.cos(now / 1300 + d.seed)) * delta * speed;
      if (d.y > height + 10) { d.y = -10; d.x = Math.random() * width; }
      if (d.x < 0) d.x += width;
      if (d.x > width) d.x -= width;
      const edge = Math.abs(d.x / width - .5);
      ctx.globalAlpha = (.1 + Math.max(0, edge - .22) * 1.65) * speed;
      ctx.beginPath();
      if (rain) {
        ctx.lineWidth = d.near ? 1.4 : 1;
        ctx.moveTo(d.x, d.y);
        ctx.lineTo(d.x + 2 * speed, d.y - 13 * speed);
        ctx.stroke();
      } else {
        ctx.arc(d.x, d.y, 3 * speed, 0, Math.PI * 2);
        ctx.fill();
      }
    }
  }
  async function update() {
    clearTimeout(timer);
    if (!allowed()) {
      version++;
      loading = false;
      request?.abort();
      stop();
      return;
    }
    if (loading) return;
    if (Date.now() >= until) {
      stop();
      const current = ++version;
      loading = true;
      const data = await query({ purpose: 'home' });
      if (current !== version) return;
      loading = false;
      reading = data;
      until = Date.now() + (data?.validFor ?? 900) * 1000;
      if (!allowed()) return;
    }
    timer = setTimeout(update, Math.max(1000, until - Date.now() + 50));
    if (!frame && ['snow', 'rain'].includes(reading?.effect)) {
      root.dataset.weatherActive = reading.effect;
      home.querySelector('[data-weather-source]').textContent = source(reading);
      home.hidden = false;
      size();
      frame = requestAnimationFrame(draw);
    }
  }
  new IntersectionObserver(entries => { visible = entries.at(-1).isIntersecting; update(); }).observe(hero);
  new MutationObserver(update).observe(root, { attributes: true, attributeFilter: ['data-reduce-motion'] });
  window.addEventListener('site-day-changed', () => {
    version++;
    request?.abort();
    loading = false;
    until = 0;
    update();
  });
  reduce.addEventListener('change', update);
  navigator.connection?.addEventListener('change', update);
  document.addEventListener('visibilitychange', update);
  window.addEventListener('offline', update);
  window.addEventListener('online', update);
  window.addEventListener('pagehide', () => { visible = false; reading = undefined; until = 0; update(); });
  window.addEventListener('pageshow', e => {
    if (e.persisted) { visible = hero.getBoundingClientRect().bottom > 0; update(); }
  });
}());
