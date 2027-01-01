import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const web = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', 'src', 'JustMd', 'web');
const source = readFileSync(join(web, 'editor.js'), 'utf8');

// Stands in for any element or editor function: every property and every call gives another one.
function anything() {
  return new Proxy(function () {}, {
    get: (target, name) => (name === 'length' ? 0 : name === Symbol.toPrimitive ? () => '' : anything()),
    set: () => true,
    apply: () => anything(),
  });
}

function loadEditor({ kind, bundle }) {
  const classes = [];
  const posted = [];
  let hooks = null;
  const window = {
    JustMdViewer: { setHooks: (value) => { hooks = value; }, post: (message) => posted.push(message) },
    JustMdHost: { kind, present: true },
    JustMdEditor: bundle ? anything() : undefined,
    addEventListener: () => {},
  };
  const document = {
    body: { classList: { add: (name) => classes.push(name) } },
    getElementById: () => anything(),
    createElement: () => anything(),
    addEventListener: () => {},
  };
  class ResizeObserver {
    observe() {}
  }
  vm.runInNewContext(source, { window, document, ResizeObserver });
  return { classes, posted, hooks };
}

for (const kind of ['webview2', 'android']) {
  test(`${kind}: the editor starts when the bundle is there`, () => {
    const { classes, hooks } = loadEditor({ kind, bundle: true });
    assert.deepEqual(classes, []);
    assert.equal(typeof hooks.message, 'function');
  });

  test(`${kind}: without the bundle the page is a pure viewer`, () => {
    const { classes, posted, hooks } = loadEditor({ kind, bundle: false });
    assert.deepEqual(classes, ['no-editor']);
    hooks.message({ type: 'edit', tabId: 4 });
    hooks.message({ type: 'back' });
    assert.equal(JSON.stringify(posted), '[{"type":"exitEdit","tabId":4}]');
  });
}
