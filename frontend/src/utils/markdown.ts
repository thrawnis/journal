import { Marked } from 'marked';
import DOMPurify from 'dompurify';
import { WIKI_LINK, isInternalHref, wikiHref } from './wikiLinks';
import { BLUR_MARK, scramble } from './blurText';
import { type HashJournal, mayHaveSections, splitSections } from './sections';
import { validColor } from './journals';

/**
 * Markdown → safe HTML for reading. The dialect matches the server's:
 * CommonMark + GitHub tables, task lists, ~~strike~~, autolinks and <u>underline</u>.
 * Everything goes through DOMPurify; links open in a new tab without a referrer;
 * remote images are not loaded (they'd tell other servers when you read your journal).
 * `[[links]]` to other entries become in-app links (`data-internal`), which MarkdownView opens with the router.
 * `||blurred||` passages become `<span data-blur>`; while blurred text is hidden, their text is replaced (see hideBlurred).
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
  }, {
    name: 'blurMark',
    level: 'inline',
    start: (src: string) => { const i = src.indexOf('||'); return i < 0 ? undefined : i; },
    tokenizer(src: string) {
      const m = new RegExp(`^${BLUR_MARK.source}`).exec(src);
      return m ? { type: 'blurMark', raw: m[0], text: m[1], tokens: this.lexer.inlineTokens(m[1]) } : undefined;
    },
    renderer(token) { return `<span data-blur="">${this.parser.parseInline(token.tokens ?? [])}</span>`; },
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
  'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'hr', 'a', 'table', 'thead', 'tbody', 'tr', 'th', 'td', 'input', 'img', 'mark', 'sub', 'sup', 'span'];
const ALLOWED_ATTR = ['href', 'title', 'type', 'checked', 'disabled', 'align', 'alt', 'src', 'start', 'data-blocked-src', 'data-internal', 'data-blur'];

export interface RenderOptions {
  /** The journals whose hashtag lines (`#Work`) are shown as colored labels, each heading its section. */
  journals?: HashJournal[];
  /** Blurred passages are hidden: their text is replaced with stand-in text, so the real words aren't on the page. */
  hideMarks?: boolean;
  /** The whole entry is hidden that way. */
  whole?: boolean;
}

export function renderMarkdown(text: string, options?: RenderOptions): string {
  hook();
  const journals = options?.journals ?? [];
  const sections = journals.length && mayHaveSections(text ?? '') ? splitSections(text, journals) : [];
  const safe = sections.some(s => s.journals.length)
    ? sections.map(s => (s.journals.length ? sectionHtml(s.journals, toHtml(s.text)) : toHtml(s.text))).join('')
    : toHtml(text);
  return options?.hideMarks || options?.whole ? hideBlurred(safe, !!options.whole) : safe;
}

function toHtml(text: string): string {
  return DOMPurify.sanitize(md.parse(text ?? '', { async: false }) as string, { ALLOWED_TAGS, ALLOWED_ATTR });
}

/** A journal's section, headed by its hashtags. (Made after sanitizing: writing can't make one of its own.) */
function sectionHtml(journals: HashJournal[], html: string): string {
  const tags = journals.map(j => `<span class="journal-hash" data-color="${validColor(j.color)}">#${escapeHtml(j.name)}</span>`).join(' ');
  return `<section class="journal-section" data-color="${validColor(journals[0].color)}"><p class="journal-line">${tags}</p>${html}</section>`;
}

/**
 * Hidden blurred text: words become stand-in letters, pictures and links go (a link's address would give it away), and
 * each hidden passage can be selected to show it (MarkdownView asks the person to confirm it's them).
 */
function hideBlurred(html: string, whole: boolean): string {
  const t = document.createElement('template');
  t.innerHTML = html;
  const roots: ParentNode[] = whole ? [t.content] : [...t.content.querySelectorAll('span[data-blur]')].filter(s => !s.parentElement?.closest('span[data-blur]'));
  for (const root of roots) {
    root.querySelectorAll('img').forEach(i => i.remove());
    root.querySelectorAll('a').forEach(a => { const s = document.createElement('span'); s.append(...a.childNodes); a.replaceWith(s); });
    const walk = document.createTreeWalker(root as Node, NodeFilter.SHOW_TEXT);
    for (let n = walk.nextNode(); n; n = walk.nextNode()) n.nodeValue = scramble(n.nodeValue ?? '');
    if (root instanceof HTMLElement) {
      root.className = 'blurred';
      root.setAttribute('role', 'button');
      root.setAttribute('tabindex', '0');
      root.setAttribute('aria-label', 'Blurred text. Select to show it.');
      root.setAttribute('title', 'Blurred: select to show');
    }
  }
  return t.innerHTML;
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
