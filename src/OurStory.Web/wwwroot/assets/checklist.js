(() => {
  'use strict';
  const form = document.querySelector('.cl-ideas');
  if (form) {
    const all = form.querySelector('[data-select-all]');
    all.closest('label').hidden = false;
    const count = form.querySelector('[data-picked]');
    const submit = form.querySelector('[type=submit]');
    const checkboxes = scope => Array.from(scope.querySelectorAll('input[name=ideas]:enabled'));
    const available = checkboxes(form);
    const groups = [...form.querySelectorAll('[data-pick-group]')];
    const sync = () => {
      const selected = available.filter(option => option.checked).length;
      all.checked = available.length > 0 && selected === available.length;
      all.indeterminate = selected > 0 && selected < available.length;
      all.disabled = available.length === 0;
      count.textContent = available.length ? '已选 ' + selected + ' 件' : '已全部添加';
      submit.disabled = selected === 0;
      for (const button of groups) {
        const choices = checkboxes(button.closest('section'));
        button.hidden = choices.length === 0;
        button.textContent = choices.every(input => input.checked) ? '取消本组' : '选中本组';
      }
    };
    all.addEventListener('change', () => available.forEach(option => { option.checked = all.checked; }));
    for (const button of groups) {
      button.addEventListener('click', () => {
        const choices = checkboxes(button.closest('section'));
        const next = choices.some(input => !input.checked);
        choices.forEach(input => { input.checked = next; });
        sync();
      });
    }
    form.addEventListener('change', sync);
    window.addEventListener('pageshow', sync);
    sync();
  }
  for (const editor of document.querySelectorAll('.cl-editor')) {
    const upload = editor.elements.upload;
    upload.addEventListener('change', () => {
      upload.setCustomValidity(upload.files[0]?.size > 20 * 1024 * 1024 ? '照片超过 20 MB，请换一张。' : '');
      if (!upload.reportValidity()) return;
      if (upload.files.length && editor.elements.removePhoto) editor.elements.removePhoto.checked = false;
    });
  }
  const updated = document.querySelector('.cl-item[data-selected=true]');
  if (updated && updated.getBoundingClientRect().top > innerHeight - 130) {
    updated.scrollIntoView({ block:'center', behavior:'instant' });
  }
})();
