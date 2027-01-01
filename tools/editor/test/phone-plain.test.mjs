// Plain-text documents (.txt) and the sheet that asks for the kind of a file. Android only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { TextSelection } from '../src/index.js';
import { loadPage } from './page.mjs';

const TEXT = '# one\n\n\ttwo  \n\u0645\u0631\u062d\u0628\u0627\n';
const HTML = '<div class="plain-text"><p dir="auto"># one</p><p dir="auto"><br></p><p dir="auto">\u0645\u0631\u062d\u0628\u0627</p></div>';

function editing(extra, kind = 'android') {
  const page = loadPage(kind);
  page.receive({ type: 'tabs', tabs: [{ id: 1, name: 'notes.txt', path: 'Downloads', plain: true }], activeTabId: 1 });
  page.edit({ markdown: TEXT, plain: true, ...extra });
  return page;
}

const sheet = (page) => page.window.JustMdViewer.sheets.current()?.id ?? null;
const inEditor = (page) => page.document.activeElement === page.el('editor');
const isPlain = (page) => page.view.state.schema === page.bundle.plain.schema;
const text = (page) => page.content({ peek: true }).markdown;
const note = (page, format) => page.el(`format-${format}-note`).textContent;
const requests = (page) => page.posted.filter((m) => m.type === 'newFile' || m.type === 'saveAs');
const select = (page, from, to = from) => page.view.dispatch(page.view.state.tr.setSelection(TextSelection.create(page.view.state.doc, from, to)));

// ---------- editing ----------

test('a plain document is edited and handed over exactly as it is', () => {
  const page = editing();
  assert.equal(isPlain(page), true);
  assert.equal(page.last('editorDirty').dirty, false);
  assert.deepEqual(page.content(), { type: 'editorContent', tabId: 1, requestId: 7, markdown: TEXT, rtl: false });
  page.type('**x** ');
  assert.equal(text(page), `**x** ${TEXT}`);
  const { props } = page.view;
  assert.equal(props.attributes.class, 'plain-text');
  assert.deepEqual([props.nodeViews, props.handleClick, props.handlePaste], [undefined, undefined, undefined]);
  assert.deepEqual(page.errors, []);
});

test('unsaved changes, saving and drafts work as for Markdown', () => {
  const page = editing();
  page.type('A');
  assert.equal(page.last('editorDirty').dirty, true);
  page.content();
  page.type('B');
  page.receive({ type: 'saved', tabId: 1, revision: 2 });
  assert.equal(page.last('editorDirty').dirty, true, 'B is not on disk');
  assert.equal(page.el('saved-note').textContent, 'Saved');
  page.content();
  page.receive({ type: 'saved', tabId: 1, revision: 3 });
  assert.equal(page.last('editorDirty').dirty, false);
  assert.equal(page.el('doc-name-dot').hidden, true);

  const draft = editing({ draft: '\n- draft ', draftRtl: false });
  assert.equal(draft.last('editorDirty').dirty, true);
  assert.equal(text(draft), '\n- draft ');
  assert.equal(draft.command('undo').disabled, true);
  assert.equal(editing({ draft: TEXT }).last('editorDirty').dirty, false);
});

test('native spelling is switched on for it, and the host\'s spelling is not used', () => {
  assert.equal(editing({ nativeSpelling: true }).view.props.attributes.spellcheck, 'true');
  const page = editing({ spelling: true });
  assert.equal(page.view.props.attributes.spellcheck, 'false');
  assert.equal(page.bundle.spelling.key.get(page.view.state), undefined);
});

test('only Undo and Redo are left, and no other command runs', () => {
  const page = editing();
  const bar = page.el('toolbar');
  assert.equal(bar.classList.contains('plain'), true);
  assert.equal(page.el('tb-table').hidden, true);
  const enabled = () => bar.querySelectorAll('button[data-cmd]').filter((b) => !b.disabled).map((b) => b.dataset.cmd);
  assert.deepEqual(enabled(), []);
  page.type('A');
  assert.deepEqual(enabled(), ['undo']);
  for (const button of page.document.body.querySelectorAll('button[data-cmd]')) {
    const { cmd, arg } = button.dataset;
    if (cmd !== 'undo' && cmd !== 'redo') page.receive({ type: 'editorCommand', tabId: 1, command: cmd, arg });
  }
  page.receive({ type: 'imagePicked', tabId: 1, src: 'a.png' });
  page.receive({ type: 'imagePasted', tabId: 1, src: 'a.png' });
  assert.deepEqual([text(page), sheet(page), page.content().rtl, page.errors.length], [`A${TEXT}`, null, false, 0]);
  page.tap(page.command('undo'));
  assert.deepEqual([text(page), enabled(), inEditor(page)], [TEXT, ['redo'], true]);
  page.tap(page.command('redo'));
  assert.equal(text(page), `A${TEXT}`);
});

