import { useEffect, useState, useSyncExternalStore } from 'react';
import { errorMessage } from '../api/client';
import { alertDialog } from '../utils/dialogs';
import { privateJournals } from '../utils/privateJournals';
import Icon from './Icon';

/** "Show private journals" (after confirming it's you) / "Hide private journals". Shown only to someone with a private journal. */
export default function PrivateToggle({ className = 'btn' }: { className?: string }) {
  const status = useSyncExternalStore(privateJournals.subscribe, privateJournals.get);
  const [busy, setBusy] = useState(false);
  useEffect(() => { void privateJournals.refresh().catch(() => undefined); }, []);
  if (status.count === 0) return null;
  const hidden = privateJournals.hidden(status);
  const toggle = async () => {
    setBusy(true);
    try {
      if (hidden) await privateJournals.show(); else await privateJournals.hide();
    } catch (err) {
      await alertDialog(errorMessage(err, "That didn't work."));
    } finally { setBusy(false); }
  };
  return (
    <button type="button" className={className} disabled={busy} aria-pressed={!hidden} onClick={() => void toggle()}
      title={hidden ? 'Entries in private journals are hidden' : 'Private journals are shown on this device'}>
      <Icon name={hidden ? 'lock' : 'unlock'} size={18} /> {hidden ? 'Show private' : 'Hide private'}
    </button>
  );
}
