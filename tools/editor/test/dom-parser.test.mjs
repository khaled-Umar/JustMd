// The view reads typed text back from the DOM. These tests call the parsers it would pick, with the
// options prosemirror-view passes (parseBetween and parseFromClipboard), on a stand-in for the DOM.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { DOMParser } from 'prosemirror-model';
import { EditorState, basePlugins, parse, schema, serialize } from '../src/index.js';

const state = EditorState.create({ schema, plugins: basePlugins() });
const prop = (name) => state.plugins.map((plugin) => plugin.props[name]).find(Boolean);
const viewParser = prop('domParser') || DOMParser.fromSchema(schema);
const clipboardParser = prop('clipboardParser') || prop('domParser') || DOMParser.fromSchema(schema);

const textNode = (value) => ({ nodeType: 3, nodeName: '#text', nodeValue: value, childNodes: [] });

function element(tag, children = [], rule = null) {
  const dom = {
    nodeType: 1, nodeName: tag.toUpperCase(), tagName: tag.toUpperCase(), childNodes: children, rule,
    firstChild: children[0] ?? null,
    lastChild: children.at(-1) ?? null,
    getAttribute: () => null,
    hasAttribute: () => false,
    matches: (selector) => selector === tag,
  };
  children.forEach((child, i) => Object.assign(child, {
    parentNode: dom, previousSibling: children[i - 1] ?? null, nextSibling: children[i + 1] ?? null,
  }));
  return dom;
}

// What the view draws for a node, with the rule its view description gives for reading it back.
function draw(node) {
  if (node.isText) {
    return node.marks.reduce((inner, mark) => element('span', [inner], { mark: mark.type.name, attrs: mark.attrs }), textNode(node.text));
  }
  const rule = { node: node.type.name, attrs: node.attrs };
  if (node.type.whitespace === 'pre') rule.preserveWhitespace = 'full';
  return element('div', node.content.content.map(draw), rule);
}

const typed = (dom, from, to) => {
  const visit = (node) => {
    if (node.nodeType === 3) node.nodeValue = node.nodeValue.replace(from, to);
    node.childNodes.forEach(visit);
  };
  visit(dom);
  return dom;
};

const readBack = (dom, topNode) => viewParser.parse(dom, {
  topNode,
  topMatch: topNode.contentMatchAt(0),
  topOpen: true,
  from: 0,
  to: dom.childNodes.length,
  preserveWhitespace: topNode.type.whitespace === 'pre' ? 'full' : true,
  ruleFromNode: (node) => node.rule,
  context: state.doc.resolve(0),
});

for (const [name, source, expected] of [
  ['paragraph', 'First line\nSecond line\n', 'First line X\nSecond line\n'],
  ['bold text', '**First line\nSecond** line\n', '**First line X\nSecond** line\n'],
  ['alert', '> [!NOTE]\n> First line\n> Second line\n', '> [!NOTE]\n> First line X\n> Second line\n'],
  ['list item', '- First line\n  Second line\n- other\n  item\n', '- First line X\n  Second line\n- other\n  item\n'],
  ['table cell', '| a | b |\n| --- | --- |\n| First line | c |\n', '| a | b |\n| --- | --- |\n| First line X | c |\n'],
  ['code block', '```\nFirst line\n  Second line\n```\n', '```\nFirst line X\n  Second line\n```\n'],
  ['definition list', 'Term\n: First line\n', 'Term\n: First line X\n'],
]) {
  test(`text typed by the browser keeps the lines of its block: ${name}`, () => {
    const { doc, baseline } = parse(source);
    const read = readBack(typed(draw(doc), 'First line', 'First line X'), doc);
    assert.equal(serialize(read, baseline), expected);
  });
}

test('an untouched document reads back as itself, so a change is never found wider than it is', () => {
  const { doc } = parse('# One\n\nwrapped\ntext\n\n> - a\n>   b\n>\n>   c\n\n| x |\n| --- |\n| y |\n');
  assert.ok(readBack(draw(doc), doc).eq(doc));
});

test('the content of a single text block keeps its lines', () => {
  const paragraph = parse('one\ntwo\n').doc.child(0);
  assert.equal(readBack(draw(paragraph), paragraph).textContent, 'one\ntwo');
});

test('an element the browser made itself keeps its lines, and whitespace between blocks stays nothing', () => {
  const dom = element('div', [element('p', [textNode('one\ntwo')]), textNode('\n  '), element('p', [textNode('three')])]);
  const read = readBack(dom, parse('x\n').doc);
  assert.deepEqual(read.content.content.map((node) => node.textContent), ['one\ntwo', 'three']);
});

test('pasted HTML still collapses the newlines and indentation of its source', () => {
  assert.equal(clipboardParser, DOMParser.fromSchema(schema), 'what the view uses when no parser is given');
  const pasted = element('div', [textNode('\n  '), element('p', [textNode('one\n      two')]), textNode('\n')]);
  const slice = clipboardParser.parseSlice(pasted, { preserveWhitespace: false, ruleFromNode: () => null });
  assert.deepEqual(slice.content.content.map((node) => node.textContent), ['one two']);
});
