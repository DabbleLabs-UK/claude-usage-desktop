'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const updates = require('../../wwwroot/desktop-updates.js');

function fixture() {
  const elements = {};
  for (const id of ['updateBanner', 'updateText', 'updateRestart', 'updateRetry', 'updateLink']) {
    elements[id] = { hidden: true, disabled: false, textContent: '', handlers: {},
      classList: { toggle(name, hidden) { this[name] = hidden; } },
      addEventListener(name, handler) { this.handlers[name] = handler; } };
  }
  const sent = [];
  const bridge = { postMessage(message) { sent.push(message); },
    addEventListener(name, handler) { this.receive = handler; } };
  updates.init({ getElementById(id) { return elements[id]; } }, bridge);
  return { elements, sent, receive(state) { bridge.receive({ data: { type: 'desktop-update-state', state } }); } };
}

test('ordinary LAN browsers have no installation bridge', () => {
  assert.equal(updates.init({}, undefined), false);
  assert.equal(updates.init({}, { postMessage() {} }), false);
});
test('native ready update enables one explicit install request, never installs on receipt', () => {
  const f = fixture();
  assert.deepEqual(f.sent, [{ type: 'updates:subscribe' }]);
  f.receive({ status: 'ready', version: '0.9.0' });
  assert.equal(f.elements.updateRestart.hidden, false);
  assert.equal(f.elements.updateLink.hidden, true);
  assert.equal(f.sent.length, 1);
  f.elements.updateRestart.handlers.click();
  f.elements.updateRestart.handlers.click();
  assert.deepEqual(f.sent[1], { type: 'updates:install' });
  assert.equal(f.sent.length, 2);
});
test('download progress is bounded and unavailable/unknown checks stay unobtrusive', () => {
  const f = fixture();
  f.receive({ status: 'downloading', version: '0.9.0', percent: 180 });
  assert.equal(f.elements.updateText.textContent, 'Downloading v0.9.0 (100%)');
  assert.equal(f.elements.updateRestart.hidden, true);
  f.receive({ status: 'error', version: null, message: 'Offline' });
  assert.equal(f.elements.updateBanner.classList.hidden, true);
  f.receive(null);
  assert.equal(f.elements.updateBanner.classList.hidden, true);
});
test('download error offers fixed manual fallback and acknowledged retry can be repeated', () => {
  const f = fixture();
  const failed = { status: 'error', version: '0.9.0', message: '<not markup>', releaseUrl: 'https://evil.test/' };
  f.receive(failed);
  assert.equal(f.elements.updateText.textContent, '<not markup>');
  assert.equal(f.elements.updateLink.href, 'https://github.com/DabbleLabs-UK/claude-usage-desktop/releases/latest');
  f.elements.updateRetry.handlers.click();
  f.elements.updateRetry.handlers.click();
  assert.equal(f.sent.length, 2);
  f.receive(failed);
  assert.equal(f.elements.updateRetry.disabled, false);
  f.elements.updateRetry.handlers.click();
  assert.equal(f.sent.length, 3);
});
