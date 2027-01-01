// The editor of plain-text documents (.txt): lines of text and nothing else. What is typed is what
// is saved, so there is no Markdown here, no marks, and every character stays as it is.

import { baseKeymap } from 'prosemirror-commands';
import { history, undo, redo } from 'prosemirror-history';
import { keymap } from 'prosemirror-keymap';
import { Fragment, Schema, Slice } from 'prosemirror-model';
import { Plugin, TextSelection } from 'prosemirror-state';
import { ReplaceStep } from 'prosemirror-transform';

const schema = new Schema({
  nodes: {
    doc: { content: 'line+' },
    line: {
      content: 'text*',
      // Also makes the view read typed text back exactly, see dom-parser.js for what goes wrong otherwise.
      whitespace: 'pre',
      selectable: false,
      parseDOM: [{ tag: 'p' }],
      toDOM: () => ['p', { dir: 'auto' }, 0],
    },
    text: {},
  },
});

const toLines = (text) => text.split('\n').map((line) => schema.nodes.line.create(null, line ? schema.text(line) : null));
const toSlice = (text) => new Slice(Fragment.from(toLines(text.replace(/\r\n?/g, '\n'))), 1, 1);

function toText(fragment) {
  const lines = [];
  fragment.forEach((line) => lines.push(line.textContent));
  return lines.join('\n');
}

const parse = (text) => schema.topNodeType.create(null, toLines(text));
const serialize = (doc) => toText(doc.content);

// The step is made by hand: what fits a slice into the document for us drops empty lines at its start.
function insertText(state, text) {
  // Selecting everything goes around the first and the last line, and the step has to start and end in one.
  const from = Math.max(1, state.selection.from);
  const to = Math.min(state.doc.content.size - 1, state.selection.to);
  const tr = state.tr.step(new ReplaceStep(from, to, toSlice(text)));
  return tr.setSelection(TextSelection.create(tr.doc, tr.mapping.map(to))).scrollIntoView();
}

function newLine(state, dispatch) {
  if (dispatch) dispatch(insertText(state, '\n'));
  return true;
}

const clipboard = {
  clipboardTextSerializer: (slice) => toText(slice.content),
  clipboardTextParser: toSlice,
  // The view prefers the clipboard's HTML, and its paragraphs are not the lines of the text.
  handlePaste(view, event, slice) {
    const text = event.clipboardData?.getData('text/plain') || toText(slice.content);
    if (!text) return false;
    view.dispatch(insertText(view.state, text).setMeta('paste', true).setMeta('uiEvent', 'paste'));
    return true;
  },
};

function plugins({ onEscape, underWebView = true } = {}) {
  const bindings = {
    Enter: newLine,
    'Shift-Enter': newLine,
    Backspace: baseKeymap.Backspace,
    Delete: baseKeymap.Delete,
    Escape: (state, dispatch, view) => {
      onEscape?.(view);
      return true;
    },
    ...(underWebView ? {} : { 'Mod-z': undo, 'Mod-y': redo, 'Mod-Shift-z': redo }),
  };
  return [keymap(bindings), history(), new Plugin({ props: clipboard })];
}

export const plain = { schema, parse, serialize, plugins };
