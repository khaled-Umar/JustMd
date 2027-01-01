// The phone layout: sheets, documents, options and the outline panel. Android only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { loadPage } from './page.mjs';

const TABS = [
  { id: 1, name: 'notes.md', path: 'Downloads' },
  { id: 2, name: 'plan.md', path: 'Documents', dirty: true, editing: true },
  { id: 3, name: 'cloud.md', path: 'cloud.md', editing: true },
];
const RECENT = {
  type: 'recent',
  revision: 5,
  recent: [
    { name: 'notes.md', path: 'Downloads\\notes.md', open: true },
    { name: 'report.md', path: 'Downloads\\report.md', open: false },
    { name: 'old.md', path: 'old.md' },
  ],
};

function reading(extra) {
  const page = loadPage('android');
  page.receive({ type: 'tabs', tabs: TABS, activeTabId: 1 });
  page.receive(RECENT);
  page.render(extra);
  return page;
}

const sheets = (page) => page.window.JustMdViewer.sheets;
const overlays = (page) => page.posted.filter((m) => m.type === 'overlay').map((m) => m.open);
const byClass = (root, name) => {
  const found = [];
  const visit = (node) => node.children.forEach((child) => {
    if (child.classList.contains(name)) found.push(child);
    visit(child);
  });
  visit(root);
  return found;
};
const text = (node) => (node.textContent ?? '') + node.children.map(text).join('');
const rows = (page, id = 'docs-list') => byClass(page.el(id), 'doc-row');

// ---------- sheets ----------

test('a sheet covers the page, takes the focus and gives it back', () => {
  const page = reading();
  page.tap(page.el('btn-more'));
  const sheet = page.el('sheet-more');
  assert.equal(sheet.hidden, false);
  assert.equal(page.el('scrim').hidden, false);
  assert.equal(page.document.body.classList.contains('overlay-open'), true);
  assert.equal(page.document.activeElement, sheet);
  assert.equal(sheets(page).current(), sheet);
  for (const other of page.document.body.children) {
    const covered = other !== sheet && other !== page.el('scrim');
    assert.equal('inert' in other.attributes, covered, other.id);
    assert.equal(other.getAttribute('aria-hidden'), covered ? 'true' : null);
  }

  page.tap(sheet.querySelectorAll('button[data-sheet-close]')[0]);
  assert.equal(sheet.hidden, true);
  assert.equal(page.el('scrim').hidden, true);
  assert.equal(page.document.activeElement, page.el('btn-more'));
  assert.equal(sheets(page).current(), null);
  for (const other of page.document.body.children) {
    assert.equal('inert' in other.attributes || 'aria-hidden' in other.attributes, false);
  }
  assert.deepEqual(overlays(page), [true, false]);
});

test('one sheet at a time: the next replaces the first, and the host hears one opening and one closing', () => {
  const page = reading();
  const reasons = [];
  page.el('scroller').focus();
  sheets(page).open(page.el('sheet-docs'), { onClose: (reason) => reasons.push(reason) });
  assert.equal(sheets(page).open(page.el('sheet-docs')), false, 'open already');
  sheets(page).open(page.el('sheet-more'), { focus: page.el('btn-zoom-in') });
  assert.equal(page.document.activeElement, page.el('btn-zoom-in'));
  assert.equal(page.el('sheet-docs').hidden, true);
  assert.equal('inert' in page.el('sheet-more').attributes, false);
  assert.deepEqual(reasons, ['replaced']);
  sheets(page).close();
  assert.equal(page.document.activeElement, page.el('scroller'), 'where the first one was opened from');
  assert.equal(sheets(page).close(), false);
  assert.deepEqual(overlays(page), [true, false]);
});

test('a tap on the dimmed area closes a sheet, but not a form', () => {
  const page = reading();
  sheets(page).open(page.el('sheet-more'), { form: true });
  page.tap(page.el('scrim'));
  assert.equal(page.el('sheet-more').hidden, false);
  page.receive({ type: 'back' });
  assert.equal(page.el('sheet-more').hidden, true);
  page.tap(page.el('btn-more'));
  page.tap(page.el('scrim'));
  assert.equal(page.el('sheet-more').hidden, true);
});

test('the caller may put the focus back itself, and may open the next sheet on closing', () => {
  const page = reading();
  let returned = 0;
  sheets(page).open(page.el('sheet-more'), {
    returnFocus: () => returned++,
    onClose: () => sheets(page).open(page.el('sheet-docs'), { returnFocus: () => returned++ }),
  });
  sheets(page).close();
  assert.equal(sheets(page).current(), page.el('sheet-docs'));
  assert.equal(page.el('scrim').hidden, false);
  assert.equal(returned, 0);
  sheets(page).close();
  assert.equal(returned, 1);
  assert.deepEqual(overlays(page), [true, false]);
});