test('the Options sheet has no right-to-left switch for a plain document', () => {
  const page = editing();
  page.tap(page.el('btn-more'));
  assert.deepEqual([page.el('more-editing').hidden, page.el('more-rtl').hidden], [false, true]);
  page.receive({ type: 'back' });
  page.edit({ tabId: 2 });
  page.tap(page.el('btn-more'));
  assert.equal(page.el('more-rtl').hidden, false);
});

test('plain and Markdown documents take turns in the editor', () => {
  const page = editing();
  page.type('A');
  page.edit({ tabId: 2, markdown: '**two**\n' });
  assert.equal(isPlain(page), false);
  assert.equal(page.el('toolbar').classList.contains('plain'), false);
  assert.equal(page.command('toggleBold').disabled, false);
  assert.equal(page.content({ tabId: 1 }).markdown, `A${TEXT}`, 'in the background');
  page.edit({ markdown: TEXT, plain: true });
  assert.deepEqual([isPlain(page), text(page)], [true, `A${TEXT}`]);
});

test('"Save as" the other kind replaces the editor, both ways', () => {
  const page = editing();
  page.type('A');
  page.content();
  const steps = [
    { revision: 2, markdown: '# one\n', plain: undefined },
    { revision: 3, markdown: 'one', plain: true },
  ];
  for (const { revision, markdown, plain } of steps) {
    page.receive({ type: 'tabs', tabs: [{ id: 1, name: 'notes', path: 'Downloads', plain }], activeTabId: 1 });
    page.edit({ revision, markdown, plain });
    page.receive({ type: 'saved', tabId: 1, revision });
    assert.equal(isPlain(page), plain === true);
    assert.equal(page.el('toolbar').classList.contains('plain'), plain === true);
    assert.equal(text(page), markdown);
    assert.equal(page.el('saved-note').textContent, 'Saved');
    assert.equal(page.last('editorDirty').dirty, false);
    assert.equal(page.command('undo').disabled, true);
    assert.equal(inEditor(page), true);
    page.type('B');
    assert.equal(page.last('editorDirty').dirty, true);
    page.content();
  }
  assert.deepEqual(page.errors, []);
});

// ---------- the kind of a file ----------

test('"New file" asks for the kind, from the Documents sheet and the welcome screen', () => {
  for (const format of ['md', 'txt']) {
    const page = editing();
    page.tap(page.el('btn-doc-name'));
    page.tap(page.el('btn-docs-new'));
    assert.equal(sheet(page), 'sheet-format');
    assert.equal(page.el('sheet-docs').hidden, true);
    assert.equal(page.el('sheet-format-title').textContent, 'New file');
    assert.equal(page.el('format-md-label').textContent, 'Markdown document (.md)');
    assert.equal(page.el('format-txt-label').textContent, 'Plain text (.txt)');
    assert.ok(note(page, 'md') && note(page, 'txt'));
    assert.equal(page.last('newFile'), undefined);
    page.tap(page.el(`format-${format}`));
    assert.deepEqual(page.last('newFile'), { type: 'newFile', format });
    assert.equal(sheet(page), null);

    const welcome = loadPage('android');
    welcome.receive({ type: 'welcome' });
    welcome.tap(welcome.el('btn-welcome-new'));
    welcome.tap(welcome.el(`format-${format}`));
    assert.deepEqual(requests(welcome), [{ type: 'newFile', format }]);
  }
});

test('"Save as" asks for the kind and says what happens to the formatting', () => {
  for (const format of ['md', 'txt']) {
    const page = editing();
    select(page, 2, 4);
    page.tap(page.el('btn-more'));
    page.tap(page.el('more-save-as'));
    assert.deepEqual([sheet(page), page.el('sheet-more').hidden], ['sheet-format', true]);
    assert.equal(page.el('sheet-format-title').textContent, 'Save as');
    assert.equal(page.el('format-md-label').textContent, 'Markdown (.md)');
    assert.equal(page.el('format-txt-label').textContent, 'Plain text (.txt)');
    assert.match(note(page, 'md'), /can then be formatted/);
    page.tap(page.el(`format-${format}`));
    assert.deepEqual(requests(page), [{ type: 'saveAs', tabId: 1, format }]);
    assert.deepEqual([sheet(page), inEditor(page), page.view.state.selection.from, page.view.state.selection.to], [null, true, 2, 4]);
  }
  const markdown = editing({ plain: undefined });
  markdown.tap(markdown.el('btn-more'));
  markdown.tap(markdown.el('more-save-as'));
  assert.match(note(markdown, 'txt'), /formatting is removed/);
  assert.doesNotMatch(note(markdown, 'md'), /can then/);
});

