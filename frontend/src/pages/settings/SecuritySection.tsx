import { useCallback, useEffect, useState } from 'react';
import { useLocation } from 'react-router-dom';
import { QRCodeSVG } from 'qrcode.react';
import { authApi, goTo, ssoApi, type SsoLink } from '../../api/auth';
import { settingsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { ActivityItem, MfaStatus, SessionInfo } from '../../api/types';
import { useAuth } from '../../contexts/auth';
import { requestReauth } from '../../utils/reauth';
import { alertDialog, confirmDialog, promptDialog } from '../../utils/dialogs';
import { createPasskey, defaultPasskeyName, passkeyErrorMessage } from '../../utils/webauthn';
import { usePasskeys } from '../../utils/passkeyAvailability';
import { dateTime, timeAgo } from '../../utils/dates';
import { passwordProblem } from '../../utils/passwords';
import RecoveryCodes from '../../components/RecoveryCodes';
import Modal from '../../components/Modal';
import styles from './Settings.module.css';

const events: Record<string, string> = {
  SIGN_IN: 'Signed in', SIGN_IN_FAILED: 'Failed sign-in', SIGN_OUT: 'Signed out', SIGN_OUT_EVERYWHERE: 'Signed out everywhere',
  MFA_ENROLLED: 'Second step set up', MFA_ADDED: 'Sign-in method added', MFA_REMOVED: 'Sign-in method removed', MFA_FAILED: 'Wrong code or passkey',
  RECOVERY_CODE_USED: 'Recovery code used', RECOVERY_CODES_RENEWED: 'New recovery codes', PASSWORD_CHANGED: 'Password changed',
  SESSION_REPLAY: 'A stolen sign-in was blocked', SESSION_ENDED: 'Signed out a device', EXPORT: 'Exported journal', IMPORT: 'Imported',
  ENTRY_DELETED: 'Deleted a day', AI_ON: 'Turned AI on', AI_OFF: 'Turned AI off', AI_DATA_DELETED: 'Deleted AI data',
  REMINDERS_ON: 'Turned reminders on', REMINDERS_OFF: 'Turned reminders off', REMINDERS_UNSUBSCRIBED: 'Turned reminders off from an email',
  REMINDER_EMAIL_SET: 'Reminder email address added', REMINDER_EMAIL_VERIFIED: 'Reminder email address confirmed', REMINDER_EMAIL_REMOVED: 'Reminder email address removed',
  APP_LOCK_ON: 'App lock turned on', APP_LOCK_OFF: 'App lock turned off',
  SSO_LINKED: 'Single sign-on connected', SSO_UNLINKED: 'Single sign-on disconnected',
  REGISTER: 'Account created', LOCKED_OUT: 'Locked after too many attempts', ADMIN_RESET: 'Reset by the server owner',
};

const APP_LOCK_CHOICES: [number, string][] = [
  [0, 'Never'], [1, 'After 1 minute away'], [5, 'After 5 minutes away'], [15, 'After 15 minutes away'], [30, 'After 30 minutes away'], [60, 'After 1 hour away'],
];

export default function SecuritySection() {
  const { dropSession, settings, setSettings } = useAuth();
  const [mfa, setMfa] = useState<MfaStatus | null>(null);
  const passkeys = usePasskeys();
  const [sessions, setSessions] = useState<SessionInfo[]>([]);
  const [activity, setActivity] = useState<ActivityItem[] | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);
  const [totpSetup, setTotpSetup] = useState<{ sharedKey: string; authenticatorUri: string } | null>(null);
  const [pwOpen, setPwOpen] = useState(false);
  const [sso, setSso] = useState<{ name: string; links: SsoLink[] } | null>(null);
  const notice = (useLocation().state as { notice?: string } | null)?.notice;

  const load = useCallback(() => {
    authApi.mfaStatus().then(setMfa).catch(() => undefined);
    authApi.sessions().then(setSessions).catch(() => undefined);
    ssoApi.get().then(s => setSso(s.configured ? s : null)).catch(() => undefined);
  }, []);
  useEffect(load, [load]);

  const fail = (err: unknown, fallback: string) => alertDialog(errorMessage(err, fallback));

  const addPasskey = async () => {
    const token = await requestReauth('Adding a passkey changes how you can sign in.');
    if (!token) return;
    try {
      const options = await authApi.passkeyAddBegin(token);
      await authApi.passkeyAddComplete(await createPasskey(options), defaultPasskeyName());
      load();
    } catch (err) { await alertDialog(passkeyErrorMessage(err)); }
  };

  const setAppLock = async (minutes: number) => {
    const token = await requestReauth(minutes ? 'The app lock changes when the app asks for you again.' : 'Turning off the app lock makes the app easier to open for anyone holding your device.');
    if (!token) return;
    try {
      const m = await authApi.setAppLock(minutes, token);
      if (settings) setSettings({ ...settings, appLockMinutes: m });
    } catch (err) { await fail(err, "The app lock couldn't be changed."); }
  };

  const connectSso = async () => {
    if (!sso) return;
    const token = await requestReauth(`Connecting ${sso.name} changes how you can sign in.`);
    if (!token) return;
    try { goTo.url(await ssoApi.link(token)); } catch (err) { await fail(err, "Single sign-on couldn't be started."); }
  };

  const disconnectSso = async (l: SsoLink) => {
    if (!sso) return;
    if (!(await confirmDialog(`Disconnect ${l.name ? `"${l.name}"` : `this ${sso.name} account`}?\n\nYou won't be able to sign in with it any more.`, { confirmLabel: 'Disconnect', danger: true }))) return;
    const token = await requestReauth(`Disconnecting ${sso.name} changes how you can sign in.`);
    if (!token) return;
    try { await ssoApi.remove(l.id, token); load(); } catch (err) { await fail(err, "It couldn't be disconnected."); }
  };

  const renamePasskey = async (id: number, name: string | null) => {
    const n = await promptDialog('Name this passkey:', { defaultValue: name ?? '', title: 'Rename passkey', confirmLabel: 'Save' });
    if (n === null) return;
    try { await authApi.passkeyRename(id, n); load(); } catch (err) { await fail(err, "It couldn't be renamed."); }
  };

  const removePasskey = async (id: number, name: string | null) => {
    if (!(await confirmDialog(`Remove the passkey "${name ?? 'Passkey'}"?\n\nYou won't be able to sign in with it any more.`))) return;
    const token = await requestReauth('Removing a passkey changes how you can sign in.');
    if (!token) return;
    try { await authApi.passkeyRemove(id, token); load(); } catch (err) { await fail(err, "The passkey couldn't be removed."); }
  };

  const startTotp = async () => {
    if (mfa?.totpEnrolled && !(await confirmDialog('Replace your authenticator app?\n\nThe old one stops working once the new one is confirmed.', { confirmLabel: 'Continue' }))) return;
    const token = await requestReauth('Setting up an authenticator app changes how you can sign in.');
    if (!token) return;
    try { setTotpSetup(await authApi.totpResetSetup(token)); } catch (err) { await fail(err, "Setup couldn't start."); }
  };

  const removeTotp = async () => {
    if (!(await confirmDialog('Remove your authenticator app?\n\nYou\'ll sign in with a passkey instead.'))) return;
    const token = await requestReauth('Removing your authenticator app changes how you can sign in.');
    if (!token) return;
    try { await authApi.totpRemove(token); load(); } catch (err) { await fail(err, "It couldn't be removed."); }
  };

  const newCodes = async () => {
    if (!(await confirmDialog('Make new recovery codes?\n\nYour old codes stop working.', { confirmLabel: 'Make new codes' }))) return;
    const token = await requestReauth('New recovery codes replace your old ones.');
    if (!token) return;
    try { setCodes(await authApi.regenerateRecoveryCodes(token)); } catch (err) { await fail(err, "New codes couldn't be made."); }
  };

  const endSession = async (s: SessionInfo) => {
    if (!(await confirmDialog(`Sign out "${s.device}"?`, { confirmLabel: 'Sign out', danger: true }))) return;
    try { await authApi.endSession(s.id); load(); } catch (err) { await fail(err, "That device couldn't be signed out."); }
  };

  const signOutAll = async () => {
    if (!(await confirmDialog('Sign out on every device, including this one?', { confirmLabel: 'Sign out everywhere', danger: true }))) return;
    try { await authApi.logoutAll(); } catch { /* signing out here anyway */ }
    dropSession();
  };

  return (
    <section id="security" className={`card ${styles.section}`}>
      <h2>Security</h2>
      {notice && <p className="notice" role="status">{notice}</p>}
      <p className={styles.lead}>Signing in takes your password (or a passkey alone) plus a second step.</p>

      <h3>Passkeys</h3>
      {mfa && mfa.passkeys.length === 0 && <p className="muted">No passkeys yet.</p>}
      <ul className={styles.list}>
        {mfa?.passkeys.map(p => (
          <li key={p.id}>
            <div className={styles.itemMain}><strong>{p.name ?? 'Passkey'}</strong><small>Added {dateTime(p.createdAt)}{p.lastUsedAt ? ` · used ${timeAgo(p.lastUsedAt)}` : ''}</small></div>
            <button type="button" className="btn btn-small btn-ghost" onClick={() => void renamePasskey(p.id, p.name)}>Rename</button>
            <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} onClick={() => void removePasskey(p.id, p.name)}>Remove</button>
          </li>
        ))}
      </ul>
      {passkeys.available
        ? <button type="button" className="btn btn-small" onClick={() => void addPasskey()}>Add a passkey</button>
        : <p className="hint">{passkeys.problem ?? "Passkeys can't be added here."}</p>}

      <h3>Authenticator app</h3>
      <p className="muted" style={{ margin: '0 0 8px' }}>{mfa?.totpEnrolled ? 'Set up.' : 'Not set up.'}</p>
      <div className="row">
        <button type="button" className="btn btn-small" onClick={() => void startTotp()}>{mfa?.totpEnrolled ? 'Replace' : 'Set up'}</button>
        {mfa?.totpEnrolled && <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} onClick={() => void removeTotp()}>Remove</button>}
      </div>

      <h3>Recovery codes</h3>
      <p className="muted" style={{ margin: '0 0 8px' }}>{mfa ? `${mfa.recoveryCodesLeft} left.` : ''} Each one signs you in once without your passkey or app.</p>
      {mfa && mfa.recoveryCodesLeft <= 3 && <p className="notice notice-warn">You're running low. Make new codes.</p>}
      <button type="button" className="btn btn-small" onClick={() => void newCodes()}>Make new codes</button>

      {sso && (
        <>
          <h3>Single sign-on</h3>
          <p className="muted" style={{ margin: '0 0 8px' }}>
            Sign in with your {sso.name} account. {sso.name} checks your password and second step, so the journal doesn't ask for its own.
          </p>
          {sso.links.length > 0 && (
            <ul className={styles.list}>
              {sso.links.map(l => (
                <li key={l.id}>
                  <div className={styles.itemMain}><strong>{l.name ?? `${sso.name} account`}</strong><small>Connected {dateTime(l.createdAt)}{l.lastUsedAt ? ` · used ${timeAgo(l.lastUsedAt)}` : ''}</small></div>
                  <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} onClick={() => void disconnectSso(l)}>Disconnect</button>
                </li>
              ))}
            </ul>
          )}
          <button type="button" className="btn btn-small" onClick={() => void connectSso()}>{sso.links.length ? `Connect another ${sso.name} account` : `Connect ${sso.name}`}</button>
        </>
      )}

      <h3>App lock</h3>
      <p className="muted" style={{ margin: '0 0 8px' }}>
        After time away, the app asks for your passkey, code or password before showing anything. You stay signed in, and anything you were writing is kept.
      </p>
      <div className="field" style={{ maxWidth: 320 }}>
        <label className="label" htmlFor="app-lock">Lock the app</label>
        <select id="app-lock" className="input" value={settings?.appLockMinutes ?? 0} onChange={e => void setAppLock(Number(e.target.value))}>
          {APP_LOCK_CHOICES.map(([m, label]) => <option key={m} value={m}>{label}</option>)}
        </select>
        <p className="hint">Time away means the app in the background, or no taps, typing or scrolling.</p>
      </div>

      <h3>Password</h3>
      <button type="button" className="btn btn-small" onClick={() => setPwOpen(true)}>Change password</button>

      <h3>Signed-in devices</h3>
      <ul className={styles.list}>
        {sessions.map(s => (
          <li key={s.id}>
            <div className={styles.itemMain}>
              <strong>{s.device}</strong>{s.current && <span className={styles.current}>This device</span>}
              <small>Signed in {dateTime(s.signedInAt)} · active {timeAgo(s.lastActiveAt)}</small>
            </div>
            {!s.current && <button type="button" className="btn btn-small btn-ghost" onClick={() => void endSession(s)}>Sign out</button>}
          </li>
        ))}
      </ul>
      <button type="button" className="btn btn-small" onClick={() => void signOutAll()}>Sign out everywhere</button>

      <h3>Recent activity</h3>
      {activity === null
        ? <button type="button" className="btn btn-small" onClick={() => settingsApi.activity().then(setActivity).catch(err => void fail(err, "Activity couldn't be loaded."))}>Show</button>
        : <div className={styles.tableWrap}>
            <table className={styles.table}>
              <thead><tr><th>When</th><th>What</th><th>Where</th></tr></thead>
              <tbody>
                {activity.map((a, i) => (
                  <tr key={i}><td style={{ whiteSpace: 'nowrap' }}>{dateTime(a.at)}</td><td>{events[a.event] ?? a.event}{a.detail ? <small className="muted"> · {a.detail}</small> : null}</td><td className="muted">{[a.device, a.ip].filter(Boolean).join(' · ')}</td></tr>
                ))}
              </tbody>
            </table>
          </div>}

      {codes && <Modal title="Your new recovery codes" onClose={() => setCodes(null)}><RecoveryCodes codes={codes} doneLabel="Done" onDone={() => { setCodes(null); load(); }} /></Modal>}
      {totpSetup && <TotpDialog setup={totpSetup} onClose={() => setTotpSetup(null)} onDone={() => { setTotpSetup(null); load(); }} />}
      {pwOpen && <PasswordDialog onClose={() => setPwOpen(false)} onChanged={() => { setPwOpen(false); dropSession(); }} />}
    </section>
  );
}

