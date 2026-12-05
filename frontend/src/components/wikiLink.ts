import { Node, mergeAttributes, nodeInputRule, nodePasteRule } from '@tiptap/core';
import { WIKI_LINK } from '../utils/wikiLinks';

export { WIKI_LINK };

/**
 * A link to another entry, kept in the Markdown as `[[…]]` (the rich editor would
 * otherwise escape the brackets). Typing the closing `]]` or pasting one makes it.
 */
export const WikiLink = Node.create({
  name: 'wikiLink',
  group: 'inline',
  inline: true,
  atom: true,
  selectable: true,

  addAttributes() {
    return { target: { default: '' }, label: { default: null } };
  },

  parseHTML() {
    return [{ tag: 'span[data-wiki-link]', getAttrs: el => ({ target: (el as HTMLElement).dataset.target ?? '', label: (el as HTMLElement).dataset.label ?? null }) }];
  },

  renderHTML({ node, HTMLAttributes }) {
    return ['span', mergeAttributes(HTMLAttributes, {
      'data-wiki-link': '', 'data-target': node.attrs.target, 'data-label': node.attrs.label ?? undefined, class: 'wiki-link',
    }), node.attrs.label || node.attrs.target];
  },

  renderText({ node }) {
    return `[[${node.attrs.target}${node.attrs.label ? `|${node.attrs.label}` : ''}]]`;
  },

  markdownTokenizer: {
    name: 'wikiLink',
    level: 'inline',
    start: (src: string) => src.indexOf('[['),
    tokenize: (src: string) => {
      const m = new RegExp(`^${WIKI_LINK.source}`).exec(src);
      if (!m) return undefined;
      return { type: 'wikiLink', raw: m[0], target: m[1].trim(), label: m[2]?.trim() || null };
    },
  },

  parseMarkdown: token => {
    const t = token as { target?: string; label?: string | null };
    return { type: 'wikiLink', attrs: { target: t.target ?? '', label: t.label ?? null } };
  },

  renderMarkdown: (node: { attrs?: { target?: string; label?: string | null } }) =>
    `[[${node.attrs?.target ?? ''}${node.attrs?.label ? `|${node.attrs.label}` : ''}]]`,

  addInputRules() {
    return [nodeInputRule({
      find: new RegExp(`${WIKI_LINK.source}$`),
      type: this.type,
      getAttributes: m => ({ target: m[1].trim(), label: m[2]?.trim() || null }),
    })];
  },

  addPasteRules() {
    return [nodePasteRule({
      find: new RegExp(WIKI_LINK.source, 'g'),
      type: this.type,
      getAttributes: m => ({ target: m[1].trim(), label: m[2]?.trim() || null }),
    })];
  },
});
