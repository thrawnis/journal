import { useEffect, useState } from 'react';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, Revision } from '../api/types';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { dateTime, longDate } from '../utils/dates';
import Modal from './Modal';
import MarkdownView from './MarkdownView';
import BlurredText from './BlurredText';
import styles from './RevisionsDialog.module.css';

const reasons: Record<string, string> = {
  edit: 'While editing', import: 'Before an import', restore: 'Before restoring', 'big-change': 'Before a big change', hashtags: 'Before a journal hashtag changed',
};

export default function RevisionsDialog({ date, label, onClose, onRestored, beforeRestore, blurred }: {
  /** The entry is blurred as a whole: so are its earlier versions. */
  blurred?: boolean;
  /** The entry's key (a day's date, or an entry id). */
  date: string;
  /** How the entry is named in the title; the date when absent. */
  label?: string;
  onClose: () => void; onRestored: (e: Entry) => void; beforeRestore: () => Promise<void>;
}) {
  const [list, setList] = useState<Revision[] | null>(null);
  const [error, setError] = useState<string>();
  const [open, setOpen] = useState<{ id: number; content: string } | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    entriesApi.revisions(date).then(setList).catch(e => setError(errorMessage(e, "Earlier versions couldn't be loaded.")));
  }, [date]);

  const view = async (id: number) => {
    try { setOpen(await entriesApi.revision(date, id)); }
    catch (e) { await alertDialog(errorMessage(e)); }
  };

  const restore = async () => {
    if (!open) return;
    if (!(await confirmDialog('Replace this day with the earlier version?\n\nWhat\'s there now is kept as an earlier version, so you can switch back.', { confirmLabel: 'Restore' }))) return;
    setBusy(true);
    try {
      await beforeRestore();
      onRestored(await entriesApi.restore(date, open.id));
    } catch (e) {
      await alertDialog(errorMessage(e, "That version couldn't be restored."));
    } finally { setBusy(false); }
  };

  return (
    <Modal title={`Earlier versions · ${label ?? longDate(date)}`} onClose={onClose} wide
      footer={open
        ? <>
            <button type="button" className="btn" onClick={() => setOpen(null)}>Back to the list</button>
            <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void restore()}>Restore this version</button>
          </>
        : <button type="button" className="btn" onClick={onClose}>Close</button>}>
      {error && <p className="error-text">{error}</p>}
      {!list && !error && <p className="muted"><span className="spinner" /> Loading…</p>}
      {list && !open && (list.length === 0
        ? <p className="muted">No earlier versions yet. They're kept automatically as you write (up to 50 per entry).</p>
        : <ul className={styles.list}>
            {list.map(r => (
              <li key={r.id}>
                <button type="button" className={styles.item} onClick={() => void view(r.id)}>
                  <span className={styles.when}>{dateTime(r.savedAt)}</span>
                  <span className={styles.meta}>{reasons[r.reason] ?? r.reason} · {r.wordCount} words</span>
                  <span className={styles.preview}>{r.preview ? <BlurredText text={r.preview} blurred={blurred || r.blurred} /> : <em>(empty)</em>}</span>
                </button>
              </li>
            ))}
          </ul>)}
      {open && <MarkdownView markdown={open.content} blurred={blurred} />}
    </Modal>
  );
}