test('leaving the sheet without a choice sends nothing and goes back to the text', () => {
  const closers = [
    (page) => page.tap(page.el('sheet-format').querySelectorAll('button[data-sheet-close]')[0]),
    (page) => page.tap(page.el('scrim')),
    (page) => page.receive({ type: 'back' }),
  ];
  const page = editing();
  for (const close of closers) {
    select(page, 2, 4);
    page.posted.length = 0;
    page.tap(page.el('btn-more'));
    page.tap(page.el('more-save-as'));
    select(page, 1); // whatever the browser makes of losing the focus
    close(page);
    assert.deepEqual([sheet(page), inEditor(page), page.view.state.selection.from, page.view.state.selection.to], [null, true, 2, 4]);
    assert.deepEqual(page.posted, [{ type: 'overlay', open: true }, { type: 'overlay', open: false }]);
  }
});

test('the "Save as" sheet goes away with its document', () => {
  const page = editing();
  page.tap(page.el('btn-more'));
  page.tap(page.el('more-save-as'));
  page.edit({ tabId: 2 });
  assert.equal(sheet(page), null);
  assert.deepEqual(requests(page), []);
});

// ---------- reading ----------

test('a plain document is shown line by line, without an outline', () => {
  const page = loadPage('android');
  page.render({ html: HTML, plain: true });
  const [root] = page.el('content').children[0].children; // the stand-in keeps the fragment
  assert.equal(root.classList.contains('plain-text'), true);
  assert.deepEqual(root.children.map((line) => [line.tagName, line.getAttribute('dir'), line.textContent ?? '']),
    [['P', 'auto', '# one'], ['P', 'auto', ''], ['P', 'auto', '\u0645\u0631\u062d\u0628\u0627']]);
  page.tap(page.el('btn-outline'));
  assert.equal(sheet(page), 'outline');
  assert.equal(page.el('outline-empty').hidden, false);
  assert.equal(page.el('outline-tree').children.length, 0);
});

test('a plain document without any text says that it is empty', () => {
  const page = loadPage('android');
  page.render({ html: '<div class="plain-text"><p dir="auto"><br></p></div>', plain: true });
  assert.deepEqual(page.el('content').children[0].children.map((child) => child.className), ['empty-hint']);
});

test('copying from a plain document gives its lines, without empty ones in between', () => {
  const page = loadPage('android');
  const copy = (...lines) => {
    const part = { textContent: lines.join(''), querySelectorAll: () => (lines.length > 1 ? lines.map((textContent) => ({ textContent })) : []) };
    page.window.getSelection = () => ({ rangeCount: 1, isCollapsed: false, getRangeAt: () => ({ cloneContents: () => part }) });
    let copied = null;
    const event = page.fire(page.el('content'), 'copy', { clipboardData: { setData: (type, data) => { copied = [type, data]; } } });
    assert.equal(event.defaultPrevented, copied !== null);
    return copied;
  };
  page.render({ html: HTML, plain: true });
  assert.deepEqual(copy('ne', '', ' two'), ['text/plain', 'ne\n\n two']);
  assert.deepEqual(copy('part'), ['text/plain', 'part']);
  page.render();
  assert.equal(copy('One', 'Two'), null, 'Markdown is copied with its formatting');
});

// ---------- Windows ----------

test('webview2: a new file and "Save as" are asked for without a format, and there is no sheet', () => {
  const page = editing({ plain: undefined }, 'webview2');
  for (const id of ['btn-new', 'btn-welcome-new']) {
    page.posted.length = 0;
    page.tap(page.el(id));
    assert.deepEqual(page.posted, [{ type: 'newFile' }]);
  }
  page.tap(page.el('tb-save-as'));
  assert.deepEqual(page.last('saveAs'), { type: 'saveAs', tabId: 1 });
  page.posted.length = 0;
  for (const id of ['btn-docs-new', 'more-save-as', 'format-md', 'format-txt']) page.tap(page.el(id));
  assert.deepEqual(page.posted, []);
  assert.equal(page.el('sheet-format').hidden, true);
  assert.equal(page.el('sheet-format').classList.contains('android-only'), true);
  assert.equal(page.el('toolbar').className, 'toolbar');
});
