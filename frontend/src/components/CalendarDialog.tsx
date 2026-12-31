import { useEffect, useMemo, useState } from 'react';
import { entriesApi } from '../api/journal';
import { isValidDate, monthGrid, monthName, weekdayInitials } from '../utils/dates';
import { useAuth } from '../contexts/auth';
import { moodColor, moodLabel } from '../utils/mood';
import Modal from './Modal';
import Icon from './Icon';
import styles from './CalendarDialog.module.css';

/** Pick any day to read or write. Days with writing are marked. */
export default function CalendarDialog({ today, initial, weekStartsOn, onPick, onClose }: {
  today: string; initial?: string; weekStartsOn: number; onPick: (date: string) => void; onClose: () => void;
}) {
  const start = initial && isValidDate(initial) ? initial : today;
  const [ym, setYm] = useState({ y: Number(start.slice(0, 4)), m: Number(start.slice(5, 7)) });
  const [typed, setTyped] = useState(start);
  const [written, setWritten] = useState<Map<string, number>>(new Map());
  const [moods, setMoods] = useState<Map<string, number>>(new Map());
  const moodOn = !!useAuth().settings?.moodEnabled;

  useEffect(() => {
    entriesApi.dates().then(d => setWritten(new Map(d.map(x => [x.date, x.words])))).catch(() => undefined);
    if (moodOn) entriesApi.moods().then(d => setMoods(new Map(d.map(x => [x.date, x.mood])))).catch(() => undefined);
  }, [moodOn]);

  const weeks = useMemo(() => monthGrid(ym.y, ym.m, weekStartsOn), [ym, weekStartsOn]);
  const move = (n: number) => setYm(({ y, m }) => {
    const t = y * 12 + (m - 1) + n;
    return { y: Math.floor(t / 12), m: (t % 12) + 1 };
  });
  const monthCount = [...written.keys()].filter(d => d.startsWith(`${ym.y}-${String(ym.m).padStart(2, '0')}`)).length;

  return (
    <Modal title="Go to a day" onClose={onClose}>
      <form className={styles.typed} onSubmit={e => { e.preventDefault(); if (isValidDate(typed)) onPick(typed); }}>
        <label className="sr-only" htmlFor="go-date">Date</label>
        <input id="go-date" type="date" className="input" value={typed} min="1800-01-01" max="2299-12-31" onChange={e => setTyped(e.target.value)} />
        <button type="submit" className="btn btn-primary" disabled={!isValidDate(typed)}>Open</button>
      </form>
      <div className={styles.monthBar}>
        <button type="button" className={styles.nav} aria-label="Previous month" onClick={() => move(-1)}><Icon name="back" /></button>
        <div className={styles.month} aria-live="polite">
          {monthName(ym.y, ym.m)}
          <span className={styles.count}>{monthCount ? `${monthCount} ${monthCount === 1 ? 'day' : 'days'} written` : 'Nothing written'}</span>
        </div>
        <button type="button" className={styles.nav} aria-label="Next month" onClick={() => move(1)}><Icon name="forward" /></button>
      </div>
      <table className={styles.grid} role="grid">
        <thead><tr>{weekdayInitials(weekStartsOn).map((d, i) => <th key={i} scope="col">{d}</th>)}</tr></thead>
        <tbody>
          {weeks.map((w, i) => (
            <tr key={i}>
              {w.map((d, j) => (
                <td key={j}>
                  {d && (
                    <button type="button" onClick={() => onPick(d)}
                      className={`${styles.day} ${written.has(d) ? styles.has : ''} ${d === today ? styles.today : ''} ${moods.has(d) ? styles.rated : ''} ${d === initial ? styles.sel : ''}`}
                      style={moods.has(d) ? { background: moodColor(moods.get(d)) } : undefined}
                      aria-label={`${d}${written.has(d) ? `, ${written.get(d)} words` : ''}${moods.has(d) ? `, rated ${moodLabel(moods.get(d)!)}` : ''}${d === today ? ', today' : ''}`}>
                      {Number(d.slice(8))}
                    </button>
                  )}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      <div className={styles.quick}>
        <button type="button" className="btn btn-small" onClick={() => onPick(today)}>Today</button>
        <button type="button" className="btn btn-small" onClick={() => setYm({ y: Number(today.slice(0, 4)), m: Number(today.slice(5, 7)) })}>This month</button>
      </div>
    </Modal>
  );
}
