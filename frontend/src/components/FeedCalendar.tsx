import { useMemo, useState } from 'react';
import type { Precision } from '../api/types';
import { longDate, monthGrid, monthName, weekdayInitials } from '../utils/dates';
import { rangeLabel } from '../utils/period';
import {
  type CalendarMarks, type CalendarView, type SeenCard, daysPerMonth, monthKey, sameView, stepView, viewFor,
} from '../utils/feedCalendar';
import { moodColor, moodLabel } from '../utils/mood';
import Icon from './Icon';
import styles from './FeedCalendar.module.css';

const shortMonth = (m: number) => new Date(Date.UTC(2000, m - 1, 1)).toLocaleDateString(undefined, { month: 'short', timeZone: 'UTC' });
const entriesFor = (n: number, what: string) => `${n} ${n === 1 ? 'entry' : 'entries'} for ${what}`;
const daysText = (n: number) => (n ? `${n} ${n === 1 ? 'day' : 'days'} written` : 'Nothing written');

/**
 * The calendar beside the feed on large screens. It follows the scroll: it shows
 * the month (or, for a year entry, the year) at the top of the screen and marks
 * the days on screen. Days with writing get a dot; ranges of days are shaded
 * across their days; months and years that have their own entries say so. The arrows and the title look elsewhere until the
 * feed scrolls on.
 */
