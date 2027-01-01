// The phone layout while editing: top bar, format bar, editing sheets and forms. Android only.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { TextSelection } from '../src/index.js';
import { loadPage } from './page.mjs';

const TABLE = '| a | b |\n|---|---|\n| c | d |\n';
const LINK = 'see [site](https://example.com) now\n';

function editing(extra, kind = 'android') {
  const page = loadPage(kind);
  page.receive({ type: 'tabs', tabs: [{ id: 1, name: 'notes.md', path: 'Downloads' }], activeTabId: 1 });
  page.edit(extra);
  return page;
}

const sheet = (page) => page.window.JustMdViewer.sheets.current()?.id ?? null;
const item = (page, id, data, arg) => page.el(id).querySelectorAll('button')
  .find((button) => (button.dataset.cmd === data || button.dataset.table === data) && (arg === undefined || button.dataset.arg === arg));
const cancel = (page, id) => page.el(id).querySelectorAll('button[data-sheet-close]')[0];
const markdown = (page) => page.content({ peek: true }).markdown;
const select = (page, from, to = from) => page.view.dispatch(page.view.state.tr.setSelection(TextSelection.create(page.view.state.doc, from, to)));
const positionOf = (page, text) => {
  let at = -1;
  page.view.state.doc.descendants((node, pos) => {
    if (node.isText && node.text.includes(text)) at = pos + node.text.indexOf(text);
  });
  return at;
};
const selection = (page) => [page.view.state.selection.from, page.view.state.selection.to];
const inEditor = (page) => page.document.activeElement === page.el('editor');
const filled = (page) => page.el('btn-save').classList.contains('btn-primary');

// ---------- top bar ----------

test('"Finish editing" and Save send what Done and the toolbar\'s Save send', () => {
  const page = editing();
  const sent = (id) => {
    page.posted.length = 0;
    page.tap(page.el(id));
    return page.posted.slice();
  };
  assert.deepEqual(sent('btn-finish'), sent('tb-done'));
  assert.deepEqual(page.last('exitEdit'), { type: 'exitEdit', tabId: 1 });
  assert.ok(page.view, 'the host decides');
  assert.deepEqual(sent('btn-save'), sent('tb-save'));
  assert.deepEqual(page.last('save'), { type: 'save', tabId: 1 });
  assert.equal(inEditor(page), true);
});

test('the dot and the filled Save follow the unsaved changes', () => {
  const page = editing();
  const dot = page.el('doc-name-dot');
  const label = () => page.el('btn-doc-name').getAttribute('aria-label');
  assert.deepEqual([dot.hidden, filled(page), label()], [true, false, 'notes.md, open documents']);
  page.type('A');
  assert.deepEqual([dot.hidden, filled(page), label()], [false, true, 'notes.md, unsaved changes, open documents']);
  page.view.dispatch(page.view.state.tr.delete(1, 2));
  page.runTimers();
  assert.deepEqual([dot.hidden, filled(page)], [true, false]);
  page.type('B');
  page.receive({ type: 'exitEdit', tabId: 1 });
  assert.equal(dot.hidden, true);
});

test('Save is filled for a document without a file until it has one', () => {
  const page = editing({ untitled: true });
  assert.deepEqual([page.el('doc-name-dot').hidden, filled(page)], [true, true]);
  page.content();
  page.receive({ type: 'documentRenamed', tabId: 1, fileName: 'new.md' });
  page.receive({ type: 'saved', tabId: 1, revision: 2 });
  assert.equal(filled(page), false);
});

test('the top bar shows the state of the document that is switched to', () => {
  const page = editing();
  page.type('A');
  page.edit({ tabId: 2 });
  assert.deepEqual([page.el('doc-name-dot').hidden, filled(page)], [true, false]);
  page.edit();
  assert.deepEqual([page.el('doc-name-dot').hidden, filled(page)], [false, true]);
});

// ---------- format bar and sheets ----------

test('a command does the same from the bar and from a sheet', () => {
  const results = ['toolbar', 'sheet-style'].map((parent) => {
    const page = editing();
    if (parent === 'sheet-style') page.tap(page.el('tb-style'));
    page.tap(item(page, parent, 'toggleBlockquote'));
    assert.equal(inEditor(page), true);
    for (const id of ['toolbar', 'sheet-style']) assert.equal(item(page, id, 'toggleBlockquote').getAttribute('aria-pressed'), 'true');
    return markdown(page);
  });
  assert.deepEqual(results, ['> one\n', '> one\n']);
});

test('the Style sheet marks the current style, applies another and closes', () => {
  const page = editing({ markdown: '## one\n' });
  const heading = (level) => item(page, 'sheet-style', 'setHeading', level);
  page.tap(page.el('tb-style'));
  assert.equal(sheet(page), 'sheet-style');
  assert.deepEqual([heading('2'), heading('3'), item(page, 'sheet-style', 'setParagraph')].map((b) => b.getAttribute('aria-pressed')), ['true', 'false', 'false']);
  assert.equal(heading('2').disabled, false, 'the current style is no dead end');
  page.tap(heading('3'));
  assert.deepEqual([sheet(page), markdown(page), inEditor(page)], [null, '### one\n', true]);
  page.tap(page.el('tb-style'));
  page.tap(item(page, 'sheet-style', 'setParagraph'));
  assert.equal(markdown(page), 'one\n');
  page.tap(page.el('tb-style'));
  page.tap(item(page, 'sheet-style', 'setCodeBlock'));
  assert.equal(markdown(page), '```\none\n```\n');
});

