(() => {
  const calendar = document.querySelector('.couple-calendar');
  if (!calendar) return;
  const field = calendar.querySelector('.month-field input');
  if (field?.type === 'month') {
    const label = field.nextElementSibling;
    const sync = () => {
      const [year, month] = field.value.split('-');
      label.textContent = month ? year + ' 年 ' + Number(month) + ' 月' : '';
      field.parentElement.classList.toggle('localized', !!month);
    };
    field.addEventListener('input', sync);
    window.addEventListener('pageshow', sync);
    sync();
  }
  const scope = calendar.querySelector('.day-scope');
  if (scope) {
    scope.classList.add('ready');
    scope.querySelector('select').addEventListener('change', () => scope.requestSubmit());
  }
  const compose = document.querySelector('.dock-compose');
  const update = () => {
    const panels = calendar.querySelector('.day-detail');
    if (!panels) return;
    const day = /^#day-(\d+)$/.exec(location.hash)?.[1];
    const selected = (day && panels.querySelector('#day-' + day)) || panels.querySelector('.initial');
    const number = selected.id.slice(4);
    const selectedDay = scope.querySelector('[name=day]');
    if (selectedDay) selectedDay.value = number;
    calendar.querySelector('.day-display [name=selected]').value = number;
    if (compose) compose.href = selected.querySelector('.day-write').href;
    for (const cell of calendar.querySelectorAll('.mem-day')) {
      const active = cell.dataset.day === number;
      cell.classList.toggle('picked', active);
      cell.setAttribute('aria-label', cell.title + (active ? '，已选中' : ''));
    }
  };
  window.addEventListener('hashchange', update);
  window.addEventListener('pageshow', update);
  // 站点跨天时按原月份重新取数，不丢失刚修改的显示开关、筛选或所选日期。
  window.addEventListener('site-day-changed', async () => {
    const url = new URL(location.href);
    if (calendar.dataset.month) {
      url.searchParams.set('period', calendar.dataset.month);
      url.searchParams.set('day', calendar.querySelector('.day-display [name=selected]').value);
    }
    try {
      const result = await fetch(url, { cache: 'no-store', redirect: 'error' });
      if (!result.ok) return;
      const page = new DOMParser().parseFromString(await result.text(), 'text/html');
      if (page.body.dataset.viewer !== document.body.dataset.viewer) return;
      const fresh = page.querySelector('.couple-calendar');
      if (!fresh) return;
      for (const selector of ['.days-grid', '.day-legend', '.day-detail', '.days-list', '.days-next .day-period']) {
        const replacement = fresh.querySelector(selector);
        if (replacement) calendar.querySelector(selector)?.replaceWith(replacement);
      }
      if (calendar.dataset.month) {
        calendar.querySelector('.days-today')?.remove();
        const today = fresh.querySelector('.days-today');
        if (today) calendar.querySelector('.day-period').append(today);
      }
      update();
    } catch { /* 离线时保留已渲染的月份，仍可选日。 */ }
  });
  update();
})();
