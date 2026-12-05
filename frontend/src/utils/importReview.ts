import type { ImportDay, JournalColor, ParsedImport, Precision } from '../api/types';
import { fold } from './wildcard';
import { addDays, isValidDate } from './dates';
import { mergeTagNames } from './tags';
import { normalizeTitle, periodKey, validPeriod } from './period';

/** One entry on the import review screen. Lives in memory only; nothing is stored in the browser. */
export interface ReviewDay {
  key: number;
  /** yyyy-MM-dd; for a range, month or year entry, the first day of its period ("" when not chosen yet). */
  date: string;
  /** A range's last day, yyyy-MM-dd ("" for anything else). */
  end: string;
  precision: Precision;
  /** Range, month and year entries only. */
  title: string;
  content: string;
  /** Comma-separated, as typed. */
  tags: string;
  /** The journals it goes in: comma-separated, as typed (made on import if missing). */
  journals: string;
  /** The colours the file gave its journals, by name without case (new journals get them). */
  journalColors?: Record<string, JournalColor | null | undefined>;
  summary?: string | null;
  starred?: boolean;
  /** Days only. */
  mood?: number | null;
  include: boolean;
  /** Why this entry should be checked (only part of a date, or a range, was given), until it's checked. */
  note: string | null;
}

let nextKey = 1;

/** The entries read from a file, plus a row for any text that had no date (left out until it's given one). */
export function toReview(parsed: ParsedImport): ReviewDay[] {
  const rows: ReviewDay[] = parsed.days.map(d => ({
    key: nextKey++, date: d.date, end: d.end ?? '', precision: d.precision ?? 'day', title: d.title ?? '',
    content: d.content, tags: d.tags.join(', '),
    journals: (d.journals ?? []).map(j => j.name).join(', '),
    journalColors: Object.fromEntries((d.journals ?? []).map(j => [fold(j.name), j.color])),
    summary: d.summary, starred: !!d.starred, mood: d.mood ?? null, include: true, note: d.note ?? null,
  }));
  if (parsed.undated?.trim()) {
    rows.unshift({ key: nextKey++, date: '', end: '', precision: 'day', title: '', content: parsed.undated, tags: '', journals: '', include: false,
      note: 'This text came before the first date. Give it a date to import it.' });
  }
  return rows;
}

export const tagList = (tags: string) => mergeTagNames([], tags.split(','));

export const yearOf = (date: string) => date.split('-')[0] ?? '';
export const monthOf = (date: string) => Math.min(12, Math.max(1, Number(date.split('-')[1]) || 1));

/** The last day of a month (yyyy-MM-dd), from any day in it. */
const monthEnd = (date: string) => addDays(`${addDays(`${date.slice(0, 7)}-28`, 4).slice(0, 7)}-01`, -1);

/**
 * The change to make when a row's precision changes. Moving to a day keeps a
 * range, month or year entry's title, as the first line of its text (days have no title).
 * A range covers what the row covered: its month or year, or from its day to the next.
 */
export function precisionPatch(d: ReviewDay, precision: Precision): Partial<ReviewDay> {
  const y = yearOf(d.date);
  const mm = String(monthOf(d.date)).padStart(2, '0');
  if (precision === 'day') {
    const title = normalizeTitle(d.title);
    return {
      precision, title: '', note: null, end: '',
      date: d.date && (d.precision === 'month' || d.precision === 'year') ? (d.precision === 'month' ? `${y}-${mm}-01` : `${y}-01-01`) : d.date,
      content: title ? `**${title}**\n\n${d.content}` : d.content,
    };
  }
  if (precision === 'range') {
    if (!isValidDate(d.date)) return { precision, note: null, end: '' };
    const start = d.precision === 'month' ? `${y}-${mm}-01` : d.precision === 'year' ? `${y}-01-01` : d.date;
    const end = d.precision === 'month' ? monthEnd(start) : d.precision === 'year' ? `${y}-12-31` : d.precision === 'range' && d.end ? d.end : addDays(start, 1);
    return { precision, note: null, date: start, end };
  }
  return { precision, note: null, end: '', date: d.date ? (precision === 'month' ? `${y}-${mm}-01` : `${y}-01-01`) : '' };
}