test('the Insert sheet inserts a rule at once and opens the forms for the rest', () => {
  const page = editing();
  page.tap(page.el('tb-insert'));
  page.tap(item(page, 'sheet-insert', 'insertHorizontalRule'));
  assert.equal(sheet(page), null);
  assert.match(markdown(page), /---/);

  page.tap(page.command('undo'));
  page.posted.length = 0;
  page.tap(page.el('tb-insert'));
  page.tap(item(page, 'sheet-insert', 'insertImage'));
  assert.equal(sheet(page), 'pop-image');
  assert.equal(page.document.activeElement, page.el('pop-image-src'));
  page.el('pop-image-src').value = 'a.png';
  page.tap(page.el('pop-image-apply'));
  assert.deepEqual([sheet(page), inEditor(page)], [null, true]);
  assert.match(markdown(page), /!\[\]\(a\.png\)/);
  assert.deepEqual(page.posted.filter((m) => m.type === 'overlay').map((m) => m.open), [true, false]);

  page.tap(page.el('tb-insert'));
  page.tap(item(page, 'sheet-insert', 'insertTable'));
  assert.equal(sheet(page), 'pop-table');
  page.tap(page.el('pop-table-apply'));
  assert.equal(page.el('tb-table').hidden, false);
});

test('closing a sheet puts the selection back in the same document', () => {
  const page = editing({ markdown: 'some words\n' });
  const closers = [
    () => page.tap(cancel(page, 'sheet-style')),
    () => page.tap(page.el('scrim')),
    () => page.receive({ type: 'back' }),
  ];
  for (const close of closers) {
    select(page, 2, 5);
    page.tap(page.el('tb-style'));
    assert.equal(inEditor(page), false);
    select(page, 1); // whatever the browser makes of losing the focus
    close();
    assert.deepEqual([sheet(page), selection(page), inEditor(page)], [null, [2, 5], true]);
  }
  select(page, 2, 5);
  page.tap(page.el('tb-style'));
  select(page, 1);
  page.tap(item(page, 'sheet-style', 'setHeading', '1'));
  assert.deepEqual([markdown(page), selection(page)], ['# some words\n', [2, 5]]);
});

test('another document closes the sheet and keeps its own selection', () => {
  const page = editing({ markdown: 'some words\n' });
  for (const open of ['tb-style', 'btn-more']) {
    select(page, 2, 5);
    page.tap(page.el(open));
    page.edit({ tabId: 2, markdown: 'other text\n' });
    assert.equal(sheet(page), null);
    assert.deepEqual(selection(page), [1, 1]);
    assert.equal(page.content({ tabId: 2 }).markdown, 'other text\n');
    page.edit({ markdown: 'some words\n' });
  }
  page.tap(page.el('tb-style'));
  page.receive({ type: 'exitEdit', tabId: 1 });
  assert.equal(sheet(page), null);
});

// ---------- table ----------

test('the Table button is there only in a table, and opens its commands', () => {
  const page = editing({ markdown: `${TABLE}\ntext\n` });
  select(page, positionOf(page, 'text'));
  assert.equal(page.el('tb-table').hidden, true);
  page.el('toolbar').scrollLeft = 120;
  select(page, positionOf(page, 'a'));
  assert.equal(page.el('tb-table').hidden, false);
  assert.equal(page.el('toolbar').scrollLeft, 0);
  assert.equal(page.el('table-bar').hidden, true);

  page.tap(page.el('tb-table'));
  assert.equal(sheet(page), 'sheet-table');
  const disabled = () => page.el('sheet-table').querySelectorAll('button[data-table]').filter((b) => b.disabled).map((b) => b.dataset.table);
  assert.deepEqual(disabled(), ['addRowBefore', 'deleteRow'], 'the header row');
  page.tap(item(page, 'sheet-table', 'addRowAfter'));
  assert.deepEqual([sheet(page), inEditor(page)], [null, true]);
  assert.equal(markdown(page).split('\n').filter((line) => line.startsWith('|')).length, 4);

  select(page, positionOf(page, 'c'));
  page.tap(page.el('tb-table'));
  assert.deepEqual(disabled(), []);
  page.tap(item(page, 'sheet-table', 'deleteTable'));
  assert.equal(markdown(page), 'text\n');
  assert.equal(page.el('tb-table').hidden, true);
});

// ---------- forms ----------

