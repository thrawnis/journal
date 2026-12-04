import type { ParsedImport } from '../api/types';
import { isValidDate } from './dates';
import { mergeTagNames } from './tags';

/** One day on the import review screen. Lives in memory only; nothing is stored in the browser. */
export interface ReviewDay {
  key: number;
  date: string;
  content: string;
  /** Comma-separated, as typed. */
  tags: string;
  summary?: string | null;
  include: boolean;
}

let nextKey = 1;

/** The days read from a file, plus a row for any text that had no date (left out until it's given one). */
export function toReview(parsed: ParsedImport): ReviewDay[] {
  const rows: ReviewDay[] = parsed.days.map(d => ({
    key: nextKey++, date: d.date, content: d.content, tags: d.tags.join(', '), summary: d.summary, include: true,
  }));
  if (parsed.undated?.trim()) rows.unshift({ key: nextKey++, date: '', content: parsed.undated, tags: '', include: false });
  return rows;
}

export const tagList = (tags: string) => mergeTagNames([], tags.split(','));

/** What's wrong with a day that's set to be imported, or undefined. */
export function rowProblem(d: ReviewDay): string | undefined {
  if (!d.include) return undefined;
  if (!d.date) return 'Choose the day this belongs to, or leave it out.';
  if (!isValidDate(d.date)) return "That date isn't valid.";
  if (!d.content.trim() && tagList(d.tags).length === 0) return 'This day is empty. Add text or tags, or leave it out.';
  return undefined;
}

export const wordCount = (s: string) => (s.match(/[\p{L}\p{N}][\p{L}\p{N}'’_-]*/gu) ?? []).length;

/**
 * The reviewed days as a file in the app's own JSON format, ready for the
 * normal import (which previews and applies it). Days with the same date are
 * joined by the server.
 */
export function toImportFile(days: ReviewDay[]): File {
  const entries = days.filter(d => d.include).map(d => ({
    date: d.date, content: d.content, tags: tagList(d.tags), summary: d.summary ?? null,
  }));
  const json = JSON.stringify({ format: 'journal-export', version: 1, exportedAt: new Date().toISOString(), entries });
  return new File([json], 'reviewed-import.json', { type: 'application/json' });
}
