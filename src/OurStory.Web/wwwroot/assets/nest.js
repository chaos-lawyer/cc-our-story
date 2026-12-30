(() => {
  'use strict';
  function bindLetter() {
    const form = document.querySelector('[data-letter]');
    if (!form) return;
    const text = form.elements.Text;
    const date = form.elements.OpenOn;
    const send = form.querySelector('[data-send]');
    const syncDate = () => {
      if (send) send.hidden = date.value > date.min;
    };
    date.addEventListener('input', syncDate);
    syncDate();
    // 网络断开或服务端没有确认，仍在本页保留原文。封存内容不写到共享设备存储。
    form.addEventListener('submit', async event => {
      if (!event.submitter || !window.fetch) return;
      event.preventDefault();
      if (form.dataset.saving) return;
      const body = new FormData(form);
      body.set('action', event.submitter.value);
      if (body.get('action') === 'seal' && !body.get('OpenOn')) {
        form.querySelector('details').open = true;
        form.elements.OpenOn.focus();
        return;
      }
      form.dataset.saving = '1';
      const status = form.querySelector('[role=alert]');
      text.readOnly = true;
      status.textContent = '正在保存…';
      try {
        const response = await fetch('/letters', { method: 'POST', body, headers: { 'X-Requested-With': 'XMLHttpRequest' } });
        if (!response.redirected && response.ok && response.headers.get('Content-Type')?.includes('application/json')) {
          const result = await response.json();
          if (result.saved) {
            location.replace('/letters');
            return;
          }
        }
        if (!response.redirected && response.ok) {
          const page = new DOMParser().parseFromString(await response.text(), 'text/html');
          status.textContent = page.querySelector('[role=alert]')?.textContent || '请核对这封信。';
        } else throw new Error();
      } catch {
        status.textContent = '没能确认保存。原文还在，请先复制，再检查信箱。';
      } finally {
        delete form.dataset.saving;
        text.readOnly = false;
      }
    });
  }
  bindLetter();
  for (const reminder of document.querySelectorAll('[data-week-from]')) {
    const due = reminder.closest('form').elements.due;
    const checkbox = reminder.querySelector('input[type=checkbox]');
    const hint = reminder.querySelector('small');
    const syncReminder = () => {
      const first = reminder.dataset.weekFrom;
      checkbox.disabled = !due.value || due.value < first;
      reminder.querySelector('[data-week-option]').hidden = checkbox.disabled;
      hint.textContent = !due.value ? '选好日期后，可以设置提前一周提醒。'
        : due.value < first ? '距约定日期不足一周，不会提前一周提醒。'
        : due.value === first ? '如果今天的通知时间已过，不会补发提醒。' : '';
      hint.hidden = !hint.textContent;
    };
    due.addEventListener('input', syncReminder);
    due.addEventListener('change', syncReminder);
    syncReminder();
  }
  for (const field of document.querySelectorAll('[data-plan-return]')) {
    const form = field.closest('form');
    const { kind, date, returnDate } = form.elements;
    const earliest = returnDate.min;
    const labels = form.querySelectorAll('[data-plan-date-label]');
    const syncDates = () => {
      const travel = kind.value === 'travel';
      field.hidden = !travel;
      returnDate.disabled = !travel;
      returnDate.min = date?.value || earliest;
      if (date) date.required = travel && !!returnDate.value;
      if (kind.selectedOptions?.length) {
        for (const label of labels) label.textContent = kind.selectedOptions[0].dataset.dateLabel;
      }
    };
    kind.addEventListener('change', syncDates);
    date?.addEventListener('input', syncDates);
    returnDate.addEventListener('input', syncDates);
    syncDates();
  }
  const ideas = document.querySelector('.plan-ideas');
  if (ideas) {
    const title = ideas.closest('form').elements.title;
    const syncIdeas = () => { ideas.hidden = !!title.value.trim(); };
    title.addEventListener('input', syncIdeas);
    syncIdeas();
    for (const button of ideas.querySelectorAll('[data-plan-idea]')) button.addEventListener('click', () => {
      title.value = button.textContent.trim();
      syncIdeas();
      title.focus();
    });
  }
  const options = [...document.querySelectorAll('[data-option]')];
  const photos = [...document.querySelectorAll('[data-plan-photo]')];
  const validate = () => {
    const required = [...options, ...photos].some(e => e.value.trim());
    for (const input of options) input.required = required;
  };
  for (const element of [...options, ...photos]) element.addEventListener('input', validate);
  for (const select of photos) select.addEventListener('change', () => {
    const img = select.closest('label').nextElementSibling;
    img.hidden = !select.value;
    if (select.value) img.src = select.value;
    else img.removeAttribute('src');
  });
  for (const btn of document.querySelectorAll('[data-share]')) btn.addEventListener('click', async () => {
    const input = btn.previousElementSibling;
    input.select();
    try { await navigator.clipboard.writeText(input.value); btn.textContent = '已复制'; }
    catch { btn.textContent = '已选中，请复制'; }
  });
})();
