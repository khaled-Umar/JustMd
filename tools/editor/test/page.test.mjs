import assert from 'node:assert/strict';
import { test } from 'node:test';
import { TextSelection } from '../src/index.js';
import { loadPage } from './page.mjs';

const KINDS = ['webview2', 'android'];

function editing(kind, extra) {
  const page = loadPage(kind);
  page.edit(extra);
  assert.ok(page.view, 'the editor is shown');
  return page;
}

const clipboard = (text, files) => ({
  clipboardData: {
    getData: (type) => (type === 'text/plain' ? text : ''),
    items: files.map((type) => ({ kind: 'file', type })),
    files: files.map((type) => ({ type })),
  },
});

for (const kind of KINDS) {
  test(`${kind}: "saved" refers to the last requested content`, () => {
    const page = editing(kind);
    page.type('A');
    page.content();
    page.type('B');
    page.receive({ type: 'saved', tabId: 1, revision: 2 });
    assert.equal(page.last('editorDirty').dirty, true);
    page.content();
    page.receive({ type: 'saved', tabId: 1, revision: 3 });
    assert.equal(page.last('editorDirty').dirty, false);
  });

  test(`${kind}: a peek answers like a request but does not move the snapshot`, () => {
    const page = editing(kind);
    page.type('A');
    page.content();
    page.type('B');
    assert.deepEqual(page.content({ peek: true, requestId: 8 }), { type: 'editorContent', tabId: 1, requestId: 8, markdown: 'BAone\n', rtl: false });
    page.receive({ type: 'saved', tabId: 1, revision: 2 });
    assert.equal(page.last('editorDirty').dirty, true, 'B is not on disk');
  });

  test(`${kind}: a draft is shown as unsaved work on top of the saved text`, () => {
    const page = editing(kind, { markdown: 'one\n\n_two_\n', draft: 'new\n\none\n\n_two_ more\n', draftRtl: true });
    assert.deepEqual(page.last('editorDirty'), { type: 'editorDirty', tabId: 1, dirty: true });
    assert.equal(page.el('editor').getAttribute('dir'), 'rtl');
    assert.equal(page.command('undo').disabled, true);
    const content = page.content({ peek: true });
    assert.equal(content.markdown, 'new\n\none\n\n_two_ more\n');
    assert.equal(content.rtl, true);
    page.content();
    page.receive({ type: 'saved', tabId: 1, revision: 2 });
    assert.equal(page.last('editorDirty').dirty, false);
  });

  test(`${kind}: a draft with only another direction is unsaved too`, () => {
    const page = editing(kind, { draft: 'one\n', draftRtl: true });
    assert.equal(page.last('editorDirty').dirty, true);
    page.tap(page.command('toggleRtl'));
    page.runTimers();
    assert.equal(page.last('editorDirty').dirty, false);
  });

  test(`${kind}: a draft equal to the saved text is clean, and so is one edited back to it`, () => {
    const page = editing(kind, { draft: 'one\n', draftRtl: false });
    assert.equal(page.last('editorDirty').dirty, false);

    const other = editing(kind, { draft: 'Xone\n' });
    assert.equal(other.last('editorDirty').dirty, true);
    other.view.dispatch(other.view.state.tr.delete(1, 2));
    other.runTimers();
    assert.equal(other.last('editorDirty').dirty, false);
  });

  test(`${kind}: a draft that cannot be parsed is kept as a code block, still unsaved`, () => {
    const page = loadPage(kind);
    const bundle = page.bundle;
    const parse = bundle.parse;
    bundle.parse = (markdown) => {
      if (markdown === 'bad') throw new Error('cannot parse');
      return parse(markdown);
    };
    page.edit({ draft: 'bad', draftRtl: true });
    assert.equal(page.errors.length, 1);
    assert.equal(page.last('editorDirty').dirty, true);
    assert.deepEqual([page.content().markdown, page.content().rtl], ['```\nbad\n```\n', true]);
  });

  test(`${kind}: a draft that cannot be parsed in any form gives way to the saved text`, () => {
    const page = loadPage(kind);
    const bundle = page.bundle;
    const parse = bundle.parse;
    bundle.parse = (markdown) => {
      if (markdown.includes('bad')) throw new Error('cannot parse');
      return parse(markdown);
    };
    page.edit({ draft: 'bad', draftRtl: true });
    assert.equal(page.errors.length, 2);
    assert.equal(page.last('editorDirty').dirty, false);
    assert.deepEqual([page.content().markdown, page.content().rtl], ['one\n', false]);
  });

  test(`${kind}: back closes an open popover first, then asks to leave edit mode`, () => {
    const page = editing(kind);
    page.tap(page.command('insertTable'));
    assert.equal(page.el('pop-table').hidden, false);
    page.receive({ type: 'back' });
    assert.equal(page.el('pop-table').hidden, true);
    assert.ok(!page.types().includes('exitEdit'));
    page.receive({ type: 'back' });
    assert.deepEqual(page.last('exitEdit'), { type: 'exitEdit', tabId: 1 });
  });

  test(`${kind}: back closes the recent files menu before anything else`, () => {
    const page = editing(kind);
    page.tap(page.el('btn-recent'));
    assert.equal(page.el('pop-recent').hidden, false);
    page.receive({ type: 'back' });
    assert.equal(page.el('pop-recent').hidden, true);
    assert.ok(!page.types().includes('exitEdit'));
  });

  test(`${kind}: back does nothing without an editor`, () => {
    const page = loadPage(kind);
    page.receive({ type: 'welcome' });
    const before = page.posted.length;
    page.receive({ type: 'back' });
    assert.equal(page.posted.length, before);
  });
}