export default function FeedCalendar({ today, weekStartsOn, seen, marks, onPick }: {
  today: string;
  weekStartsOn: number;
  /** The cards on screen, top to bottom. */
  seen: SeenCard[];
  marks: CalendarMarks;
  /** Show a day, or a range's, month's or year's entries (`date` is the period's first day, `end` a range's last). */
  onPick: (precision: Precision, date: string, end?: string) => void;
}) {
  const focus = seen[0];
  const followKey = focus ? `${focus.precision}:${focus.date}` : today;
  const [view, setView] = useState<CalendarView>(() => viewFor(focus, today));
  // Follow the feed whenever the card at the top changes; until then, the arrows and title win.
  const [followed, setFollowed] = useState(followKey);
  if (followed !== followKey) {
    setFollowed(followKey);
    setView(viewFor(focus, today));
  }

  const seenDays = useMemo(() => new Set(seen.filter(s => s.precision === 'day').map(s => s.date)), [seen]);
  const seenPeriods = useMemo(() => new Set(seen.filter(s => s.precision !== 'day').map(s => s.date.slice(0, s.precision === 'month' ? 7 : 4))), [seen]);
  const seenMonths = useMemo(() => new Set(seen.filter(s => s.precision !== 'year').map(s => s.date.slice(0, 7))), [seen]);
  const seenRanges = useMemo(() => new Set(seen.filter(s => s.precision === 'range').map(s => s.date)), [seen]);
  const perMonth = useMemo(() => daysPerMonth(marks.days), [marks.days]);
  // Range entries ("2019-06-01/2019-06-05" → how many), as [start, end, count].
  const ranges = useMemo(() => [...marks.periods].filter(([k]) => k.includes('/'))
    .map(([k, n]) => [k.slice(0, 10), k.slice(11), n] as const), [marks.periods]);

  const y = view.y;
  const yearEntries = marks.periods.get(String(y)) ?? 0;
  const yearLink = yearEntries > 0 && (
    <button type="button" className={`${styles.periodLink} ${seenPeriods.has(String(y)) ? styles.seenLink : ''}`}
      onClick={() => onPick('year', `${y}-01-01`)}>
      <span className={styles.periodMark} aria-hidden="true" /> {entriesFor(yearEntries, String(y))}
    </button>
  );
  const atToday = sameView(view, viewFor(undefined, today));

  return (
    <aside className={`card ${styles.cal}`} aria-label="Calendar">
      {view.mode === 'month' ? (() => {
        const mk = monthKey(y, view.m);
        const monthEntries = marks.periods.get(mk) ?? 0;
        const inMonth = ranges.filter(([a, b]) => a.slice(0, 7) <= mk && b.slice(0, 7) >= mk);
        const rangeAt = (d: string) => inMonth.filter(([a, b]) => a <= d && b >= d);
        return (
          <>
            <div className={styles.bar}>
              <button type="button" className={styles.nav} aria-label="Previous month" onClick={() => setView(stepView(view, -1))}><Icon name="back" size={18} /></button>
              <button type="button" className={`${styles.title} ${seenPeriods.has(mk) ? styles.seenTitle : ''}`}
                onClick={() => setView({ mode: 'year', y })} title="Show the whole year">
                {monthName(y, view.m)}
                {monthEntries > 0 && <><span className={styles.periodMark} aria-hidden="true" /><span className="sr-only">, {entriesFor(monthEntries, 'the month')}</span></>}
              </button>
              <button type="button" className={styles.nav} aria-label="Next month" onClick={() => setView(stepView(view, 1))}><Icon name="forward" size={18} /></button>
            </div>
            <table className={styles.grid}>
              <thead><tr>{weekdayInitials(weekStartsOn).map((d, i) => <th key={i} scope="col">{d}</th>)}</tr></thead>
              <tbody>
                {monthGrid(y, view.m, weekStartsOn).map((w, i) => (
                  <tr key={i}>
                    {w.map((d, j) => {
                      const r = d ? rangeAt(d) : [];
                      return (
                        <td key={j}>
                          {d && (
                            <button type="button" onClick={() => onPick('day', d)}
                              className={`${styles.day} ${marks.days.has(d) ? styles.has : ''} ${seenDays.has(d) ? styles.seen : ''} ${d === today ? styles.today : ''} ${marks.moods?.has(d) ? styles.rated : ''} ${r.length ? styles.inRange : ''} ${r.some(([a]) => a === d) ? styles.rangeStart : ''} ${r.some(([, b]) => b === d) ? styles.rangeEnd : ''}`}
                              style={marks.moods?.has(d) ? { background: moodColor(marks.moods.get(d)) } : undefined}
                              aria-label={`${longDate(d)}${marks.days.has(d) ? ', written' : ''}${r.length ? `, in ${r.length === 1 ? 'a range' : `${r.length} ranges`}` : ''}${marks.moods?.has(d) ? `, rated ${moodLabel(marks.moods.get(d)!)}` : ''}${seenDays.has(d) ? ', on screen' : ''}${d === today ? ', today' : ''}`}>
                              {Number(d.slice(8))}
                            </button>
                          )}
                        </td>
                      );
                    })}
                  </tr>
                ))}
              </tbody>
            </table>
            <div className={styles.foot}>
              <span className="muted">{daysText(perMonth.get(mk) ?? 0)}</span>
              {inMonth.map(([a, b, n]) => (
                <button key={`${a}/${b}`} type="button" className={`${styles.periodLink} ${seenRanges.has(a) ? styles.seenLink : ''}`}
                  onClick={() => onPick('range', a, b)}>
                  <span className={styles.rangeMark} aria-hidden="true" /> {entriesFor(n, rangeLabel(a, b))}
                </button>
              ))}
              {monthEntries > 0 && (
                <button type="button" className={`${styles.periodLink} ${seenPeriods.has(mk) ? styles.seenLink : ''}`}
                  onClick={() => onPick('month', `${mk}-01`)}>
                  <span className={styles.periodMark} aria-hidden="true" /> {entriesFor(monthEntries, monthName(y, view.m))}
                </button>
              )}
              {yearLink}
            </div>
          </>
        );
      })() : (
        <>
          <div className={styles.bar}>
            <button type="button" className={styles.nav} aria-label="Previous year" onClick={() => setView(stepView(view, -1))}><Icon name="back" size={18} /></button>
            <div className={`${styles.title} ${seenPeriods.has(String(y)) ? styles.seenTitle : ''}`} aria-live="polite">
              {y}
              {yearEntries > 0 && <><span className={styles.periodMark} aria-hidden="true" /><span className="sr-only">, {entriesFor(yearEntries, 'the year')}</span></>}
            </div>
            <button type="button" className={styles.nav} aria-label="Next year" onClick={() => setView(stepView(view, 1))}><Icon name="forward" size={18} /></button>
          </div>
          <div className={styles.months}>
            {Array.from({ length: 12 }, (_, i) => i + 1).map(m => {
              const mk = monthKey(y, m);
              const days = perMonth.get(mk) ?? 0;
              const entries = marks.periods.get(mk) ?? 0;
              const written = days > 0 || entries > 0;
              const parts = [days ? daysText(days) : '', entries ? entriesFor(entries, 'the month') : ''].filter(Boolean);
              return (
                <button key={m} type="button" onClick={() => setView({ mode: 'month', y, m })}
                  className={`${styles.month} ${written ? styles.has : ''} ${seenMonths.has(mk) ? styles.seen : ''} ${mk === today.slice(0, 7) ? styles.today : ''}`}
                  aria-label={`${monthName(y, m)}${parts.length ? `, ${parts.join(', ')}` : ''}${seenMonths.has(mk) ? ', on screen' : ''}`}>
                  {shortMonth(m)}
                  {entries > 0 && <span className={styles.periodMark} aria-hidden="true" />}
                </button>
              );
            })}
          </div>
          <div className={styles.foot}>
            <span className="muted">{daysText([...perMonth].filter(([k]) => k.startsWith(`${y}-`)).reduce((n, [, c]) => n + c, 0))}</span>
            {yearLink}
          </div>
        </>
      )}
      <div className={styles.legend} aria-hidden="true">
        <span><span className={styles.legendDot} /> Written</span>
        <span><span className={styles.rangeMark} /> Range of days</span>
        <span><span className={styles.periodMark} /> Month or year entry</span>
        <span><span className={styles.legendSeen} /> On screen</span>
        {!!marks.moods?.size && (
          <span className={styles.moodScale}>Rating {[1, 2, 3, 4, 5].map(m => <span key={m} className={styles.moodSwatch} style={{ background: moodColor(m) }}>{m}</span>)}</span>
        )}
      </div>
      {!atToday && (
        <button type="button" className={`btn btn-small btn-ghost ${styles.todayBtn}`} onClick={() => setView(viewFor(undefined, today))}>This month</button>
      )}
    </aside>
  );
}
