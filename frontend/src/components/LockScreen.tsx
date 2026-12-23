import { useEffect, useState } from 'react';
import { authApi } from '../api/auth';
import { errorMessage } from '../api/client';
import { useAuth } from '../contexts/auth';
import { getPasskey, passkeyErrorMessage, passkeysSupported } from '../utils/webauthn';
import AuthShell from '../pages/auth/AuthShell';
import styles from './LockScreen.module.css';

type Method = 'passkey' | 'totp' | 'password';
const names: Record<Method, string> = { passkey: 'Use a passkey', totp: 'Use an authenticator code', password: 'Use your password' };

/**
 * The app lock: covers everything until the person confirms it's them (passkey, authenticator code or password).
 * Still signed in underneath; "Sign out" ends this sign-in instead.
 */
export default function LockScreen() {
  const { unlocked, signOut } = useAuth();
  const [who, setWho] = useState<{ userName: string; passkey: boolean; totp: boolean } | null>(null);
  const [method, setMethod] = useState<Method | null>(null);
  const [value, setValue] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    authApi.unlockMethods().then(w => {
      setWho(w);
      setMethod(w.passkey && passkeysSupported() ? 'passkey' : w.totp ? 'totp' : 'password');
    }).catch(err => {
      // The sign-in ended elsewhere meanwhile: there's nothing left to unlock.
      if ((err as { response?: { status?: number } })?.response?.status === 401) void signOut();
      else { setMethod('password'); setError(errorMessage(err, "Can't reach the server. Check your connection.")); }
    });
  }, [signOut]);

  const submit = async () => {
    if (!method) return;
    setBusy(true); setError(undefined);
    try {
      const t = method === 'passkey'
        ? await authApi.unlock({ assertionResponseJson: await getPasskey(await authApi.unlockPasskeyBegin()) })
        : await authApi.unlock(method === 'totp' ? { totpCode: value.replace(/\s/g, '') } : { password: value });
      await unlocked(t);
    } catch (err) {
      setError(method === 'passkey' ? passkeyErrorMessage(err) : errorMessage(err, "That didn't match. Please try again."));
      setValue('');
      setBusy(false);
    }
  };

  const others = (['passkey', 'totp', 'password'] as const).filter(m => m !== method &&
    (m === 'password' || (m === 'totp' && who?.totp) || (m === 'passkey' && who?.passkey && passkeysSupported())));

  return (
    <div className={styles.cover} role="dialog" aria-modal="true" aria-label="Journal is locked">
      <AuthShell title="Journal is locked" subtitle={who ? `Signed in as ${who.userName}. Confirm it's you to open it.` : "Confirm it's you to open it."}>
        <form onSubmit={e => { e.preventDefault(); void submit(); }}>
          {method === 'passkey' && <p className="muted">Your device will ask for your fingerprint, face or screen lock.</p>}
          {method === 'totp' && (
            <div className="field">
              <label className="label" htmlFor="unlock-code">Code from your authenticator app</label>
              <input id="unlock-code" className="input" inputMode="numeric" autoComplete="one-time-code" maxLength={8} autoFocus
                value={value} onChange={e => setValue(e.target.value)} />
            </div>
          )}
          {method === 'password' && (
            <div className="field">
              <label className="label" htmlFor="unlock-pw">Password</label>
              <input id="unlock-pw" className="input" type="password" autoComplete="current-password" autoFocus
                value={value} onChange={e => setValue(e.target.value)} />
            </div>
          )}
          {error && <p className="error-text" role="alert">{error}</p>}
          <button type="submit" className="btn btn-primary btn-block" disabled={busy || !method || (method !== 'passkey' && !value)}>
            {busy ? 'Checking…' : method === 'passkey' ? 'Unlock with passkey' : 'Unlock'}
          </button>
        </form>
        <div className={styles.links}>
          {others.map(m => <button key={m} type="button" className="btn btn-small btn-ghost" onClick={() => { setMethod(m); setValue(''); setError(undefined); }}>{names[m]}</button>)}
          <button type="button" className="btn btn-small btn-ghost" onClick={() => void signOut()}>Sign out</button>
        </div>
      </AuthShell>
    </div>
  );
}
