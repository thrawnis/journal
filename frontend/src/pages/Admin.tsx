import { useCallback, useEffect, useState } from 'react';
import { Navigate } from 'react-router-dom';
import { adminApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { AdminAccount, AdminOverview, BackupHealth, RegistrationMode } from '../api/types';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { dateTime, timeAgo } from '../utils/dates';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { requestReauth } from '../utils/reauth';
import Icon from '../components/Icon';
import styles from './Admin.module.css';

const REGISTRATION: { id: RegistrationMode; label: string }[] = [
  { id: 'first-only', label: 'Only the first account (then closed)' },
  { id: 'open', label: 'Anyone can make an account' },
  { id: 'closed', label: 'Closed: no new accounts' },
];

/** The server owner's page: accounts, backups, email, AI and registration, and the admin commands. Never anyone's writing. */
export default function Admin() {
  usePageTitle('Journal');
  const { role } = useAuth();
  const [data, setData] = useState<AdminOverview | null>(null);
  const [error, setError] = useState<string>();
  const [checks, setChecks] = useState<{ email?: string; ai?: string }>({});

  const load = useCallback(() => {
    adminApi.overview().then(setData).catch(err => setError(errorMessage(err, "The admin page couldn't be loaded.")));
  }, []);
  useEffect(() => { if (role === 'Admin') load(); }, [role, load]);
  if (role !== 'Admin') return <Navigate to="/" replace />;

  const act = async (reason: string, run: (token: string) => Promise<unknown>, done?: string) => {
    const token = await requestReauth(reason);
    if (!token) return;
    try {
      await run(token);
      if (done) await alertDialog(done);
      load();
    } catch (err) { await alertDialog(errorMessage(err, "That didn't work.")); }
  };

  const resetMfa = async (a: AdminAccount) => {
    if (!(await confirmDialog(`Remove ${a.userName}'s passkeys, authenticator app and recovery codes? They'll be signed out everywhere and set up a second step again at their next sign-in, with their password.`, { confirmLabel: 'Reset two-step sign-in', danger: true }))) return;
    await act(`Resetting ${a.userName}'s two-step sign-in needs you to confirm it's you.`, t => adminApi.resetMfa(a.id, t), `${a.userName}'s two-step sign-in was reset.`);
  };
  const resetPassword = async (a: AdminAccount) => {
    if (!(await confirmDialog(`Give ${a.userName} a temporary password? Their current password stops working and they're signed out everywhere.`, { confirmLabel: 'Reset password', danger: true }))) return;
    const token = await requestReauth(`Resetting ${a.userName}'s password needs you to confirm it's you.`);
    if (!token) return;
    try {
      const temp = await adminApi.resetPassword(a.id, token);
      await alertDialog(`Temporary password for ${a.userName}:\n\n${temp}\n\nGive it to them privately. They should change it in Settings → Security. It isn't shown again.`);
      load();
    } catch (err) { await alertDialog(errorMessage(err, "The password couldn't be reset.")); }
  };
  const unlock = (a: AdminAccount) => act(`Unlocking ${a.userName} needs you to confirm it's you.`, t => adminApi.unlock(a.id, t));
  const setRegistration = async (mode: RegistrationMode) => {
    if (mode === data?.registration) return;
    await act('Changing who can make accounts needs you to confirm it\'s you.', t => adminApi.setRegistration(mode, t));
  };
  const test = async (what: 'email' | 'ai') => {
    setChecks(c => ({ ...c, [what]: 'Checking…' }));
    try {
      const said = what === 'email' ? `Sent to ${await adminApi.testEmail()}` : `The AI answered: “${await adminApi.testAi()}”`;
      setChecks(c => ({ ...c, [what]: said }));
    } catch (err) { setChecks(c => ({ ...c, [what]: errorMessage(err, "That didn't work.") })); }
  };

  return (
    <div className={styles.page}>
      <h1><Icon name="shield" /> Admin</h1>
      <p className="muted">For whoever runs this server. Accounts are shown by name, dates and counts only: nobody's writing is ever shown here.</p>
      {error && <p className="error-text" role="alert">{error}</p>}
      {!data && !error && <p className="muted" role="status"><span className="spinner" /> Loading…</p>}
      {data && (
        <>
          <section className={`card ${styles.card}`} aria-labelledby="ad-server">
            <h2 id="ad-server">Server</h2>
            <dl className={styles.facts}>
              <dt>Backups</dt>
              <dd><Backup b={data.backup} alerts={data.backupAlerts} /></dd>
              <dt>Email</dt>
              <dd>
                <Status ok={data.email}>{data.email ? 'Set up' : 'Not set up (SMTP_HOST, SMTP_FROM): no reminders or alerts'}</Status>
                {data.email && <button type="button" className="btn btn-small" onClick={() => void test('email')}>Send a test email</button>}
                {checks.email && <span className={styles.check} role="status">{checks.email}</span>}
              </dd>
              <dt>AI</dt>
              <dd>
                <Status ok={data.ai.configured}>
                  {data.ai.configured ? `Set up${data.ai.embeddings ? ', with meaning search' : ''}${data.ai.transcribe ? ', with speech to text' : ''} · on for ${data.ai.users} ${data.ai.users === 1 ? 'account' : 'accounts'}` : 'Not set up (AI_BASE_URL, AI_MODEL)'}
                </Status>
                {data.ai.configured && <button type="button" className="btn btn-small" onClick={() => void test('ai')}>Test the AI</button>}
                {checks.ai && <span className={styles.check} role="status">{checks.ai}</span>}
              </dd>
              <dt>Single sign-on</dt>
              <dd><Status ok={data.sso}>{data.sso ? 'Set up' : 'Not set up (optional)'}</Status></dd>
              <dt><label htmlFor="ad-registration">New accounts</label></dt>
              <dd>
                <select id="ad-registration" className="select" value={data.registration} onChange={e => void setRegistration(e.target.value as RegistrationMode)}>
                  {REGISTRATION.map(r => <option key={r.id} value={r.id}>{r.label}</option>)}
                </select>
              </dd>
            </dl>
          </section>

          <section className={`card ${styles.card}`} aria-labelledby="ad-accounts">
            <h2 id="ad-accounts">Accounts ({data.accounts.length})</h2>
            <div className={styles.tableWrap}>
              <table className={styles.table}>
                <thead><tr><th>Name</th><th>Made</th><th>Last used</th><th>Second step</th><th>Entries</th><th><span className="sr-only">Actions</span></th></tr></thead>
                <tbody>
                  {data.accounts.map(a => (
                    <tr key={a.id}>
                      <td>
                        <strong>{a.userName}</strong>{a.you && <span className={styles.tag}>you</span>}{a.role === 'Admin' && <span className={styles.tag}>admin</span>}
                        {a.locked && <span className={`${styles.tag} ${styles.warn}`}>locked</span>}
                      </td>
                      <td title={dateTime(a.createdAt)}>{a.createdAt.slice(0, 10)}</td>
                      <td>{a.lastActiveAt ? <span title={dateTime(a.lastActiveAt)}>{timeAgo(a.lastActiveAt)}</span> : '—'}</td>
                      <td>{secondStep(a)}</td>
                      <td>{a.entries.toLocaleString()}</td>
                      <td className={styles.actions}>
                        {a.locked && <button type="button" className="btn btn-small" onClick={() => void unlock(a)}>Unlock</button>}
                        {!a.you && <button type="button" className="btn btn-small btn-ghost" onClick={() => void resetMfa(a)}>Reset two-step</button>}
                        {!a.you && <button type="button" className="btn btn-small btn-ghost" onClick={() => void resetPassword(a)}>Reset password</button>}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        </>
      )}
    </div>
  );
}

function secondStep(a: AdminAccount) {
  const parts = [a.passkeys ? `${a.passkeys} ${a.passkeys === 1 ? 'passkey' : 'passkeys'}` : null, a.totp ? 'authenticator' : null, a.sso ? 'single sign-on' : null].filter(Boolean);
  return parts.length ? parts.join(', ') : a.secondFactor ? 'set up' : 'not set up yet';
}

function Status({ ok, children }: { ok: boolean; children: React.ReactNode }) {
  return <span className={styles.status} data-ok={ok || undefined}><Icon name={ok ? 'check' : 'warn'} size={15} /> {children}</span>;
}

function Backup({ b, alerts }: { b: BackupHealth; alerts: boolean }) {
  if (b.state === 'unknown') return <Status ok={false}>No backup reports here yet (the db-backup container writes them to data/backup-status)</Status>;
  const last = b.lastSuccess ? `Last good backup ${timeAgo(b.lastSuccess)} (${dateTime(b.lastSuccess)})${b.lastSize ? `, ${b.lastSize}` : ''}` : 'No good backup yet';
  return (
    <>
      <Status ok={b.state === 'ok'}>
        {b.state === 'ok' ? last : b.state === 'failing' ? `The last backup failed${b.lastError ? `: ${b.lastError}` : ''}` : 'No backup for over a day: is the backup container running?'}
      </Status>
      {b.state !== 'ok' && <div className="hint">{last}.</div>}
      <div className="hint">{alerts ? 'Alerts are emailed to BACKUP_ALERT_EMAIL.' : 'Set BACKUP_ALERT_EMAIL to be emailed if backups fail.'}</div>
    </>
  );
}