function TotpDialog({ setup, onClose, onDone }: { setup: { sharedKey: string; authenticatorUri: string }; onClose: () => void; onDone: () => void }) {
  const [code, setCode] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const submit = async () => {
    setBusy(true); setError(undefined);
    try { await authApi.totpResetEnroll(code.replace(/\s/g, '')); onDone(); }
    catch (err) { setError(errorMessage(err)); setCode(''); } finally { setBusy(false); }
  };
  return (
    <Modal title="Set up your authenticator app" onClose={onClose}>
      <form onSubmit={e => { e.preventDefault(); void submit(); }}>
        <p>Scan this code with your authenticator app, then type the 6-digit code it shows.</p>
        <div className={styles.qr}><QRCodeSVG value={setup.authenticatorUri} size={176} marginSize={0} /></div>
        <p className="hint">Or enter this key: <span className={styles.key}>{setup.sharedKey}</span></p>
        <div className="field" style={{ marginTop: 12 }}>
          <label className="label" htmlFor="totp-new">Code</label>
          <input id="totp-new" className="input" inputMode="numeric" autoComplete="one-time-code" maxLength={8} value={code} onChange={e => setCode(e.target.value)} autoFocus />
        </div>
        {error && <p className="error-text" role="alert">{error}</p>}
        <button type="submit" className="btn btn-primary" disabled={busy || code.replace(/\s/g, '').length < 6}>{busy ? 'Checking…' : 'Confirm'}</button>
      </form>
    </Modal>
  );
}

