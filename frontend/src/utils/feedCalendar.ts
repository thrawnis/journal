import type { Precision } from '../api/types';

/** A card in the feed that's on screen. `date` is a day's date, or the first day of a range, month or year entry. */
export interface SeenCard { key: string; date: string; precision: Precision }

/** What the calendar marks: words per written day, range, month and year entries per period ("2019-06-01/2019-06-05" / "2019-06" / "2019"), and day ratings (1–5) when those are on. */
export interface CalendarMarks { days: Map<string, number>; periods: Map<string, number>; moods?: Map<string, number> }

export type CalendarView = { mode: 'month'; y: number; m: number } | { mode: 'year'; y: number };

/** How much of a card must show before it counts as on screen. */
const MIN_VISIBLE = 24;

/**
 * The cards on screen, top to bottom. `cards` are in page order; the search stops
 * at the first card below the view, so it stays cheap however long the feed gets.
 */
export function visibleCards(
  cards: Iterable<{ top: number; bottom: number } & SeenCard>, viewTop: number, viewBottom: number,
): SeenCard[] {
  const out: SeenCard[] = [];
  for (const c of cards) {
    if (c.top >= viewBottom - MIN_VISIBLE) break;
    const shown = Math.min(c.bottom, viewBottom) - Math.max(c.top, viewTop);
    if (shown >= Math.min(MIN_VISIBLE, c.bottom - c.top)) out.push({ key: c.key, date: c.date, precision: c.precision });
  }
  return out;
}

/** The view that shows a card: its month, or for a year entry, its year. */
export function viewFor(card: Pick<SeenCard, 'date' | 'precision'> | undefined, today: string): CalendarView {
  const d = card?.date ?? today;
  const y = Number(d.slice(0, 4));
  return card?.precision === 'year' ? { mode: 'year', y } : { mode: 'month', y, m: Number(d.slice(5, 7)) };
}

export const sameView = (a: CalendarView, b: CalendarView) =>
  a.mode === b.mode && a.y === b.y && (a.mode === 'year' || (b.mode === 'month' && a.m === b.m));

/** Moves a view by n months (month view) or n years (year view). */
export function stepView(v: CalendarView, n: number): CalendarView {
  if (v.mode === 'year') return { mode: 'year', y: v.y + n };
  const t = v.y * 12 + (v.m - 1) + n;
  return { mode: 'month', y: Math.floor(t / 12), m: (t % 12) + 1 };
}

export const monthKey = (y: number, m: number) => `${y}-${String(m).padStart(2, '0')}`;

/** Written days per month ("2019-06" → 12). */
export function daysPerMonth(days: Map<string, number>): Map<string, number> {
  const out = new Map<string, number>();
  for (const d of days.keys()) out.set(d.slice(0, 7), (out.get(d.slice(0, 7)) ?? 0) + 1);
  return out;
}

/** The marks after an entry was saved or deleted. Unchanged marks are returned as they were. */
export function withDay(days: Map<string, number>, date: string, words: number | null): Map<string, number> {
  if (words === null ? !days.has(date) : days.get(date) === words) return days;
  const next = new Map(days);
  if (words === null) next.delete(date); else next.set(date, words);
  return next;
}
