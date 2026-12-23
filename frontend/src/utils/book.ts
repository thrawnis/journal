import type { JournalColor, Precision } from '../api/types';
import { BLUR_MARK } from './blurText';
import { longDate } from './dates';
import { periodLabel } from './period';

/** One entry of the printable book, read from the journal's JSON export (memory only, never stored). */
export interface BookEntry {
  key: string;
  precision: Precision;
  /** First day ("2026-06-01"); `end` is a range's last day. */
  date: string;
  end?: string;
  title: string | null;
  content: string;
  tags: string[];
  summary: string | null;
  journals: { name: string; color?: JournalColor | null }[];
  photos: string[];
  starred: boolean;
  mood: number | null;
  blurred: boolean;
}

export interface BookOptions {
  title: string;
  subtitle: string;
  /** Leave out blurred passages (shown as "…") and wholly blurred entries. */
  leaveOutBlurred: boolean;
  photos: boolean;
  tags: boolean;
  summaries: boolean;
  ratings: boolean;
  /** Start a new page at each year, each month or each entry. */
  newPage: 'year' | 'month' | 'entry';
  size: 'small' | 'medium' | 'large';
}

export const DEFAULT_BOOK: BookOptions = {
  title: 'My Journal', subtitle: '', leaveOutBlurred: true, photos: true, tags: false, summaries: false, ratings: false, newPage: 'year', size: 'medium',
};

interface ExportedEntry {
  date?: string; content?: string; tags?: string[] | null; summary?: string | null; title?: string | null; starred?: boolean | null;
  mood?: number | null; journals?: { name: string; color?: JournalColor | null }[] | null; photos?: { image: string }[] | null; blurred?: boolean | null;
}

/** "2026-06-01", "2026-06-01/2026-06-05", "2026-06" or "2026" → its precision and days. */
export function readPeriod(s: string): { precision: Precision; date: string; end?: string } | null {
  if (/^\d{4}-\d{2}-\d{2}$/.test(s)) return { precision: 'day', date: s };
  const range = /^(\d{4}-\d{2}-\d{2})\/(\d{4}-\d{2}-\d{2})$/.exec(s);
  if (range) return { precision: 'range', date: range[1], end: range[2] };
  if (/^\d{4}-\d{2}$/.test(s)) return { precision: 'month', date: `${s}-01` };
  if (/^\d{4}$/.test(s)) return { precision: 'year', date: `${s}-01-01` };
  return null;
}

/** The export file's entries, oldest first (the export's own order). */
export function readBookExport(json: unknown): BookEntry[] {
  const list = (json as { entries?: ExportedEntry[] } | null)?.entries;
  if (!Array.isArray(list)) return [];
  const out: BookEntry[] = [];
  list.forEach((e, i) => {
    const p = readPeriod(e.date ?? '');
    if (!p) return;
    out.push({
      key: `${i}`, ...p, title: e.title?.trim() || null, content: e.content ?? '', tags: e.tags ?? [], summary: e.summary ?? null,
      journals: e.journals ?? [], photos: (e.photos ?? []).map(x => x.image).filter(src => typeof src === 'string' && src.startsWith('data:image/')),
      starred: !!e.starred, mood: e.mood ?? null, blurred: !!e.blurred,
    });
  });
  return out;
}

/** What goes in the book: entries with writing or photos, with blurred writing left out unless the person chose otherwise. */
export function bookEntries(entries: BookEntry[], o: Pick<BookOptions, 'leaveOutBlurred' | 'photos'>): BookEntry[] {
  const marks = new RegExp(BLUR_MARK.source, 'g');
  return entries
    .filter(e => !(o.leaveOutBlurred && e.blurred))
    .map(e => ({ ...e, content: o.leaveOutBlurred ? e.content.replace(marks, '…') : e.content, photos: o.photos ? e.photos : [] }))
    .filter(e => e.content.trim() !== '' || e.photos.length > 0 || !!e.title);
}

export interface BookMonth { key: string; label: string; entries: BookEntry[] }
export interface BookYear { year: string; entries: BookEntry[]; months: BookMonth[] }

/** Years, each with its year entries first, then its months in order. */
export function bookYears(entries: BookEntry[]): BookYear[] {
  const years = new Map<string, BookYear>();
  for (const e of entries) {
    const y = e.date.slice(0, 4);
    let year = years.get(y);
    if (!year) { year = { year: y, entries: [], months: [] }; years.set(y, year); }
    if (e.precision === 'year') { year.entries.push(e); continue; }
    const key = e.date.slice(0, 7);
    let month = year.months.find(m => m.key === key);
    if (!month) { month = { key, label: periodLabel('month', `${key}-01`), entries: [] }; year.months.push(month); }
    month.entries.push(e);
  }
  const list = [...years.values()].sort((a, b) => a.year.localeCompare(b.year));
  list.forEach(y => y.months.sort((a, b) => a.key.localeCompare(b.key)));
  return list;
}

/** "June 1, 2025 – December 23, 2026": the book's dates, for its title page. */
export function bookDates(entries: BookEntry[]): string {
  if (entries.length === 0) return '';
  const first = entries.reduce((a, e) => (e.date < a ? e.date : a), entries[0].date);
  const last = entries.reduce((a, e) => { const end = e.end ?? periodEnd(e); return end > a ? end : a; }, entries[0].date);
  const words = (d: string) => longDate(d).replace(/^[^,]+,\s*/, '');   // without the weekday
  return first === last ? words(first) : `${words(first)} – ${words(last)}`;
}

function periodEnd(e: BookEntry): string {
  if (e.precision === 'year') return `${e.date.slice(0, 4)}-12-31`;
  if (e.precision === 'month') {
    const [y, m] = [Number(e.date.slice(0, 4)), Number(e.date.slice(5, 7))];
    return `${e.date.slice(0, 7)}-${String(new Date(Date.UTC(y, m, 0)).getUTCDate()).padStart(2, '0')}`;
  }
  return e.date;
}

/** An entry's heading: its date (or dates) and any title. */
export const entryHeading = (e: BookEntry) => {
  const when = periodLabel(e.precision, e.date, e.end);
  return e.title ? `${when} — ${e.title}` : when;
};
