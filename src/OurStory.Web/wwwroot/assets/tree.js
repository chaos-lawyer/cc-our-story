// 防止连点重复提交，浏览器从往返缓存恢复时重新启用。
(() => {
  const form = document.querySelector('.garden-water');
  if (!form) return;
  const button = form.querySelector('button');
  form.addEventListener('submit', event => {
    if (button.disabled) event.preventDefault();
    button.disabled = true;
  });
  window.addEventListener('pageshow', () => { button.disabled = false; });
})();
