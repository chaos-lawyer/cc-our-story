(function () {
  'use strict';

  // 内容与访客访问分别提交。不要让另一份表单的刷新带走正在编辑的设置。
  const edit = document.querySelector('[data-module-edit]');
  if (edit) {
    const existing = edit.querySelector('[data-edit-status]');
    const state = existing || document.createElement('span');
    if (!existing) {
      state.className = 'module-edit-status';
      state.setAttribute('role', 'status');
      edit.querySelector('.form-actions')?.prepend(state);
    }

    let dirty = false;
    function changed() {
      if (dirty) return;
      dirty = true;
      edit.classList.add('has-changes');
      state.textContent = '更改尚未保存';
    }
    edit.addEventListener('input', changed);
    edit.addEventListener('change', changed);
    const atmosphere = edit.matches('[data-atmosphere-settings]');
    if (edit.querySelector('.admin-error') || (atmosphere && document.querySelector('.admin-error'))) changed();

    for (const other of document.querySelectorAll('form.site-privacy, .atmosphere-actions form, .atmosphere-try')) {
      if (!window.storyConfirm || !edit.requestSubmit) break;
      // 通用确认框就绪后才收起勾选框，脚本加载失败时仍需显式确认。
      const consent = other.querySelector('[data-privacy-consent]');
      const checkbox = consent?.querySelector('input');
      if (checkbox) {
        checkbox.required = false;
        consent.hidden = true;
      }
      other.addEventListener('submit', async event => {
        if (checkbox) checkbox.checked = !dirty && other.dataset.confirmed === 'yes';
        if (!dirty) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        delete other.dataset.confirmed;
        const save = await window.storyConfirm({
          title: '其他设置还没保存',
          text: atmosphere
            ? '角色操作只会使用已保存的公用规矩。请先保存修改，再单独操作角色。'
            : '切换访问权限会重新加载页面。请先保存当前修改，保存后再单独确认访问范围。',
          ok: '先保存设置', cancel: '继续编辑', icon: 'circle-alert', danger: false
        });
        if (save) edit.requestSubmit();
      }, true);
    }
    // 封存和发布前再次核对。确认前不触发通用离开保护的提交分支。
    const question = edit.matches('[data-affinity-question-editor]');
    const wish = edit.matches('[data-shop-form]');
    let checked = false;
    let pending = false;
    if (question || wish) {
      edit.addEventListener('submit', async event => {
        if (checked) return;
        event.preventDefault();
        event.stopImmediatePropagation();
        if (pending) return;
        pending = true;
        const field = name => edit.elements.namedItem('Input.' + name)?.value.trim() || '';
        const gift = wish && field('Gift') === 'true';
        const text = question
          ? [field('Text'), edit.querySelector('[data-affinity-options-container]').hidden ? '' : field('Options'),
            field('When') === 'date' ? field('OpenOn') + ' 开启' : field('When') === 'tonight' ? '现在开启' : '排进每日一题',
            '封存后不能修改或删除，开启后可作答。'].filter(Boolean).join('\n')
          : gift
            ? '「' + field('Title') + '」直接送给对方，仅双方可见，不扣心意。'
              + (field('OfferedDate') ? '想约在 ' + field('OfferedDate') + '，等对方回应。' : '随时都能约时间。')
            : '「' + field('Title') + '」定价 ' + field('Price') + ' 心意。'
              + (field('IsPrivate') === 'true' ? '仅双方可见。' : '允许访客访问时，访客也能看到。')
              + '兑换前可以收回。';
        const ok = await window.storyConfirm({
          title: question ? '确认封存这道题？' : gift ? '把这份心愿送给对方？' : '确认发布心愿？', text,
          ok: question ? '确认封存' : gift ? '送给你' : '确认发布', cancel: '继续修改',
          icon: question ? 'lock' : 'store', danger: false
        });
        pending = false;
        if (!ok) return;
        checked = true;
        edit.requestSubmit();
        checked = false;
      }, true);
    }
    edit.addEventListener('submit', event => {
      if (event.defaultPrevented) return;
      dirty = false;
      edit.classList.remove('has-changes');
      state.textContent = '正在保存…';
      edit.querySelectorAll('button[type="submit"]').forEach(button => { button.disabled = true; });
    });
    window.addEventListener('pageshow', event => {
      if (!event.persisted) return;
      edit.querySelectorAll('button[type="submit"]').forEach(button => { button.disabled = false; });
      changed();
    });
  }

  const backup = document.querySelector('[data-request-backup]');
  if (backup) {
    const button = backup.querySelector('button[type="submit"]');
    backup.addEventListener('submit', event => {
      if (button.disabled) {
        event.preventDefault();
        return;
      }
      button.disabled = true;
      document.querySelector('[data-backup-status]').textContent = '正在请求备份，请稍候…';
    });
  }
}());
