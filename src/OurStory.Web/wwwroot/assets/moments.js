(function () {
  'use strict';

  // 跨天只刷新周历。日记列表里的搜索框和未提交的文字保持原样。
  if (document.querySelector('.moment-calendar')) window.addEventListener('site-day-changed', async () => {
    const week = document.querySelector('.moment-calendar');
    const url = new URL(location.href);
    url.searchParams.set('focus', week.dataset.focus);
    try {
      const result = await fetch(url, {
        cache: 'no-store', redirect: 'error', headers: { 'X-Week-Viewer': document.body.dataset.viewer }
      });
      if (!result.ok) return;
      const page = new DOMParser().parseFromString(await result.text(), 'text/html');
      const refreshed = page.querySelector('.moment-calendar');
      if (refreshed) week.replaceWith(refreshed);
    } catch { /* 保留原周历。 */ }
  });

/* 留言：回复框跟着被回复的那条走，取消后回到最下面 */
  const timeline = document.querySelector('.moment-timeline');
  if (timeline) {
    timeline.addEventListener('click', event => {
      if (event.target.closest('.moment-card')) history.replaceState({ ...history.state, diaryY: scrollY }, '');
    });
    window.addEventListener('pageshow', () => {
      if (!Number.isFinite(history.state?.diaryY)) return;
      window.scrollTo({ top: history.state.diaryY, behavior: 'instant' });
      history.replaceState({ ...history.state, diaryY: null }, '');
    });
  }
  const previous = document.querySelector('.moment-article .back-moments');
  if (previous && document.referrer) {
    const referrer = new URL(document.referrer);
    const memories = /^\/memories(?:\/(today|calendar|year|timeline|map))?\/?$/.test(referrer.pathname);
    if (referrer.origin === location.origin && (memories || referrer.pathname === '/moments')) {
      previous.href = referrer.pathname + referrer.search;
      if (memories) previous.lastChild.textContent = '返回回忆';
      previous.addEventListener('click', event => {
        const nav = window.navigation;
        const cameFrom = nav?.entries?.()[nav.currentEntry.index - 1]?.url;
        if (event.ctrlKey || event.metaKey || event.shiftKey || !cameFrom) return;
        const url = new URL(cameFrom);
        if (url.origin !== location.origin || url.pathname !== referrer.pathname || url.search !== referrer.search) return;
        event.preventDefault();
        history.back();
      });
    }
  }
  const respond = document.querySelector('.moment-article > .comments > #respond');
  if (respond) {
    const parentInput = respond.querySelector('input[name="replyTo"]');
    const title = respond.querySelector('[data-respond-title]');
    const cancel = respond.querySelector('.cancel-comment-reply');
    const textarea = respond.querySelector('textarea');
    const defaultTitle = '写下想说的话';
    const form = respond.querySelector('form');
    const submit = form.querySelector('[type=submit]');
    const feedback = form.querySelector('[data-comment-feedback]');
    let posting = false, uncertain = false;
    const keepVisible = () => {
      if (document.activeElement !== textarea) return;
      textarea.scrollIntoView({ block: 'nearest', behavior: 'instant' });
      if (window.visualViewport?.height > 280) submit.scrollIntoView({ block: 'nearest', behavior: 'instant' });
    };
    window.visualViewport?.addEventListener('resize', keepVisible);
    form.addEventListener('submit', async event => {
      event.preventDefault();
      if (posting || event.isComposing || new URL(form.action).origin !== location.origin) return;
      if (!navigator.onLine) {
        feedback.hidden = false;
        feedback.textContent = '网络已断开，输入已保留在本页。';
        return;
      }
      if (uncertain && !confirm('上次留言未确认。请先在另一窗口查看是否已送达，确认仍要重新提交吗？')) return;
      const body = new FormData(form);
      const fields = [...form.querySelectorAll('textarea, input:not([type=hidden]), button')];
      posting = true;
      fields.forEach(field => { field.disabled = true; });
      feedback.hidden = false;
      feedback.textContent = '正在发送留言…';
      const abort = new AbortController();
      const timer = setTimeout(() => abort.abort(), 30000);
      try {
        const result = await fetch(form.action, {
          method: 'POST', body, signal: abort.signal, redirect: 'error', headers: { Accept: 'application/json' }
        });
        const data = await result.json();
        if (!result.ok || !Number.isInteger(data.id)) {
          if (!data.error) throw new Error();
          uncertain = false;
          feedback.textContent = data.error;
          return;
        }
        textarea.value = '';
        feedback.textContent = '留言已发送。';
        const url = new URL(location.href);
        url.searchParams.delete('replyTo');
        url.hash = 'comment-' + data.id;
        if (url.pathname + url.search === location.pathname + location.search) {
          history.replaceState({ ...history.state }, '', url);
          location.reload();
        } else location.replace(url);
      } catch {
        uncertain = true;
        feedback.textContent = '发送结果未确认，输入已保留。请先查看留言，避免重复发送。';
      } finally {
        clearTimeout(timer);
        posting = false;
        fields.forEach(field => { field.disabled = false; });
      }
    });
    // 表单原来待的地方，取消回复时按它放回去
    const home = document.createComment('respond');
    respond.parentNode.insertBefore(home, respond);

    const reset = () => {
      home.parentNode.insertBefore(respond, home.nextSibling);
      respond.classList.remove('is-inline');
      if (parentInput) parentInput.value = '0';
      if (title) title.textContent = defaultTitle;
      if (cancel) cancel.hidden = true;
    };

    const replyTo = (item, name) => {
      if (respond.parentNode === item) {
        reset();
        return;
      }
      item.appendChild(respond);
      respond.classList.add('is-inline');
      if (parentInput) parentInput.value = item.id.replace('comment-', '');
      if (title) title.textContent = '回复 @' + name;
      if (cancel) cancel.hidden = false;
    };

    document.querySelectorAll('[data-reply-to]').forEach((link) => {
      link.addEventListener('click', (event) => {
        const item = link.closest('.comment');
        if (!item) return;
        event.preventDefault();
        if (posting) return;
        replyTo(item, link.dataset.replyName || '');
        if (textarea) textarea.focus({ preventScroll: true });
        respond.scrollIntoView({ block: 'nearest' });
      });
    });

    if (cancel) {
      cancel.addEventListener('click', (event) => {
        event.preventDefault();
        if (!posting) reset();
      });
    }

    // 没有 JS 时点「回复」是带着 ?replyTo= 重新加载的，这里把表单接着搬到位
    if (parentInput && parentInput.value !== '0') {
      const target = document.getElementById('comment-' + parentInput.value);
      if (target) {
        const name = target.querySelector('.comment-name');
        replyTo(target, name ? name.textContent.trim() : '');
      } else {
        // 要回的那条已经不在了，当成写新留言，别提交一个挂空的 parentId
        reset();
      }
    }
  }

/* 留言：复制这一条的直链 */
  document.querySelectorAll('[data-comment-link]').forEach((link) => {
    const label = link.querySelector('span');
    if (!label) return;
    const text = label.textContent;

    link.addEventListener('click', (event) => {
      if (!navigator.clipboard) return;
      event.preventDefault();
      const url = new URL(link.getAttribute('href'), window.location.href).href;
      navigator.clipboard.writeText(url).then(() => {
        label.textContent = '已复制';
        link.classList.add('is-copied');
        window.setTimeout(() => {
          label.textContent = text;
          link.classList.remove('is-copied');
        }, 1600);
      }, () => {
        // 剪贴板被浏览器挡了就退回普通锚点
        window.location.hash = link.getAttribute('href');
      });
    });
  });

/* 留言：直链指向的那条被折叠了的话，先展开再滚过去 */
  const revealComment = () => {
    if (!window.location.hash.startsWith('#comment-')) return;
    const target = document.getElementById(window.location.hash.slice(1));
    if (!target) return;

    let opened = false;
    for (let box = target.closest('details'); box; box = box.parentElement.closest('details')) {
      if (!box.open) {
        box.open = true;
        opened = true;
      }
    }
    if (opened) target.scrollIntoView({ block: 'center' });
  };

  revealComment();
  window.addEventListener('hashchange', revealComment);

/* 受密码保护的文章：就地校验，不跳转到异常页 */
  const protectedForm = document.querySelector('.article-body form.protected');
  if (protectedForm) {
    const password = protectedForm.querySelector('input[name="protectPassword"]');
    const submit = protectedForm.querySelector('input[type="submit"]');
    if (password) password.setAttribute('placeholder', '输入这篇记录的访问密码');
    if (submit) submit.value = '解锁这篇记录';

    protectedForm.addEventListener('submit', async (event) => {
      event.preventDefault();
      if (!password || !password.value) {
        window.ccShowModal({ title: '还没有输入密码', message: '输入密码后再试一次吧。', eyebrow: 'PRIVATE MOMENT', icon: 'lock' });
        return;
      }

      if (submit) {
        submit.disabled = true;
        submit.value = '验证中…';
      }

      try {
        const response = await fetch(protectedForm.action, {
          method: 'POST',
          body: new FormData(protectedForm),
          credentials: 'same-origin'
        });

        if (response.ok) {
          window.location.reload();
          return;
        }

        const html = await response.text();
        const page = new DOMParser().parseFromString(html, 'text/html');
        const detail = page.querySelector('[data-exception-message], .container');
        window.ccShowModal({
          title: '密码不正确',
          message: detail ? detail.textContent.trim() : '请检查密码后重新输入。',
          eyebrow: 'PRIVATE MOMENT',
          icon: 'circle-alert',
          button: '重新输入'
        });
        password.focus();
      } catch (error) {
        window.ccShowModal({ title: '暂时无法验证', message: '网络似乎开了个小差，请稍后再试。', eyebrow: 'OUR STORY', icon: 'wifi-off' });
      } finally {
        if (submit) {
          submit.disabled = false;
          submit.value = '解锁这篇记录';
        }
      }
    });
  }
}());