/** What's wrong with an entry that's set to be imported, or undefined. */
export function rowProblem(d: ReviewDay): string | undefined {
  if (!d.include) return undefined;
  if (d.precision === 'day') {
    if (!d.date) return 'Choose the day this belongs to, or leave it out.';
    if (!isValidDate(d.date)) return "That date isn't valid.";
  } else if (d.precision === 'range') {
    if (!validPeriod('range', d.date, d.end)) return 'Choose the first and the last day; the last must come after the first.';
  } else if (!validPeriod(d.precision, d.date)) return 'Enter a year between 1800 and 2299.';
  const hasTitle = d.precision !== 'day' && normalizeTitle(d.title).length > 0;
  if (!d.content.trim() && tagList(d.tags).length === 0 && tagList(d.journals).length === 0 && !hasTitle && !d.starred && !(d.precision === 'day' && d.mood)) return 'This entry is empty. Add text or tags, or leave it out.';
  return undefined;
}

/** Matches a row to what the server's dry run says it would do with it. */
export const reviewKey = (d: Pick<ReviewDay, 'precision' | 'date' | 'end' | 'title'>) =>
  d.precision === 'day' ? d.date : `${periodKey(d.precision, d.date, d.end)}|${normalizeTitle(d.title).toLowerCase()}`;
export const importDayKey = (d: ImportDay) =>
  !d.precision || d.precision === 'day' ? d.date : `${d.date}|${normalizeTitle(d.title).toLowerCase()}`;

export const wordCount = (s: string) => (s.match(/[\p{L}\p{N}][\p{L}\p{N}'’_-]*/gu) ?? []).length;

/**
 * The reviewed entries as a file in the app's own JSON format, ready for the
 * normal import (which previews and applies it). Each row stays an entry of
 * its own, even when several are for the same day.
 */
export function toImportFile(days: ReviewDay[]): File {
  const entries = days.filter(d => d.include).map(d => {
    const title = d.precision === 'day' ? '' : normalizeTitle(d.title);
    return {
      date: periodKey(d.precision, d.date, d.end), content: d.content, tags: tagList(d.tags), summary: d.summary ?? null,
      ...(title ? { title } : {}),
      ...(tagList(d.journals).length ? { journals: tagList(d.journals).map(name => ({ name, color: d.journalColors?.[fold(name)] ?? null })) } : {}),
      ...(d.starred ? { starred: true } : {}),
      ...(d.precision === 'day' && d.mood ? { mood: d.mood } : {}),
    };
  });
  const json = JSON.stringify({ format: 'journal-export', version: 1, exportedAt: new Date().toISOString(), entries });
  return new File([json], 'reviewed-import.json', { type: 'application/json' });
}

// ── Changes to many entries at once (the review screen's bulk actions) ──

/** Every entry marked as checked (their notes dismissed). */
export const markAllChecked = (days: ReviewDay[]) => days.map(d => (d.note ? { ...d, note: null } : d));

/** Every entry still marked for a look becomes a month entry (in the month of its date, where it has one). */
export const flaggedToMonths = (days: ReviewDay[]) =>
  days.map(d => (d.note && d.precision !== 'month' ? { ...d, ...precisionPatch(d, 'month') } : d));

/** Whether an entry has nothing to import: no text, tags, journals, title, star or rating. */
export const isEmptyRow = (d: ReviewDay) =>
  !d.content.trim() && tagList(d.tags).length === 0 && tagList(d.journals).length === 0 && !(d.precision !== 'day' && normalizeTitle(d.title)) && !d.starred && !(d.precision === 'day' && d.mood);

/** Empty entries left out. */
export const leaveOutEmpty = (days: ReviewDay[]) => days.map(d => (d.include && isEmptyRow(d) ? { ...d, include: false } : d));

/** A tag added to every entry being imported (once; names are compared without case). */
export const tagIncluded = (days: ReviewDay[], tag: string) => {
  const t = tagList(tag)[0];
  if (!t) return days;
  return days.map(d => (d.include ? { ...d, tags: mergeTagNames(tagList(d.tags), [t]).join(', ') } : d));
};
