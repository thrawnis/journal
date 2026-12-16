/** Journal days are calendar dates ("2026-12-02"), never instants: no time zone shifting. */

const pad = (n: number) => String(n).padStart(2, '0');

export const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;

/** Today's date in the given IANA time zone (or the browser's). */
export function todayIn(timeZone?: string | null, now = new Date()): string {
  try {
    const parts = new Intl.DateTimeFormat('en-CA', {
      timeZone: timeZone || undefined, year: 'numeric', month: '2-digit', day: '2-digit',
    }).formatToParts(now);
    const get = (t: string) => parts.find(p => p.type === t)?.value ?? '';
    return `${get('year')}-${get('month')}-${get('day')}`;
  } catch {
    return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
  }
}

export function parseDate(s: string): { y: number; m: number; d: number } | null {
  if (!ISO_DATE.test(s)) return null;
  const [y, m, d] = s.split('-').map(Number);
  const dt = new Date(Date.UTC(y, m - 1, d));
  if (dt.getUTCFullYear() !== y || dt.getUTCMonth() !== m - 1 || dt.getUTCDate() !== d) return null;
  return { y, m, d };
}

export const isValidDate = (s: string) => parseDate(s) !== null && s >= '1800-01-01' && s <= '2299-12-31';

const asUtc = (s: string) => { const p = parseDate(s)!; return new Date(Date.UTC(p.y, p.m - 1, p.d)); };
const fromUtc = (d: Date) => `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}`;

export function addDays(s: string, n: number): string {
  const d = asUtc(s);
  d.setUTCDate(d.getUTCDate() + n);
  return fromUtc(d);
}

export function daysBetween(a: string, b: string): number {
  return Math.round((asUtc(b).getTime() - asUtc(a).getTime()) / 86_400_000);
}


/** "Wednesday, December 2, 2026" (in the browser's language). */
export function longDate(s: string): string {
  return asUtc(s).toLocaleDateString(undefined, { weekday: 'long', year: 'numeric', month: 'long', day: 'numeric', timeZone: 'UTC' });
}

/** A day as a card heading: "Wednesday, December 16", with the year only when it isn't this year. */
export function cardDate(s: string, today: string): string {
  const sameYear = s.slice(0, 4) === today.slice(0, 4);
  return asUtc(s).toLocaleDateString(undefined, { weekday: 'long', year: sameYear ? undefined : 'numeric', month: 'long', day: 'numeric', timeZone: 'UTC' });
}

export function shortDate(s: string): string {
  return asUtc(s).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric', timeZone: 'UTC' });
}

/** "Today", "Yesterday", "Tomorrow", "3 days ago", or "" for further away. */
export function relativeDay(s: string, today: string): string {
  const n = daysBetween(s, today);
  if (n === 0) return 'Today';
  if (n === 1) return 'Yesterday';
  if (n === -1) return 'Tomorrow';
  if (n > 1 && n < 7) return `${n} days ago`;
  if (n >= 365 && s.slice(5) === today.slice(5)) {
    const years = Number(today.slice(0, 4)) - Number(s.slice(0, 4));
    return years === 1 ? 'A year ago today' : `${years} years ago today`;
  }
  return '';
}

/** The weeks of a month for a calendar grid: arrays of 7 dates (null outside the month). */
export function monthGrid(year: number, month: number, weekStartsOn = 0): (string | null)[][] {
  const first = new Date(Date.UTC(year, month - 1, 1));
  const lead = (first.getUTCDay() - weekStartsOn + 7) % 7;
  const days = new Date(Date.UTC(year, month, 0)).getUTCDate();
  const cells: (string | null)[] = Array(lead).fill(null);
  for (let d = 1; d <= days; d++) cells.push(`${year}-${pad(month)}-${pad(d)}`);
  while (cells.length % 7) cells.push(null);
  const weeks: (string | null)[][] = [];
  for (let i = 0; i < cells.length; i += 7) weeks.push(cells.slice(i, i + 7));
  return weeks;
}

export function weekdayInitials(weekStartsOn = 0): string[] {
  const base = Date.UTC(2023, 0, 1); // a Sunday
  return Array.from({ length: 7 }, (_, i) =>
    new Date(base + ((i + weekStartsOn) % 7) * 86_400_000).toLocaleDateString(undefined, { weekday: 'narrow', timeZone: 'UTC' }));
}

export function monthName(year: number, month: number): string {
  return new Date(Date.UTC(year, month - 1, 1)).toLocaleDateString(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' });
}

/** "just now", "5 min ago", "3:42 PM", "Dec 1" — for "Saved …" labels. */
export function timeAgo(iso: string, now = Date.now()): string {
  const t = Date.parse(iso);
  const s = Math.round((now - t) / 1000);
  if (s < 45) return 'just now';
  if (s < 3600) return `${Math.round(s / 60)} min ago`;
  const d = new Date(t);
  if (s < 86_400) return d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
  return d.toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: now - t > 300 * 86_400_000 ? 'numeric' : undefined });
}

export function dateTime(iso: string): string {
  return new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
}

export function detectTimeZone(): string {
  try { return Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'; } catch { return 'UTC'; }
}

export function timeZones(): string[] {
  try {
    const list = (Intl as unknown as { supportedValuesOf?: (k: string) => string[] }).supportedValuesOf?.('timeZone');
    if (list?.length) return list.includes('UTC') ? list : ['UTC', ...list];
  } catch { /* older browsers */ }
  return [detectTimeZone(), 'UTC'].filter((z, i, a) => a.indexOf(z) === i);
}

/** 0–23 → "12 am", "9 am", "12 pm", "8 pm". */
/** A time input's "HH:mm" (seconds ignored) as hour and minute; null if it isn't a whole time. */
export function parseTime(value: string): { hour: number; minute: number } | null {
  const m = /^(\d{2}):(\d{2})(?::\d{2}(?:\.\d+)?)?$/.exec(value);
  if (!m) return null;
  const hour = Number(m[1]), minute = Number(m[2]);
  return hour < 24 && minute < 60 ? { hour, minute } : null;
}