function PasswordDialog({ onClose, onChanged }: { onClose: () => void; onChanged: () => void }) {
  const { userName } = useAuth();
  const [current, setCurrent] = useState('');
  const [pw, setPw] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const submit = async () => {
    const problem = passwordProblem(pw, confirm, userName ?? '');
    if (problem) { setError(problem); return; }
    setBusy(true); setError(undefined);
    try {
      const r = await authApi.changePassword(current, pw);
      await alertDialog(r.message, { title: 'Password changed' });
      onChanged();
    } catch (err) { setError(errorMessage(err, "The password couldn't be changed.")); } finally { setBusy(false); }
  };
  return (
    <Modal title="Change password" onClose={onClose}>
      <form onSubmit={e => { e.preventDefault(); void submit(); }}>
        <div className="field"><label className="label" htmlFor="pw-cur">Current password</label><input id="pw-cur" type="password" className="input" autoComplete="current-password" value={current} onChange={e => setCurrent(e.target.value)} autoFocus /></div>
        <div className="field"><label className="label" htmlFor="pw-new">New password</label><input id="pw-new" type="password" className="input" autoComplete="new-password" value={pw} onChange={e => setPw(e.target.value)} /><p className="hint">At least 12 characters.</p></div>
        <div className="field"><label className="label" htmlFor="pw-new2">New password again</label><input id="pw-new2" type="password" className="input" autoComplete="new-password" value={confirm} onChange={e => setConfirm(e.target.value)} /></div>
        <p className="hint">You'll be signed out on all your devices, including this one.</p>
        {error && <p className="error-text" role="alert">{error}</p>}
        <button type="submit" className="btn btn-primary" style={{ marginTop: 8 }} disabled={busy || !current || !pw}>{busy ? 'Changing…' : 'Change password'}</button>
      </form>
    </Modal>
  );
}
