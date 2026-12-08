/**
 * Blurring, the text side. A passage written as `||like this||` (inside one paragraph) is blurred until the person
 * confirms it's them; the same rule is on the server (Services/Blur.cs). Showing it is utils/blur.ts.
 */
export const BLUR_MARK = /\|\|(?=[^\s|])((?:(?!\n\s*\n)[\s\S])*?[^\s|\\])\|\|(?!\|)/;

export const hasMarks = (markdown: string | null | undefined) => !!markdown && BLUR_MARK.test(markdown);

/** Whether an entry shows anything blurred: then its summary, snippets and previews are blurred too. */
export const isBlurred = (e: { content?: string; blurred?: boolean } | null | undefined) => !!e && (!!e.blurred || hasMarks(e.content));

/** Stand-in text of about the same shape, so blurred text is never on the page (or in a screenshot) at all. */
export const scramble = (text: string) => text.replace(/[\p{L}\p{N}]/gu, c => (/\p{N}/u.test(c) ? '0' : 'x'));

/** Where the marks already are (start and end of each, marks included). */
function marked(markdown: string): [number, number][] {
  const re = new RegExp(BLUR_MARK.source, 'g');
  return [...markdown.matchAll(re)].map(m => [m.index!, m.index! + m[0].length]);
}

/** Wraps each quoted passage in `||…||`, at its first place in the text that isn't blurred yet (quotes not found are skipped). */
export function blurQuotes(markdown: string, quotes: string[]): string {
  let out = markdown;
  for (const raw of quotes) {
    const quote = raw.trim();
    if (!quote || quote.includes('\n')) continue;
    const ranges = marked(out);
    let i = out.indexOf(quote);
    while (i >= 0 && ranges.some(([s, e]) => i < e && i + quote.length > s)) i = out.indexOf(quote, i + 1);
    if (i < 0) continue;
    out = `${out.slice(0, i)}||${quote}||${out.slice(i + quote.length)}`;
  }
  return out;
}

/** Wraps the trimmed part of a selection in `||…||`, keeping spaces around it outside (a mark can't start or end with one). */
export function wrapInMarks(text: string, start: number, end: number): { text: string; start: number; end: number } {
  const sel = text.slice(start, end);
  const lead = sel.length - sel.trimStart().length;
  const core = sel.trim();
  if (!core || core.includes('\n\n')) return { text, start, end };
  const s = start + lead, e = s + core.length;
  return { text: `${text.slice(0, s)}||${core}||${text.slice(e)}`, start: s + 2, end: e + 2 };
}

export const TOPIC_LABELS: Record<string, string> = {
  health: 'health', sexual: 'sex and intimacy', mental: 'mental health', other: 'money, legal or private matters',
};
