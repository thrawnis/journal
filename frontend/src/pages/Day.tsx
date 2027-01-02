import { useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry } from '../api/types';
import { useAuth } from '../contexts/auth';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import { addDays, isValidDate, longDate } from '../utils/dates';
import { separateDays } from '../utils/sections';
import { tagStore } from '../utils/tagStore';
import { previewOf } from '../utils/preview';
import { privateJournalOf } from '../utils/privateEntry';
import PrivateLabel from '../components/PrivateLabel';
import DayCard from '../components/DayCard';
import EntryPreview from '../components/EntryPreview';
import CalendarDialog from '../components/CalendarDialog';
import Icon from '../components/Icon';
import Backlinks from '../components/Backlinks';
import styles from './Day.module.css';
import BlurredText from '../components/BlurredText';
import { isBlurred } from '../utils/blurText';

/**
 * One day on its own: write for any date, step through days, see the same date in other years.
 * A day has one entry (`?edit=<id>&part=<journal>` opens it with a new part for that journal). Entries in private journals
 * are shown beside it, and so are separate entries from before a day had one, oldest first.
 */
export default function Day() {
  usePageTitle('Journal');
  const { date = '' } = useParams();
  const [params] = useSearchParams();
  const today = useToday();
  const { settings } = useAuth();
  const navigate = useNavigate();
  // Results are kept with the date they're for, so switching days never shows the previous day's text.
  const [loaded, setLoaded] = useState<{ date: string; entries?: Entry[]; error?: string; others?: Entry[] }>({ date: '' });
  const mine = loaded.date === date ? loaded : { date };
  const entries = mine.entries;
  const error = mine.error;
  const others = mine.others ?? [];
  const [calendar, setCalendar] = useState(false);
  // The entry from another year open to read.
  const [reading, setReading] = useState<Entry | null>(null);
  const stopReading = useCallback(() => setReading(null), []);
  const edit = params.get('edit');
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const part = tags.find(t => String(t.id) === params.get('part'));
  const separate = separateDays(entries ?? [], tags).has(date);
  const valid = isValidDate(date);

  useEffect(() => {
    if (!valid) return;
    let canceled = false;
    const put = (patch: { entries?: Entry[]; error?: string; others?: Entry[] }) => {
      if (!canceled) setLoaded(l => ({ ...(l.date === date ? l : { date }), ...patch }));
    };
    entriesApi.day(date)
      .then(list => put({ entries: list }))
      .catch(err => put({ error: errorMessage(err, "This day couldn't be loaded.") }));
    entriesApi.onThisDay(date).then(o => put({ others: o })).catch(() => undefined);
    window.scrollTo({ top: 0 });
    return () => { canceled = true; };
  }, [date, valid]);

  // `key` is an entry's id, or the date before the day's first save. An entry moved to another date leaves the page.
  const onEntryChange = useCallback((key: string, e: Entry | null) => setLoaded(l => {
    if (!l.entries) return l;
    const stays = e && e.precision === 'day' && e.date === l.date;
    const at = l.entries.findIndex(x => x.id === key);
    const list = l.entries.filter(x => x.id !== key);
    if (stays) list.splice(at < 0 ? list.length : at, 0, e);
    return { ...l, entries: list };
  }), []);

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
      {entries === undefined && !error && <div className={`card ${styles.loading}`}><span className="spinner" /> Loading {longDate(date)}…</div>}
      {entries?.length === 0 && (
        <DayCard key={date} date={date} entry={null} today={today} onEntryChange={onEntryChange}
          startEditing={edit === '1' || date === today} />
      )}
      {/* The first entry keeps the date as its key, so the card written into above stays put once it's saved. */}
      {entries?.map((e, i) => (
        <DayCard key={i === 0 ? date : e.id} date={date} entry={e} today={today} onEntryChange={onEntryChange} showRating={i === 0} continued={i > 0}
          separate={separate} addPart={e.id === edit ? part : undefined}
          startEditing={e.id === edit || (i === 0 && edit === '1')} />
      ))}

      {entries !== undefined && <Backlinks entryKey={date} />}

      {others.length > 0 && (
        <section className={styles.others} aria-label="This date in other years">
          <h2 className={styles.othersTitle}>This date in other years</h2>
          {others.map(o => (
            <button key={o.id} type="button" className={`card ${styles.other}`} onClick={() => setReading(o)}>
              <span className={styles.year}>{o.date.slice(0, 4)}</span>
              <span className={styles.otherText}>{privateJournalOf(o) ? <PrivateLabel journal={privateJournalOf(o)!} /> : <BlurredText text={o.summary ?? previewOf(o.content, 280)} blurred={isBlurred(o)} />}</span>
              <span className={styles.readMore}>Read the whole entry</span>
            </button>
          ))}
        </section>
      )}

      {reading && <EntryPreview entry={reading} onClose={stopReading} />}
      {calendar && (
        <CalendarDialog today={today} initial={date} weekStartsOn={settings?.weekStartsOn ?? 0} onClose={() => setCalendar(false)}
          onPick={d => { setCalendar(false); navigate(`/day/${d}`); }} />
      )}
    </div>
  );
}