test('the link form is filled in for the link under the cursor', () => {
  const page = editing({ markdown: LINK });
  select(page, positionOf(page, 'site') + 1);
  page.tap(page.command('setLink'));
  const form = page.el('pop-link');
  assert.equal(sheet(page), 'pop-link');
  assert.equal(form.classList.contains('popover'), false);
  assert.equal(form.children[0].children[0].textContent, 'Link');
  assert.equal(page.el('pop-link-href').value, 'https://example.com');
  assert.deepEqual(form.children.at(-1).children.filter((b) => !b.hidden).map((b) => b.id || b.textContent),
    ['Cancel', 'pop-link-open', 'pop-link-remove', 'pop-link-apply']);

  page.el('pop-link-href').value = 'https://other.example';
  page.tap(page.el('scrim'));
  assert.equal(sheet(page), 'pop-link', 'a stray tap loses nothing');
  page.tap(cancel(page, 'pop-link'));
  assert.deepEqual([sheet(page), markdown(page), inEditor(page)], [null, LINK, true]);

  page.tap(page.command('setLink'));
  page.el('pop-link-href').value = 'javascript:alert(1)';
  page.tap(page.el('pop-link-apply'));
  assert.deepEqual([sheet(page), page.el('pop-link-error').hidden], ['pop-link', false]);
  page.el('pop-link-href').value = 'https://other.example';
  page.tap(page.el('pop-link-apply'));
  assert.deepEqual([sheet(page), markdown(page)], [null, 'see [site](https://other.example) now\n']);

  page.tap(page.command('setLink'));
  page.tap(page.el('pop-link-open'));
  assert.deepEqual(page.last('link'), { type: 'link', href: 'https://other.example' });
  page.tap(page.command('setLink'));
  page.receive({ type: 'back' });
  assert.equal(sheet(page), null);
  assert.ok(!page.types().includes('exitEdit'));
  page.tap(page.command('setLink'));
  page.tap(page.el('pop-link-remove'));
  assert.equal(markdown(page), 'see site now\n');
});

// ---------- More, note ----------

test('the More sheet has "Save as" and the switch for right-to-left', () => {
  const page = editing({ rtl: true });
  page.tap(page.el('btn-more'));
  const toggle = page.el('more-rtl');
  assert.equal(toggle.getAttribute('aria-checked'), 'true');
  page.tap(toggle);
  assert.equal(toggle.getAttribute('aria-checked'), 'false');
  assert.equal(page.el('editor').getAttribute('dir'), null);
  assert.equal(page.last('editorDirty').dirty, true);
  assert.equal(sheet(page), 'sheet-more');
  assert.equal(inEditor(page), false);
  page.tap(page.el('more-save-as'));
  assert.equal(sheet(page), 'sheet-format');
  page.edit({ tabId: 2, rtl: true });
  page.tap(page.el('btn-more'));
  assert.equal(toggle.getAttribute('aria-checked'), 'true');
});

test('"Saved" is shown for 3 seconds, and only when the shown document was saved', () => {
  const page = editing();
  const note = page.el('saved-note');
  const text = () => note.textContent ?? '';
  page.type('A');
  page.tap(page.el('btn-save'));
  page.content();
  assert.equal(text(), '', 'a save that fails or is cancelled ends here');
  page.receive({ type: 'saved', tabId: 1, revision: 2 });
  assert.equal(text(), 'Saved');
  assert.ok(page.timerDelays().includes(3000));
  page.runTimers();
  assert.equal(text(), '');

  page.edit({ tabId: 2 });
  page.receive({ type: 'saved', tabId: 1, revision: 3 });
  assert.equal(text(), '');
  page.receive({ type: 'saved', tabId: 2, revision: 2 });
  page.receive({ type: 'exitEdit', tabId: 2 });
  assert.equal(text(), '');
});

// ---------- Windows ----------

test('webview2: popovers, table bar and toolbar are as before', () => {
  const page = editing({ markdown: `${TABLE}\n${LINK}` }, 'webview2');
  select(page, positionOf(page, 'c'));
  assert.equal(page.el('table-bar').hidden, false);
  page.tap(item(page, 'table-bar', 'deleteRow'));
  assert.ok(!markdown(page).includes('| c'));

  select(page, positionOf(page, 'site') + 1);
  assert.equal(page.el('table-bar').hidden, true);
  page.tap(page.command('setLink'));
  const popover = page.el('pop-link');
  assert.deepEqual([popover.hidden, popover.className, popover.getAttribute('aria-label')], [false, 'popover', 'Link']);
  assert.equal(popover.querySelectorAll('button[data-sheet-close]').length, 0);
  assert.equal(page.el('scrim').hidden, true);
  page.tap(page.el('pop-link-remove'));
  assert.equal(popover.hidden, true);
  assert.equal(inEditor(page), true);

  for (const id of ['tb-style', 'tb-insert', 'tb-table', 'btn-finish', 'btn-save', 'more-save-as', 'more-rtl']) page.tap(page.el(id));
  page.receive({ type: 'saved', tabId: 1, revision: 2 });
  assert.equal(page.el('saved-note').textContent ?? '', '');
  assert.equal(sheet(page), null);
  for (const type of ['overlay', 'save', 'saveAs', 'exitEdit']) assert.ok(!page.types().includes(type), type);
  for (const id of ['btn-finish', 'btn-save', 'tb-style', 'tb-insert', 'tb-table', 'saved-note']) {
    assert.equal(page.el(id).classList.contains('android-only'), true, id);
  }
});
