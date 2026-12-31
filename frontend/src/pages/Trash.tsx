import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { trashApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { TrashedEntry } from '../api/types';
import { usePageTitle } from '../hooks/usePageTitle';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { entryKey, labelOf } from '../utils/period';
import Icon from '../components/Icon';
import styles from './Trash.module.css';
import BlurredText from '../components/BlurredText';

const nameOf = (t: TrashedEntry) => {
  const when = labelOf(t);
  return t.title ? `${when} — ${t.title}` : when;
};

const daysLeft = (removedAt: string, now = Date.now()) => {
  const d = Math.max(0, Math.ceil((new Date(removedAt).getTime() - now) / 86_400_000));
  return d <= 1 ? 'Deleted for good within a day' : `Deleted for good in ${d} days`;
};

/** Deleted entries, kept for 30 days: restore them, or delete them for good. */
export default function Trash() {
  usePageTitle('Journal');
  const [list, setList] = useState<TrashedEntry[] | null>(null);
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState<string | null>(null);
  const [restored, setRestored] = useState<{ name: string; to: string; merged: boolean } | null>(null);

  useEffect(() => {
    trashApi.list().then(setList).catch(err => setError(errorMessage(err, "The Trash couldn't be loaded.")));
  }, []);

  const drop = (id: string) => setList(cur => (cur ?? []).filter(x => x.id !== id));

  const restore = async (t: TrashedEntry) => {
    setBusy(t.id);
    try {
      const r = await trashApi.restore(t.id);
      drop(t.id);
      setRestored({ name: nameOf(t), to: t.precision === 'day' ? `/?date=${t.date}` : `/entry/${entryKey(r.entry)}`, merged: r.merged });
    } catch (err) {
      await alertDialog(errorMessage(err, "It couldn't be restored."));
    } finally { setBusy(null); }
  };

  const remove = async (t: TrashedEntry) => {
    if (!(await confirmDialog(`Delete ${nameOf(t)} for good?\n\nIt and its earlier versions can't be brought back.`))) return;
    setBusy(t.id);
    try {
      await trashApi.deleteForever(t.id);
      drop(t.id);
    } catch (err) {
      await alertDialog(errorMessage(err, "It couldn't be deleted."));
    } finally { setBusy(null); }
  };

  const empty = async () => {
    const n = list?.length ?? 0;
    if (!(await confirmDialog(`Delete ${n === 1 ? 'the entry' : `all ${n} entries`} in the Trash for good?\n\nThis can't be undone.`))) return;
    setBusy('all');
    try {
      await trashApi.empty();
      setList([]);
      setRestored(null);
    } catch (err) {
      await alertDialog(errorMessage(err, "The Trash couldn't be emptied."));
    } finally { setBusy(null); }
  };

  return (
    <div className={styles.page}>
      <Link to="/" className="back-link">← Journal</Link>
      <section className={`card ${styles.intro}`}>
        <h1>Trash</h1>
        <p className="muted">Deleted entries stay here for 30 days, then they're deleted for good. Restore one to put it back in your journal.</p>
        {!!list?.length && (
          <button type="button" className="btn btn-danger" disabled={busy !== null} onClick={() => void empty()}>
            <Icon name="trash" size={18} /> Empty the Trash
          </button>
        )}
      </section>

      {restored && (
        <p className="notice" role="status">
          Restored {restored.name}{restored.merged ? ' — that day has another entry now, so it was added to that one' : ''}.{' '}
          <Link to={restored.to}>Show it</Link>
        </p>
      )}
      {error && <p className="notice notice-danger" role="alert">{error}</p>}
      {!list && !error && <p className="muted"><span className="spinner" /> Loading…</p>}
      {list?.length === 0 && <p className="muted">The Trash is empty.</p>}

      {!!list?.length && (
        <ul className={styles.list}>
          {list.map(t => (
            <li key={t.id} className={`card ${styles.item}`}>
              <div className={styles.text}>
                <strong>{nameOf(t)}</strong>
                <p className={styles.preview}>{t.preview ? <BlurredText text={t.preview} blurred={t.blurred} /> : <span className="muted">Nothing written</span>}</p>
                <p className={`muted ${styles.meta}`}>{daysLeft(t.removedAt)}</p>
              </div>
              <div className={styles.actions}>
                <button type="button" className="btn btn-small" disabled={busy !== null} onClick={() => void restore(t)}>
                  <Icon name="undo" size={16} /> Restore
                </button>
                <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} disabled={busy !== null} onClick={() => void remove(t)}
                  aria-label={`Delete ${nameOf(t)} for good`}>
                  Delete for good
                </button>
              </div>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
