import type { ImportDay, JournalColor, ParsedImport, Precision } from '../api/types';
import { fold } from './wildcard';
import { addDays, isValidDate } from './dates';
import { mergeTagNames } from './tags';
import { normalizeTitle, periodKey, validPeriod } from './period';
import { normalizeMarkdown } from './markdown';
import { blobToDataUrl, dataUrlToBlob, preparePhoto } from './photoResize';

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
  /** The colors the file gave its journals, by name without case (new journals get them). */
  journalColors?: Record<string, JournalColor | null | undefined>;
  summary?: string | null;
  starred?: boolean;
  /** Blurred as a whole (from the file). */
  blurred?: boolean;
  /** Days only. */
  mood?: number | null;
  include: boolean;
  /** The journal already holds this text (found when the file was read; cleared once the row is changed). */
  inJournal?: boolean;
  /** Why this entry should be checked (only part of a date, or a range, was given), until it's checked. */
  note: string | null;
  /** The entry's photos, as data URLs (in memory only), with a small preview once made. */
  photos?: ReviewPhoto[];
  /** Its voice notes, as data URLs (in memory only). */
  voiceNotes?: { audio: string; seconds?: number | null }[];
}

export interface ReviewPhoto { image: string; thumb?: string }

let nextKey = 1;

/**
 * The entries read from a file, plus a row for any text that had no date (left out until it's given one).
 * Empty entries, and entries that repeat one above them, start out left out.
 */
export function toReview(parsed: ParsedImport): ReviewDay[] {
  const rows = readRows(parsed);
  const dups = repeats(rows);
  return rows.map(d => (d.include && (isEmptyRow(d) || dups.has(d.key)) ? { ...d, include: false } : d));
}

