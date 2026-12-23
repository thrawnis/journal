import { useEffect, useRef, useState } from 'react';
import styles from './Pwa.module.css';
import { newDraftId, offlineDrafts } from '../utils/offlineDrafts';
import { longDate, todayIn } from '../utils/dates';

/**
 * When the server can't be reached at start-up: say so plainly, and try again (also by itself when back online).
 * If this device has the account's drafts key, the person can write meanwhile: what they write is sealed on the
 * device (only the server can open it) and saved to the journal once it's reachable and they're signed in.
 */
export default function Offline({ onRetry }: { onRetry: () => Promise<void> }) {
  const [trying, setTrying] = useState(false);
  const [canWrite, setCanWrite] = useState(false);
  const [writing, setWriting] = useState(false);
  const [text, setText] = useState('');
  const [kept, setKept] = useState(false);
  const [draft] = useState(() => ({ id: newDraftId(), date: todayIn() }));
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);

  const retry = async () => {
    if (trying) return;
    setTrying(true);
    try { await onRetry(); } finally { setTrying(false); }
  };
  useEffect(() => {
    const online = () => { void onRetry(); };
    window.addEventListener('online', online);
    return () => window.removeEventListener('online', online);
  }, [onRetry]);
  useEffect(() => {
    let alive = true;
    void offlineDrafts.deviceKey().then(k => { if (alive) setCanWrite(!!k); });
    return () => { alive = false; };
  }, []);

  const keep = (value: string) => {
    void offlineDrafts.keep({ id: draft.id, key: `new:${draft.date}`, period: draft.date, baseVersion: 0, text: value, label: longDate(draft.date) }, { live: false })
      .then(() => setKept(true));
  };
  const change = (value: string) => {
    setText(value);
    setKept(false);
    if (timer.current) clearTimeout(timer.current);
    timer.current = setTimeout(() => keep(value), 600);
  };
  useEffect(() => () => { if (timer.current) clearTimeout(timer.current); }, []);

  return (
    <main className={styles.offline}>
      <img src="/icon.svg" alt="" width={56} height={56} />
      <h1>Can't reach the server</h1>
      <p className="muted">Check that you're connected to the internet. If you are, the journal's server may be down or restarting.</p>
      <button type="button" className="btn btn-primary" onClick={() => void retry()} disabled={trying}>
        {trying ? 'Trying…' : 'Try again'}
      </button>
      {canWrite && !writing && (
        <button type="button" className="btn" onClick={() => setWriting(true)}>Write while offline</button>
      )}
      {writing && (
        <section className={styles.offlineWrite} aria-label="Write while offline">
          <label htmlFor="offline-text">{longDate(draft.date)}</label>
          <textarea id="offline-text" value={text} onChange={e => change(e.target.value)} autoFocus rows={10}
            placeholder="Write here. It's kept on this device, locked so only your journal's server can read it, and saved to your journal as a new entry once you're back online." />
          <p className="muted" role="status">{text.trim() === '' ? '' : kept ? 'Kept on this device, locked. It goes to your journal when you\'re back online.' : 'Keeping…'}</p>
        </section>
      )}
    </main>
  );
}
