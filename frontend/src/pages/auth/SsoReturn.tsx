import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { authApi, ssoApi } from '../../api/auth';
import { ssoAccount, type ConnectSso } from '../../utils/afterSignIn';
import { finishOnce } from '../../utils/ssoFinish';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { usePageTitle } from '../../hooks/usePageTitle';
import AuthShell from './AuthShell';
import styles from './Auth.module.css';

interface Problem { message: string; linking: boolean }

/**
 * Where the sign-in provider (e.g. Authelia) sends the browser back to, by way
 * of /api/auth/sso/callback. Finishes a sign-in (then opens the journal) or the
 * connecting of an account from Settings → Security (then goes back there).
 * When no journal account is connected to the provider account, the person
 * chooses: log in to theirs, or make one. Neither happens by itself.
 */
export default function SsoReturn() {
  usePageTitle('Journal');
  const { signedIn } = useAuth();
  const navigate = useNavigate();
  const visit = useLocation().key;
  const [problem, setProblem] = useState<Problem | null>(null);
  const [unlinked, setUnlinked] = useState<{ connect: ConnectSso; canRegister: boolean } | null>(null);

  useEffect(() => {
    let live = true;
    finishOnce(visit).then(async r => {
      if (!live) return;
      if (r.mode === 'signin') {
        await signedIn(r.tokens);
        navigate('/', { replace: true });
      } else if (r.mode === 'unlinked') {
        const canRegister = await authApi.config().then(c => c.registrationOpen).catch(() => false);
        if (live) setUnlinked({ connect: { provider: r.provider, account: r.account }, canRegister });
      } else {
        navigate('/settings/security', { replace: true, state: { notice: 'Single sign-on is connected. You can now sign in with it.' } });
      }
    }).catch(err => {
      if (!live) return;
      const data = (err as { response?: { data?: { mode?: string } } })?.response?.data;
      setProblem({ message: errorMessage(err, 'Single sign-on didn’t finish. Try again.'), linking: data?.mode === 'link' });
    });
    return () => { live = false; };
  }, [visit, signedIn, navigate]);

  if (unlinked) {
    const { connect, canRegister } = unlinked;
    const go = (to: string) => navigate(to, { replace: true, state: { connect } });
    const cancel = () => { void ssoApi.forgetPending().catch(() => undefined); navigate('/login', { replace: true }); };
    return (
      <AuthShell title="Not connected yet">
        <p>Your {ssoAccount(connect)} isn't connected to a journal account. {canRegister
          ? 'Do you already have one?'
          : "Log in to your journal account to connect it. New accounts can't be created on this server; ask its owner if you need one."}</p>
        <div className={styles.choices}>
          <button type="button" className="btn btn-primary btn-block" onClick={() => go('/login')}>Log in to my journal account</button>
          {canRegister && <button type="button" className="btn btn-block" onClick={() => go('/register')}>Create a new account</button>}
        </div>
        <div className={styles.links}><button type="button" className={styles.linkBtn} onClick={cancel}>Cancel</button></div>
      </AuthShell>
    );
  }

  return (
    <AuthShell title="Single sign-on">
      {!problem ? <p role="status">Finishing sign-in…</p> : (
        <>
          <p className="error-text" role="alert">{problem.message}</p>
          {problem.linking
            ? <Link className="btn" to="/settings/security">Back to Settings</Link>
            : <Link className="btn" to="/login">Back to sign-in</Link>}
        </>
      )}
    </AuthShell>
  );
}
