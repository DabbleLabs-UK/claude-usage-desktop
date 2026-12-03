'use strict';

const assert = require('node:assert/strict');
const layout = require('../../wwwroot/card-layout.js');

// Minimal DOM for controller behavior. Removing focused descendants clears focus,
// as replacing live browser nodes does; tests must restore it through the controller.
class Node {
  constructor(tag = 'div', dataset = {}, classes = []) {
    this.tag = tag;
    this.dataset = dataset;
    this.children = [];
    this.parentNode = null;
    this.listeners = {};
    this.attributes = {};
    this.style = {};
    this.hidden = false;
    this.disabled = false;
    this.textContent = '';
    this.scrollTop = 0;
    this.bounds = { top: 0, bottom: tag === 'button' ? 44 : 600 };
    const names = new Set(classes);
    this.classList = {
      contains: name => names.has(name),
      add: name => names.add(name),
      remove: name => names.delete(name),
      toggle(name, on) { on = on === undefined ? !names.has(name) : on; if (on) names.add(name); else names.delete(name); return on; }
    };
  }
  matches(selector) {
    if (selector.startsWith('.')) return this.classList.contains(selector.slice(1));
    const match = selector.match(/^\[data-([a-z-]+)(?:="([^"]*)")?\]$/);
    if (match) {
      const key = match[1].replace(/-([a-z])/g, (_, letter) => letter.toUpperCase());
      return this.dataset[key] !== undefined && (match[2] === undefined || this.dataset[key] === match[2]);
    }
    return this.tag === selector;
  }
  closest(selector) { return this.matches(selector) ? this : this.parentNode ? this.parentNode.closest(selector) : null; }
  querySelector(selector) {
    for (const node of this.children) {
      if (node.matches(selector)) return node;
      const found = node.querySelector(selector);
      if (found) return found;
    }
    return null;
  }
  contains(node) { return node === this || this.children.some(child => child.contains(node)); }
  detach(node) {
    if (node.contains(document.activeElement)) document.activeElement = document.body;
    this.children.splice(this.children.indexOf(node), 1);
    node.parentNode = null;
  }
  appendChild(node) {
    if (node.parentNode) node.parentNode.detach(node);
    node.parentNode = this;
    this.children.push(node);
    return node;
  }
  replaceChildren() {
    for (const child of this.children.slice()) this.detach(child);
    if (this.parentNode) this.parentNode.scrollTop = 0; // temporary empty-list scroll clamping
  }
  getBoundingClientRect() { return this.bounds; }
  setAttribute(name, value) { this.attributes[name] = value; }
  addEventListener(name, handler) { (this.listeners[name] ||= []).push(handler); }
  emit(name, target = this, extra = {}) {
    const event = Object.assign({ target, prevented: false, stopped: false,
      preventDefault() { this.prevented = true; }, stopPropagation() { this.stopped = true; }
    }, extra);
    for (const listener of this.listeners[name] || []) listener(event);
    return event;
  }
  focus(options) { this.focusOptions = options; if (!this.disabled) document.activeElement = this; }
  scrollIntoView() { this.scrolled = true; }
}

function card(id) {
  const node = new Node('article', { layoutId: id });
  const controls = node.appendChild(new Node('div', {}, ['position-controls']));
  controls.appendChild(new Node('button', {}, ['drag-handle']));
  controls.appendChild(new Node('button', { move: 'up' }));
  controls.appendChild(new Node('button', { move: 'down' }));
  controls.appendChild(new Node('button', { move: 'left' }));
  controls.appendChild(new Node('button', { move: 'right' }));
  return node;
}

const settle = () => new Promise(resolve => setImmediate(resolve));
function deferred() { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; }

function setup(saved, columns = 1) {
  const body = new Node('body');
  global.document = { body, activeElement: body, querySelector: selector => body.querySelector(selector) };
  global.window = new Node('window');
  window.getComputedStyle = () => ({ gridTemplateColumns: Array(columns).fill('200px').join(' ') });
  const toolbar = body.appendChild(new Node('div', {}, ['toolbar', 'toolbar-hidden']));
  toolbar.bounds = { top: 550, bottom: 600 };
  const toggle = toolbar.appendChild(new Node('button'));
  toggle.appendChild(new Node('svg'));
  toggle.appendChild(new Node('span'));
  const board = body.appendChild(new Node('main'));
  const status = new Node();
  const posts = [];
  let respond = () => Promise.resolve({ ok: true });
  let gets = 0;
  global.fetch = async (url, options) => {
    // Desktop (two-column) and phone (single-column) read/write independent arrangements, keyed
    // by the same column count the rest of the suite already drives via setup()/resize(). `saved`
    // is either one array (shared by both modes, what every pre-existing test below passes) or
    // `{ desktop, mobile }` for tests that need to tell the two apart.
    const expectedMode = columns > 1 ? 'desktop' : 'mobile';
    assert.equal(url, '/api/card-order?layout=' + expectedMode);
    if (!options) { gets++; return { ok: true, json: async () => Array.isArray(saved) ? saved : saved[expectedMode] }; }
    assert.equal(options.method, 'POST');
    assert.equal(options.headers['Content-Type'], 'application/json');
    const order = JSON.parse(options.body).order;
    posts.push(order);
    return respond(order);
  };
  const controller = layout.attach(board, toggle, status);
  return {
    board, toggle, status, controller, posts,
    resize: count => { columns = count; window.emit('resize'); },
    respond: callback => { respond = callback; },
    gets: () => gets,
    order: () => board.children.filter(node => node.dataset.layoutId).map(node => node.dataset.layoutId),
    current: id => board.children.find(node => node.dataset.layoutId === id),
    update(source, ids) { const container = new Node(); for (const id of ids) container.appendChild(card(id)); controller.update(source, container); },
    arrow(id, direction) { const target = this.current(id).querySelector('[data-move="' + direction + '"]'); target.focus(); return board.emit('click', target); }
  };
}

let failures = 0;
async function test(name, fn) {
  try { await fn(); console.log('  ok - ' + name); }
  catch (error) { failures++; console.error('FAIL - ' + name + '\n' + error.stack); }
}

(async () => {
  await test('restores cross-source order and keeps focus when live cards are replaced', async () => {
    const env = setup(['codex:credits', 'claude:week', 'codex:week']);
    env.update('claude', ['claude:week']);
    env.update('codex', ['codex:week', 'codex:credits']);
    await settle();
    assert.deepEqual(env.order(), ['codex:credits', 'claude:week', 'codex:week']);
    env.toggle.emit('click');
    const old = env.current('claude:week').querySelector('[data-move="up"]');
    old.focus();
    env.update('claude', ['claude:week']);
    assert.notEqual(document.activeElement, old);
    assert.equal(document.activeElement, env.current('claude:week').querySelector('[data-move="up"]'));
    assert.deepEqual(env.order(), ['codex:credits', 'claude:week', 'codex:week']);
    env.current('codex:credits').querySelector('.drag-handle').focus();
    env.update('codex', ['codex:week', 'codex:credits']);
    assert.equal(document.activeElement, env.current('codex:credits').querySelector('.drag-handle'));
  });

  await test('arrow moves update boundaries, focus and persisted positions', async () => {
    const env = setup(['a', 'b', 'c']);
    env.update('claude', ['a', 'b']); env.update('codex', ['c']); await settle();
    assert.equal(env.current('a').querySelector('.position-controls').hidden, true);
    env.arrow('a', 'down');
    assert.equal(env.posts.length, 0);
    env.toggle.emit('click');
    assert.equal(env.current('a').querySelector('.position-controls').hidden, false);
    assert.equal(document.querySelector('.toolbar').classList.contains('toolbar-hidden'), false);
    assert.equal(env.current('a').querySelector('[data-move="up"]').disabled, true);
    env.arrow('b', 'up'); await settle();
    assert.deepEqual(env.order(), ['b', 'a', 'c']);
    assert.deepEqual(env.posts, [['b', 'a', 'c']]);
    assert.equal(document.activeElement, env.current('b').querySelector('.drag-handle'));
    assert.equal(env.current('b').scrolled, undefined);
    assert.deepEqual(document.activeElement.focusOptions, { preventScroll: true });
    assert.equal(env.status.textContent, 'Positions saved');
    env.toggle.emit('click');
    assert.equal(env.toggle.attributes['aria-pressed'], 'false');
  });

  await test('moves during an in-flight save persist the newest order afterward', async () => {
    const env = setup(['a', 'b', 'c']); env.update('claude', ['a', 'b', 'c']); await settle();
    const first = deferred(), second = deferred();
    env.respond(() => env.posts.length === 1 ? first.promise : second.promise);
    env.toggle.emit('click'); env.arrow('a', 'down'); env.arrow('a', 'down');
    assert.deepEqual(env.order(), ['b', 'c', 'a']);
    assert.deepEqual(env.posts, [['b', 'a', 'c']]);
    first.resolve({ ok: true }); await settle();
    assert.deepEqual(env.posts, [['b', 'a', 'c'], ['b', 'c', 'a']]);
    second.resolve({ ok: true }); await settle();
    assert.equal(env.status.textContent, 'Positions saved');
    env.toggle.emit('click'); assert.equal(env.toggle.attributes['aria-pressed'], 'false');
  });

  await test('failed saves retain the layout and Done retries before leaving edit mode', async () => {
    const env = setup(['a', 'b']); env.update('claude', ['a', 'b']); await settle();
    env.respond(async () => ({ ok: env.posts.length > 1 }));
    env.toggle.emit('click'); env.arrow('b', 'up'); await settle();
    assert.equal(env.status.textContent, 'Positions not saved. Press Done to retry.');
    assert.deepEqual(env.order(), ['b', 'a']);
    env.toggle.emit('click'); await settle();
    assert.deepEqual(env.posts, [['b', 'a'], ['b', 'a']]);
    assert.equal(env.status.textContent, 'Positions saved');
    env.toggle.emit('click'); assert.equal(env.toggle.attributes['aria-pressed'], 'false');
  });

  await test('drag handles reorder cards and defer live refresh until drop', async () => {
    const env = setup(['a', 'b', 'c']); env.update('claude', ['a', 'b']); env.update('codex', ['c']); await settle();
    const dataTransfer = { setData(type, value) { this.type = type; this.value = value; } };
    assert.equal(env.board.emit('dragstart', env.current('c'), { dataTransfer }).prevented, true);
    env.toggle.emit('click');
    assert.equal(env.board.emit('dragstart', env.current('c'), { dataTransfer }).prevented, true);
    const old = env.current('c');
    env.board.emit('dragstart', old.querySelector('.drag-handle'), { dataTransfer });
    assert.equal(dataTransfer.value, 'c');
    env.update('codex', ['c']);
    assert.equal(env.current('c'), old);
    assert.equal(env.board.emit('dragover', env.current('a'), { dataTransfer }).prevented, true);
    env.board.emit('drop', env.current('a'), { dataTransfer }); await settle();
    assert.deepEqual(env.order(), ['c', 'a', 'b']);
    assert.notEqual(env.current('c'), old);
    assert.deepEqual(env.posts, [['c', 'a', 'b']]);
    env.board.emit('dragend');
    assert.deepEqual(env.order(), ['c', 'a', 'b']);
  });

  await test('temporarily absent sources regain their saved positions after other cards move', async () => {
    const env = setup(['claude:week', 'codex:credits', 'claude:five', 'codex:week']);
    env.update('claude', ['claude:five', 'claude:week']); env.update('codex', ['codex:week', 'codex:credits']); await settle();
    env.update('codex', []);
    assert.deepEqual(env.order(), ['claude:week', 'claude:five']);
    env.toggle.emit('click'); env.arrow('claude:five', 'up'); await settle();
    assert.deepEqual(env.posts[0], ['claude:five', 'codex:credits', 'claude:week', 'codex:week']);
    env.update('codex', ['codex:week', 'codex:credits']);
    assert.deepEqual(env.order(), ['claude:five', 'codex:credits', 'claude:week', 'codex:week']);
  });

  await test('focus moves to the handle when a source change disables the focused arrow', async () => {
    const env = setup(['a', 'b']); env.update('claude', ['a']); env.update('codex', ['b']); await settle();
    env.toggle.emit('click'); env.current('b').querySelector('[data-move="up"]').focus();
    env.update('claude', []);
    assert.equal(document.activeElement, env.current('b').querySelector('.drag-handle'));
  });

  await test('single-column arrows preserve the viewport and move exactly one visible neighbour', async () => {
    const env = setup(['a', 'b', 'c']); env.update('claude', ['a', 'b', 'c']); await settle();
    env.toggle.emit('click'); document.body.scrollTop = 320;
    env.arrow('b', 'up'); await settle();
    assert.deepEqual(env.order(), ['b', 'a', 'c']);
    assert.equal(document.body.scrollTop, 320);
    env.arrow('b', 'down'); await settle();
    assert.deepEqual(env.order(), ['a', 'b', 'c']);
    assert.equal(document.body.scrollTop, 320);
    env.update('codex', ['d']);
    assert.equal(document.body.scrollTop, 320);
  });

  await test('a tall card only scrolls enough to expose its move button above the toolbar', async () => {
    const env = setup(['a', 'b', 'c']); env.update('claude', ['a', 'b', 'c']); await settle();
    env.toggle.emit('click'); document.body.scrollTop = 200;
    env.current('a').bounds = { top: 520, bottom: 1400 };
    env.current('a').querySelector('[data-move="down"]').bounds = { top: 520, bottom: 564 };
    env.arrow('a', 'down'); await settle();
    assert.equal(document.body.scrollTop, 214);
    assert.equal(env.current('a').scrolled, undefined);
    env.current('a').querySelector('.drag-handle').bounds = { top: -20, bottom: 24 };
    env.arrow('a', 'up'); await settle();
    assert.equal(document.body.scrollTop, 194);
  });

  await test('two-column arrows swap only the neighbour in the requested direction', async () => {
    const env = setup(['a', 'b', 'c', 'd', 'e', 'f'], 2);
    env.update('claude', ['a', 'b', 'c', 'd', 'e', 'f']); await settle();
    env.toggle.emit('click');
    env.arrow('a', 'down'); await settle();
    assert.deepEqual(env.order(), ['c', 'b', 'a', 'd', 'e', 'f']);
    env.arrow('a', 'right'); await settle();
    assert.deepEqual(env.order(), ['c', 'b', 'd', 'a', 'e', 'f']);
    env.arrow('a', 'up'); await settle();
    assert.deepEqual(env.order(), ['c', 'a', 'd', 'b', 'e', 'f']);
    env.arrow('a', 'left'); await settle();
    assert.deepEqual(env.order(), ['a', 'c', 'd', 'b', 'e', 'f']);
    assert.deepEqual(env.posts.at(-1), env.order());
  });

  await test('grid edges and the incomplete last row hide unavailable directions', async () => {
    const env = setup(['a', 'b', 'c', 'd', 'e'], 2);
    env.update('claude', ['a', 'b', 'c', 'd', 'e']); await settle();
    env.toggle.emit('click');
    const expected = { a: ['down', 'right'], b: ['down', 'left'], c: ['up', 'down', 'right'], d: ['up', 'left'], e: ['up'] };
    for (const [id, available] of Object.entries(expected)) {
      for (const direction of ['up', 'down', 'left', 'right']) {
        const button = env.current(id).querySelector('[data-move="' + direction + '"]');
        assert.equal(button.hidden, !available.includes(direction), id + ' ' + direction);
        assert.equal(button.disabled, button.hidden);
        if (button.hidden) env.arrow(id, direction);
      }
    }
    assert.equal(env.posts.length, 0);
    assert.deepEqual(env.order(), ['a', 'b', 'c', 'd', 'e']);
  });

  await test('resizing updates directions and focus without changing order or saving', async () => {
    const env = setup(['a', 'b', 'c', 'd'], 2);
    env.update('claude', ['a', 'b', 'c', 'd']); await settle();
    env.toggle.emit('click');
    env.current('a').querySelector('[data-move="right"]').focus();
    env.resize(1);
    assert.equal(document.activeElement, env.current('a').querySelector('.drag-handle'));
    for (const id of env.order()) {
      assert.equal(env.current(id).querySelector('[data-move="left"]').hidden, true);
      assert.equal(env.current(id).querySelector('[data-move="right"]').hidden, true);
    }
    assert.equal(env.current('b').querySelector('[data-move="up"]').hidden, false);
    env.resize(2);
    assert.equal(env.current('b').querySelector('[data-move="up"]').hidden, true);
    assert.equal(env.current('b').querySelector('[data-move="left"]').hidden, false);
    assert.deepEqual(env.order(), ['a', 'b', 'c', 'd']);
    assert.equal(env.posts.length, 0);
    env.toggle.emit('click');
    assert.deepEqual(env.order(), ['a', 'b', 'c', 'd']);
  });

  await test('desktop and phone keep independent arrangements, reloaded across the breakpoint only while idle', async () => {
    const env = setup({ desktop: ['a', 'b', 'c'], mobile: ['c', 'b', 'a'] }, 2);
    env.update('claude', ['a', 'b', 'c']); await settle();
    assert.deepEqual(env.order(), ['a', 'b', 'c']); // desktop (2 columns) order on first load

    env.resize(1); // crosses to phone width while idle -- reloads the separate mobile order
    await settle();
    assert.deepEqual(env.order(), ['c', 'b', 'a']);

    env.toggle.emit('click'); // enter editing before crossing back
    env.resize(2); // back to desktop width, but mid-edit -- must not reload out from under it
    await settle();
    assert.deepEqual(env.order(), ['c', 'b', 'a']); // unchanged: still the phone order/mode
    env.toggle.emit('click'); // Done -- no edits were made, so nothing posts
    assert.equal(env.posts.length, 0);

    env.resize(2); // same width as above, but idle now -- safe to pick the desktop order back up
    await settle();
    assert.deepEqual(env.order(), ['a', 'b', 'c']);

    env.toggle.emit('click'); // re-enter editing to make an actual change
    env.arrow('a', 'right'); // swaps with its row neighbour 'b'
    assert.deepEqual(env.posts.at(-1), ['b', 'a', 'c']);
    assert.equal(env.posts.length, 1); // only the desktop save fired -- never a phone one too
  });

  const css = require('node:fs').readFileSync(require('node:path').join(__dirname, '../../wwwroot/card-layout.css'), 'utf8');
  assert.doesNotMatch(css, /(?:\.arranging|\.editing-layout)[^{]*\{[^}]*grid-template-columns/);
  assert.match(css, /\.position-controls button\[hidden\]\s*\{\s*display:\s*none/);
  assert.match(css, /\.editing-layout #mainView\s*\{\s*overflow-anchor:\s*none/);
  delete global.document; delete global.window; delete global.fetch;
  if (failures) process.exitCode = 1;
  else console.log('All card layout controller tests passed.');
})();
