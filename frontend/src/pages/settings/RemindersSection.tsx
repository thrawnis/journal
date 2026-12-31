import { useEffect, useState, type FormEvent } from 'react';
import { remindersApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { ReminderStatus } from '../../api/types';
import { alertDialog, confirmDialog } from '../../utils/dialogs';
import { useUnsavedChanges } from '../../hooks/useUnsavedChanges';
import { detectTimeZone, parseTime } from '../../utils/dates';
import { Link } from 'react-router-dom';
import Toggle from './Toggle';
import styles from './Settings.module.css';

const pad = (n: number) => String(n).padStart(2, '0');

/** Email reminders when yesterday (or, if chosen, today so far) has no entry. Needs email (SMTP) set up on the server. */
export default function RemindersSection() {
  const [status, setStatus] = useState<ReminderStatus | null>(null);
  const [loadError, setLoadError] = useState<string>();
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [address, setAddress] = useState('');
  const [code, setCode] = useState('');
  const [changing, setChanging] = useState(false);
  // The time being typed or picked, saved when the field is left (or Enter is pressed).
  const [time, setTime] = useState<string | null>(null);

  useEffect(() => {
    remindersApi.get().then(setStatus).catch(err => setLoadError(errorMessage(err, "Reminder settings couldn't be loaded.")));
  }, []);

  const typedAddress = address.trim();
  const savedTime = status ? `${pad(status.hour)}:${pad(status.minute ?? 0)}` : '';
  const timeChanged = time !== null && parseTime(time) !== null && time.slice(0, 5) !== savedTime;
  useUnsavedChanges(!busy && ((typedAddress !== '' && typedAddress.toLowerCase() !== (status?.email ?? '').toLowerCase()) || code.trim() !== '' || timeChanged));

  const run = async (action: () => Promise<ReminderStatus | void>, after?: (s: ReminderStatus) => void) => {
    setBusy(true); setError(undefined);
    try {
      const s = await action();
      if (s) { setStatus(s); after?.(s); }
    } catch (err) {
      setError(errorMessage(err));
    } finally { setBusy(false); }
  };

  if (loadError) return <section id="reminders" className={`card ${styles.section}`}><h2>Reminders</h2><p className="error-text" role="alert">{loadError}</p></section>;
  if (!status) return null;

  const sendCode = (e: FormEvent) => {
    e.preventDefault();
    if (!typedAddress) { setError('Enter your email address.'); return; }
    void run(() => remindersApi.setEmail(typedAddress), () => { setChanging(false); setCode(''); setAddress(''); });
  };
  const resend = () => void run(() => remindersApi.setEmail(status.email!));
  const verify = (e: FormEvent) => {
    e.preventDefault();
    if (code.replace(/\D/g, '').length !== 6) { setError('Enter the 6-digit code from the email.'); return; }
    void run(() => remindersApi.verify(code), () => setCode(''));
  };
  const remove = async () => {
    if (!(await confirmDialog(`Remove ${status.email} and stop all reminder emails?`, { confirmLabel: 'Remove', title: 'Remove email address' }))) return;
    void run(() => remindersApi.removeEmail(), () => { setChanging(false); setCode(''); setAddress(''); });
  };
  const test = () => void run(async () => {
    const r = await remindersApi.test();
    await alertDialog(`A test email was sent to ${r.sentTo}. If it doesn't arrive in a few minutes, check your spam folder.`, { title: 'Test email sent' });
  });

  const saveTime = () => {
    const t = time === null ? null : parseTime(time);
    if (!t || !timeChanged) { setTime(null); return; }   // unfinished or unchanged: back to the saved time
    void run(() => remindersApi.update(t), () => setTime(null));
  };

  const tz = status.timeZoneId ?? detectTimeZone();
  const showAddressForm = !status.email || changing;

  return (
    <section id="reminders" className={`card ${styles.section}`}>
      <h2>Reminders</h2>
      {!status.serverConfigured ? (
        <p className="notice">Email isn't set up on this server, so reminders can't be sent. The server's owner can add an email (SMTP) server in its settings.</p>
      ) : (
        <>
          <p className={styles.lead}>Get an email when you haven't written anything for the day, the same evening or the next day. Emails never include what you've written. Your address is encrypted like your journal.</p>

          {showAddressForm ? (
            <form onSubmit={sendCode} noValidate>
              <label className="label" htmlFor="reminder-email">{status.email ? 'New email address' : 'Email address'}</label>
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                <input id="reminder-email" className="input" type="email" inputMode="email" autoComplete="email" spellCheck={false}
                  style={{ flex: '1 1 220px' }} value={address} onChange={e => setAddress(e.target.value)} placeholder="you@example.com" />
                <button type="submit" className="btn btn-primary" disabled={busy}>Send code</button>
                {changing && <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => { setChanging(false); setAddress(''); }}>Cancel</button>}
              </div>
              <p className="hint">We'll email you a code to confirm it's yours.</p>
            </form>
          ) : (
            <div className={styles.address}>
              <div className={styles.addressText}>
                <strong>{status.email}</strong>
                <span>{status.emailVerified ? 'Confirmed' : 'Not confirmed yet'}</span>
              </div>
              <div className={styles.addressActions}>
                <button type="button" className="btn btn-small btn-ghost" disabled={busy} onClick={() => { setChanging(true); setAddress(''); }}>Change</button>
                <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} disabled={busy} onClick={() => void remove()}>Remove</button>
              </div>
            </div>
          )}

          {status.email && !status.emailVerified && !changing && (
            <form onSubmit={verify} noValidate style={{ marginTop: 12 }}>
              <p className="hint" style={{ marginTop: 0, marginBottom: 8 }}>
                {status.codePending ? `We sent a 6-digit code to ${status.email}. It expires in 30 minutes.` : 'Your code has expired. Send a new one.'}
              </p>
              <label className="label" htmlFor="reminder-code">Confirmation code</label>
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                <input id="reminder-code" className="input" inputMode="numeric" autoComplete="one-time-code" maxLength={7}
                  style={{ flex: '0 1 160px', letterSpacing: 2 }} value={code} onChange={e => setCode(e.target.value)} placeholder="123456" />
                <button type="submit" className="btn btn-primary" disabled={busy}>Confirm</button>
                <button type="button" className="btn btn-ghost" disabled={busy} onClick={resend}>Send a new code</button>
              </div>
            </form>
          )}

          {status.emailVerified && !changing && (
            <>
              <Toggle id="reminders-on" label="Email me reminders" checked={status.enabled} disabled={busy}
                onChange={v => void run(() => remindersApi.update({ enabled: v }))}
                help="Turns every reminder email on or off." />
              <Toggle id="reminders-daily" label="When I haven't written for the day" checked={status.daily} disabled={busy || !status.enabled}
                onChange={v => void run(() => remindersApi.update({ daily: v }))}
                help={status.sameDay ? 'Sent once a day, at the time below, only if today has no entry yet.' : 'Sent once a day, at the time below, only if yesterday has no entry.'} />
              <p className="hint">Journals can remind you too, when you haven't written in one for a while: choose that for each journal under <Link to="/settings/journals">Journals</Link>.</p>
              <div className={styles.grid} style={{ marginTop: 14 }}>
                <div>
                  <label className="label" htmlFor="reminder-time">Send it at</label>
                  <input id="reminder-time" className="input" type="time" required value={time ?? savedTime} disabled={!status.enabled}
                    onChange={e => setTime(e.target.value)} onBlur={saveTime}
                    onKeyDown={e => { if (e.key === 'Enter') { e.preventDefault(); saveTime(); } }} />
                  <p className="hint">Your time ({tz.replace(/_/g, ' ')}), give or take 5 minutes. Change the time zone under <Link to="/settings/profile">Profile</Link>.</p>
                </div>
                <div>
                  <label className="label" htmlFor="reminder-day">Remind me about</label>
                  <select id="reminder-day" className="select" value={status.sameDay ? 'today' : 'yesterday'} disabled={busy || !status.enabled || !status.daily}
                    onChange={e => void run(() => remindersApi.update({ sameDay: e.target.value === 'today' }))}>
                    <option value="today">The same day, if I haven't written yet</option>
                    <option value="yesterday">The day before, the next day</option>
                  </select>
                  <p className="hint">{status.sameDay ? 'Choose a time late enough that you\'d normally have written by then.' : 'Sent the morning (or whenever you choose) after a day with no entry.'}</p>
                </div>
              </div>
              {status.lastError && <p className="notice notice-warn" style={{ marginTop: 12 }}>{status.lastError}</p>}
              <button type="button" className="btn btn-small" style={{ marginTop: 12 }} disabled={busy} onClick={test}>Send a test email</button>
            </>
          )}
        </>
      )}
      {error && <p className="error-text" role="alert">{error}</p>}
    </section>
  );
}
