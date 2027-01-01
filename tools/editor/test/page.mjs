// Runs the page's own scripts (host.js, viewer.js, editor.js) against viewer.html without a browser:
// a small DOM with just what those scripts touch, and an EditorView that keeps state but draws nothing.
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import * as editor from '../src/index.js';

const web = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', 'src', 'JustMd', 'web');
const read = (name) => readFileSync(join(web, name), 'utf8');
const html = read('viewer.html');
const scripts = ['host.js', 'viewer.js', 'editor.js'].map(read);
const VOID_TAGS = new Set(['meta', 'link', 'input', 'br', 'hr', 'img']);

class Element {
  constructor(document, tag, attributes = {}) {
    this.ownerDocument = document;
    this.tagName = tag.toUpperCase();
    this.attributes = attributes;
    this.id = attributes.id ?? '';
    this.hidden = 'hidden' in attributes;
    this.value = attributes.value ?? '';
    this.type = attributes.type ?? '';
    this.dataset = {};
    for (const [name, value] of Object.entries(attributes)) if (name.startsWith('data-')) this.dataset[name.slice(5)] = value;
    this.children = [];
    this.parentNode = null;
    this.listeners = [];
    this.style = { setProperty: () => {} };
    this.scrollTop = 0;
    this.offsetWidth = 100;
    this.offsetHeight = 50;
    this.box = { left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 };
    const classes = new Set();
    Object.defineProperty(this, 'className', {
      get: () => [...classes].join(' '),
      set: (names) => {
        classes.clear();
        names.split(' ').filter(Boolean).forEach((name) => classes.add(name));
      },
    });
    this.className = attributes.class ?? '';
    this.classList = {
      add: (name) => classes.add(name),
      remove: (name) => classes.delete(name),
      contains: (name) => classes.has(name),
      toggle: (name, on = !classes.has(name)) => (on ? classes.add(name) : classes.delete(name)),
    };
  }
  get childNodes() { return this.children; }
  get firstChild() { return this.children[0] ?? null; }
  appendChild(child) {
    child.detach();
    child.parentNode = this;
    this.children.push(child);
    return child;
  }
  insertBefore(child, next) {
    child.detach();
    child.parentNode = this;
    this.children.splice(this.children.indexOf(next), 0, child);
    return child;
  }
  detach() {
    if (this.parentNode) this.parentNode.children = this.parentNode.children.filter((other) => other !== this);
  }
  replaceChildren(...children) {
    this.children = [];
    children.forEach((child) => this.appendChild(child));
  }
  setAttribute(name, value) { this.attributes[name] = String(value); }
  getAttribute(name) { return this.attributes[name] ?? null; }
  removeAttribute(name) { delete this.attributes[name]; }
  addEventListener(type, callback, options) {
    this.listeners.push({ type, callback, capture: options === true || !!options?.capture });
  }
  contains(other) {
    for (let node = other; node; node = node.parentNode) if (node === this) return true;
    return false;
  }
  hasChildNodes() { return this.children.length > 0; }
  scrollIntoView() { this.ownerDocument.scrolledTo = this; }
  // Selectors of the form tag, [attribute] or tag[attribute].
  matches(selector) {
    const [, tag, name] = /^([a-z0-9]*)(?:\[([a-z-]+)\])?$/.exec(selector);
    return (!tag || tag.toUpperCase() === this.tagName) && (!name || name in this.attributes);
  }
  closest(selector) {
    for (let node = this; node; node = node.parentNode) {
      if (selector.split(', ').some((part) => node.matches(part))) return node;
    }
    return null;
  }
  querySelectorAll(selector) {
    if (/[.#]/.test(selector)) return []; // rows built from messages these tests do not send
    const found = [];
    const visit = (node) => node.children.forEach((child) => {
      if (selector.split(', ').some((part) => child.matches(part))) found.push(child);
      visit(child);
    });
    visit(this);
    return found;
  }
  getBoundingClientRect() { return this.box; }
  focus() { this.ownerDocument.activeElement = this; }
  select() {}
}

function buildDocument() {
  const document = { listeners: [], activeElement: null };
  document.addEventListener = Element.prototype.addEventListener;
  document.createElement = (tag) => new Element(document, tag);
  const root = new Element(document, 'html');
  const byId = new Map();
  let open = root;
  for (const [, end, tag, rest] of html.matchAll(/<(\/?)([a-z][a-z0-9]*)([^>]*)>/g)) {
    if (tag === 'html') continue;
    if (end) {
      open = open.parentNode;
      continue;
    }
    const attributes = {};
    for (const [, name, value] of rest.matchAll(/([a-zA-Z-]+)(?:="([^"]*)")?/g)) attributes[name] = value ?? '';
    const element = open.appendChild(new Element(document, tag, attributes));
    if (element.id) byId.set(element.id, element);
    if (tag === 'body') document.body = element;
    if (!VOID_TAGS.has(tag) && !rest.endsWith('/')) open = element;
  }
  document.documentElement = root;
  document.activeElement = document.body;
  document.getElementById = (id) => byId.get(id) ?? null;
  return document;
}

// Elements without void ones in them, attributes and text; nothing is unescaped.
function parseMarkup(document, root, markup) {
  let open = root;
  for (const [, end, tag, rest, text] of markup.matchAll(/<(\/?)([a-z0-9]+)([^>]*)>|([^<]+)/g)) {
    if (text !== undefined) {
      for (let node = open; node; node = node.parentNode) node.textContent = (node.textContent ?? '') + text;
    } else if (end) {
      open = open.parentNode;
    } else {
      const attributes = Object.fromEntries([...rest.matchAll(/([a-z-]+)="([^"]*)"/g)].map(([, name, value]) => [name, value]));
      const element = open.appendChild(new Element(document, tag, attributes));
      if (!VOID_TAGS.has(tag)) open = element;
    }
  }
}

// Kind "none" is a plain browser; search is the query of the page's URL.
export function loadPage(kind, search = '') {
  const document = buildDocument();
  const posted = [];
  const errors = [];
  const timers = new Map();
  const windowListeners = [];
  let timerId = 0;
  const observers = [];
  let emitToPage = null;
  const page = { document, posted, errors, view: null, bundle: null };

  class EditorView {
    constructor({ mount }, props) {
      Object.assign(this, { dom: mount, props, state: props.state, composing: false, scrolls: 0 });
      this.caret = { left: 0, right: 0, top: 0, bottom: 0 };
      page.view = this;
    }
    dispatch = (tr) => {
      if (tr.scrolledIntoView) this.scrolls++;
      this.props.dispatchTransaction(tr);
    };
    updateState(state) { this.state = state; }
    focus() { this.dom.focus(); }
    hasFocus() { return document.activeElement === this.dom; }
    coordsAtPos() { return this.caret; }
    posAtCoords() { return null; }
    destroy() { page.view = null; }
  }

  const window = {
    innerWidth: 360,
    innerHeight: 640,
    JustMdEditor: { ...editor, EditorView },
    addEventListener: (type, callback) => windowListeners.push([type, callback]),
    matchMedia: () => ({ matches: true }),
    getSelection: () => ({ rangeCount: 0, isCollapsed: true }),
    location: { search },
    // The "html" of a render message is one "tag text" per line here, or the markup of a plain-text document.
    DOMPurify: {
      isSupported: true,
      addHook: () => {},
      sanitize: (list) => {
        const fragment = document.createElement('fragment');
        if (list.startsWith('<')) {
          parseMarkup(document, fragment, list);
          return fragment;
        }
        list.split('\n').filter(Boolean).forEach((line) => {
          const [tag, text] = line.split(' ');
          fragment.appendChild(Object.assign(document.createElement(tag), { id: text, textContent: text }));
        });
        return fragment;
      },
    },
  };
  if (kind === 'android') {
    window.justmdHost = { post: (json) => posted.push(JSON.parse(json)) };
  } else if (kind === 'webview2') {
    window.chrome = {
      webview: {
        postMessage: (message) => posted.push(JSON.parse(JSON.stringify(message))),
        addEventListener: (type, callback) => { emitToPage = (data) => callback({ data }); },
      },
    };
  }

  const context = vm.createContext({
    window,
    document,
    console: { error: (e) => errors.push(e), debug: () => {} },
    setTimeout: (callback, delay = 0) => {
      timers.set(++timerId, { callback, delay });
      return timerId;
    },
    clearTimeout: (id) => timers.delete(id),
    URLSearchParams,
    IntersectionObserver: class {
      observe() {}
      disconnect() {}
    },
    ResizeObserver: class {
      constructor(callback) { this.callback = callback; }
      observe(element) {
        observers.push({ element, callback: this.callback });
        this.callback();
      }
    },
  });
  page.bundle = window.JustMdEditor;
  scripts.forEach((source) => vm.runInContext(source, context));

  page.el = (id) => document.getElementById(id);
  page.command = (name) => document.body.querySelectorAll('button[data-cmd]').find((button) => button.dataset.cmd === name);
  page.window = window;
  page.receive = (message) => (kind === 'android' ? window.JustMdHost.receive(JSON.stringify(message)) : emitToPage(message));
  page.types = () => posted.map((message) => message.type);
  page.last = (type) => posted.filter((message) => message.type === type).at(-1);
  // Capturing listeners of the document first, then the target and up. Returns the event.
  page.fire = (target, type, properties = {}) => {
    const event = {
      type, target, button: 0, defaultPrevented: false, stopped: false,
      preventDefault() { this.defaultPrevented = true; },
      stopPropagation() { this.stopped = true; },
      ...properties,
    };
    const call = (node, capture) => node.listeners
      .filter((listener) => listener.type === type && listener.capture === capture)
      .forEach((listener) => listener.callback(event));
    call(document, true);
    for (let node = target; node && !event.stopped; node = node.parentNode) {
      call(node, true);
      call(node, false);
    }
    if (!event.stopped) call(document, false);
    return event;
  };
  // What the browser makes of a tap or a mouse click.
  page.tap = (target) => {
    const down = page.fire(target, 'mousedown');
    page.fire(target, 'mouseup');
    page.fire(target, 'click');
    return down;
  };
  page.runTimers = () => {
    const waiting = [...timers.values()];
    timers.clear();
    waiting.forEach(({ callback }) => callback());
  };
  page.timerDelays = () => [...timers.values()].map(({ delay }) => delay);
  page.resizeWindow = () => windowListeners.filter(([type]) => type === 'resize').forEach(([, callback]) => callback());
  page.resized = (element) => observers.filter((o) => o.element === element).forEach((o) => o.callback());
  page.resizeScroller = (height) => {
    page.el('scroller').box = { left: 0, right: 360, width: 360, top: 100, height, bottom: 100 + height };
    page.resized(page.el('scroller'));
  };
  page.render = (extra = {}) => page.receive({ type: 'render', tabId: 1, html: 'h1 One\nh2 Two\n', ...extra });
  page.edit = (extra = {}) => page.receive({ type: 'edit', tabId: 1, revision: 1, markdown: 'one\n', rtl: false, ...extra });
  page.type = (text, at = 1) => page.view.dispatch(page.view.state.tr.insertText(text, at));
  page.content = (extra = {}) => {
    page.receive({ type: 'requestContent', tabId: 1, requestId: 7, ...extra });
    return page.last('editorContent');
  };
  return page;
}
