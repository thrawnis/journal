import type { Entry, Precision } from '../api/types';
import { isValidDate, longDate } from './dates';

export const MIN_YEAR = 1800, MAX_YEAR = 2299;

/**
 * How an entry is told apart from the others: its id (a day can have several entries).
 * The API also takes a day's date, which names that day's first entry (see entriesApi).
 */
export const entryKey = (e: Pick<Entry, 'id'>) => e.id;

/** An entry with a title and its own page: a range, a month or a year (anything but a day). */
export const isPeriodEntry = (e: Pick<Entry, 'precision'> | null | undefined) => !!e && e.precision !== 'day';

/** A range's last day, from its period ("2019-06-01/2019-06-05"); undefined for anything else. */
export const rangeEnd = (e: Pick<Entry, 'precision' | 'period'>) =>
  e.precision === 'range' ? e.period.split('/')[1] : undefined;

/** "2019-06-10", "2019-06", "2019" or "2019-06-01/2019-06-05", from an entry's first day (and a range's last). */
export function periodKey(precision: Precision, date: string, end?: string): string {
  return precision === 'year' ? date.slice(0, 4) : precision === 'month' ? date.slice(0, 7) : precision === 'range' ? `${date.slice(0, 10)}/${end ?? ''}` : date;
}

/** The first day of the period: "2019-06-01" for a month or a range, "2019-01-01" for a year. */
export function periodStart(precision: Precision, date: string): string {
  return precision === 'year' ? `${date.slice(0, 4)}-01-01` : precision === 'month' ? `${date.slice(0, 7)}-01` : date.slice(0, 10);
}

const monthFmt = (y: number, m: number) =>
  new Date(Date.UTC(y, m - 1, 1)).toLocaleDateString(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' });

const utc = (d: string) => new Date(`${d}T00:00:00Z`);
const rangeFmt = () => new Intl.DateTimeFormat(undefined, { month: 'long', day: 'numeric', year: 'numeric', timeZone: 'UTC' });

/** "June 1 – 5, 2026" or "December 28, 2025 – January 3, 2026" (in the browser's language). */
export function rangeLabel(start: string, end: string): string {
  if (!isValidDate(start) || !isValidDate(end)) return start;
  const f = rangeFmt();
  return typeof f.formatRange === 'function' ? f.formatRange(utc(start), utc(end)) : `${f.format(utc(start))} – ${f.format(utc(end))}`;
}

/** "Wednesday, June 10, 2019", "June 1 – 5, 2019", "June 2019" or "2019" (in the browser's language). */
export function periodLabel(precision: Precision, date: string, end?: string): string {
  if (precision === 'year') return date.slice(0, 4);
  if (precision === 'month') return monthFmt(Number(date.slice(0, 4)), Number(date.slice(5, 7)));
  if (precision === 'range') return rangeLabel(date.slice(0, 10), end ?? date.slice(11, 21));
  return longDate(date);
}

/** An entry's dates as words: its day, range, month or year. */
export const labelOf = (e: Pick<Entry, 'precision' | 'date' | 'period'>) => periodLabel(e.precision, e.date, rangeEnd(e));

/** How an entry is named: its date, or its title (or its range, month or year when it has none). */
export const entryName = (e: Pick<Entry, 'precision' | 'date' | 'title' | 'period'>) =>
  e.precision === 'day' ? longDate(e.date) : e.title?.trim() || labelOf(e);

/** The entry in the journal itself, scrolled to and picked out (`/?date=…&entry=<id>`). */
export const feedPath = (e: Pick<Entry, 'precision' | 'date' | 'id' | 'period'>) =>
  `/?date=${encodeURIComponent(periodKey(e.precision, e.date, rangeEnd(e)))}&entry=${encodeURIComponent(e.id)}`;

/** Where an entry is opened: a day's page, or the entry's own page. */
export const entryPath = (e: Pick<Entry, 'precision' | 'date' | 'id'>) => (e.precision === 'day' ? `/day/${e.date}` : `/entry/${e.id}`);

export const monthNames = () => Array.from({ length: 12 }, (_, i) =>
  new Date(Date.UTC(2000, i, 1)).toLocaleDateString(undefined, { month: 'long', timeZone: 'UTC' }));

export const validYear = (y: string | number) => {
  const n = typeof y === 'number' ? y : /^\d{4}$/.test(y) ? Number(y) : NaN;
  return Number.isInteger(n) && n >= MIN_YEAR && n <= MAX_YEAR;
};

/** Whether a date for this precision is usable ("2019-06-01" for a month, "2019-01-01" for a year; a range needs a later end). */
export const validPeriod = (precision: Precision, date: string, end?: string) =>
  precision === 'day' ? isValidDate(date)
    : precision === 'range' ? isValidDate(date) && validYear(date.slice(0, 4)) && !!end && isValidDate(end) && validYear(end.slice(0, 4)) && end > date
    : isValidDate(date) && validYear(date.slice(0, 4));

/**
 * Newest first: by date, then the day's entries before the ranges, months and years that begin on it,
 * then newest made first.
 */
const rank: Record<Precision, number> = { day: 0, range: 1, month: 2, year: 3 };
export function compareNewestFirst(a: Entry, b: Entry): number {
  if (a.date !== b.date) return a.date < b.date ? 1 : -1;
  if (a.precision !== b.precision) return rank[a.precision] - rank[b.precision];
  return a.createdAt < b.createdAt ? 1 : a.createdAt > b.createdAt ? -1 : 0;
}

/** A title as the server keeps it: one line, single spaces, trimmed. */
export const normalizeTitle = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, ' ').trim().slice(0, 200);

/**
 * Where a feed opened at a date starts: a day ("2019-06-10"), a range ("2019-06-01/2019-06-05"),
 * a month ("2019-06") or a year ("2019"). Null if it isn't one of those, or is out of range.
 */
export function parseAnchor(s: string | null): { precision: Precision; start: string; end?: string } | null {
  if (!s) return null;
  const r = /^(\d{4}-\d{2}-\d{2})\/(\d{4}-\d{2}-\d{2})$/.exec(s);
  if (r) return validPeriod('range', r[1], r[2]) ? { precision: 'range', start: r[1], end: r[2] } : null;
  if (/^\d{4}-\d{2}-\d{2}$/.test(s)) return isValidDate(s) ? { precision: 'day', start: s } : null;
  if (/^\d{4}-\d{2}$/.test(s)) {
    const start = `${s}-01`;
    return isValidDate(start) ? { precision: 'month', start } : null;
  }
  if (/^\d{4}$/.test(s)) return isValidDate(`${s}-01-01`) ? { precision: 'year', start: `${s}-01-01` } : null;
  return null;
}
