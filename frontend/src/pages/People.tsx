import { useEffect, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { aiApi, tagsApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { PersonOrPlace } from '../api/types';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { shortDate } from '../utils/dates';
import { parseAnchor, periodLabel } from '../utils/period';
import { wildcardMatcher } from '../utils/wildcard';
import styles from './People.module.css';

const when = (key: string) => {
  const a = parseAnchor(key);
  return !a ? key : a.precision === 'day' ? shortDate(a.start) : periodLabel(a.precision, a.start, a.end);
};
const plural = (n: number, one: string, many: string) => `${n.toLocaleString()} ${n === 1 ? one : many}`;

/**
 * People & places: tags the AI (or the person) marked as a person or a place, with how often and
 * when they come up. Each opens the journal filtered to that tag.
 */
export default function People() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const aiOn = !!settings?.aiEnabled && !!settings?.aiServerConfigured;
  const [list, setList] = useState<PersonOrPlace[] | null>(null);
  const [error, setError] = useState('');
  const [note, setNote] = useState('');
  const [query, setQuery] = useState('');
  const [busy, setBusy] = useState(false);

  const load = () => tagsApi.people().then(setList).catch(err => setError(errorMessage(err, "People and places couldn't be loaded.")));
  useEffect(() => { void load(); }, []);

  const shown = useMemo(() => {
    const match = wildcardMatcher(query.trim());
    return (list ?? []).filter(p => !query.trim() || match(p.name));
  }, [list, query]);

  const lookThrough = async () => {
    setBusy(true); setError(''); setNote('');
    try {
      const r = await aiApi.peoplePlaces();
      setNote(r.people + r.places === 0
        ? 'No more people or places were found among your tags.'
        : `Found ${plural(r.people, 'person', 'people')} and ${plural(r.places, 'place', 'places')} among your tags.`);
      await load();
    } catch (err) {
      setError(errorMessage(err, "Your tags couldn't be looked through. Try again later."));
    } finally { setBusy(false); }
  };

  const setKind = async (p: PersonOrPlace, kind: 'person' | 'place' | 'topic') => {
    setError('');
    try {
      await tagsApi.setKind(p.id, kind);
      setList(l => (l ?? []).flatMap(x => x.id !== p.id ? [x] : kind === 'topic' ? [] : [{ ...x, kind, byUser: true }]));
      if (kind === 'topic') setNote(`“${p.name}” is no longer listed here. It's still a tag on its entries.`);
    } catch (err) {
      setError(errorMessage(err, "That couldn't be changed."));
    }
  };

  const section = (kind: 'person' | 'place', title: string) => {
    const items = shown.filter(p => p.kind === kind);
    return (
      <section className={styles.section} aria-label={title}>
        <h2 className={styles.heading}>{title} <span className="muted">{items.length > 0 && items.length.toLocaleString()}</span></h2>
        {items.length === 0
          ? <p className="muted">{query.trim() ? 'None match.' : kind === 'person' ? 'No people yet.' : 'No places yet.'}</p>
          : (
            <ul className={styles.list}>
              {items.map(p => (
                <li key={p.id} className={`card ${styles.item}`}>
                  <div className={styles.main}>
                    <Link to={`/?tags=${p.id}`} className={styles.name}>{p.name}</Link>
                    <span className={styles.meta}>
                      {plural(p.count, 'entry', 'entries')} · {p.first === p.last ? when(p.first) : <>first {when(p.first)} · last {when(p.last)}</>}
                    </span>
                  </div>
                  <select className={`select ${styles.kind}`} value={p.kind} aria-label={`What “${p.name}” is`}
                    onChange={e => void setKind(p, e.target.value as 'person' | 'place' | 'topic')}>
                    <option value="person">Person</option>
                    <option value="place">Place</option>
                    <option value="topic">Neither</option>
                  </select>
                </li>
              ))}
            </ul>
          )}
      </section>
    );
  };

  return (
    <div className={styles.page}>
      <div className={styles.intro}>
        <h1>People &amp; places</h1>
        <p className="muted">
          Who and where your journal mentions, found by AI as it tags your entries. Choose one to read every entry with it.
        </p>
        {!aiOn && (
          <p className="notice notice-warn">
            {settings?.aiServerConfigured
              ? <>AI is turned off, so new people and places aren't found. <Link to="/settings/ai">Settings → AI</Link></>
              : <>AI isn't set up on this server, so people and places aren't found automatically.</>}
          </p>
        )}
        <div className="row">
          <input type="search" className={`input ${styles.search}`} placeholder="Find a name (* and ? work)" aria-label="Find a name"
            value={query} onChange={e => setQuery(e.target.value)} />
          {aiOn && (
            <button type="button" className="btn" onClick={() => void lookThrough()} disabled={busy}
              title="Asks the AI which of your existing tags are people or places. Only the tag names are sent.">
              {busy ? <><span className="spinner" /> Looking…</> : 'Look through my tags'}
            </button>
          )}
        </div>
      </div>

      {error && <p className="notice notice-danger" role="alert">{error}</p>}
      {note && <p className="notice" role="status">{note}</p>}
      {list === null && !error && <p className="muted"><span className="spinner" /> Loading…</p>}
      {list !== null && (
        <>
          {list.length === 0 && aiOn && (
            <p className="muted">
              Nobody and nowhere yet. As the AI tags your entries it notes the people and places in them; for tags you already have,
              choose “Look through my tags”.
            </p>
          )}
          {list.length > 0 && <>{section('person', 'People')}{section('place', 'Places')}</>}
        </>
      )}
    </div>
  );
}
