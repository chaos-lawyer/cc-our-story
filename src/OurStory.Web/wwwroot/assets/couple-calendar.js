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
  const panels = calendar.querySelector('.day-detail');
  if (!panels) return;
  const compose = document.querySelector('.dock-compose');
  const update = () => {
    const day = /^#day-(\d+)$/.exec(location.hash)?.[1];
    const selected = (day && panels.querySelector('#day-' + day)) || panels.querySelector('.initial');
    const number = selected.id.slice(4);
    const selectedDay = scope.querySelector('[name=day]');
    if (selectedDay) selectedDay.value = number;
    if (compose) compose.href = selected.querySelector('.day-write').href;
    for (const cell of calendar.querySelectorAll('.mem-day')) {
      const active = cell.dataset.day === number;
      cell.classList.toggle('picked', active);
      cell.setAttribute('aria-label', cell.title + (active ? '，已选中' : ''));
    }
  };
  window.addEventListener('hashchange', update);
  window.addEventListener('pageshow', update);
  update();
})();
