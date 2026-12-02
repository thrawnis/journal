import type { Entry } from '../api/types';
import { daysBetween } from './dates';

export type FeedItem =
  | { kind: 'entry'; date: string; entry: Entry | null }
  | { kind: 'gap'; key: string; days: number };

/**
 * The feed's rows: entries newest first, today's card always present in its
 * place (even before anything is written), and a quiet note between days that
 * are far apart.
 */
export function buildFeed(entries: Entry[], today: string, includeToday: boolean): FeedItem[] {
  const byDate = new Map<string, Entry>();
  for (const e of entries) byDate.set(e.date, e);
  const dates = [...byDate.keys()];
  if (includeToday && !byDate.has(today)) dates.push(today);
  dates.sort((a, b) => (a < b ? 1 : a > b ? -1 : 0));
  const out: FeedItem[] = [];
  dates.forEach((d, i) => {
    if (i > 0) {
      const gap = daysBetween(d, dates[i - 1]) - 1;
      if (gap >= 2) out.push({ kind: 'gap', key: `gap-${d}`, days: gap });
    }
    out.push({ kind: 'entry', date: d, entry: byDate.get(d) ?? null });
  });
  return out;
}

/** Merge a fetched page into the loaded list (no duplicates; later data wins). */
export function mergeEntries(current: Entry[], page: Entry[]): Entry[] {
  const map = new Map(current.map(e => [e.date, e]));
  for (const e of page) map.set(e.date, e);
  return [...map.values()].sort((a, b) => (a.date < b.date ? 1 : -1));
}

export function gapText(days: number): string {
  if (days < 14) return `${days} days without writing`;
  if (days < 60) return `${Math.round(days / 7)} weeks without writing`;
  if (days < 730) return `${Math.round(days / 30.4)} months without writing`;
  return `${Math.round(days / 365)} years without writing`;
}
