// The plain-text editor of the bundle: schema, keys and clipboard.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { AllSelection } from 'prosemirror-state';
import { EditorState, TextSelection, commands, plain } from '../src/index.js';

const { schema, parse, serialize, plugins } = plain;

// A view with just what the keys and the clipboard need.
function open(text, options = {}) {
  const view = {
    state: EditorState.create({ doc: parse(text), plugins: plugins(options) }),
    dispatch: (tr) => { view.state = view.state.apply(tr); },
    endOfTextblock: (direction, { selection: { $head } }) => $head.parentOffset === (direction === 'backward' ? 0 : $head.parent.content.size),
  };
  const prop = (name, ...args) => view.state.plugins.some((plugin) => plugin.props[name]?.(...args));
  return {
    view,
    text: () => serialize(view.state.doc),
    caret: () => view.state.selection.head,
    select: (from, to = from) => view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, from, to))),
    selectAll: () => view.dispatch(view.state.tr.setSelection(new AllSelection(view.state.doc))),
    type: (typed) => view.dispatch(view.state.tr.insertText(typed)),
    key: (key, modifiers = {}) => prop('handleKeyDown', view, { key, keyCode: 0, ...modifiers }),
    paste: (data, html = '') => prop('handlePaste', view, { clipboardData: { getData: (type) => (type === 'text/plain' ? data : html) } },
      parse('from the html\nalone').slice(1, 21)),
    clipboardText: (from, to) => view.state.plugins.find((p) => p.props.clipboardTextSerializer).props.clipboardTextSerializer(view.state.doc.slice(from, to)),
  };
}

const TEXTS = [
  '', 'one', 'one\ntwo', '\n', '\n\n\n', '\none', 'one\n', 'one\n\n', '\n\none\n\n\ntwo\n\n',
  '    four spaces', '\ttab\tand\t\ttabs', 'two  three   spaces', 'trailing   ', ' ', '  \n\t\n ', 'a \n b\t\n',
  '\u0645\u0631\u062d\u0628\u0627 \u0628\u0643\n\u0627\u0644\u0633\u0637\u0631 2', 'mixed \u0646\u0635 text', 'e\u0301 \u{1f469}\u200d\u{1f4bb} \u{20000}', 'nbsp\u00a0zwj\u200d\u200f\u202b\ufeff\u2028\u2029\u0085',
  '# not a heading\n- [ ] not a task\n**no** _marks_ `code`\n```\n| a | b |\n---', '<b>x</b> &amp; &lt; \\* \\', 'lone \ud800 half',
];

test('every text comes back exactly', () => {
  for (const text of TEXTS) {
    const doc = parse(text);
    doc.check();
    assert.equal(serialize(doc), text, JSON.stringify(text));
    assert.equal(doc.childCount, text.split('\n').length);
  }
});

test('a line is a paragraph with its own direction, without marks', () => {
  assert.deepEqual(schema.nodes.line.spec.toDOM(), ['p', { dir: 'auto' }, 0]);
  assert.deepEqual(Object.keys(schema.marks), []);
  assert.equal(parse('').childCount, 1);
  assert.equal(schema.nodes.line.whitespace, 'pre', 'typed text is read back with its spaces');
});

test('Enter and Shift+Enter start a new line, with nothing copied or turned into Markdown', () => {
  for (const modifiers of [{}, { shiftKey: true }]) {
    const editor = open('- one');
    editor.select(4);
    assert.equal(editor.key('Enter', modifiers), true);
    assert.equal(editor.text(), '- o\nne');
    editor.key('Enter', modifiers);
    editor.type('# x ');
    assert.equal(editor.text(), '- o\n\n# x ne');
    editor.select(2, 8);
    editor.key('Enter', modifiers);
    assert.equal(editor.text(), '-\n# x ne', 'over a selection');
    editor.selectAll();
    editor.key('Enter', modifiers);
    assert.deepEqual([editor.text(), editor.caret()], ['\n', 3]);
  }
});

test('Backspace and Delete join lines and keep empty ones', () => {
  const editor = open('a\n\n b');
  editor.select(6);
  assert.equal(editor.key('Backspace'), true);
  assert.equal(editor.text(), 'a\n b');
  editor.select(2);
  assert.equal(editor.key('Delete'), true);
  assert.equal(editor.text(), 'a b');
  editor.selectAll();
  editor.key('Backspace');
  assert.equal(editor.text(), '');
});

test('there are no other keys', () => {
  const editor = open('one');
  for (const key of ['Tab', 'b', 'i', 'e', 'k']) {
    for (const modifiers of [{}, { ctrlKey: true }, { metaKey: true }]) assert.equal(editor.key(key, modifiers), false, key);
  }
});

test('undo and redo run as commands, and as keys only outside WebView2', () => {
  for (const [options, bound] of [[{}, false], [{ underWebView: true }, false], [{ underWebView: false }, true]]) {
    const editor = open('one', options);
    editor.type('A');
    assert.equal(editor.key('z', { ctrlKey: true }), bound);
    assert.equal(editor.text(), bound ? 'one' : 'Aone');
  }
  const { view, type, text } = open('one');
  type('A');
  commands.undo(view.state, (tr) => view.dispatch(tr));
  assert.equal(text(), 'one');
  commands.redo(view.state, (tr) => view.dispatch(tr));
  assert.equal(text(), 'Aone');
});

test('Escape is handed to the page', () => {
  let escapes = 0;
  assert.equal(open('one', { onEscape: () => escapes++ }).key('Escape'), true);
  assert.equal(escapes, 1);
});

test('pasting inserts the plain text with every line break, never the HTML', () => {
  for (const [pasted, expected] of [
    ['x', 'axb'], ['x\ny', 'ax\nyb'], ['\n\nx\n\n\ny\n', 'a\n\nx\n\n\ny\nb'], ['\n', 'a\nb'],
    ['  x \t\r\n\r\ny\rz', 'a  x \t\n\ny\nzb'], ['**x**', 'a**x**b'], ['\u0645\u0631\u062d\u0628\u0627\n ', 'a\u0645\u0631\u062d\u0628\u0627\n b'],
  ]) {
    const editor = open('ab');
    editor.select(2);
    assert.equal(editor.paste(pasted, '<h1>other</h1>'), true);
    assert.equal(editor.text(), expected, JSON.stringify(pasted));
    editor.view.state.doc.check();
    editor.type('|');
    assert.equal(editor.text(), `${expected.slice(0, -1)}|b`, 'the cursor is after it');
  }
  const editor = open('one\ntwo');
  editor.selectAll();
  editor.paste('\nx');
  assert.equal(editor.text(), '\nx');
});

test('without plain text on the clipboard the lines come from the HTML', () => {
  const editor = open('');
  assert.equal(editor.paste(''), true);
  assert.equal(editor.text(), 'from the html\nalone');
});

test('copying gives the lines as they are', () => {
  const editor = open('a\n\n\tb ');
  assert.equal(editor.clipboardText(0, editor.view.state.doc.content.size), 'a\n\n\tb ');
  assert.equal(editor.clipboardText(1, 2), 'a');
});
