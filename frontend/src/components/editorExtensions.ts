import { Editor, mergeAttributes, type Extensions } from '@tiptap/core';
import StarterKit from '@tiptap/starter-kit';
import { Markdown } from '@tiptap/markdown';
import { TaskItem, TaskList } from '@tiptap/extension-list';
import { TableKit } from '@tiptap/extension-table';
import Image from '@tiptap/extension-image';
import { Placeholder } from '@tiptap/extensions';
import { markdownToText, normalizeMarkdown } from '../utils/markdown';
import { WikiLink } from './wikiLink';
import { BlurMark } from './blurMark';
import { JournalHashtags } from './journalHashtags';

/** Images in entries are kept, but remote ones aren't loaded (that would tell other servers when you read your journal). */
const PrivateImage = Image.extend({
  renderHTML({ HTMLAttributes }) {
    const { src, ...rest } = HTMLAttributes as { src?: string; alt?: string };
    const local = typeof src === 'string' && /^(data:image\/|\/)/i.test(src);
    return ['img', mergeAttributes(rest, local ? { src } : { 'data-blocked-src': src, alt: `[image: ${rest.alt || src}]` })];
  },
});

export function editorExtensions(placeholder = ''): Extensions {
  return [
    StarterKit.configure({
      heading: { levels: [1, 2, 3] },
      link: { openOnClick: false, autolink: true, protocols: ['http', 'https', 'mailto'], HTMLAttributes: { rel: 'noopener noreferrer nofollow', target: '_blank' } },
      codeBlock: {},
    }),
    TaskList,
    TaskItem.configure({ nested: true }),
    TableKit.configure({ table: { resizable: false } }),
    PrivateImage.configure({ inline: false }),
    WikiLink,
    BlurMark,
    JournalHashtags,
    Placeholder.configure({ placeholder }),
    Markdown.configure({ indentation: { style: 'space', size: 2 } }),
  ];
}

/** What a person would read, ignoring whitespace and formatting differences. */
const readable = (md: string) => markdownToText(md).replace(/\s+/g, '');

/**
 * Whether editing this Markdown in the rich editor keeps every word (and
 * images, links, checkboxes). If not, the day opens in the Markdown editor
 * instead so nothing is silently dropped.
 */
export function richEditorKeeps(original: string, roundTripped: string): boolean {
  if (normalizeMarkdown(original) === normalizeMarkdown(roundTripped)) return true;
  if (readable(original) !== readable(roundTripped)) return false;
  const count = (s: string, re: RegExp) => (s.match(re) ?? []).length;
  for (const re of [/!\[/g, /\]\(/g, /^\s*[-*+] \[[ xX]\]/gm, /<u>/gi, /~~/g, /\|/g]) {
    if (count(original, re) !== count(roundTripped, re)) return false;
  }
  return true;
}

/** Markdown → rich editor → Markdown, without a screen (used for the check above, and in tests). */
export function roundTrip(markdown: string): string {
  const editor = new Editor({ extensions: editorExtensions(), content: markdown, contentType: 'markdown' });
  try { return editor.getMarkdown(); } finally { editor.destroy(); }
}
