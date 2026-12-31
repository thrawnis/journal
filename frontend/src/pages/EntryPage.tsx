import { useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import type { Entry } from '../api/types';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import { tagStore } from '../utils/tagStore';
import DayCard from '../components/DayCard';
import Backlinks from '../components/Backlinks';
import styles from './Periods.module.css';

const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/**
 * One range, month or year entry on its own (days have their own page).
 * `/entry/<title>` (from a `[[Title]]` link) opens the newest such entry with that title.
 */
export default function EntryPage() {
  usePageTitle('Journal');
  const { id = '' } = useParams();
  const [params] = useSearchParams();
  const today = useToday();
  const navigate = useNavigate();
  const [loaded, setLoaded] = useState<{ id: string; entry?: Entry | null; error?: string }>({ id: '' });
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const part = tags.find(t => String(t.id) === params.get('part'));   // the journal its writing starts in
  const mine = loaded.id === id ? loaded : { id };

  useEffect(() => {
    let canceled = false;
    (GUID.test(id) ? entriesApi.get(id) : entriesApi.byTitle(id))
      .then(e => {
        if (canceled) return;
        // A day has its own page; a title becomes the entry's own address.
        if (e.precision === 'day') navigate(`/day/${e.date}${params.get('edit') === '1' ? `?edit=${e.id}` : ''}`, { replace: true });
        else if (e.id !== id) navigate(`/entry/${e.id}${params.get('edit') === '1' ? '?edit=1' : ''}`, { replace: true });
        else setLoaded({ id, entry: e });
      })
      .catch(err => { if (!canceled) setLoaded({ id, ...(statusOf(err) === 404 ? { entry: null } : { error: errorMessage(err, "This entry couldn't be loaded.") }) }); });
    return () => { canceled = true; };
  }, [id, navigate]); // eslint-disable-line react-hooks/exhaustive-deps -- `params` only matters on the first load

  const onEntryChange = useCallback((_key: string, e: Entry | null) => {
    if (e?.precision === 'day') navigate(`/day/${e.date}`, { replace: true });   // moved to a single day
    else if (e) setLoaded({ id: e.id, entry: e });
    else navigate('/periods', { replace: true });
  }, [navigate]);

  return (
    <div className={styles.page}>
      <Link to="/periods" className="back-link">← Ranges, months &amp; years</Link>
      {mine.error && <p className="notice notice-danger" role="alert">{mine.error}</p>}
      {mine.entry === null && (GUID.test(id)
        ? <p>That entry doesn't exist (it may have been deleted). <Link to="/">Back to your journal</Link></p>
        : <p>No entry is called “{id}” yet. <Link to="/periods">Ranges, months &amp; years</Link></p>)}
      {mine.entry === undefined && !mine.error && <p className="muted"><span className="spinner" /> Loading…</p>}
      {mine.entry && (
        <DayCard key={mine.entry.id} date={mine.entry.date} entry={mine.entry} today={today} onEntryChange={onEntryChange}
          startEditing={params.get('edit') === '1'} addPart={part} open />
      )}
      {mine.entry && <Backlinks entryKey={mine.entry.id} />}
    </div>
  );
}
