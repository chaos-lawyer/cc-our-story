/* 回忆地图。底图是站内静态资源，坐标、选点与缩放只在当前页使用。 */
(function () {
  'use strict';

  const vertical = 1 / Math.cos(35 * Math.PI / 180);
  const wrap = value => value - 360 * Math.floor((value + 180) / 360);
  const clamp = (v, min, max) => Math.min(max, Math.max(min, v));
  const maximum = 480;

  // 去掉最大的一段空白经度，跨日期变更线的两张照片也能同时居中。
  function bounds(points) {
    const longs = points.map(p => p.lon).sort((a, b) => a - b);
    let gap = 0, west = longs[0], north = -90, south = 90;
    longs.forEach((value, i) => {
      const next = longs[i + 1] ?? longs[0] + 360;
      if (next - value > gap) { west = next; gap = next - value; }
    });
    for (const p of points) {
      north = Math.max(north, p.lat);
      south = Math.min(south, p.lat);
    }
    return { lon: wrap(west + (360 - gap) / 2), lat: (north + south) / 2,
      width: 360 - gap, height: (north - south) * vertical };
  }

  // 相邻点按屏幕距离聚合，放大后自然拆开。列表保留每个地点的全部日记。
  function clusters(points, screen, w, h) {
    const result = [], cells = new Map();
    const span = 48;
    for (const point of points) {
      const { x, y } = screen(point);
      if (x < 0 || x > w || y < 0 || y > h) continue;
      const col = Math.floor(x / span), row = Math.floor(y / span);
      let group;
      for (let i = col - 1; i <= col + 1 && !group; i++) {
        for (let j = row - 1; j <= row + 1 && !group; j++) {
          group = cells.get(i + '/' + j)?.find(p => Math.hypot(p.x - x, p.y - y) < span);
        }
      }
      if (!group) {
        group = { x, y, members: [] };
        const cell = col + '/' + row;
        if (!cells.has(cell)) cells.set(cell, []);
        cells.get(cell).push(group);
        result.push(group);
      }
      group.members.push(point);
    }
    return result;
  }

  async function mount(root) {
    const find = selector => root.querySelector(selector);
    const frame = find('.mm-frame');
    const canvas = find('canvas');
    const ctx = canvas.getContext('2d');
    const pins = find('.mm-pins');
    const list = find('ol');
    const clear = find('.mm-panel [data-fit]');
    const selection = find('.mm-selection');
    const points = Array.from(list.children, item => ({
      item, lat: Number(item.dataset.lat), lon: Number(item.dataset.lon),
      name: item.querySelector('strong').textContent
    }));
    const response = await fetch(root.dataset.baseMap, { mode: 'same-origin', credentials: 'omit', referrerPolicy: 'no-referrer' });
    if (!response.ok || !ctx) throw new Error();
    const data = await response.json();
    const land = new Path2D(data.land), water = new Path2D(data.water), rivers = new Path2D(data.rivers);
    const view = { lat: 0, lon: 0, scale: 1 };
    let width = 0, height = 0, minimum = 1, pending = 0;
    let selected = new Set();
    const screen = point => ({
      x: width / 2 + wrap(point.lon - view.lon) * view.scale,
      y: height / 2 + (view.lat - point.lat) * view.scale * vertical
    });

    function render() {
      if (!pending) pending = requestAnimationFrame(paint);
    }

    function paint() {
      pending = 0;
      const groups = clusters(points, screen, width, height);
      draw(groups);
      const fragment = document.createDocumentFragment();
      for (const group of groups) {
        const pin = find('template').content.firstElementChild.cloneNode(true);
        const members = group.members, count = members.length;
        const label = count > 1 ? members[0].name + '等 ' + count + ' 处地点' : members[0].name;
        pin.title = label;
        pin.setAttribute('aria-label', '查看' + label);
        pin.setAttribute('aria-pressed', String(members.some(p => selected.has(p))));
        pin.style.left = group.x + 'px';
        pin.style.top = group.y + 'px';
        if (count > 1) {
          pin.classList.add('is-cluster');
          pin.textContent = count > 99 ? '99+' : String(count);
        }
        pin.addEventListener('click', () => select(members));
        fragment.append(pin);
      }
      pins.replaceChildren(fragment);
      find('[data-zoom="in"]').disabled = view.scale >= maximum;
      find('[data-zoom="out"]').disabled = view.scale <= minimum;
    }

    function draw(groups) {
      const styles = getComputedStyle(frame);
      const color = key => styles.getPropertyValue('--mm-' + key).trim();
      const scale = view.scale, sy = scale * vertical;
      const offset = width / 2 - view.lon * scale;
      const equator = height / 2 + view.lat * sy;
      ctx.clearRect(0, 0, width, height);
      ctx.save();
      // 每个地理位置只画一次。跨 ±180° 时从另一侧接续底图。
      ctx.beginPath();
      ctx.rect(width / 2 - 180 * scale, equator - 90 * sy, 360 * scale, 180 * sy);
      ctx.clip();
      for (const copy of [-1, 0, 1]) {
        const x = offset + copy * 360 * scale;
        if (x + 180 * scale < 0 || x - 180 * scale > width) continue;
        ctx.save();
        ctx.translate(x, equator);
        ctx.scale(scale / 100, -sy / 100);
        ctx.fillStyle = color('land');
        ctx.fill(land, 'evenodd');
        ctx.strokeStyle = color('coast');
        ctx.lineWidth = 75 / scale;
        ctx.stroke(land);
        ctx.fillStyle = color('sea');
        ctx.fill(water, 'evenodd');
        if (scale >= 4) {
          ctx.lineWidth = clamp(scale / 14, .6, 2) * 100 / scale;
          ctx.strokeStyle = color('river');
          ctx.stroke(rivers);
        }
        ctx.restore();
      }

      const step = [.25, .5, 1, 2, 5, 10, 15, 30, 60].find(n => n * scale >= 65) || 60;
      ctx.strokeStyle = color('grid');
      ctx.lineWidth = 1;
      ctx.beginPath();
      for (let x = offset % (step * scale); x < width; x += step * scale) {
        ctx.moveTo(x, 0); ctx.lineTo(x, height);
      }
      for (let y = equator % (step * sy); y < height; y += step * sy) {
        ctx.moveTo(0, y); ctx.lineTo(width, y);
      }
      ctx.stroke();
      ctx.restore();

      const occupied = groups.map(({ x, y }) => [x - 25, y - 25, x + 25, y + 25]);
      occupied.push([0, 0, 94, 62], [width - 66, 0, width, 104]);
      if (!selection.hidden) occupied.push([0, height - 64, width, height]);
      // 优先标出相册里的地点，再为周围城市留出空间。
      ctx.textBaseline = 'middle';
      ctx.lineWidth = 3;
      ctx.lineJoin = 'round';
      ctx.strokeStyle = color('land');
      ctx.font = '600 12px ' + styles.fontFamily;
      ctx.fillStyle = color('pin-label');
      for (const { x, y, members } of groups) {
        const original = members[0].name;
        if (/^地图标记 [0-9]+$/.test(original)) continue;
        const name = (original.length > 9 ? Array.from(original).slice(0, 8).join('') + '…' : original)
          + (members.length > 1 ? '等 ' + members.length + ' 处' : '');
        const half = ctx.measureText(name).width / 2;
        const left = x - half, right = x + half;
        if (left < 7 || right > width - 7) continue;
        for (const mid of [y + 36, y - 36]) {
          if (mid < 12 || mid > height - 12) continue;
          if (occupied.some(([l, t, r, b]) => left < r && right > l && mid + 9 > t && mid - 9 < b)) continue;
          ctx.strokeText(name, left, mid);
          ctx.fillText(name, left, mid);
          occupied.push([left - 8, mid - 10, right + 8, mid + 10]);
          break;
        }
      }
      const rankLimit = scale < 2 ? 0 : scale < 6 ? 1 : scale < 16 ? 3 : scale < 35 ? 4 : 10;
      ctx.fillStyle = color('city');
      for (const [rank, lon, lat, name] of data.cities) {
        if (rank > rankLimit) break;
        const { x, y } = screen({ lon: lon / 100, lat: lat / 100 });
        if (x < 7 || x >= width - 28 || y < 12 || y > height - 12) continue;
        ctx.font = (rank <= 2 ? '500 12px ' : '11px ') + styles.fontFamily;
        const right = x + 8 + ctx.measureText(name).width;
        if (right > width - 5 || occupied.some(([l, t, r, b]) => x < r && right > l && y + 10 > t && y - 10 < b)) continue;
        occupied.push([x - 18, y - 15, right + 18, y + 15]);
        ctx.beginPath();
        ctx.arc(x, y, 1.8, 0, 2 * Math.PI);
        ctx.fill();
        ctx.strokeText(name, x + 6, y);
        ctx.fillText(name, x + 6, y);
      }
    }

    function fit(subset) {
      const box = bounds(subset);
      const overview = Math.min(width / 10, height / 8);
      const limit = subset.length === 1 ? Math.max(overview, selected.size ? view.scale : 0) : maximum;
      const scale = Math.min(limit, (width - 154) / (box.width || .001), (height - 150) / (box.height || .001));
      view.lat = box.lat;
      view.lon = box.lon;
      view.scale = clamp(scale, minimum, maximum);
      render();
    }

    function select(subset) {
      selected = new Set(subset);
      for (const p of points) p.item.hidden = selected.size > 0 && !selected.has(p);
      list.scrollTop = 0;
      clear.hidden = !selected.size;
      find('h2 small').textContent = (selected.size || points.length) + ' 处';
      selection.replaceChildren();
      selection.hidden = !selected.size;
      if (selected.size) {
        const label = document.createElement('span');
        const first = subset[0];
        label.textContent = selected.size > 1 ? '已选中附近 ' + selected.size + ' 处地点' : first.name;
        selection.append(label);
        if (selected.size === 1) {
          const link = document.createElement('a');
          link.href = first.item.querySelector('a').href;
          link.textContent = first.item.querySelectorAll('a').length > 1 ? '最近日记' : '读日记';
          selection.append(link);
        }
      }
      fit(selected.size ? subset : points);
    }

    // 鼠标以指针为锚点，双指以中点为锚点。平移和缩放共用同一个变换。
    function move(from, to, factor) {
      const scale = clamp(view.scale * factor, minimum, maximum);
      view.lon = wrap(view.lon + (from.x - width / 2) / view.scale - (to.x - width / 2) / scale);
      view.lat = clamp(view.lat - ((from.y - height / 2) / view.scale - (to.y - height / 2) / scale) / vertical, -90, 90);
      view.scale = scale;
      render();
    }
    const center = () => ({ x: width / 2, y: height / 2 });
    function zoom(factor) {
      const at = center();
      // 记录分散时，直接对着空白中心放大可能会丢失所有可见标记。
      if (factor > 1) {
        const visible = points.map(screen).filter(p => p.x >= 0 && p.x <= width && p.y >= 0 && p.y <= height);
        const fits = p => Math.abs(p.x - at.x) * factor < at.x - 24 && Math.abs(p.y - at.y) * factor < at.y - 24;
        if (visible.length && !visible.some(fits)) {
          const distance = p => Math.hypot(p.x - at.x, p.y - at.y);
          const closest = visible.reduce((a, b) => distance(a) < distance(b) ? a : b);
          move(closest, at, factor);
          return;
        }
      }
      move(at, at, factor);
    }
    const local = event => {
      const rect = canvas.getBoundingClientRect();
      return { x: event.clientX - rect.left, y: event.clientY - rect.top };
    };
    const touch = matchMedia('(max-width: 780px), (pointer: coarse)');
    const interact = find('.mm-interact');
    const leave = () => {
      frame.classList.remove('is-interactive');
      interact.setAttribute('aria-pressed', 'false');
      interact.textContent = '操作地图';
      find('.mm-note').textContent = '点标记看日记。点「操作地图」后拖动或双指缩放。';
      window.storyLayers?.close(frame);
    };
    interact.addEventListener('click', () => {
      if (frame.classList.contains('is-interactive')) return leave();
      frame.classList.add('is-interactive');
      interact.textContent = '退出操作';
      interact.setAttribute('aria-pressed', 'true');
      find('.mm-note').textContent = '拖动或双指缩放，退出后可继续滚动页面。';
      window.storyLayers?.open(frame, leave, interact);
    });
    touch.addEventListener('change', () => {
      if (!touch.matches && frame.classList.contains('is-interactive')) leave();
    });
    const pointers = new Map();
    function position() {
      const [a, b] = pointers.values();
      return b ? { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2, span: Math.max(1, Math.hypot(a.x - b.x, a.y - b.y)) }
        : { ...a, span: 1 };
    }
    canvas.addEventListener('pointerdown', event => {
      if (touch.matches && !frame.classList.contains('is-interactive')) return;
      if (event.button !== 0 || pointers.size >= 2) return;
      canvas.setPointerCapture(event.pointerId);
      pointers.set(event.pointerId, local(event));
    });
    canvas.addEventListener('pointermove', event => {
      if (!pointers.has(event.pointerId)) return;
      const start = position();
      pointers.set(event.pointerId, local(event));
      const end = position();
      move(start, end, end.span / start.span);
    });
    for (const action of ['lostpointercapture', 'pointerup', 'pointercancel']) {
      canvas.addEventListener(action, event => pointers.delete(event.pointerId));
    }
    canvas.addEventListener('wheel', event => {
      if (!event.ctrlKey && !event.metaKey && document.activeElement !== canvas) return;
      event.preventDefault();
      const at = local(event);
      move(at, at, Math.exp(-event.deltaY * .002));
    }, { passive: false });
    canvas.addEventListener('dblclick', event => move(local(event), center(), 2));
    canvas.addEventListener('keydown', event => {
      const pan = { ArrowLeft: [60, 0], ArrowRight: [-60, 0], ArrowUp: [0, 60], ArrowDown: [0, -60] };
      const at = center();
      if (Object.hasOwn(pan, event.key)) {
        const [x, y] = pan[event.key];
        move(at, { x: at.x + x, y: at.y + y }, 1);
      } else if (['+', '-', '='].includes(event.key)) {
        zoom(event.key === '-' ? .5 : 2);
      } else if (event.key === 'Home' || event.key === 'Escape') select([]);
      else return;
      event.preventDefault();
    });
    for (const button of root.querySelectorAll('[data-fit]')) button.addEventListener('click', () => select([]));
    for (const button of root.querySelectorAll('[data-zoom]')) {
      button.addEventListener('click', () => zoom(button.dataset.zoom === 'in' ? 2 : .5));
    }
    for (const point of points) {
      const button = point.item.querySelector('button');
      button.disabled = false;
      button.addEventListener('click', () => {
        select([point]);
        if (frame.getBoundingClientRect().top < 74) frame.scrollIntoView({ block: 'start' });
      });
    }
    const resize = () => {
      width = frame.clientWidth;
      height = frame.clientHeight;
      if (!width || !height) return;
      const dpr = Math.min(devicePixelRatio || 1, 2);
      canvas.width = Math.round(width * dpr);
      canvas.height = Math.round(height * dpr);
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      minimum = Math.max(.25, Math.min((width - 154) / 360, (height - 150) / 220));
      fit(selected.size ? Array.from(selected) : points);
      // 修改画布尺寸会清空像素。退出全屏时在本帧同步重绘，避免底图闪空或残留旧标记。
      cancelAnimationFrame(pending);
      paint();
    };
    frame.hidden = false;
    resize();
    new ResizeObserver(resize).observe(frame);
    new MutationObserver(render).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
    find('.mm-note').textContent = touch.matches ? '点标记看日记。点「操作地图」后拖动或双指缩放。' : '拖动或双指缩放，点标记查看日记。';
  }

  for (const root of document.querySelectorAll('[data-memory-map]')) {
    mount(root).catch(() => {
      root.querySelector('.mm-frame').hidden = true;
      root.querySelector('.mm-note').textContent = '底图暂时无法加载，仍可从地点列表打开日记。';
    });
  }
}());