function readRows(parsed: ParsedImport): ReviewDay[] {
  const rows: ReviewDay[] = parsed.days.map(d => ({
    key: nextKey++, date: d.date, end: d.end ?? '', precision: d.precision ?? 'day', title: d.title ?? '',
    content: d.content, tags: d.tags.join(', '),
    journals: (d.journals ?? []).map(j => j.name).join(', '),
    journalColors: Object.fromEntries((d.journals ?? []).map(j => [fold(j.name), j.color])),
    summary: d.summary, starred: !!d.starred, blurred: !!d.blurred, mood: d.mood ?? null, include: true, note: d.note ?? null,
    ...(d.photos?.length ? { photos: d.photos.map(image => ({ image })) } : {}),
    ...(d.voiceNotes?.length ? { voiceNotes: d.voiceNotes } : {}),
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
  if (!d.content.trim() && tagList(d.tags).length === 0 && tagList(d.journals).length === 0 && !hasTitle && !d.starred && !(d.precision === 'day' && d.mood) && !d.photos?.length && !d.voiceNotes?.length) return 'This entry is empty. Add text or tags, or leave it out.';
  return undefined;
}

/** A row's dates and title, as one key ("2019-06-10", or "2019-06|moving house"). */
export const reviewKey = (d: Pick<ReviewDay, 'precision' | 'date' | 'end' | 'title'>) =>
  d.precision === 'day' ? d.date : `${periodKey(d.precision, d.date, d.end)}|${normalizeTitle(d.title).toLowerCase()}`;

/** What the server's dry run says it would do with each row, by row key (each row is sent with its key as `ref`). */
export const actionsByRow = (days: ImportDay[]) =>
  new Map(days.filter(d => d.ref).map(d => [Number(d.ref), d] as const));

/**
 * Rows that repeat an earlier row (the same dates and title, and the same text, ignoring
 * spacing at line ends), mapped to the row they repeat. Rows with no text never count.
 */
export function repeats(days: ReviewDay[]): Map<number, number> {
  const seen = new Map<string, number>();
  const out = new Map<number, number>();
  for (const d of days) {
    // Spacing and line breaks don't make an entry different.
    const text = normalizeMarkdown(d.content).replace(/\s+/g, ' ').trim();
    if (!text || !d.date) continue;
    const k = `${reviewKey(d)}\n${(d.photos ?? []).map(p => p.image.length).join(',')}\n${(d.voiceNotes ?? []).map(v => v.audio.length).join(',')}\n${text}`;
    const first = seen.get(k);
    if (first === undefined) seen.set(k, d.key); else out.set(d.key, first);
  }
  return out;
}

/** Why a row is left out, when that's something the review screen found (not just unticked). */
export type LeftOutReason = 'empty' | 'repeat' | 'inJournal';
export function leftOutReason(d: ReviewDay, dups: Map<number, number>): LeftOutReason | null {
  if (isEmptyRow(d)) return 'empty';
  if (dups.has(d.key)) return 'repeat';
  if (d.inJournal) return 'inJournal';
  return null;
}

/** Whether a row could be imported as it is (its dates are complete and it isn't empty), whether or not it's included. */
export const importable = (d: ReviewDay) => rowProblem({ ...d, include: true }) === undefined;

/** Rows the journal already holds (from a dry run of every importable row): left out, and marked. */
export function markInJournal(days: ReviewDay[], actions: Map<number, ImportDay>): ReviewDay[] {
  return days.map(d => (actions.get(d.key)?.action === 'unchanged' ? { ...d, inJournal: true, include: false } : d));
}

export const wordCount = (s: string) => (s.match(/[\p{L}\p{N}][\p{L}\p{N}'’_-]*/gu) ?? []).length;

/**
 * The reviewed entries as a file in the app's own JSON format, ready for the
 * normal import (which previews and applies it). Each row stays an entry of
 * its own, even when several are for the same day, and carries its key as `ref`
 * so the dry run's answer can be matched back to it. `which` picks the rows
 * (by default, the ones being imported).
 */
export function toImportFile(days: ReviewDay[], which: (d: ReviewDay) => boolean = d => d.include, templates?: { name: string; content: string }[] | null): File {
  const entries = days.filter(which).map(d => {
    const title = d.precision === 'day' ? '' : normalizeTitle(d.title);
    return {
      date: periodKey(d.precision, d.date, d.end), content: d.content, tags: tagList(d.tags), summary: d.summary ?? null,
      ...(title ? { title } : {}),
      ...(tagList(d.journals).length ? { journals: tagList(d.journals).map(name => ({ name, color: d.journalColors?.[fold(name)] ?? null })) } : {}),
      ...(d.starred ? { starred: true } : {}),
      ...(d.blurred ? { blurred: true } : {}),
      ...(d.precision === 'day' && d.mood ? { mood: d.mood } : {}),
      ...(d.photos?.length ? { photos: d.photos.map(p => ({ image: p.image, ...(p.thumb ? { thumb: p.thumb } : {}) })) } : {}),
      ...(d.voiceNotes?.length ? { voiceNotes: d.voiceNotes.map(v => ({ audio: v.audio, ...(v.seconds ? { seconds: v.seconds } : {}) })) } : {}),
      ref: String(d.key),
    };
  });
  const json = JSON.stringify({ format: 'journal-export', version: 1, exportedAt: new Date().toISOString(), entries, ...(templates?.length ? { templates } : {}) });
  return new File([json], 'reviewed-import.json', { type: 'application/json' });
}

// ── Changes to many entries at once (the review screen's bulk actions) ──

/** Every entry marked as checked (their notes dismissed). */
export const markAllChecked = (days: ReviewDay[]) => days.map(d => (d.note ? { ...d, note: null } : d));

/** Every entry still marked for a look becomes a month entry (in the month of its date, where it has one). */
export const flaggedToMonths = (days: ReviewDay[]) =>
  days.map(d => (d.note && d.precision !== 'month' ? { ...d, ...precisionPatch(d, 'month') } : d));

/** Whether an entry has nothing to import: no text, tags, journals, title, star, rating, photos or voice notes. */
export const isEmptyRow = (d: ReviewDay) =>
  !d.content.trim() && tagList(d.tags).length === 0 && tagList(d.journals).length === 0 && !(d.precision !== 'day' && normalizeTitle(d.title)) && !d.starred && !(d.precision === 'day' && d.mood)
  && !d.photos?.length && !d.voiceNotes?.length;

/** Empty entries left out. */
export const leaveOutEmpty = (days: ReviewDay[]) => days.map(d => (d.include && isEmptyRow(d) ? { ...d, include: false } : d));

/** A tag added to every entry being imported (once; names are compared without case). */
export const tagIncluded = (days: ReviewDay[], tag: string) => {
  const t = tagList(tag)[0];
  if (!t) return days;
  return days.map(d => (d.include ? { ...d, tags: mergeTagNames(tagList(d.tags), [t]).join(', ') } : d));
};

/**
 * Gets the rows' photos ready to import: each gets a small preview, and a picture that's too big or carries
 * hidden details (such as where it was taken) is made small like a photo added by hand. Plain pictures that
 * are small enough (like those in the app's own exports) stay as they are, so importing them again doesn't add them twice.
 * A picture the browser can't read is sent as it is (the server checks it).
 */
export async function preparePhotos(days: ReviewDay[], onProgress?: (done: number, total: number) => void): Promise<ReviewDay[]> {
  const total = days.reduce((n, d) => n + (d.photos?.length ?? 0), 0);
  let done = 0;
  const out: ReviewDay[] = [];
  for (const d of days) {
    if (!d.photos?.length) { out.push(d); continue; }
    const photos: ReviewPhoto[] = [];
    for (const p of d.photos) {
      try {
        const blob = dataUrlToBlob(p.image);
        const made = await preparePhoto(blob, { keepPlain: true });
        photos.push({ image: made.image === blob ? p.image : await blobToDataUrl(made.image), thumb: await blobToDataUrl(made.thumb) });
      } catch {
        photos.push(p);
      }
      onProgress?.(++done, total);
    }
    out.push({ ...d, photos });
  }
  return out;
}
