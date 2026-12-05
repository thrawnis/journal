import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import type { Entry } from '../api/types';
import { useAuth } from '../contexts/auth';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import { addDays, isValidDate, longDate } from '../utils/dates';
import DayCard from '../components/DayCard';
import CalendarDialog from '../components/CalendarDialog';
import MarkdownView from '../components/MarkdownView';
import Icon from '../components/Icon';
import Backlinks from '../components/Backlinks';
import styles from './Day.module.css';

/** One day on its own: write for any date, step through days, see the same date in other years. */
export default function Day() {
  usePageTitle('Journal');
  const { date = '' } = useParams();
  const [params] = useSearchParams();
  const today = useToday();
  const { settings } = useAuth();
  const navigate = useNavigate();
  // Results are kept with the date they're for, so switching days never shows the previous day's text.
  const [loaded, setLoaded] = useState<{ date: string; entry?: Entry | null; error?: string; others?: Entry[] }>({ date: '' });
  const mine = loaded.date === date ? loaded : { date };
  const entry = mine.entry;
  const error = mine.error;
  const others = mine.others ?? [];
  const [calendar, setCalendar] = useState(false);
  const valid = isValidDate(date);

  useEffect(() => {
    if (!valid) return;
    let cancelled = false;
    const put = (patch: { entry?: Entry | null; error?: string; others?: Entry[] }) => {
      if (!cancelled) setLoaded(l => ({ ...(l.date === date ? l : { date }), ...patch }));
    };
    entriesApi.get(date)
      .then(e => put({ entry: e }))
      .catch(err => put(statusOf(err) === 404 ? { entry: null } : { error: errorMessage(err, "This day couldn't be loaded.") }));
    entriesApi.onThisDay(date).then(o => put({ others: o })).catch(() => undefined);
    window.scrollTo({ top: 0 });
    return () => { cancelled = true; };
  }, [date, valid]);

  const onEntryChange = useCallback((d: string, e: Entry | null) => setLoaded(l => (l.date === d ? { ...l, entry: e } : l)), []);

  if (!valid) return <div className={styles.page}><p>That isn't a date this journal understands.</p><Link to="/">Back to your journal</Link></div>;

  return (
    <div className={styles.page}>
      <nav className={styles.nav} aria-label="Days">
        <button type="button" className="btn btn-small" onClick={() => navigate(`/day/${addDays(date, -1)}`)} aria-label="Previous day">
          <Icon name="back" size={18} /> <span className={styles.navText}>Previous</span>
        </button>
        <button type="button" className="btn btn-small btn-ghost" onClick={() => setCalendar(true)}><Icon name="calendar" size={18} /> {date === today ? 'Today' : 'Calendar'}</button>
        <button type="button" className="btn btn-small" onClick={() => navigate(`/day/${addDays(date, 1)}`)} aria-label="Next day">
          <span className={styles.navText}>Next</span> <Icon name="forward" size={18} />
        </button>
      </nav>

      {error && <p className="notice notice-danger" role="alert">{error}</p>}
      {entry === undefined && !error && <div className={`card ${styles.loading}`}><span className="spinner" /> Loading {longDate(date)}…</div>}
      {entry !== undefined && (
        <DayCard key={date} date={date} entry={entry} today={today} onEntryChange={onEntryChange}
          startEditing={params.get('edit') === '1' || (!entry && date === today)} />
      )}

      {entry !== undefined && <Backlinks entryKey={date} />}

      {others.length > 0 && (
        <section className={styles.others} aria-label="This date in other years">
          <h2 className={styles.othersTitle}>This date in other years</h2>
          {others.map(o => (
            <Link key={o.date} to={`/day/${o.date}`} className={`card ${styles.other}`}>
              <span className={styles.year}>{o.date.slice(0, 4)}</span>
              <MarkdownView markdown={o.content.length > 600 ? `${o.content.slice(0, 600)}…` : o.content} className={styles.clamp} />
            </Link>
          ))}
        </section>
      )}

      {calendar && (
        <CalendarDialog today={today} initial={date} weekStartsOn={settings?.weekStartsOn ?? 0} onClose={() => setCalendar(false)}
          onPick={d => { setCalendar(false); navigate(`/day/${d}`); }} />
      )}
    </div>
  );
}
