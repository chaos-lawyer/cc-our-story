(function () {
  'use strict';
  const banner = document.querySelector('[data-photo-warning]');
  if (!banner) return;
  fetch('/admin/synology?handler=Status', { cache: 'no-store' })
    .then(response => response.ok ? response.json() : null)
    .then(status => {
      if (!status?.warning) return;
      banner.querySelector('span').textContent = status.warning;
      banner.hidden = false;
    }).catch(() => {});
}());