test('back and Escape close the sheet before they leave the editor', () => {
  const page = loadPage('android');
  page.edit();
  page.tap(page.el('btn-more'));
  page.receive({ type: 'back' });
  assert.equal(page.el('sheet-more').hidden, true);
  page.tap(page.el('btn-more'));
  const event = page.fire(page.el('sheet-more'), 'keydown', { key: 'Escape' });
  assert.equal(event.defaultPrevented, true);
  assert.equal(page.el('sheet-more').hidden, true);
  assert.ok(!page.types().includes('exitEdit'));
  page.receive({ type: 'back' });
  assert.ok(page.types().includes('exitEdit'));
});

// ---------- app bar and Edit ----------

test('the app bar names the document and counts the open ones', () => {
  const page = reading();
  assert.equal(page.el('doc-name-text').textContent, 'notes.md');
  assert.equal(page.el('docs-count').textContent, '3');
  assert.equal(page.el('docs-dot').hidden, false);
  assert.match(page.el('btn-docs').getAttribute('aria-label'), /^Open documents, 3 open, .*unsaved/);
  page.receive({ type: 'tabs', tabs: TABS, activeTabId: 2 });
  assert.equal(page.el('docs-dot').hidden, true, 'only another document counts');
  assert.equal(page.el('btn-docs').getAttribute('aria-label'), 'Open documents, 3 open');

  page.receive({ type: 'tabs', tabs: [], activeTabId: 0 });
  page.receive({ type: 'welcome' });
  assert.equal(page.el('btn-doc-name').hidden, true);
  assert.equal(page.el('btn-docs').hidden, true);
  assert.equal(page.el('app-title').hidden, false);
});

test('the floating button asks to edit, and hides when there is nothing to edit', () => {
  const page = reading();
  const button = page.el('btn-edit-float');
  assert.equal(button.hidden, false);
  page.tap(button);
  assert.deepEqual(page.last('enterEdit'), { type: 'enterEdit', tabId: 1 });
  page.edit();
  assert.equal(button.hidden, true);
  page.receive({ type: 'exitEdit', tabId: 1 });
  page.render({ tooLarge: true });
  assert.equal(button.hidden, true);
  page.receive({ type: 'error', tabId: 1, message: 'gone' });
  assert.equal(button.hidden, true);
  page.receive({ type: 'welcome' });
  assert.equal(button.hidden, true);
});

// ---------- documents ----------

test('the Documents sheet lists the open documents with location and state', () => {
  for (const opener of ['btn-docs', 'btn-doc-name']) {
    const page = reading();
    page.tap(page.el(opener));
    assert.equal(page.el('sheet-docs').hidden, false);
    const open = rows(page).slice(0, 3).map((row) => text(row.firstChild));
    assert.deepEqual(open, ['notes.mdDownloads', 'plan.mdDocuments\u00a0\u00b7 Unsaved', 'cloud.mdEditing']);
    assert.deepEqual(rows(page).map((row) => row.classList.contains('current')), [true, false, false, false, false]);
    assert.equal(rows(page)[0].firstChild.getAttribute('aria-current'), 'true');
    assert.equal(rows(page)[1].children[1].getAttribute('aria-label'), 'Close plan.md');
  }
});

test('tapping a document switches to it and closes the sheet', () => {
  const page = reading();
  page.tap(page.el('btn-docs'));
  page.tap(rows(page)[1].firstChild);
  assert.deepEqual(page.last('activateTab'), { type: 'activateTab', tabId: 2 });
  assert.equal(page.el('sheet-docs').hidden, true);

  page.posted.length = 0;
  page.tap(page.el('btn-docs'));
  page.tap(rows(page)[0].firstChild);
  assert.equal(page.el('sheet-docs').hidden, true);
  assert.ok(!page.types().includes('activateTab'), 'it is the current one');
});

test('closing a document keeps the sheet open, up to date and focused', () => {
  const page = reading();
  page.tap(page.el('btn-docs'));
  const close = rows(page)[1].children[1];
  close.focus();
  page.tap(close);
  assert.deepEqual(page.last('closeTab'), { type: 'closeTab', tabId: 2 });
  page.receive({ type: 'tabs', tabs: [TABS[0], TABS[2]], activeTabId: 1 });
  assert.equal(page.el('sheet-docs').hidden, false);
  assert.equal(rows(page).length, 4);
  assert.equal(page.document.activeElement, rows(page)[1].children[1]);
  page.receive({ type: 'tabs', tabs: [], activeTabId: 0 });
  page.receive({ type: 'welcome' });
  assert.equal(page.el('sheet-docs').hidden, true, 'the welcome screen has the rest');
  assert.deepEqual(overlays(page), [true, false]);
});

