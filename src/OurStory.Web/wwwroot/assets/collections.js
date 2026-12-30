(() => {
  'use strict';
  const form = document.querySelector('.sc-pick');
  const count = form?.querySelector('[data-pick-count]');
  if (count) {
    const groups = [...form.querySelectorAll('[data-trip-select]')].map(button => ({
      button, items: [...button.closest('.sc-trip-group').querySelectorAll('[name=picked]')]
    }));
    const update = () => {
      const selected = form.querySelectorAll('[name=picked]:enabled:checked').length;
      count.textContent = selected ? '已选 ' + selected + ' 项' : '请先选择回忆';
      form.querySelector('.sc-save button').disabled = selected === 0;
      for (const {button, items} of groups) {
        button.textContent = items.every(i => i.checked) ? '取消全选' : '全选';
      }
    };
    for (const {button, items} of groups) {
      button.hidden = false;
      button.addEventListener('click', () => {
        const include = items.some(i => !i.checked);
        items.forEach(i => { i.checked = include; });
        update();
      });
    }
    // 同一页挑片中途去补日记，回来只勾回仍然可选的照片。禁用存储时仍可正常挑选。
    const write = document.querySelector('[data-pick-write]');
    if (write && form.dataset.selection) {
      const key = 'story-photo-selection';
      const choices = [...form.querySelectorAll('input[data-choice]:enabled')];
      write.addEventListener('click', () => {
        try {
          sessionStorage.setItem(key, JSON.stringify({
            page:form.dataset.selection, until:Date.now()+7200000,
            marked:choices.filter(c => c.checked).map(c => c.dataset.choice)
          }));
        } catch { /* 当前浏览器未允许临时存储 */ }
      });
      try {
        const draft = JSON.parse(sessionStorage.getItem(key));
        sessionStorage.removeItem(key);
        if (draft?.page === form.dataset.selection && draft.until > Date.now() && Array.isArray(draft.marked)) {
          for (const option of choices) option.checked = draft.marked.includes(option.dataset.choice);
        }
      } catch { /* 忽略不可用的临时勾选 */ }
    }
    form.addEventListener('change', update);
    window.addEventListener('pageshow', update);
    update();
  }
  const print = document.querySelector('[data-print-volume]');
  if (!print) return;
  const notice = document.querySelector('[data-print-status]');
  print.hidden = false;
  print.addEventListener('click', async () => {
    print.disabled = true;
    const images = [...document.querySelectorAll('.sc-print-photo')];
    const original = notice.textContent;
    notice.textContent = '正在准备打印图片…';
    try {
      await Promise.allSettled(images.map(img => img.decode()));
      const missing = images.filter(img => !img.naturalWidth).length;
      if (missing && !window.confirm('有 ' + missing + ' 张图片未能载入。仍要打印吗？')) return;
      window.print();
    } finally {
      notice.textContent = original;
      print.disabled = false;
    }
  });
})();
