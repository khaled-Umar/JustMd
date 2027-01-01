// How the view reads its own DOM back after the browser has changed it (typing, an IME, a phone's
// keyboard). prosemirror-view asks for `preserveWhitespace: true`, which turns every newline into a
// space, but here a newline in a text block is a line break of the source (see parser.js) and one
// typed character would join all lines of its paragraph. So text blocks are read exactly as they are.
// Between blocks nothing changes: there "full" would make a paragraph of any stray whitespace.

import { DOMParser } from 'prosemirror-model';
import { Plugin } from 'prosemirror-state';
import { schema } from './schema.js';

const exact = (rule) =>
  (rule && rule.node && schema.nodes[rule.node].inlineContent ? { ...rule, preserveWhitespace: 'full' } : rule);

class ViewParser extends DOMParser {
  parse(dom, options = {}) {
    const { topNode, ruleFromNode } = options;
    return super.parse(dom, {
      ...options,
      ...(topNode && topNode.inlineContent ? { preserveWhitespace: 'full' } : {}),
      // Elements the view drew itself are described by these rules, not by those of the schema.
      ...(ruleFromNode ? { ruleFromNode: (node) => exact(ruleFromNode(node)) } : {}),
    });
  }
}

const domParser = new ViewParser(schema, DOMParser.schemaRules(schema).map(exact));

// The view would use domParser for the clipboard too, but in pasted HTML a newline is only a space.
export const readDomExactly = () =>
  new Plugin({ props: { domParser, clipboardParser: DOMParser.fromSchema(schema) } });
