import { useEffect, useState } from 'react';
import styles from './Pwa.module.css';

/** When the server can't be reached at start-up: say so plainly, and try again (also by itself when back online). */
export default function Offline({ onRetry }: { onRetry: () => Promise<void> }) {
  const [trying, setTrying] = useState(false);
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
  return (
    <main className={styles.offline}>
      <img src="/icon.svg" alt="" width={56} height={56} />
      <h1>Can't reach the server</h1>
      <p className="muted">Check that you're connected to the internet. If you are, the journal's server may be down or restarting.</p>
      <button type="button" className="btn btn-primary" onClick={() => void retry()} disabled={trying}>
        {trying ? 'Trying…' : 'Try again'}
      </button>
    </main>
  );
}
