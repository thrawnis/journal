import type { Entry, Precision } from '../api/types';
import { isValidDate, longDate } from './dates';

export const MIN_YEAR = 1800, MAX_YEAR = 2299;

/** How an entry is addressed in the API: a day by its date, a month or year entry by its id. */
export const entryKey = (e: Pick<Entry, 'id' | 'date' | 'precision'>) => (e.precision === 'day' ? e.date : e.id);

export const isPeriodEntry = (e: Pick<Entry, 'precision'> | null | undefined) => !!e && e.precision !== 'day';

/** "2019-06-10", "2019-06" or "2019", from an entry's first day. */
export function periodKey(precision: Precision, date: string): string {
  return precision === 'year' ? date.slice(0, 4) : precision === 'month' ? date.slice(0, 7) : date;
}

/** The first day of the period: "2019-06-01" for a month, "2019-01-01" for a year. */
export function periodStart(precision: Precision, date: string): string {
  return precision === 'year' ? `${date.slice(0, 4)}-01-01` : precision === 'month' ? `${date.slice(0, 7)}-01` : date;
}

const monthFmt = (y: number, m: number) =>
  new Date(Date.UTC(y, m - 1, 1)).toLocaleDateString(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' });

/** "Wednesday, June 10, 2019", "June 2019" or "2019" (in the browser's language). */
export function periodLabel(precision: Precision, date: string): string {
  if (precision === 'year') return date.slice(0, 4);
  if (precision === 'month') return monthFmt(Number(date.slice(0, 4)), Number(date.slice(5, 7)));
  return longDate(date);
}

/** How an entry is named: its date, or its title (or month/year when it has none). */
export const entryName = (e: Pick<Entry, 'precision' | 'date' | 'title'>) =>
  e.precision === 'day' ? longDate(e.date) : e.title?.trim() || periodLabel(e.precision, e.date);

export const monthNames = () => Array.from({ length: 12 }, (_, i) =>
  new Date(Date.UTC(2000, i, 1)).toLocaleDateString(undefined, { month: 'long', timeZone: 'UTC' }));

export const validYear = (y: string | number) => {
  const n = typeof y === 'number' ? y : /^\d{4}$/.test(y) ? Number(y) : NaN;
  return Number.isInteger(n) && n >= MIN_YEAR && n <= MAX_YEAR;
};

/** Whether a date for this precision is usable ("2019-06-01" for a month, "2019-01-01" for a year). */
export const validPeriod = (precision: Precision, date: string) =>
  precision === 'day' ? isValidDate(date) : isValidDate(date) && validYear(date.slice(0, 4));

/** Newest first: by date, then a day before the month and year entries that begin on it, then newest made first. */
const rank: Record<Precision, number> = { day: 0, month: 1, year: 2 };
export function compareNewestFirst(a: Entry, b: Entry): number {
  if (a.date !== b.date) return a.date < b.date ? 1 : -1;
  if (a.precision !== b.precision) return rank[a.precision] - rank[b.precision];
  return a.createdAt < b.createdAt ? 1 : a.createdAt > b.createdAt ? -1 : 0;
}

/** A title as the server keeps it: one line, single spaces, trimmed. */
export const normalizeTitle = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, ' ').trim().slice(0, 200);

/**
 * Where a feed opened at a date starts: a day ("2019-06-10"), a month ("2019-06") or a year ("2019").
 * Null if it isn't one of those, or is out of range.
 */
export function parseAnchor(s: string | null): { precision: Precision; start: string } | null {
  if (!s) return null;
  if (/^\d{4}-\d{2}-\d{2}$/.test(s)) return isValidDate(s) ? { precision: 'day', start: s } : null;
  if (/^\d{4}-\d{2}$/.test(s)) {
    const start = `${s}-01`;
    return isValidDate(start) ? { precision: 'month', start } : null;
  }
  if (/^\d{4}$/.test(s)) return isValidDate(`${s}-01-01`) ? { precision: 'year', start: `${s}-01-01` } : null;
  return null;
}
