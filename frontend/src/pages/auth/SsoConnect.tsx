import { useState } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { ssoApi } from '../../api/auth';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { usePageTitle } from '../../hooks/usePageTitle';
import { ssoAccount, type SignInState } from '../../utils/afterSignIn';
import AuthShell from './AuthShell';
import styles from './Auth.module.css';

/** After signing in to (or making) a journal account, having come from single sign-on: connect the two? Only on a yes. */
export default function SsoConnect() {
  usePageTitle('Journal');
  const { userName } = useAuth();
  const navigate = useNavigate();
  const state = useLocation().state as SignInState | null;
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();

  if (!state?.connect) return <Navigate to="/" replace />;
  const open = () => navigate(state.from ?? '/', { replace: true });

  const connect = async () => {
    setBusy(true);
    try { await ssoApi.linkPending(); open(); }
    catch (err) { setError(errorMessage(err, "The accounts couldn't be connected. You can try again under Settings → Security.")); setBusy(false); }
  };
  const skip = () => { void ssoApi.forgetPending().catch(() => undefined); open(); };

  return (
    <AuthShell title="Connect your accounts?">
      {error ? (
        <>
          <p className="error-text" role="alert">{error}</p>
          <button type="button" className="btn btn-primary btn-block" onClick={skip}>Open my journal</button>
        </>
      ) : (
        <>
          <p>Connect your {ssoAccount(state.connect)} to the journal account <strong>{userName}</strong>? Then you can log in with SSO. You can disconnect it any time in Settings → Security.</p>
          <div className={styles.choices}>
            <button type="button" className="btn btn-primary btn-block" onClick={() => void connect()} disabled={busy}>{busy ? 'Connecting…' : 'Connect'}</button>
            <button type="button" className="btn btn-block" onClick={skip} disabled={busy}>Not now</button>
          </div>
        </>
      )}
    </AuthShell>
  );
}
