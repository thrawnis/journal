import { addDays, monthName, parseDate, shortDate } from './dates';

export type ReviewKind = 'week' | 'month' | 'year';
/** A period to look back on. `key` is how it's written in the address: "2026" (year), "2026-12" (month), "2026-12-14/2026-12-20" (week). */
export interface ReviewPeriod { kind: ReviewKind; from: string; to: string; key: string }

const pad = (n: number) => String(n).padStart(2, '0');
const lastOfMonth = (y: number, m: number) => new Date(Date.UTC(y, m, 0)).getUTCDate();
const weekday = (s: string) => { const p = parseDate(s)!; return new Date(Date.UTC(p.y, p.m - 1, p.d)).getUTCDay(); };

/** The week, month or year that holds `day`. */
export function reviewPeriod(kind: ReviewKind, day: string, weekStartsOn = 0): ReviewPeriod {
  const y = Number(day.slice(0, 4)), m = Number(day.slice(5, 7));
  if (kind === 'year') return { kind, from: `${y}-01-01`, to: `${y}-12-31`, key: String(y) };
  if (kind === 'month') return { kind, from: `${y}-${pad(m)}-01`, to: `${y}-${pad(m)}-${pad(lastOfMonth(y, m))}`, key: `${y}-${pad(m)}` };
  const from = addDays(day, -((weekday(day) - weekStartsOn + 7) % 7));
  const to = addDays(from, 6);
  return { kind, from, to, key: `${from}/${to}` };
}

/** Reads `?p=`; anything else gives this month. */
export function parseReview(p: string | null, today: string, weekStartsOn = 0): ReviewPeriod {
  if (p && /^\d{4}$/.test(p) && p >= '1800' && p <= '2299') return reviewPeriod('year', `${p}-01-01`);
  if (p && /^\d{4}-(0[1-9]|1[0-2])$/.test(p) && parseDate(`${p}-01`)) return reviewPeriod('month', `${p}-01`);
  const week = p?.match(/^(\d{4}-\d{2}-\d{2})\/\d{4}-\d{2}-\d{2}$/);
  if (week && parseDate(week[1])) return reviewPeriod('week', week[1], weekStartsOn);
  return reviewPeriod('month', today);
}

/** The period before (-1) or after (+1). */
export function shiftReview(r: ReviewPeriod, by: -1 | 1, weekStartsOn = 0): ReviewPeriod {
  if (r.kind === 'week') return reviewPeriod('week', addDays(r.from, 7 * by), weekStartsOn);
  if (r.kind === 'year') return reviewPeriod('year', `${Number(r.from.slice(0, 4)) + by}-01-01`);
  const y = Number(r.from.slice(0, 4)), m = Number(r.from.slice(5, 7)) + by;
  const d = m < 1 ? `${y - 1}-12-01` : m > 12 ? `${y + 1}-01-01` : `${y}-${pad(m)}-01`;
  return reviewPeriod('month', d);
}

/** "Week of Dec 14, 2026", "December 2026", "2026". */
export function reviewLabel(r: ReviewPeriod): string {
  if (r.kind === 'year') return r.key;
  if (r.kind === 'month') return monthName(Number(r.from.slice(0, 4)), Number(r.from.slice(5, 7)));
  return `Week of ${shortDate(r.from)}`;
}

/** "this week" / "last month" / "2025": how to talk about the period in a sentence. */
export function reviewNoun(r: ReviewPeriod, today: string, weekStartsOn = 0): string {
  const now = reviewPeriod(r.kind, today, weekStartsOn);
  if (now.key === r.key) return `this ${r.kind}`;
  if (shiftReview(now, -1, weekStartsOn).key === r.key) return `last ${r.kind}`;
  return reviewLabel(r).replace(/^Week/, 'the week');
}

/** Heat levels 0–4 for words written on a day, relative to the period's busiest day. */
export function heatLevel(words: number, max: number): 0 | 1 | 2 | 3 | 4 {
  if (words <= 0 || max <= 0) return 0;
  const f = words / max;
  return f > 0.75 ? 4 : f > 0.5 ? 3 : f > 0.25 ? 2 : 1;
}

/** A change from the period before: "+12%", "−3", or "" when there's nothing to compare. */
export function change(now: number, before: number | undefined): string {
  if (before === undefined || before === now) return '';
  if (before === 0) return 'new';
  const pct = Math.round(((now - before) / before) * 100);
  return `${pct > 0 ? '+' : '−'}${Math.abs(pct)}%`;
}

/** The question that asks the AI for a recap of the period. */
export function recapQuestion(r: ReviewPeriod, today: string, weekStartsOn = 0): string {
  return `Write a warm, short recap of ${reviewNoun(r, today, weekStartsOn)} (${r.from} to ${r.to}) from my journal: `
    + 'the main things that happened, the people and places that mattered, how I seemed to feel, and any themes or changes. '
    + 'A few short paragraphs, citing the days.';
}
