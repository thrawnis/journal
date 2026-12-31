import { useEffect, useState, useSyncExternalStore } from 'react';
import { authApi } from '../api/auth';
import { errorMessage } from '../api/client';
import type { MfaStatus } from '../api/types';
import { reauthStore } from '../utils/reauth';
import { getPasskey, passkeyErrorMessage, passkeysSupported } from '../utils/webauthn';
import Modal from './Modal';

export default function ReauthHost() {
  const req = useSyncExternalStore(reauthStore.subscribe, reauthStore.get);
  return req ? <ReauthDialog key={req.id} reason={req.reason} /> : null;
}

function ReauthDialog({ reason }: { reason: string }) {
  const [status, setStatus] = useState<MfaStatus | null>(null);
  const [method, setMethod] = useState<'passkey' | 'totp' | 'password' | null>(null);
  const [value, setValue] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    authApi.mfaStatus().then(s => {
      setStatus(s);
      setMethod(s.passkeys.length && passkeysSupported() ? 'passkey' : s.totpEnrolled ? 'totp' : 'password');
    }).catch(() => setMethod('password'));
  }, []);

  const done = (t: string | null) => reauthStore.finish(t);

  const submit = async () => {
    setBusy(true); setError(undefined);
    try {
      if (method === 'passkey') {
        const options = await authApi.confirmPasskeyBegin();
        done(await authApi.confirmWithPasskey(await getPasskey(options)));
      } else if (method === 'totp') done(await authApi.confirmWithTotp(value.replace(/\s/g, '')));
      else done(await authApi.confirmWithPassword(value));
    } catch (err) {
      setError(method === 'passkey' ? passkeyErrorMessage(err) : errorMessage(err, "That didn't match. Please try again."));
      setValue('');
    } finally { setBusy(false); }
  };

  const others = (['passkey', 'totp', 'password'] as const).filter(m => m !== method && (
    m === 'password' || (m === 'totp' && status?.totpEnrolled) || (m === 'passkey' && !!status?.passkeys.length && passkeysSupported())));
  const names = { passkey: 'Use a passkey', totp: 'Use an authenticator code', password: 'Use your password' };

  return (
    <Modal title="Confirm it's you" onClose={() => done(null)}>
      <form onSubmit={e => { e.preventDefault(); void submit(); }}>
        <p>{reason}</p>
        {method === 'passkey' && <p className="muted">Your device will ask for your fingerprint, face or screen lock.</p>}
        {method === 'totp' && (
          <div className="field">
            <label className="label" htmlFor="reauth-code">Code from your authenticator app</label>
            <input id="reauth-code" className="input" inputMode="numeric" autoComplete="one-time-code" maxLength={8} autoFocus
              value={value} onChange={e => setValue(e.target.value)} />
          </div>
        )}
        {method === 'password' && (
          <div className="field">
            <label className="label" htmlFor="reauth-pw">Password</label>
            <input id="reauth-pw" className="input" type="password" autoComplete="current-password" autoFocus
              value={value} onChange={e => setValue(e.target.value)} />
          </div>
        )}
        {error && <p className="error-text" role="alert">{error}</p>}
        <div className="row" style={{ marginTop: 12 }}>
          <button type="submit" className="btn btn-primary" disabled={busy || !method || (method !== 'passkey' && !value)}>
            {busy ? 'Checking…' : method === 'passkey' ? 'Use passkey' : 'Confirm'}
          </button>
          <button type="button" className="btn btn-ghost" onClick={() => done(null)}>Cancel</button>
        </div>
        {others.length > 0 && (
          <div className="row" style={{ margin: '12px 0 0 -12px' }}>
            {others.map(m => <button key={m} type="button" className="btn btn-small btn-ghost" onClick={() => { setMethod(m); setValue(''); setError(undefined); }}>{names[m]}</button>)}
          </div>
        )}
      </form>
    </Modal>
  );
}
