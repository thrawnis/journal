import { useEffect } from 'react';
import { useAuth } from '../contexts/auth';
import { draftsSynced, offlineDrafts, syncMessage } from '../utils/offlineDrafts';
import { alertDialog } from '../utils/dialogs';

const EVERY_MS = 2 * 60_000;

/**
 * Offline writing, while signed in: fetches the account's drafts key, and sends drafts kept on this device (written
 * offline, or left unsaved by a closed tab) at start, when the connection comes back, and every couple of minutes.
 */
export default function DraftSync() {
  const { status, locked, settings } = useAuth();
  const active = status === 'signedIn' && !locked;
  const persist = !(settings?.appLockMinutes);

  useEffect(() => {
    if (!active || !offlineDrafts.available()) return;
    let stopped = false;
    let busy = false;
    const send = async () => {
      if (busy || stopped || !offlineDrafts.ready()) return;
      busy = true;
      try {
        const results = await offlineDrafts.sync();
        if (results.some(r => r.status === 'saved' || r.status === 'new' || r.status === 'history')) draftsSynced.bump();
        const msg = syncMessage(results);
        if (msg && !stopped) await alertDialog(msg, { title: 'Offline writing' });
      } catch { /* not reachable: try again later */ } finally { busy = false; }
    };
    void offlineDrafts.start(persist).then(send, () => undefined);
    const online = () => { void send(); };
    window.addEventListener('online', online);
    const timer = setInterval(() => { void send(); }, EVERY_MS);
    return () => { stopped = true; window.removeEventListener('online', online); clearInterval(timer); };
  }, [active, persist]);

  return null;
}
