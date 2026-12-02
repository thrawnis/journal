import { fold } from './wildcard';

export const MAX_TAG_LENGTH = 40;
export const MAX_TAGS = 25;

/** Same rules as the server's TagService.Normalize: no leading #, single spaces, at most 40 characters. */
export function normalizeTag(s: string): string {
  // eslint-disable-next-line no-control-regex
  const t = s.trim().replace(/^#+/, '').trim().replace(/\s+/g, ' ').replace(/[\u0000-\u001f\u007f-\u009f]/g, '');
  return t.length > MAX_TAG_LENGTH ? t.slice(0, MAX_TAG_LENGTH).trimEnd() : t;
}

/** Adds names to a list, ignoring case-insensitive duplicates (first spelling wins). */
export function mergeTagNames(existing: string[], added: string[]): string[] {
  const out = [...existing];
  for (const raw of added) {
    const n = normalizeTag(raw);
    if (n && !out.some(o => fold(o) === fold(n))) out.push(n);
  }
  return out.slice(0, MAX_TAGS);
}
