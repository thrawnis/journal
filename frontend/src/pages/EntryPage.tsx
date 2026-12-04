import { useCallback, useEffect, useState } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import type { Entry } from '../api/types';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import DayCard from '../components/DayCard';
import styles from './Periods.module.css';

/** One month or year entry on its own (days have their own page). */
export default function EntryPage() {
  usePageTitle('Journal');
  const { id = '' } = useParams();
  const [params] = useSearchParams();
  const today = useToday();
  const navigate = useNavigate();
  const [loaded, setLoaded] = useState<{ id: string; entry?: Entry | null; error?: string }>({ id: '' });
  const mine = loaded.id === id ? loaded : { id };

  useEffect(() => {
    let cancelled = false;
    entriesApi.get(id)
      .then(e => {
        if (cancelled) return;
        // A day has its own page.
        if (e.precision === 'day') navigate(`/day/${e.date}`, { replace: true });
        else setLoaded({ id, entry: e });
      })
      .catch(err => { if (!cancelled) setLoaded({ id, ...(statusOf(err) === 404 ? { entry: null } : { error: errorMessage(err, "This entry couldn't be loaded.") }) }); });
    return () => { cancelled = true; };
  }, [id, navigate]);

  const onEntryChange = useCallback((_key: string, e: Entry | null) => {
    if (e) setLoaded({ id: e.id, entry: e });
    else navigate('/periods', { replace: true });
  }, [navigate]);

  return (
    <div className={styles.page}>
      <p><Link to="/periods">← Month &amp; year entries</Link></p>
      {mine.error && <p className="notice notice-danger" role="alert">{mine.error}</p>}
      {mine.entry === null && <p>That entry doesn't exist (it may have been deleted). <Link to="/">Back to your journal</Link></p>}
      {mine.entry === undefined && !mine.error && <p className="muted"><span className="spinner" /> Loading…</p>}
      {mine.entry && (
        <DayCard key={mine.entry.id} date={mine.entry.date} entry={mine.entry} today={today} onEntryChange={onEntryChange}
          startEditing={params.get('edit') === '1'} />
      )}
    </div>
  );
}
