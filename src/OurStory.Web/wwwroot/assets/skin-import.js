/* 本地试读只生成预览。保存时后端独立校验清单、文件边界、类型和像素。 */
(() => {
  const form = document.querySelector('#skin-upload'), input = form.elements.package;
  const out = form.querySelector('[data-import-preview]'), options = form.querySelector('details');
  let urls = [], ticket = 0, current;
  const clear = () => { out.replaceChildren(); urls.forEach(url => URL.revokeObjectURL(url)); urls = []; };
  const paint = () => {
    clear();
    if (!current) return;
    const { pack, blobs, file } = current;
    const labels = [...form.elements.festival.options].filter(o => (pack?.suggestedFestivals || [form.elements.festival.value]).includes(o.value));
    const name = pack?.name || form.elements.title.value || '我的装扮';
    const slots = pack?.art || { hero: 'image' };
    const girlLeft = out.dataset.girlLeft === 'true';
    const pins = girlLeft ? ['avatarGirl','avatarBoy'] : ['avatarBoy','avatarGirl'];
    const title = document.createElement('b');
    title.textContent = name + ' · v' + (pack?.version || 1) + ' · ' + Math.ceil(file.size/1024) + ' KiB · ' + (labels.map(o=>o.text).join('、') || '不限节日');
    if (pack?.pinsOnTop === true) title.append(' · 头像顶部佩戴');
    out.append(title);
    for (const scheme of ['light','dark']) {
      const day = scheme === 'light', article = document.createElement('article');
      const colors = pack?.[scheme];
      const color = (x,fallback) => /^#[0-9a-f]{6}$/i.test(x) ? x : fallback;
      article.style.backgroundColor = color(colors?.wash,day?'#ffe1c4':'#452935');
      article.style.color = color(colors?.accent,form.elements[scheme].value);
      for (const key of ['hero', ...pins]) {
        const image = blobs.get(slots[key]);
        if (!image) continue;
        const img = new Image();
        img.alt = {hero:'插画',avatarBoy:'男生挂件',avatarGirl:'女生挂件'}[key];
        if (key !== 'hero' && girlLeft && pack?.mirrorPinsOnSwap === true) img.style.transform = 'scaleX(-1)';
        img.src = URL.createObjectURL(image);
        urls.push(img.src); article.append(img);
      }
      article.append(day?'日间 · 两个人的小窝':'夜间 · 两个人的小窝');
      out.append(article);
    }
  };
  input.addEventListener('change',async () => {
    const file = input.files[0], seq = ++ticket;
    clear(); current = null;
    if (!file) return;
    const zip = /\.zip$/i.test(file.name);
    options.open = !zip;
    form.elements.title.required = !zip;
    try {
      if (file.size > (zip ? 12 : 4)*1048576) throw Error();
      const blobs = new Map(); let pack;
      if (zip) {
        const buf = await file.arrayBuffer();
        if (seq !== ticket) return;
        const view = new DataView(buf), read = (p) => view.getUint16(p,true);
        const decoder = new TextDecoder();
        for (let p = 0; view.getUint32(p,true) === 0x04034b50;) {
          const size = view.getUint32(p+18,true), n = read(p+26), data = p+30+n+read(p+28);
          if (read(p+8) || p+30+n>data || data+size>buf.byteLength || n>64 || blobs.size>5) throw Error();
          const key = decoder.decode(buf.slice(p+30,p+30+n));
          if (key === 'manifest.json' && size <= 16384) pack = JSON.parse(decoder.decode(buf.slice(data,data+size)));
          else if (/^[a-z0-9-]+\.(webp|png|jpg)$/.test(key)) blobs.set(key,file.slice(data,data+size,'image/'+key.split('.').pop()));
          else throw Error();
          p = data+size;
        }
        if (pack?.format !== 'ccskin' || !blobs.has(pack.art?.hero)) throw Error();
      } else {
        if (!/\.(png|jpe?g|webp)$/i.test(file.name)) throw Error();
        blobs.set('image',file);
      }
      current = { file, pack, blobs };
      paint();
    } catch { out.textContent = '无法预览，请检查文件。合集需先解压，再选单款皮肤包。'; }
  });
  options.addEventListener('input',paint);
  addEventListener('pagehide',clear);
  addEventListener('pageshow',e => { if (e.persisted) paint(); });
})();
