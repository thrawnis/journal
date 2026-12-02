import { useState } from 'react';
import { settingsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { requestReauth } from '../../utils/reauth';
import { alertDialog } from '../../utils/dialogs';
import { dateTime } from '../../utils/dates';
import Modal from '../../components/Modal';
import styles from './Settings.module.css';

export default function AccountSection() {
  const { settings, signOut, dropSession } = useAuth();
  const [deleting, setDeleting] = useState(false);
  if (!settings) return null;
  return (
    <>
      <section id="account" className={`card ${styles.section}`}>
        <h2>Account</h2>
        <p className={styles.lead}>Signed in as <strong>{settings.userName}</strong>{settings.role === 'Admin' ? ' (server owner)' : ''} · since {dateTime(settings.createdAt)}</p>
        <button type="button" className="btn" onClick={() => void signOut()}>Sign out</button>
      </section>
      <section className={`card ${styles.section} ${styles.danger}`}>
        <h2>Delete account</h2>
        <p className={styles.lead}>Deletes your account and every day, tag and setting in it from this server. Download an export first if you want to keep your writing. Server backups roll over within 7 days.</p>
        <button type="button" className="btn btn-danger" onClick={() => setDeleting(true)}>Delete my account…</button>
      </section>
      {deleting && <DeleteDialog userName={settings.userName} onClose={() => setDeleting(false)} onDeleted={() => { setDeleting(false); dropSession(); }} />}
    </>
  );
}

function DeleteDialog({ userName, onClose, onDeleted }: { userName: string; onClose: () => void; onDeleted: () => void }) {
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const submit = async () => {
    const token = await requestReauth('Deleting your account can\'t be undone.');
    if (!token) return;
    setBusy(true);
    try { await settingsApi.deleteAccount(token, typed.trim()); onDeleted(); }
    catch (err) { await alertDialog(errorMessage(err, "The account couldn't be deleted.")); } finally { setBusy(false); }
  };
  return (
    <Modal title="Delete your account?" onClose={onClose}>
      <form onSubmit={e => { e.preventDefault(); void submit(); }}>
        <p>This permanently deletes <strong>everything</strong> you've written here. It can't be undone.</p>
        <div className="field">
          <label className="label" htmlFor="del-name">Type your username, <strong>{userName}</strong>, to confirm</label>
          <input id="del-name" className="input" autoCapitalize="none" autoCorrect="off" spellCheck={false} value={typed} onChange={e => setTyped(e.target.value)} autoFocus />
        </div>
        <div className="row">
          <button type="submit" className="btn btn-danger" disabled={busy || typed.trim() !== userName}>{busy ? 'Deleting…' : 'Delete everything'}</button>
          <button type="button" className="btn btn-ghost" onClick={onClose}>Cancel</button>
        </div>
      </form>
    </Modal>
  );
}
