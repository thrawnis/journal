import { Link } from 'react-router-dom';
import { monthGrid, monthName, shortDate, weekdayInitials } from '../utils/dates';
import { heatLevel, type ReviewPeriod } from '../utils/review';
import styles from './ReviewHeatmap.module.css';

/** Words per day as shaded squares: a row for a week, a calendar for a month, twelve small ones for a year. */
export default function ReviewHeatmap({ period, words, weekStartsOn = 0, today }: { period: ReviewPeriod; words: Map<string, number>; weekStartsOn?: number; today: string }) {
  const max = Math.max(0, ...words.values());
  const y = Number(period.from.slice(0, 4));
  const months = period.kind === 'year' ? Array.from({ length: 12 }, (_, i) => i + 1) : period.kind === 'month' ? [Number(period.from.slice(5, 7))] : [];
  const cell = (d: string | null, i: number) => {
    if (!d) return <span key={i} className={styles.blank} />;
    const w = words.get(d) ?? 0;
    const label = `${shortDate(d)}: ${w ? `${w.toLocaleString()} ${w === 1 ? 'word' : 'words'}` : 'nothing written'}`;
    return d > today
      ? <span key={d} className={styles.future} aria-hidden="true" />
      : <Link key={d} to={`/day/${d}`} className={styles.day} data-level={heatLevel(w, max)} title={label} aria-label={label} />;
  };

  return (
    <div className={styles.wrap} data-kind={period.kind}>
      {period.kind === 'week'
        ? <div className={styles.week}>
            {weekdayInitials(weekStartsOn).map((l, i) => <span key={`h${i}`} className={styles.head}>{l}</span>)}
            {Array.from({ length: 7 }, (_, i) => {
              const d = new Date(Date.parse(`${period.from}T00:00:00Z`) + i * 86_400_000).toISOString().slice(0, 10);
              return cell(d, i);
            })}
          </div>
        : months.map(m => (
            <div key={m} className={styles.month}>
              {period.kind === 'year' && <Link to={`/review?p=${y}-${String(m).padStart(2, '0')}`} className={styles.monthName}>{monthName(y, m).replace(/\s*\d{4}$/, '')}</Link>}
              <div className={styles.grid}>
                {weekdayInitials(weekStartsOn).map((l, i) => <span key={`h${i}`} className={styles.head}>{l}</span>)}
                {monthGrid(y, m, weekStartsOn).flat().map(cell)}
              </div>
            </div>
          ))}
      <div className={styles.legend} aria-hidden="true">
        Less {[0, 1, 2, 3, 4].map(l => <span key={l} className={styles.swatch} data-level={l} />)} More
      </div>
    </div>
  );
}
