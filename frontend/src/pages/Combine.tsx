import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { journalsApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { CombineDay, CombinedDay } from '../api/types';
import MarkdownView from '../components/MarkdownView';
import Icon from '../components/Icon';
import { usePageTitle } from '../hooks/usePageTitle';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import { confirmDialog } from '../utils/dialogs';
import { longDate } from '../utils/dates';
import { journalColor } from '../utils/journals';
import { tagStore } from '../utils/tagStore';
import styles from './Combine.module.css';

/** Days sent to the server at once, and listed at first. */
const BATCH = 20, PAGE = 40;
const days = (n: number) => `${n.toLocaleString()} ${n === 1 ? 'day' : 'days'}`;

/**
 * Turns days with several entries into one entry a day, each journal's writing under its hashtag. Every day is shown
 * first and can be left out; the separate entries go to the Trash, so it can be undone.
 */
export default function Combine() {
  usePageTitle('Journal');
  const [list, setList] = useState<CombineDay[] | null>(null);
  const [out, setOut] = useState<Set<string>>(new Set());
  const [open, setOpen] = useState<Set<string>>(new Set());
  const [limit, setLimit] = useState(PAGE);
  const [error, setError] = useState<string>();
  const [working, setWorking] = useState<string | null>(null);
  const [done, setDone] = useState<CombinedDay[]>([]);
  const [skipped, setSkipped] = useState<{ date: string; reason: string }[]>([]);
  const [undone, setUndone] = useState<string | null>(null);
  useUnsavedChanges(working !== null);

  const load = () => journalsApi.combinePreview().then(setList).catch(err => setError(errorMessage(err, "Your entries couldn't be loaded.")));
  useEffect(() => { void load(); }, []);

  const chosen = (list ?? []).filter(d => !d.problem && !out.has(d.date));
  const flip = (set: Set<string>, date: string) => { const next = new Set(set); if (!next.delete(date)) next.add(date); return next; };

  /** Reloads what's left, and the journals' entry counts. */
  const settle = async () => {
    await load();
    void tagStore.refresh().catch(() => undefined);
    setWorking(null);
  };

  const combine = async () => {
    const n = chosen.length, entries = chosen.reduce((sum, d) => sum + d.entries.length, 0);
    if (!(await confirmDialog(
      `Combine ${entries.toLocaleString()} entries into ${n === 1 ? 'one' : `${n.toLocaleString()}, one for each day`}?\n\nThe separate entries go to the Trash, where they're kept for 30 days. You can undo this.`,
      { confirmLabel: `Combine ${days(n)}` }))) return;
    setError(undefined); setUndone(null); setSkipped([]);
    const made: CombinedDay[] = [];
    try {
      for (let i = 0; i < n; i += BATCH) {
        setWorking(`Combining… ${i} of ${days(n)}`);
        const r = await journalsApi.combine(chosen.slice(i, i + BATCH));
        made.push(...r.combined);
        setSkipped(s => [...s, ...r.skipped]);
      }
    } catch (err) {
      setError(`${errorMessage(err, "That couldn't be finished.")} ${made.length ? `${days(made.length)} had been combined; the rest are as they were.` : 'Check the list below before trying again.'}`);
    }
    setDone(d => [...d, ...made]);
    await settle();
  };

  const undo = async () => {
    if (!(await confirmDialog(`Bring back the separate entries for ${days(done.length)}?\n\nThe combined entries go to the Trash, with anything you've changed in them since.`, { confirmLabel: 'Undo' }))) return;
    setError(undefined); setSkipped([]);
    let left = done, back = 0;
    const failed: string[] = [];
    try {
      while (left.length) {
        setWorking(`Undoing… ${days(left.length)} to go`);
        const r = await journalsApi.undoCombine(left.slice(0, BATCH));
        back += r.undone;
        failed.push(...r.failed);
        left = left.slice(BATCH);
      }
    } catch (err) { setError(errorMessage(err, "That couldn't be finished.")); }
    setDone(left);
    setUndone(`${days(back)} put back as they were.${failed.length ? ` These couldn't be, as their entries are no longer there: ${failed.map(longDate).join(', ')}.` : ''}`);
    await settle();
  };

  return (
    <div className={styles.page}>
      <Link to="/settings/journals" className="back-link">← Journals</Link>
      <h1>One entry a day</h1>
      <p>
        A day has one entry now, but these days still have several, from before. Each can become one entry, with every journal's writing under its own hashtag. Your words
        aren't changed, only put together; photos, voice notes, stars and tags come along.
      </p>
      <p className="hint">Entries in private journals are left out, and so are entries for a range of days, a month or a year. Earlier versions stay with the separate entries in the Trash.</p>

      {error && <p className="notice notice-danger" role="alert">{error}</p>}
      {done.length > 0 && !working && (
        <div className="notice" role="status">
          <strong>{days(done.length)} combined.</strong> The separate entries are in the <Link to="/trash">Trash</Link> for 30 days.
          <div className="row" style={{ marginTop: 8 }}>
            <Link className="btn btn-small btn-primary" to="/">See your journal</Link>
            <button type="button" className="btn btn-small" onClick={() => void undo()}><Icon name="undo" size={16} /> Undo</button>
          </div>
        </div>
      )}
      {undone && !working && <p className="notice" role="status">{undone}</p>}
      {skipped.length > 0 && !working && (
        <div className="notice notice-warn" role="status">
          <strong>Left as they were:</strong>
          <ul>{skipped.map(s => <li key={s.date}>{longDate(s.date)}: {s.reason}</li>)}</ul>
        </div>
      )}
      {working && <p className="notice" role="status"><span className="spinner" /> {working}. Keep this page open.</p>}

      {!list && !error && <p className="muted"><span className="spinner" /> Looking for days with several entries…</p>}
      {list?.length === 0 && <p className="muted">No days have separate entries to combine.</p>}
      {!!list?.length && (
        <>
          <div className={styles.bar}>
            <button type="button" className="btn btn-primary" disabled={!chosen.length || !!working} onClick={() => void combine()}>Combine {days(chosen.length)}</button>
            <button type="button" className="btn btn-ghost" disabled={!!working}
              onClick={() => setOut(chosen.length ? new Set(list.map(d => d.date)) : new Set())}>{chosen.length ? 'Select none' : 'Select all'}</button>
          </div>
          <div role="list" className={styles.list}>
            {list.slice(0, limit).map(d => {
              const name = longDate(d.date), shown = open.has(d.date);
              return (
                <div role="listitem" key={d.date} className={`card ${styles.day}`}>
                  <div className={styles.head}>
                    <label className={styles.pick}>
                      <input type="checkbox" checked={!d.problem && !out.has(d.date)} disabled={!!d.problem || !!working} onChange={() => setOut(s => flip(s, d.date))} />
                      <strong>{name}</strong>
                    </label>
                    {!d.problem && (
                      <button type="button" className="btn btn-small btn-ghost" aria-expanded={shown} aria-label={`${shown ? 'Hide' : 'Preview'} ${name}`} onClick={() => setOpen(s => flip(s, d.date))}>
                        {shown ? 'Hide' : 'Preview'}
                      </button>
                    )}
                  </div>
                  <p className={styles.parts}>
                    {d.entries.length} entries:{' '}
                    {d.entries.map(e => (
                      <span key={e.id} className={styles.part}>
                        {e.journals.length
                          ? e.journals.map(j => <span key={j.id} className={styles.chip} style={{ background: journalColor(j.color) }}>{j.name}</span>)
                          : 'no journal'} <span className="muted">({e.words.toLocaleString()} {e.words === 1 ? 'word' : 'words'})</span>
                      </span>
                    ))}
                  </p>
                  {d.problem && <p className="error-text">{d.problem}</p>}
                  {d.blurred && !d.problem && <p className="hint"><Icon name="blur" size={14} /> One of these is blurred, so the whole combined entry will be.</p>}
                  {shown && !d.problem && (
                    <div className={styles.preview}>
                      <MarkdownView markdown={d.content} blurred={d.blurred} />
                      {d.photos + d.voiceNotes > 0 && (
                        <p className="muted">With {[d.photos && `${d.photos} ${d.photos === 1 ? 'photo' : 'photos'}`, d.voiceNotes && `${d.voiceNotes} voice ${d.voiceNotes === 1 ? 'note' : 'notes'}`].filter(Boolean).join(' and ')}</p>
                      )}
                    </div>
                  )}
                </div>
              );
            })}
          </div>
          {list.length > limit && <button type="button" className="btn" onClick={() => setLimit(l => l + PAGE)}>Show more ({(list.length - limit).toLocaleString()} left)</button>}
        </>
      )}
    </div>
  );
}
