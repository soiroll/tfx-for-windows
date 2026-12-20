// Run with: node --test Tfx.Tests/TerminalKeyboardTests.cjs
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { test } = require('node:test');
const { runInNewContext } = require('node:vm');

const html = readFileSync(join(__dirname, '../Assets/terminal/terminal.html'), 'utf8');
const script = html.match(/<script>\s*([\s\S]*?)<\/script>/)[1];

// Exercise the bundled page's own handlers with a minimal xterm/WebView mock.
function createPage(realShell) {
  const messages = [];
  const copies = [];
  const terminals = [];
  const nodes = new Map();
  let clipboardReads = 0;
  let receive;

  function element(id) {
    if (!nodes.has(id)) {
      nodes.set(id, {
        classList: { add() {}, toggle() {} },
        querySelector() {},
        addEventListener(name, callback) { this[name] = callback; }
      });
    }
    return nodes.get(id);
  }

  class Terminal {
    constructor(options) {
      this.options = options;
      this.focuses = 0;
      this.selection = '';
      this.cols = 80;
      this.rows = 24;
      this.writes = [];
      this.resets = 0;
      if (realShell && !options.disableStdin) {
        this._core = realShell._core;
        this.onData = callback => realShell.onData(callback);
        this.focus = () => {
          this.focuses++;
          // Exercise the bundled xterm focus-report implementation without a DOM.
          this._core.element = { classList: { contains: () => true } };
          this._core._reportFocus();
        };
      }
      terminals.push(this);
    }
    loadAddon() {}
    open() {}
    onResize() {}
    onData(callback) { this.data = callback; }
    attachCustomKeyEventHandler(callback) { this.key = callback; }
    focus() { this.focuses++; }
    write(bytes, callback) { this.writes.push({ bytes: Array.from(bytes), callback }); }
    reset() { this.resets++; }
    hasSelection() { return !!this.selection; }
    getSelection() { return this.selection; }
    clearSelection() { this.selection = ''; }
  }

  runInNewContext(script, {
    window: { chrome: { webview: {
      postMessage(value) { messages.push(JSON.parse(value)); },
      addEventListener(_, callback) { receive = callback; }
    } } },
    document: { getElementById: element },
    navigator: { clipboard: {
      writeText(text) { copies.push(text); return Promise.resolve(); },
      readText() { clipboardReads++; return Promise.resolve('pasted'); }
    } },
    Terminal,
    FitAddon: { FitAddon: class { fit() {} } },
    ResizeObserver: class { observe() {} },
    setTimeout() {}, TextEncoder, btoa, atob, Uint8Array
  });

  function host(message) { receive({ data: JSON.stringify(message) }); }
  host({ type: 'init', options: {
    focusFilesKey: { ctrl: true, keyCode: 49 },
    toggleTerminalKey: { ctrl: true, keyCode: 74 }
  } });
  messages.length = 0;
  return { terminals, messages, copies, element, host, get clipboardReads() { return clipboardReads; } };
}

test('Shell acknowledges each batch only after xterm parsing', () => {
  const page = createPage();
  const shell = page.terminals[0];
  page.host({ type: 'shellStart', sessionId: 'first', sequence: 0 });
  assert.equal(shell.resets, 0);
  assert.equal(page.messages.length, 0);
  shell.writes.shift().callback();
  assert.equal(shell.resets, 1);
  assert.deepEqual(page.messages.pop(), { type: 'shellAck', sessionId: 'first', sequence: 0 });

  page.host({ type: 'shellBatch', sessionId: 'first', sequence: 1, dataB64: 'G1s=' });
  assert.equal(page.messages.length, 0);
  const write = shell.writes.shift();
  assert.deepEqual(write.bytes, [27, 91]);
  write.callback();
  assert.deepEqual(page.messages.pop(), { type: 'shellAck', sessionId: 'first', sequence: 1 });
});

test('New Shell resets behind a prior session write and ignores stale batches', () => {
  const page = createPage();
  const shell = page.terminals[0];
  page.host({ type: 'shellStart', sessionId: 'first', sequence: 0 });
  shell.writes.shift().callback();
  page.messages.length = 0;
  page.host({ type: 'shellBatch', sessionId: 'first', sequence: 1, dataB64: 'YQ==' });
  page.host({ type: 'reset' });
  page.host({ type: 'shellStart', sessionId: 'second', sequence: 0 });
  page.host({ type: 'shellBatch', sessionId: 'first', sequence: 2, dataB64: 'Yg==' });
  assert.equal(shell.resets, 1);
  assert.equal(shell.writes.length, 2);
  shell.writes.shift().callback();
  assert.deepEqual(page.messages.pop(), { type: 'shellAck', sessionId: 'first', sequence: 1 });
  assert.equal(shell.resets, 1);
  shell.writes.shift().callback();
  assert.equal(shell.resets, 2);
  assert.deepEqual(page.messages.pop(), { type: 'shellAck', sessionId: 'second', sequence: 0 });
});

