import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { finishOnce } from '../../utils/ssoFinish';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { usePageTitle } from '../../hooks/usePageTitle';
import AuthShell from './AuthShell';

interface Problem { message: string; linking: boolean }

/**
 * Where the sign-in provider (e.g. Authelia) sends the browser back to, by way
 * of /api/auth/sso/callback. Finishes a sign-in (then opens the journal) or the
 * connecting of an account from Settings → Security (then goes back there).
 */
export default function SsoReturn() {
  usePageTitle('Journal');
  const { signedIn } = useAuth();
  const navigate = useNavigate();
  const visit = useLocation().key;
  const [problem, setProblem] = useState<Problem | null>(null);

  useEffect(() => {
    let live = true;
    finishOnce(visit).then(async r => {
      if (!live) return;
      if (r.mode === 'signin') {
        await signedIn(r.tokens);
        navigate('/', { replace: true });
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
