import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { authApi, goTo, ssoApi, type LoginResult, type MfaMethods } from '../../api/auth';
import { errorMessage } from '../../api/client';
import type { Tokens } from '../../api/types';
import { useAuth } from '../../contexts/auth';
import { getPasskey, passkeyErrorMessage } from '../../utils/webauthn';
import { usePasskeys } from '../../utils/passkeyAvailability';
import { afterSignIn, ssoAccount, type SignInState } from '../../utils/afterSignIn';
import AuthShell from './AuthShell';
import styles from './Auth.module.css';

const isTokens = (r: LoginResult): r is Tokens => 'accessToken' in r;

export default function Login() {
  const { signedIn } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const state = location.state as SignInState | null;
  const connect = state?.connect;
  const [userName, setUserName] = useState('');
  const [password, setPassword] = useState('');
  const [remember, setRemember] = useState(true);
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [mfa, setMfa] = useState<{ userId: string; methods: MfaMethods } | null>(null);
  const [registrationOpen, setRegistrationOpen] = useState(false);
  const [sso, setSso] = useState(false);
  // Which ways to sign in are on offer is known once the server has answered (so buttons don't move under a tap).
  const [loaded, setLoaded] = useState(false);
  const [passwordChosen, setPasswordChosen] = useState(false);
  const notice = state?.notice;
  const passkeys = usePasskeys();

  useEffect(() => { authApi.config().then(c => { setRegistrationOpen(c.registrationOpen); setSso(!!c.sso && !connect); }).catch(() => undefined).finally(() => setLoaded(true)); }, [connect]);

  const done = async (t: Tokens) => { await signedIn(t); const next = afterSignIn(state); navigate(next.to, { replace: true, state: next.state }); };

  const submit = async () => {
    setBusy(true); setError(undefined);
    try {
      const r = await authApi.login(userName.trim(), password, remember);
      if (isTokens(r)) await done(r);
      else if ('requiresMfa' in r) setMfa({ userId: r.userId, methods: r.methods });
      else navigate('/setup', { state: { userId: r.userId, from: state?.from, connect } });
    } catch (err) {
      setError(errorMessage(err, "Couldn't sign in."));
    } finally { setBusy(false); }
  };

  const passkeySignIn = async () => {
    setBusy(true); setError(undefined);
    try {
      const options = await authApi.passkeySigninBegin(remember);
      await done(await authApi.passkeySigninComplete(await getPasskey(options)));
    } catch (err) {
      setError(passkeyErrorMessage(err));
    } finally { setBusy(false); }
  };

  const ssoSignIn = async () => {
    setBusy(true); setError(undefined);
    try {
      goTo.url(await ssoApi.begin(remember));
    } catch (err) {
      setError(errorMessage(err, "Single sign-on couldn't be started."));
      setBusy(false);
    }
  };

  if (mfa) return <SecondStep userId={mfa.userId} methods={mfa.methods} onDone={done} onBack={() => { setMfa(null); setPassword(''); }} />;

  const otherWays = sso || passkeys.available;
  const passwordForm = passwordChosen || !otherWays;   // the only way in: no button to press first
  const rememberMe = (
    <label className="check">
      <input type="checkbox" checked={remember} onChange={e => setRemember(e.target.checked)} />
      <span>Keep me signed in on this device</span>
    </label>
  );
  const problem = error && <p className="error-text" role="alert">{error}</p>;

  return (
    <AuthShell title="Journal">
      {notice && <p className="notice" role="status">{notice}</p>}
      {connect && <p className="notice" role="status">Log in to your journal account. You can then connect your {ssoAccount(connect)} to it.</p>}
      {!loaded ? null : passwordForm ? (
        <form onSubmit={e => { e.preventDefault(); void submit(); }}>
          <div className="field">
            <label className="label" htmlFor="user">Username</label>
            <input id="user" className="input" autoComplete="username" autoCapitalize="none" autoCorrect="off" spellCheck={false} autoFocus={passwordChosen}
              value={userName} onChange={e => setUserName(e.target.value)} required />
          </div>
          <div className="field">
            <label className="label" htmlFor="pw">Password</label>
            <input id="pw" className="input" type="password" autoComplete="current-password" value={password} onChange={e => setPassword(e.target.value)} required />
          </div>
          {rememberMe}
          {problem}
          <button type="submit" className="btn btn-primary btn-block" style={{ marginTop: 12 }} disabled={busy || !userName || !password}>
            {busy ? 'Logging in…' : 'Login'}
          </button>
          {otherWays && (
            <div className={styles.links}>
              <button type="button" className={styles.linkBtn} disabled={busy}
                onClick={() => { setPasswordChosen(false); setPassword(''); setError(undefined); }}>Other ways to log in</button>
            </div>
          )}
        </form>
      ) : (
        <>
          <div className={styles.choices} role="group" aria-label="Log in with">
            {sso && <button type="button" className="btn btn-primary btn-block" onClick={() => void ssoSignIn()} disabled={busy}>SSO</button>}
            {passkeys.available && <button type="button" className={`btn btn-block ${sso ? '' : 'btn-primary'}`} onClick={() => void passkeySignIn()} disabled={busy}>Passkey</button>}
            <button type="button" className="btn btn-block" onClick={() => { setPasswordChosen(true); setError(undefined); }} disabled={busy}>Password</button>
          </div>
          <div style={{ marginTop: 12 }}>{rememberMe}</div>
          {problem}
        </>
      )}
      {loaded && !passkeys.available && passkeys.problem && <p className="hint" role="note">{passkeys.problem}</p>}
      {registrationOpen && <p className={styles.foot}>New here? <Link to="/register" state={connect && { connect }}>Create an account</Link></p>}
    </AuthShell>
  );
}

