import { useMemo, useState } from 'react';
import { settingsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { requestReauth } from '../../utils/reauth';
import { alertDialog } from '../../utils/dialogs';
import { dateTime, detectTimeZone, timeZones } from '../../utils/dates';
import Modal from '../../components/Modal';
import { useSettingsUpdate } from './useSettingsUpdate';
import styles from './Settings.module.css';

/** Who's signed in, the account's time zone and week, signing out, and deleting the account. */
export default function ProfileSection() {
  const { signOut, dropSession } = useAuth();
  const { settings, update, error } = useSettingsUpdate();
  const [deleting, setDeleting] = useState(false);
  const zones = useMemo(() => timeZones(), []);
  const detected = detectTimeZone();
  if (!settings) return null;
  const tz = settings.timeZoneId ?? '';
  return (
    <>
      <section className={`card ${styles.section}`} aria-labelledby="profile-h">
        <h2 id="profile-h">Profile</h2>
        <p className={styles.lead}>
          Signed in as <strong>{settings.userName}</strong>{settings.role === 'Admin' ? ' (server owner)' : ''} · since {dateTime(settings.createdAt)}
        </p>
        <div className={styles.grid}>
          <div>
            <label className="label" htmlFor="tz">Time zone</label>
            <select id="tz" className="select" value={tz} onChange={e => void update({ timeZoneId: e.target.value })}>
              {!tz && <option value="">This device's ({detected})</option>}
              {zones.map(z => <option key={z} value={z}>{z}{z === detected ? ' (this device)' : ''}</option>)}
            </select>
            <p className="hint">Decides when "today" starts, and when reminders are sent.</p>
          </div>
          <div>
            <label className="label" htmlFor="week">Weeks start on</label>
            <select id="week" className="select" value={settings.weekStartsOn} onChange={e => void update({ weekStartsOn: Number(e.target.value) })}>
              <option value={0}>Sunday</option>
              <option value={1}>Monday</option>
            </select>
          </div>
        </div>
        {error && <p className="error-text" role="alert">{error}</p>}
        <p className="hint" style={{ margin: '12px 0' }}>Your password, passkeys and signed-in devices are under Security.</p>
        <button type="button" className="btn" onClick={() => void signOut()}>Sign out</button>
      </section>
      <section className={`card ${styles.section} ${styles.danger}`} aria-labelledby="delete-h">
        <h2 id="delete-h">Delete account</h2>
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
