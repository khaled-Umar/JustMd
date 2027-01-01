import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const web = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', 'src', 'JustMd', 'web');
const source = readFileSync(join(web, 'host.js'), 'utf8');

function load(window, classes = []) {
  const document = { documentElement: { classList: { add: (name) => classes.push(name) } } };
  vm.runInNewContext(source, { window, document, URLSearchParams });
  return window.JustMdHost;
}

function fakeWebView() {
  const calls = { posted: [], withFiles: [], listeners: [] };
  const webview = {
    postMessage: (message) => calls.posted.push(message),
    postMessageWithAdditionalObjects: (message, files) => calls.withFiles.push([message, files]),
    addEventListener: (type, callback) => calls.listeners.push([type, callback]),
  };
  const emit = (data) => calls.listeners.forEach(([type, callback]) => type === 'message' && callback({ data }));
  return { webview, calls, emit };
}

function loadAndroid() {
  const posted = [];
  const window = { justmdHost: { post: (json) => posted.push(json) } };
  return { window, posted, host: load(window) };
}

test('webview2: post forwards the message object itself', () => {
  const { webview, calls } = fakeWebView();
  const host = load({ chrome: { webview } });
  assert.equal(host.kind, 'webview2');
  assert.equal(host.present, true);
  const message = { type: 'ready' };
  host.post(message);
  assert.equal(calls.posted.length, 1);
  assert.equal(calls.posted[0], message);
});

test('webview2: the data of a message event reaches the listener, also when it came first', () => {
  const { webview, emit } = fakeWebView();
  const host = load({ chrome: { webview } });
  const got = [];
  const early = { type: 'tabs' };
  const late = { type: 'render' };
  emit(early);
  host.onMessage((message) => got.push(message));
  emit(late);
  assert.equal(got.length, 2);
  assert.equal(got[0], early);
  assert.equal(got[1], late);
});

test('webview2: postWithFiles passes the files along, and reports when it cannot', () => {
  const { webview, calls } = fakeWebView();
  const host = load({ chrome: { webview } });
  const message = { type: 'drop' };
  const files = [{ name: 'a.md' }];
  assert.equal(host.postWithFiles(message, files), true);
  assert.equal(calls.withFiles.length, 1);
  assert.equal(calls.withFiles[0][0], message);
  assert.equal(calls.withFiles[0][1], files);

  delete webview.postMessageWithAdditionalObjects;
  assert.equal(host.postWithFiles(message, files), false);
  assert.equal(calls.posted.length, 0);
});

test('webview2: wins over justmdHost and is left untouched', () => {
  const { webview } = fakeWebView();
  const before = { ...webview };
  const chrome = { webview };
  const window = { chrome, justmdHost: { post: () => assert.fail('posted to justmdHost') } };
  const host = load(window);
  assert.equal(host.kind, 'webview2');
  host.post({ type: 'ready' });
  assert.equal(window.chrome, chrome);
  assert.equal(window.chrome.webview, webview);
  assert.deepEqual({ ...webview }, before);
});

test('android: post sends JSON to justmdHost', () => {
  const { window, posted, host } = loadAndroid();
  assert.equal(host.kind, 'android');
  assert.equal(host.present, true);
  const message = { type: 'copy', id: 3, text: 'quote " and \u0633\u0637\u0631\nline' };
  host.post(message);
  assert.equal(posted.length, 1);
  assert.equal(typeof posted[0], 'string');
  assert.deepEqual(JSON.parse(posted[0]), message);
  assert.equal('chrome' in window, false);
});

test('android: receive takes a JSON string or an object and ignores invalid JSON', () => {
  const { host } = loadAndroid();
  const got = [];
  host.onMessage((message) => got.push(message.type));
  host.receive('{"type":"render"}');
  host.receive({ type: 'theme' });
  assert.doesNotThrow(() => host.receive('{"type":'));
  assert.doesNotThrow(() => host.receive(''));
  assert.deepEqual(got, ['render', 'theme']);
});

test('android: messages received before the listener are delivered once, in order', () => {
  const { host } = loadAndroid();
  const got = [];
  host.receive('{"type":"a"}');
  host.receive('not json');
  host.receive({ type: 'b' });
  host.onMessage((message) => got.push(message.type));
  assert.deepEqual(got, ['a', 'b']);
  host.receive('{"type":"c"}');
  assert.deepEqual(got, ['a', 'b', 'c']);
});

test('android: postWithFiles sends nothing and returns false', () => {
  const { posted, host } = loadAndroid();
  assert.equal(host.postWithFiles({ type: 'drop' }, [{}]), false);
  assert.equal(posted.length, 0);
});

test('none: a plain browser has no host', () => {
  for (const window of [{}, { chrome: {} }, { justmdHost: {} }]) {
    const host = load(window);
    assert.equal(host.kind, 'none');
    assert.equal(host.present, false);
    assert.doesNotThrow(() => host.post({ type: 'ready' }));
    assert.equal(host.postWithFiles({ type: 'drop' }, [{}]), false);
  }
});

test('devHost=android stands in for the Android app only where there is no host', () => {
  const location = { search: '?devEdit=1&devHost=android' };
  const classes = [];
  const host = load({ location }, classes);
  assert.deepEqual([host.kind, host.present, classes], ['android', false, ['host-android']]);
  assert.doesNotThrow(() => host.post({ type: 'ready' }));
  assert.equal(load({ location, chrome: { webview: fakeWebView().webview } }).kind, 'webview2');
  assert.equal(load({ location, justmdHost: { post: () => {} } }).present, true);
  assert.equal(load({ location: { search: '?devHost=other' } }).kind, 'none');
});

test('the page gets a class naming its host', () => {
  const classesOf = (window) => {
    const classes = [];
    load(window, classes);
    return classes;
  };
  assert.deepEqual(classesOf({ chrome: { webview: fakeWebView().webview } }), ['host-webview2']);
  assert.deepEqual(classesOf({ justmdHost: { post: () => {} } }), ['host-android']);
  assert.deepEqual(classesOf({}), ['host-none']);
});
