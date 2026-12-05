import { Marked } from 'marked';
import DOMPurify from 'dompurify';
import { WIKI_LINK, isInternalHref, wikiHref } from './wikiLinks';

/**
 * Markdown → safe HTML for reading. The dialect matches the server's:
 * CommonMark + GitHub tables, task lists, ~~strike~~, autolinks and <u>underline</u>.
 * Everything goes through DOMPurify; links open in a new tab without a referrer;
 * remote images are not loaded (they'd tell other servers when you read your journal).
 * `[[links]]` to other entries become in-app links (`data-internal`), which MarkdownView opens with the router.
 */
const md = new Marked({ gfm: true, breaks: false });
const escapeHtml = (s: string) => s.replace(/[&<>"']/g, c => `&#${c.charCodeAt(0)};`);
md.use({
  extensions: [{
    name: 'wikiLink',
    level: 'inline',
    start: (src: string) => { const i = src.indexOf('[['); return i < 0 ? undefined : i; },
    tokenizer(src: string) {
      const m = new RegExp(`^${WIKI_LINK.source}`).exec(src);
      return m ? { type: 'wikiLink', raw: m[0], target: m[1].trim(), label: m[2]?.trim() || null } : undefined;
    },
    renderer: token => `<a href="${escapeHtml(wikiHref(token.target))}" data-internal="">${escapeHtml(token.label || token.target)}</a>`,
  }],
});

let hooked = false;
function hook() {
  if (hooked) return;
  hooked = true;
  DOMPurify.addHook('afterSanitizeAttributes', node => {
    if (node.tagName === 'A') {
      const href = node.getAttribute('href') ?? '';
      if (/^\s*(javascript|data|vbscript):/i.test(href)) node.removeAttribute('href');
      if (node.hasAttribute('data-internal') && isInternalHref(href)) {
        node.removeAttribute('target');
        node.setAttribute('class', 'wiki-link');
      } else {
        node.removeAttribute('data-internal');
        node.setAttribute('target', '_blank');
        node.setAttribute('rel', 'noopener noreferrer nofollow');
      }
    }
    if (node.tagName === 'IMG') {
      const src = node.getAttribute('src') ?? '';
      if (!/^(data:image\/|\/)/i.test(src)) {
        node.setAttribute('data-blocked-src', src);
        node.removeAttribute('src');
        node.setAttribute('alt', `[image: ${node.getAttribute('alt') || src}]`);
      }
    }
    if (node.tagName === 'INPUT') node.setAttribute('disabled', '');
  });
}

const ALLOWED_TAGS = ['p', 'br', 'strong', 'b', 'em', 'i', 'u', 's', 'del', 'code', 'pre', 'blockquote', 'ul', 'ol', 'li',
  'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'hr', 'a', 'table', 'thead', 'tbody', 'tr', 'th', 'td', 'input', 'img', 'mark', 'sub', 'sup'];
const ALLOWED_ATTR = ['href', 'title', 'type', 'checked', 'disabled', 'align', 'alt', 'src', 'start', 'data-blocked-src', 'data-internal'];

export function renderMarkdown(text: string): string {
  hook();
  const html = md.parse(text ?? '', { async: false }) as string;
  return DOMPurify.sanitize(html, { ALLOWED_TAGS, ALLOWED_ATTR });
}

/** The text a person reads, without formatting (for comparisons and previews). */
export function markdownToText(text: string): string {
  const div = document.createElement('div');
  div.innerHTML = renderMarkdown(text);
  div.querySelectorAll('input[type=checkbox]').forEach(i => i.replaceWith((i as HTMLInputElement).checked ? '[x] ' : '[ ] '));
  return (div.textContent ?? '').replace(/\s+/g, ' ').trim();
}

/** Word count exactly like the server's (MarkdownText.WordCount). */
export function wordCount(text: string): number {
  const plain = markdownToText(text);
  return plain.match(/[\p{L}\p{N}][\p{L}\p{N}'’-]*/gu)?.length ?? 0;
}

/** Exactly the server's normalization (EntryService.Normalize), so "unchanged" checks agree. */
export function normalizeMarkdown(text: string): string {
  let s = (text ?? '').replace(/\r\n/g, '\n').replace(/\r/g, '\n');
  s = s.split('\n').map(l => (l.replace(/[ \t]+$/, '').length === 0 ? '' : l)).join('\n').replace(/^\n+|\n+$/g, '');
  return s.trim().length === 0 ? '' : s + '\n';
}
