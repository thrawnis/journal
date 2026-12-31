import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry } from '../api/types';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import { compareNewestFirst } from '../utils/period';
import DayCard from '../components/DayCard';
import PeriodDialog from '../components/PeriodDialog';
import Icon from '../components/Icon';
import styles from './Periods.module.css';

/** Every entry for a range of days, a month or a year, newest first, grouped by year; and a way to start one. */
export default function Periods() {
  usePageTitle('Journal');
  const today = useToday();
  const [list, setList] = useState<Entry[] | null>(null);
  const [error, setError] = useState<string>();
  const [creating, setCreating] = useState(false);
  const [fresh, setFresh] = useState<string | null>(null);

  useEffect(() => {
    entriesApi.periods().then(setList).catch(err => setError(errorMessage(err, "These entries couldn't be loaded.")));
  }, []);

  const onEntryChange = useCallback((key: string, e: Entry | null) => {
    setList(cur => {
      const rest = (cur ?? []).filter(x => x.id !== key);
      // An entry moved to a single day leaves this list (it's in the journal under that day).
      return e && e.precision !== 'day' ? [...rest, e].sort(compareNewestFirst) : rest;
    });
  }, []);

  const years = [...new Set((list ?? []).map(e => e.date.slice(0, 4)))];

  return (
    <div className={styles.page}>
      <Link to="/" className="back-link">← Journal</Link>
      <section className={`card ${styles.intro}`}>
        <h1>Ranges, months &amp; years</h1>
        <p className="muted">For trips, weeks and memories you can only place in a month or a year. They also appear in your journal, at their first day.</p>
        <button type="button" className="btn btn-primary" onClick={() => setCreating(true)}><Icon name="plus" size={18} /> New entry</button>
      </section>

      {error && <p className="notice notice-danger" role="alert">{error}</p>}
      {!list && !error && <p className="muted"><span className="spinner" /> Loading…</p>}
      {list?.length === 0 && <p className="muted">None yet.</p>}

      {years.map(y => (
        <section key={y} aria-label={y}>
          <h2 className={styles.year}>{y}</h2>
          {list!.filter(e => e.date.startsWith(y)).map(e => (
            <DayCard key={e.id} date={e.date} entry={e} today={today} onEntryChange={onEntryChange} linkDate startEditing={e.id === fresh} />
          ))}
        </section>
      ))}

      {creating && (
        <PeriodDialog defaultDate={today} kinds={['range', 'month', 'year']} onClose={() => setCreating(false)}
          onSaved={e => { setCreating(false); setFresh(e.id); onEntryChange(e.id, e); }} />
      )}
    </div>
  );
}
