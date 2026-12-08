import { Mark, mergeAttributes } from '@tiptap/core';
import { BLUR_MARK } from '../utils/blurText';

/**
 * Blurred text in the rich editor, kept in the Markdown as `||…||`. Spaces at either end of a marked stretch go outside
 * the marks (a mark can't start or end with one). While blurred text is hidden the editor blurs it (Editor.tsx).
 */
export const BlurMark = Mark.create({
  name: 'blurMark',

  parseHTML() {
    return [{ tag: 'span[data-blur]' }];
  },

  renderHTML({ HTMLAttributes }) {
    return ['span', mergeAttributes(HTMLAttributes, { 'data-blur': '' }), 0];
  },

  parseMarkdown(token, helpers) {
    return helpers.applyMark('blurMark', helpers.parseInline(token.tokens || []));
  },

  renderMarkdown(node, helpers) {
    const inner = helpers.renderChildren(node);
    const m = /^(\s*)([\s\S]*?)(\s*)$/.exec(inner)!;
    return m[2] ? `${m[1]}||${m[2]}||${m[3]}` : inner;
  },

  markdownTokenizer: {
    name: 'blurMark',
    level: 'inline',
    start: (src: string) => src.indexOf('||'),
    tokenize(src, _tokens, lexer) {
      const m = new RegExp(`^${BLUR_MARK.source}`).exec(src);
      if (!m) return undefined;
      return { type: 'blurMark', raw: m[0], text: m[1], tokens: lexer.inlineTokens(m[1]) };
    },
  },
});
