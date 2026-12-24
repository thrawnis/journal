import { useState } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { QRCodeSVG } from 'qrcode.react';
import { authApi, type Enrolled } from '../../api/auth';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { createPasskey, defaultPasskeyName, passkeyErrorMessage } from '../../utils/webauthn';
import { usePasskeys } from '../../utils/passkeyAvailability';
import { afterSignIn, type SignInState } from '../../utils/afterSignIn';
import RecoveryCodes from '../../components/RecoveryCodes';
import AuthShell from './AuthShell';
import styles from './Auth.module.css';

/** First sign-in: every account needs a second step — a passkey (recommended) or an authenticator app. */
export default function SetupMfa() {
  const { signedIn } = useAuth();
  const navigate = useNavigate();
  const state = useLocation().state as (SignInState & { userId?: string }) | null;
  const [step, setStep] = useState<'choose' | 'totp'>('choose');
  const [totp, setTotp] = useState<{ sharedKey: string; authenticatorUri: string } | null>(null);
  const [code, setCode] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [enrolled, setEnrolled] = useState<Enrolled | null>(null);
  const passkeys = usePasskeys();

  if (!state?.userId) return <Navigate to="/login" replace />;
  const userId = state.userId;

  const fail = (err: unknown, passkey = false) => {
    const msg = passkey ? passkeyErrorMessage(err) : errorMessage(err);
    setError(/sign in again/i.test(msg) ? 'This setup timed out. Please sign in again.' : msg);
  };

  const passkey = async () => {
    setBusy(true); setError(undefined);
    try {
      const options = await authApi.passkeyRegisterBegin(userId);
      setEnrolled(await authApi.passkeyRegisterComplete(userId, await createPasskey(options), defaultPasskeyName()));
    } catch (err) { fail(err, true); } finally { setBusy(false); }
  };

  const startTotp = async () => {
    setBusy(true); setError(undefined);
    try { setTotp(await authApi.totpSetup(userId)); setStep('totp'); } catch (err) { fail(err); } finally { setBusy(false); }
  };

  const enroll = async () => {
    setBusy(true); setError(undefined);
    try { setEnrolled(await authApi.totpEnroll(userId, code.replace(/\s/g, ''))); }
    catch (err) { fail(err); setCode(''); } finally { setBusy(false); }
  };

  if (enrolled) {
    return (
      <AuthShell title="Save your recovery codes">
        <RecoveryCodes codes={enrolled.recoveryCodes} doneLabel="Open my journal"
          onDone={async () => { await signedIn(enrolled.tokens); const next = afterSignIn(state); navigate(next.to, { replace: true, state: next.state }); }} />
      </AuthShell>
    );
  }

  if (step === 'totp' && totp) {
    return (
      <AuthShell title="Set up your authenticator" subtitle="Scan this with an authenticator app (like 1Password, Bitwarden, Google or Microsoft Authenticator).">
        <div className={styles.qr}><QRCodeSVG value={totp.authenticatorUri} size={184} marginSize={0} /></div>
        <p className="hint" style={{ textAlign: 'center' }}>Can't scan? Enter this key:</p>
        <p className={styles.key}>{totp.sharedKey}</p>
        <form onSubmit={e => { e.preventDefault(); void enroll(); }}>
          <div className="field">
            <label className="label" htmlFor="setup-code">The 6-digit code it shows</label>
            <input id="setup-code" className={`input ${styles.code}`} inputMode="numeric" autoComplete="one-time-code" maxLength={8}
              value={code} onChange={e => setCode(e.target.value)} autoFocus />
          </div>
          {error && <p className="error-text" role="alert">{error}</p>}
          <button type="submit" className="btn btn-primary btn-block" disabled={busy || code.replace(/\s/g, '').length < 6}>{busy ? 'Checking…' : 'Finish setup'}</button>
        </form>
        <div className={styles.links}><button type="button" className={styles.linkBtn} onClick={() => { setStep('choose'); setError(undefined); }}>Back</button></div>
      </AuthShell>
    );
  }

  return (
    <AuthShell title="Protect your journal" subtitle="Choose a second sign-in step. You can add more later in Settings.">
      <div className={styles.choices}>
        {passkeys.available && (
          <button type="button" className={styles.choice} onClick={() => void passkey()} disabled={busy}>
            <strong>Passkey <span className={styles.badge}>Recommended</span></strong>
            <span>Use this device's fingerprint, face or screen lock, or a security key. Fast, and can't be phished.</span>
          </button>
        )}
        <button type="button" className={styles.choice} onClick={() => void startTotp()} disabled={busy}>
          <strong>Authenticator app</strong>
          <span>Type a 6-digit code from an app on your phone.</span>
        </button>
      </div>
      {!passkeys.available && passkeys.problem && <p className="notice notice-warn" role="note">{passkeys.problem} Use an authenticator app for now; you can add a passkey later in Settings.</p>}
      {busy && <p className="muted" role="status"><span className="spinner" /> Working…</p>}
      {error && <p className="error-text" role="alert">{error}</p>}
      <div className={styles.links}><button type="button" className={styles.linkBtn} onClick={() => navigate('/login', { replace: true, state: state.connect && { connect: state.connect } })}>Cancel</button></div>
    </AuthShell>
  );
}