export function SecondStep({ userId, methods, onDone, onBack }: { userId: string; methods: MfaMethods; onDone: (t: Tokens) => Promise<void>; onBack: () => void }) {
  const passkeys = usePasskeys();
  const canPasskey = methods.passkey && passkeys.available;
  const [method, setMethod] = useState<'passkey' | 'totp' | 'recovery'>(canPasskey ? 'passkey' : methods.totp ? 'totp' : 'recovery');
  const [code, setCode] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const startPasskey = async () => {
    setBusy(true); setError(undefined);
    try {
      const options = await authApi.passkeyLoginBegin(userId);
      await onDone(await authApi.passkeyLoginComplete(userId, await getPasskey(options)));
    } catch (err) { setError(passkeyErrorMessage(err)); } finally { setBusy(false); }
  };

  const submitCode = async () => {
    setBusy(true); setError(undefined);
    try {
      const c = code.trim();
      await onDone(method === 'totp' ? await authApi.totpVerify(userId, c.replace(/\s/g, '')) : await authApi.recoveryVerify(userId, c));
    } catch (err) {
      setError(errorMessage(err, "That code didn't work."));
      setCode('');
    } finally { setBusy(false); }
  };

  return (
    <AuthShell title="One more step" subtitle="Confirm it's you with your second sign-in step.">
      {method === 'passkey' ? (
        <>
          <p>Use the passkey on this device (fingerprint, face or screen lock) or a security key.</p>
          <button type="button" className="btn btn-primary btn-block" onClick={() => void startPasskey()} disabled={busy}>{busy ? 'Waiting for passkey…' : 'Use passkey'}</button>
        </>
      ) : (
        <form onSubmit={e => { e.preventDefault(); void submitCode(); }}>
          <div className="field">
            <label className="label" htmlFor="code">{method === 'totp' ? '6-digit code from your authenticator app' : 'Recovery code'}</label>
            <input id="code" className={`input ${method === 'totp' ? styles.code : ''}`} autoFocus value={code} onChange={e => setCode(e.target.value)}
              inputMode={method === 'totp' ? 'numeric' : 'text'} autoComplete="one-time-code" autoCapitalize="none" maxLength={method === 'totp' ? 8 : 32} />
          </div>
          <button type="submit" className="btn btn-primary btn-block" disabled={busy || !code.trim()}>{busy ? 'Checking…' : 'Continue'}</button>
        </form>
      )}
      {error && <p className="error-text" role="alert">{error}</p>}
      <div className={styles.links}>
        {method !== 'passkey' && canPasskey && <button type="button" className={styles.linkBtn} onClick={() => { setMethod('passkey'); setError(undefined); }}>Use a passkey instead</button>}
        {method !== 'totp' && methods.totp && <button type="button" className={styles.linkBtn} onClick={() => { setMethod('totp'); setCode(''); setError(undefined); }}>Use your authenticator app</button>}
        {method !== 'recovery' && <button type="button" className={styles.linkBtn} onClick={() => { setMethod('recovery'); setCode(''); setError(undefined); }}>Use a recovery code</button>}
        <button type="button" className={styles.linkBtn} onClick={onBack}>Back</button>
      </div>
    </AuthShell>
  );
}
