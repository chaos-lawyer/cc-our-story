(() => {
  const root = document.documentElement, form = document.querySelector('.outfits');
  const bars = [...document.querySelectorAll('meta[data-theme-color]')];
  const syncBar = () => {
    const nav = getComputedStyle(root).getPropertyValue('--season-nav').trim();
    if (nav) bars.forEach(bar => { bar.content = nav; });
  };
  if (form) {
    form.addEventListener('click', event => {
      if (event.target.matches('input[name=fixedSkin]')) form.querySelector('[name=mode][value=fixed]').checked = true;
      if (event.target.matches('input[name=keepFestivalAuto]') && event.target.checked) form.querySelector('[name=mode][value=fixed]').checked = true;
    });
    form.addEventListener('change', () => {
      const level = form.querySelector('input[name=level]:checked').value;
      form.querySelectorAll('[data-outfit]').forEach(a => { a.href = '/?trySkin=' + a.dataset.outfit + '&level=' + level; });
    });
  }
  new MutationObserver(syncBar).observe(root,{attributes:true,attributeFilter:['data-theme','data-skin']});
  addEventListener('DOMContentLoaded',syncBar);
  let timer, busy = false;
  const trying = document.querySelector('[data-trying]');
  const endpoint = new URL('/api/appearance', location.origin);
  if (trying && root.dataset.skin) {
    endpoint.searchParams.set('trySkin', root.dataset.skin);
    endpoint.searchParams.set('level', root.dataset.skinLevel);
  }
  const schedule = () => {
    clearTimeout(timer);
    if (!document.hidden && document.body.dataset.viewer) timer = setTimeout(refresh, Math.max(15000,Math.min(15*60*1000,Number(root.dataset.nextDay)-Date.now()+1000)));
  };
  function apply(state) {
    root.classList.toggle('is-dressed',!!state?.id);
    [...root.style].filter(k => /^--s[lds]-/.test(k)).forEach(k => root.style.removeProperty(k));
    const style = document.createElement('span').style;
    style.cssText = state?.style || '';
    for (const key of style) if (/^--s[lds]-/.test(key)) root.style.setProperty(key,style.getPropertyValue(key));
    for (const [key,value] of Object.entries({skin:state?.id,skinLevel:state?.level,pattern:state?.pattern,reaction:state?.reaction,pinsOnTop:state?.pinsOnTop})) {
      if (value) root.dataset[key] = value; else delete root.dataset[key];
    }
    if (!state?.id) bars.forEach(bar => { bar.content = (root.dataset.themeMode === 'auto' ? bar.dataset.themeColor : root.dataset.theme) === 'dark' ? '#17151b' : '#fffaf8'; });
  }
  async function refresh() {
    if (busy || document.hidden || !document.body.dataset.viewer) return;
    busy = true;
    try {
      const res = await fetch(endpoint,{cache:'no-store',signal:AbortSignal.timeout(8000)});
      if (!res.ok) {
        if ([401,403,404].includes(res.status)) apply(null);
        return;
      }
      const state = await res.json();
      if (String(state.viewer) !== document.body.dataset.viewer) { apply(null); return; }
      if (state.reduceMotion) root.dataset.reduceMotion = 'true';
      else delete root.dataset.reduceMotion;
      const changed = state.day !== root.dataset.siteDay || state.zone !== root.dataset.siteZone;
      Object.assign(root.dataset,{siteDay:state.day,siteZone:state.zone,nextDay:state.nextDay});
      apply(state);
      if (changed) window.dispatchEvent(new Event('site-day-changed'));
    } catch { /* 离线期间保留页面与草稿。 */ }
    finally { busy = false; schedule(); }
  }
  addEventListener('pageshow',event => { if (event.persisted) refresh(); });
  document.addEventListener('visibilitychange',() => { if (!document.hidden) refresh(); else clearTimeout(timer); });
  schedule();
})();