test('recent files leave out the open ones and keep their index and revision', () => {
  const page = reading();
  page.tap(page.el('btn-docs'));
  const recent = rows(page).slice(3);
  assert.deepEqual(recent.map((row) => text(row.firstChild)), ['report.mdDownloads', 'old.md']);
  assert.equal(recent[0].children[1].getAttribute('aria-label'), 'Remove report.md from recent files');
  page.tap(recent[1].children[1]);
  assert.deepEqual(page.last('removeRecent'), { type: 'removeRecent', index: 2, revision: 5 });
  page.tap(byClass(page.el('docs-list'), 'clear-recent')[0]);
  assert.deepEqual(page.last('clearRecent'), { type: 'clearRecent' });
  assert.equal(page.el('sheet-docs').hidden, false);
  page.tap(recent[0].firstChild);
  assert.deepEqual(page.last('openRecent'), { type: 'openRecent', index: 1, revision: 5 });
  assert.equal(page.el('sheet-docs').hidden, true);

  page.receive({ ...RECENT, revision: 6, recent: RECENT.recent.slice(0, 1) });
  page.tap(page.el('btn-docs'));
  assert.equal(rows(page).length, 3, 'no section without files');
  assert.equal(byClass(page.el('docs-list'), 'clear-recent').length, 0);
});

test('the Documents sheet opens and creates files', () => {
  const page = reading();
  page.tap(page.el('btn-docs'));
  page.tap(page.el('btn-docs-open'));
  assert.ok(page.types().includes('open'));
  assert.equal(page.el('sheet-docs').hidden, true);
  page.tap(page.el('btn-docs'));
  page.tap(page.el('btn-docs-new'));
  assert.equal(page.el('sheet-docs').hidden, true);
  assert.equal(sheets(page).current(), page.el('sheet-format'), 'see phone-plain.test.mjs');
});

test('the welcome screen lists the recent files', () => {
  const page = loadPage('android');
  page.receive({ type: 'tabs', tabs: [], activeTabId: 0 });
  page.receive({ type: 'welcome' });
  assert.equal(page.el('welcome-recent').hidden, true);
  page.receive(RECENT);
  assert.equal(page.el('welcome-recent').hidden, false);
  page.tap(rows(page, 'welcome-recent')[0].firstChild);
  assert.deepEqual(page.last('openRecent'), { type: 'openRecent', index: 1, revision: 5 });
});

// ---------- options ----------

test('the text size moves through the steps and stops at the ends', () => {
  const page = reading();
  page.receive({ type: 'zoom', zoom: 1.3 });
  assert.equal(page.document.documentElement.getAttribute('data-zoom'), '130');
  assert.equal(page.el('zoom-value').textContent, '130%');
  page.tap(page.el('btn-more'));
  for (let i = 0; i < 4; i++) page.tap(page.el('btn-zoom-in'));
  const sent = () => page.posted.filter((m) => m.type === 'setZoom').map((m) => m.zoom);
  assert.deepEqual(sent(), [1.5, 1.75]);
  assert.equal(page.el('btn-zoom-in').getAttribute('aria-disabled'), 'true');
  page.posted.length = 0;
  for (let i = 0; i < 7; i++) page.tap(page.el('btn-zoom-out'));
  assert.deepEqual(sent(), [1.5, 1.3, 1.15, 1, 0.85]);
  assert.equal(page.el('btn-zoom-out').getAttribute('aria-disabled'), 'true');
  assert.equal(page.el('btn-zoom-in').getAttribute('aria-disabled'), 'false');
  page.receive({ type: 'zoom', zoom: 1.2 });
  assert.equal(page.el('zoom-value').textContent, '115%', 'the nearest step');
  page.receive({ type: 'zoom' });
  assert.equal(page.el('zoom-value').textContent, '115%');
});

test('the theme is asked for, and marked when the host answers', () => {
  const page = reading();
  const inputs = page.el('theme-choice').querySelectorAll('input');
  page.fire(inputs[2], 'change');
  assert.deepEqual(page.last('setTheme'), { type: 'setTheme', mode: 'dark' });
  page.receive({ type: 'theme', theme: 'dark', mode: 'dark' });
  assert.deepEqual(inputs.map((input) => !!input.checked), [false, false, true]);
});

test('the options fit what is on screen', () => {
  const shown = (page) => {
    page.tap(page.el('btn-more'));
    return ['more-editing', 'btn-more-outline', 'more-too-large'].filter((id) => !page.el(id).hidden);
  };
  assert.deepEqual(shown(reading()), ['btn-more-outline']);
  assert.deepEqual(shown(reading({ tooLarge: true })), ['btn-more-outline', 'more-too-large']);
  const editing = loadPage('android');
  editing.edit();
  assert.deepEqual(shown(editing), ['more-editing']);
  const welcome = loadPage('android');
  welcome.receive({ type: 'welcome' });
  assert.deepEqual(shown(welcome), []);
});

