import type { Entry } from '../api/types';
import { daysBetween } from './dates';
import { compareNewestFirst, entryKey } from './period';

export type FeedItem =
  | { kind: 'entry'; key: string; date: string; entry: Entry | null; firstOfDay: boolean }
  | { kind: 'gap'; key: string; days: number };

/**
 * The feed's rows: entries newest first, today's card always present in its
 * place (even before anything is written), and a quiet note between days that
 * are far apart. Range, month and year entries sit at their first day (below
 * that day's entries). `extraDay` (the day a feed was opened at) gets a card too,
 * so it can be written in.
 *
 * A day can have several entries. Its first (oldest) entry is keyed by the date, like
 * the card shown before anything is written, so that card stays put when its first
 * save makes the entry; the others are keyed by their ids. `firstOfDay` marks that
 * card, which carries the day's rating.
 */
export function buildFeed(entries: Entry[], today: string, includeToday: boolean, extraDay?: string): FeedItem[] {
  const list = [...new Map(entries.map(e => [entryKey(e), e])).values()];
  const first = new Map<string, Entry>();
  for (const e of list) {
    if (e.precision !== 'day') continue;
    const f = first.get(e.date);
    if (!f || e.createdAt < f.createdAt || (e.createdAt === f.createdAt && e.id < f.id)) first.set(e.date, e);
  }
  const rows: { key: string; date: string; entry: Entry | null; day: boolean; firstOfDay: boolean }[] = list.map(e => {
    const isFirst = first.get(e.date) === e;
    return { key: isFirst ? e.date : entryKey(e), date: e.date, entry: e, day: e.precision === 'day', firstOfDay: isFirst };
  });
  for (const d of new Set([includeToday ? today : null, extraDay].filter((x): x is string => !!x)))
    if (!first.has(d)) rows.push({ key: d, date: d, entry: null, day: true, firstOfDay: true });
  rows.sort((a, b) => {
    if (a.entry && b.entry) return compareNewestFirst(a.entry, b.entry);
    if (a.date !== b.date) return a.date < b.date ? 1 : -1;
    return a.day === b.day ? 0 : a.day ? -1 : 1;
  });
  const out: FeedItem[] = [];
  rows.forEach((r, i) => {
    const prev = rows[i - 1];
    if (prev && prev.day && r.day) {
      const gap = daysBetween(r.date, prev.date) - 1;
      if (gap >= 2) out.push({ kind: 'gap', key: `gap-${r.key}`, days: gap });
    }
    out.push({ kind: 'entry', key: r.key, date: r.date, entry: r.entry, firstOfDay: r.firstOfDay });
  });
  return out;
}

/** Merge a fetched page into the loaded list (no duplicates; later data wins). */
export function mergeEntries(current: Entry[], page: Entry[]): Entry[] {
  const map = new Map(current.map(e => [entryKey(e), e]));
  for (const e of page) map.set(entryKey(e), e);
  return [...map.values()].sort(compareNewestFirst);
}

export function gapText(days: number): string {
  if (days < 14) return `${days} days without writing`;
  if (days < 60) return `${Math.round(days / 7)} weeks without writing`;
  if (days < 730) return `${Math.round(days / 30.4)} months without writing`;
  return `${Math.round(days / 365)} years without writing`;
}
