(function(root, factory) {
  'use strict';
  if (typeof module === 'object' && module.exports) module.exports = factory();
  else root.DesktopUpdates = factory();
})(typeof globalThis === 'object' ? globalThis : this, function() {
  'use strict';
  const releases = 'https://github.com/DabbleLabs-UK/claude-usage-desktop/releases/latest';

  function init(document, bridge) {
    if (!bridge || typeof bridge.postMessage !== 'function' || typeof bridge.addEventListener !== 'function') return false;
    const banner = document.getElementById('updateBanner');
    const text = document.getElementById('updateText');
    const restart = document.getElementById('updateRestart');
    const retry = document.getElementById('updateRetry');
    const link = document.getElementById('updateLink');
    let state = null;
    let busy = false;
    function render(next) {
      state = next;
      const visible = !!next && (['downloading', 'ready', 'installing', 'manual'].includes(next.status)
        || (next.status === 'error' && !!next.version));
      banner.classList.toggle('hidden', !visible);
      restart.hidden = !visible || next.status !== 'ready';
      retry.hidden = !visible || next.status !== 'error';
      restart.disabled = busy;
      retry.disabled = busy;
      link.hidden = !visible || !['error', 'manual'].includes(next.status);
      link.href = releases;
      link.textContent = 'Download page';
      if (!visible) return;
      if (next.status === 'downloading') {
        const percent = Number.isFinite(next.percent) ? ' (' + Math.max(0, Math.min(100, Math.floor(next.percent))) + '%)' : '';
        text.textContent = 'Downloading v' + next.version + percent;
      } else if (next.status === 'ready') text.textContent = 'Update v' + next.version + ' ready.';
      else text.textContent = next.message || 'Update status unavailable.';
    }
    bridge.addEventListener('message', function(event) {
      if (!event.data || event.data.type !== 'desktop-update-state') return;
      busy = event.data.state && event.data.state.status === 'installing';
      render(event.data.state);
    });
    restart.addEventListener('click', function() {
      if (busy || !state || state.status !== 'ready') return;
      busy = true;
      restart.disabled = true;
      bridge.postMessage({ type: 'updates:install' });
    });
    retry.addEventListener('click', function() {
      if (busy || !state || state.status !== 'error') return;
      busy = true;
      retry.disabled = true;
      text.textContent = 'Checking for updates...';
      bridge.postMessage({ type: 'updates:check' });
    });
    bridge.postMessage({ type: 'updates:subscribe' });
    return true;
  }
  return { init: init };
});
