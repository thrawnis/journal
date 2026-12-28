import { Extension } from '@tiptap/core';
import type { Node as ProseNode } from '@tiptap/pm/model';
import { Plugin, PluginKey } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';
import { tagStore } from '../utils/tagStore';
import { validColor } from '../utils/journals';
import { hashJournals, parseHashtags } from '../utils/sections';

/** Highlights for the hashtag lines (`#Work`) of a document: each hashtag as its journal's colored label. */
function decorate(doc: ProseNode): DecorationSet {
  const journals = hashJournals(tagStore.get());
  if (!journals.length) return DecorationSet.empty;
  const marks: Decoration[] = [];
  doc.forEach((node, offset) => {
    if (node.type.name !== 'paragraph' || !node.textContent.startsWith('#')) return;
    const text = node.textBetween(0, node.content.size, '\n', '\n');
    const named = parseHashtags(text, journals, true);
    if (!named) return;
    marks.push(Decoration.node(offset, offset + node.nodeSize, { class: 'journal-line', 'data-color': validColor(named[0].color) }));
    let at = 0;
    for (const part of text.split(/(\s+(?=#))/)) {
      const j = part.startsWith('#') ? parseHashtags(part, journals, true)?.[0] : null;
      if (j) marks.push(Decoration.inline(offset + 1 + at, offset + 1 + at + part.trimEnd().length, { class: 'journal-hash', 'data-color': validColor(j.color) }));
      at += part.length;
    }
  });
  return DecorationSet.create(doc, marks);
}

const key = new PluginKey<DecorationSet>('journalHashtags');

/** Journal hashtags in the rich editor. They're ordinary text (so the Markdown is just `#Work`); only their look is added here. */
export const JournalHashtags = Extension.create({
  name: 'journalHashtags',
  addProseMirrorPlugins() {
    return [new Plugin<DecorationSet>({
      key,
      state: {
        init: (_, state) => decorate(state.doc),
        apply: (tr, old) => (tr.docChanged || tr.getMeta(key) ? decorate(tr.doc) : old),
      },
      props: { decorations: state => key.getState(state) },
      // The journals may load (or change) after the editor opens.
      view: view => {
        const off = tagStore.subscribe(() => { if (!view.isDestroyed) view.dispatch(view.state.tr.setMeta(key, true)); });
        return { destroy: off };
      },
    })];
  },
});