test('images from the clipboard and from a folder are asked for on Windows only', () => {
  for (const kind of KINDS) {
    const page = editing(kind);
    const handled = page.view.props.handlePaste(page.view, clipboard('', ['image/png']));
    page.tap(page.command('insertImage'));
    page.tap(page.el('pop-image-browse'));
    const asked = page.types().filter((type) => type === 'pasteImage' || type === 'pickImage');
    assert.equal(handled, kind === 'webview2');
    assert.deepEqual(asked, kind === 'webview2' ? ['pasteImage', 'pickImage'] : []);
    assert.equal(page.view.props.handlePaste(page.view, clipboard('text', ['image/png'])), false);
  }
});

test('android: a tap on the bars or on a popover button never takes the focus', () => {
  const page = editing('android');
  assert.equal(page.fire(page.command('toggleBold'), 'mousedown').defaultPrevented, true);
  assert.equal(page.fire(page.el('toolbar'), 'mousedown').defaultPrevented, true);
  assert.equal(page.fire(page.el('table-bar'), 'mousedown').defaultPrevented, true);
  assert.equal(page.fire(page.el('tb-block'), 'mousedown').defaultPrevented, false);
  assert.equal(page.fire(page.el('pop-link-apply'), 'mousedown').defaultPrevented, true);
  assert.equal(page.fire(page.el('pop-link-href'), 'mousedown').defaultPrevented, false);
});

test('webview2: only the buttons of the bars keep the focus in the document', () => {
  const page = editing('webview2');
  assert.equal(page.fire(page.command('toggleBold'), 'mousedown').defaultPrevented, true);
  assert.equal(page.fire(page.el('toolbar'), 'mousedown').defaultPrevented, false);
  assert.equal(page.fire(page.el('pop-link-apply'), 'mousedown').defaultPrevented, false);
});

test('a tapped link opens its popover, which only Android keeps through a scroll', () => {
  for (const kind of KINDS) {
    const page = editing(kind, { markdown: '[site](https://example.com)\n' });
    page.runTimers();
    const link = page.document.createElement('a');
    page.view.props.handleClick(page.view, 2, { target: link });
    assert.deepEqual(page.timerDelays(), [kind === 'android' ? 50 : 0]);
    page.view.dispatch(page.view.state.tr.setSelection(TextSelection.create(page.view.state.doc, 3)));
    page.runTimers();
    const popover = page.el('pop-link');
    assert.equal(popover.hidden, false);
    assert.equal(page.el('pop-link-href').value, 'https://example.com');
    assert.equal('top' in popover.style, kind === 'webview2', 'the style sheet places it on Android');
    page.fire(page.el('scroller'), 'scroll');
    assert.equal(popover.hidden, kind === 'webview2');
    page.fire(page.el('editor'), 'mousedown');
    assert.equal(popover.hidden, true);
  }
});

test('the recent files menu survives a resize on Android only', () => {
  for (const kind of KINDS) {
    const page = editing(kind);
    page.tap(page.el('btn-recent'));
    page.resizeWindow();
    assert.equal(page.el('pop-recent').hidden, kind === 'webview2');
  }
});

test('android: a caret that the keyboard would cover is scrolled into view', () => {
  const page = editing('android');
  page.resizeScroller(500);
  page.view.caret = { left: 0, right: 0, top: 400, bottom: 420 };
  page.resizeScroller(200);
  assert.equal(page.view.scrolls, 1);
  page.resizeScroller(500);
  assert.equal(page.view.scrolls, 1, 'growing back moves nothing');
  page.view.caret = { left: 0, right: 0, top: 900, bottom: 920 };
  page.resizeScroller(200);
  assert.equal(page.view.scrolls, 1, 'the user had scrolled away from the caret');
});

test('the indent buttons change the level of a list item', () => {
  const page = editing('android', { markdown: '- a\n- b\n' });
  let at = 0;
  page.view.state.doc.descendants((node, pos) => {
    if (node.text === 'b') at = pos;
  });
  page.view.dispatch(page.view.state.tr.setSelection(TextSelection.create(page.view.state.doc, at)));
  page.tap(page.command('indent'));
  assert.equal(page.content().markdown, '- a\n  - b\n');
  page.tap(page.command('outdent'));
  assert.equal(page.content().markdown, '- a\n- b\n');
});

test('"Save as" leaves the pinned buttons on Android only, and still works', () => {
  for (const kind of KINDS) {
    const page = editing(kind);
    const saveAs = page.el('tb-save-as');
    const pinned = page.el('tb-done').parentNode;
    assert.equal(pinned.contains(saveAs), kind === 'webview2');
    assert.equal(pinned.contains(page.el('tb-save')), true);
    if (kind === 'android') {
      const { children } = page.el('toolbar');
      assert.deepEqual(children.slice(-2), [saveAs, pinned]);
    }
    page.tap(saveAs);
    assert.deepEqual(page.last('saveAs'), { type: 'saveAs', tabId: 1 });
  }
});

test('android: the active tab stays in view when the strip gets narrower', () => {
  const page = loadPage('android');
  const strip = page.el('tabs');
  Object.assign(strip, { offsetLeft: 36, clientWidth: 168, scrollLeft: 0 });
  page.receive({ type: 'tabs', tabs: [{ id: 1, name: 'a.md' }, { id: 2, name: 'b.md' }], activeTabId: 2 });
  Object.assign(strip.children[1], { offsetLeft: 134, offsetWidth: 96 });
  page.resized(strip);
  assert.equal(strip.scrollLeft, 34);
  strip.clientWidth = 132;
  page.resized(strip);
  assert.equal(strip.scrollLeft, 70);
});