function press(term, keyCode, properties = {}, expected = false) {
  const event = {
    type: 'keydown', keyCode, ctrlKey: true, ...properties,
    preventDefault() { this.prevented = true; }
  };
  assert.equal(term.key(event), expected);
  assert.equal(!!event.prevented, !expected);
}

test('Shell sends ETX without selection; Output stays read-only', async () => {
  const page = createPage();
  const [shell, output] = page.terminals;
  assert.equal(output.options.disableStdin, true);
  assert.equal(output.data, undefined);
  press(shell, 67);
  assert.deepEqual(page.messages.pop(), { type: 'input', dataB64: 'Aw==' });
  press(shell, 67, { shiftKey: true });
  press(output, 67);
  assert.equal(page.messages.length, 0);

  press(output, 86);
  assert.equal(page.clipboardReads, 0);
  press(shell, 86);
  await Promise.resolve();
  assert.equal(page.clipboardReads, 1);
  assert.deepEqual(page.messages.pop(), { type: 'input', dataB64: 'cGFzdGVk' });
});

test('Both tabs copy text and only unshifted Shell copy clears the selection', async () => {
  const page = createPage();
  const [shell, output] = page.terminals;
  shell.selection = 'shell';
  output.selection = 'output';
  for (const term of page.terminals) {
    press(term, 67, { shiftKey: true });
    await Promise.resolve();
    assert.ok(term.selection);
    press(term, 67);
    await Promise.resolve();
  }
  assert.deepEqual(page.copies, ['shell', 'shell', 'output', 'output']);
  assert.equal(shell.selection, '');
  assert.equal(output.selection, 'output');
  assert.equal(page.messages.length, 0);
});

test('Shared shortcuts work in both tabs and follow configuration reloads', () => {
  const page = createPage();
  for (const term of page.terminals) {
    press(term, 49);
    assert.deepEqual(page.messages.pop(), { type: 'focusFiles' });
    press(term, 74);
    assert.deepEqual(page.messages.pop(), { type: 'toggleTerminal' });
    press(term, 74, { repeat: true });
    press(term, 38, { ctrlKey: false }, true);
    press(term, 74, { isComposing: true }, true);
    assert.equal(page.messages.length, 0);
  }
  page.host({ type: 'options', options: { focusFilesKey: { ctrl: true, shift: true, keyCode: 219 } } });
  const output = page.terminals[1];
  press(output, 219, { shiftKey: true });
  assert.deepEqual(page.messages.pop(), { type: 'focusFiles' });
  press(output, 74, {}, true);
  press(output, 219, { shiftKey: true, metaKey: true }, true);
});

test('Initialization and tab updates respect focus; padding clicks focus the terminal', () => {
  const page = createPage();
  const [shell, output] = page.terminals;
  assert.equal(shell.focuses + output.focuses, 0);
  const pane = page.element('pane-output');
  pane.mousedown({ target: {}, button: 0 });
  assert.equal(output.focuses, 0);
  pane.mousedown({ target: pane, button: 0, preventDefault() {} });
  assert.equal(output.focuses, 1);
  page.host({ type: 'activate', target: 'output', focus: false });
  assert.equal(output.focuses, 1);
  page.host({ type: 'focusActive' });
  assert.equal(output.focuses, 2);
});

test('Focus reports and other automatic replies remain distinct from user input', () => {
  const context = { self: {}, setTimeout, clearTimeout };
  runInNewContext(readFileSync(join(__dirname, '../Assets/terminal/xterm.js'), 'utf8'), context);
  const realShell = new context.self.Terminal();
  const page = createPage(realShell);
  const core = realShell._core;
  core.coreService.decPrivateModes.sendFocus = true;

  // The WSL path drop sends this host message while translation is in flight.
  page.host({ type: 'focus' });
  core.element = { classList: { contains: () => false } };
  core._reportFocus();
  core.textarea = { value: '' };
  realShell.paste('\x1b[I');
  realShell.paste('\x1b[O');
  core.coreService.triggerDataEvent('\x1b[0n');
  realShell.paste('\x1b[0n');
  assert.deepEqual(page.messages, [
    { type: 'focusReport', dataB64: 'G1tJ' },
    { type: 'focusReport', dataB64: 'G1tP' },
    { type: 'input', dataB64: 'G1tJ' },
    { type: 'input', dataB64: 'G1tP' },
    { type: 'input', dataB64: 'G1swbg==', userInput: false },
    { type: 'input', dataB64: 'G1swbg==' }
  ]);
});

test('Missing xterm user-input event keeps all data as normal input', () => {
  const page = createPage();
  page.terminals[0].data('\x1b[I');
  assert.deepEqual(page.messages, [{ type: 'input', dataB64: 'G1tJ' }]);
});

test('Switching to Output explicitly reports the tab change even without focus reporting', () => {
  const page = createPage();
  const tabs = page.element('tabs');
  const outputClick = { target: { getAttribute: () => 'output' } };
  tabs.click(outputClick);
  tabs.click(outputClick);
  assert.deepEqual(page.messages, [{ type: 'outputActivated' }]);
});