// ---------- outline ----------

test('the outline is a panel that picking a heading closes, and the host hears nothing of it', () => {
  const page = reading();
  const { body } = page.document;
  page.receive({ type: 'outline', visible: true, width: 300 });
  assert.equal(body.classList.contains('outline-open'), false, 'never opens by itself');

  page.tap(page.el('btn-outline'));
  assert.equal(sheets(page).current(), page.el('outline'));
  assert.equal(body.classList.contains('outline-open'), true);
  assert.equal(page.el('outline').getAttribute('role'), 'dialog');
  assert.equal('inert' in page.el('scroller').attributes, true);
  assert.equal('inert' in page.el('outline').parentNode.attributes, false);

  page.tap(byClass(page.el('outline-tree'), 'tree-row')[1]);
  assert.equal(page.document.scrolledTo.textContent, 'Two');
  assert.equal(body.classList.contains('outline-open'), false);
  assert.equal('inert' in page.el('scroller').attributes, false);
  assert.equal(page.document.activeElement, page.el('btn-outline'));

  page.tap(page.el('btn-more'));
  page.tap(page.el('btn-more-outline'));
  assert.equal(page.el('sheet-more').hidden, true);
  assert.equal(body.classList.contains('outline-open'), true);
  page.receive({ type: 'back' });
  assert.equal(body.classList.contains('outline-open'), false);
  assert.equal(page.document.activeElement, page.el('btn-more'));
  assert.deepEqual(overlays(page), [true, false, true, false]);
  assert.ok(!page.types().some((type) => type === 'outline' || type === 'outlineWidth'));
});

test('the outline panel goes away with its document', () => {
  const page = reading();
  page.tap(page.el('btn-outline'));
  page.receive({ type: 'welcome' });
  assert.equal(sheets(page).current(), null);
  assert.equal(page.el('scrim').hidden, true);
});

// ---------- other hosts ----------

test('webview2: nothing of the phone layout is active', () => {
  const page = loadPage('webview2');
  page.receive({ type: 'tabs', tabs: TABS, activeTabId: 1 });
  page.receive(RECENT);
  page.render();
  for (const id of ['btn-doc-name', 'btn-docs', 'btn-more', 'btn-more-outline', 'btn-zoom-in']) page.tap(page.el(id));
  page.receive({ type: 'zoom', zoom: 1.5 });
  assert.equal(sheets(page).open(page.el('sheet-more')), false);
  for (const id of ['scrim', 'sheet-docs', 'sheet-more', 'btn-docs', 'btn-doc-name', 'welcome-recent']) assert.equal(page.el(id).hidden, true, id);
  assert.equal(page.document.documentElement.getAttribute('data-zoom'), null);
  assert.equal(page.el('outline').getAttribute('role'), null);
  for (const type of ['overlay', 'setZoom', 'setTheme']) assert.ok(!page.types().includes(type));

  page.tap(page.el('btn-outline'));
  assert.deepEqual(page.last('outline'), { type: 'outline', visible: true });
  assert.equal(page.el('btn-outline').getAttribute('aria-pressed'), 'true');
  page.tap(byClass(page.el('outline-tree'), 'tree-row')[1]);
  assert.deepEqual(page.last('outline'), { type: 'outline', visible: false }, 'a narrow window hides it again');
});

test('the style sheet keeps the phone elements off the Windows page', () => {
  const page = loadPage('webview2');
  const marked = ['btn-doc-name', 'btn-docs', 'btn-more', 'btn-edit-float', 'welcome-recent'];
  for (const id of marked) assert.equal(page.el(id).classList.contains('android-only'), true, id);
});

test('devHost=android shows the phone layout in a plain browser, with the stand-in of devEdit', () => {
  const page = loadPage('none', '?devEdit=1&devHost=android');
  const { sent, receive } = page.window.JustMdDev;
  assert.equal(page.document.documentElement.classList.contains('host-android'), true);
  assert.ok(page.view, 'the fixture is being edited');
  receive({ type: 'exitEdit', tabId: 1 });
  receive({ type: 'render', tabId: 1, html: 'h1 One\n' });
  page.tap(page.el('btn-docs'));
  assert.deepEqual({ ...sent.at(-1) }, { type: 'overlay', open: true });
  receive({ type: 'back' });
  assert.deepEqual({ ...sent.at(-1) }, { type: 'overlay', open: false });

  const plain = loadPage('none', '?devEdit=1');
  assert.equal(plain.document.documentElement.classList.contains('host-none'), true);
  assert.equal(plain.window.JustMdViewer.sheets.open(plain.el('sheet-more')), false);
});
