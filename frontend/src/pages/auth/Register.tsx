import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate } from 'react-router-dom';
import { authApi } from '../../api/auth';
import { errorMessage } from '../../api/client';
import { detectTimeZone } from '../../utils/dates';
import { ssoAccount, type SignInState } from '../../utils/afterSignIn';
import AuthShell from './AuthShell';
import { MIN_PASSWORD, USERNAME, passwordProblem } from '../../utils/passwords';
import styles from './Auth.module.css';

export default function Register() {
  const navigate = useNavigate();
  const connect = (useLocation().state as SignInState | null)?.connect;
  const [open, setOpen] = useState<boolean | null>(null);
  const [userName, setUserName] = useState('');
  const [pw, setPw] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [touched, setTouched] = useState(false);

  useEffect(() => { authApi.config().then(c => setOpen(c.registrationOpen)).catch(() => setOpen(false)); }, []);

  const nameOk = USERNAME.test(userName.trim());
  const problem = passwordProblem(pw, confirm, userName.trim());

  const submit = async () => {
    setTouched(true);
    if (!nameOk || problem) return;
    setBusy(true); setError(undefined);
    try {
      const r = await authApi.register(userName.trim(), pw, detectTimeZone());
      navigate('/setup', { state: { userId: r.userId, from: '/', connect }, replace: true });
    } catch (err) {
      setError(errorMessage(err, "The account couldn't be created."));
    } finally { setBusy(false); }
  };

  if (open === false) {
    return (
      <AuthShell title="Journal">
        <p>New accounts can't be created on this server. Ask its owner for an account.</p>
        <p className={styles.foot}><Link to="/login">Back to sign in</Link></p>
      </AuthShell>
    );
  }

  return (
    <AuthShell title="Create your journal" subtitle="Your entries are encrypted, and only you can read them in the app.">
      {connect && <p className="notice" role="status">Once your account is made, you can connect your {ssoAccount(connect)} to it.</p>}
      <form onSubmit={e => { e.preventDefault(); void submit(); }} noValidate>
        <div className="field">
          <label className="label" htmlFor="r-user">Username</label>
          <input id="r-user" className="input" autoComplete="username" autoCapitalize="none" autoCorrect="off" spellCheck={false}
            value={userName} onChange={e => setUserName(e.target.value)} aria-invalid={touched && !nameOk} aria-describedby="r-user-hint" />
          <p id="r-user-hint" className={touched && !nameOk ? 'error-text' : 'hint'}>3–32 letters, numbers, dots, dashes or underscores. No email needed.</p>
        </div>
        <div className="field">
          <label className="label" htmlFor="r-pw">Password</label>
          <input id="r-pw" className="input" type="password" autoComplete="new-password" value={pw} onChange={e => setPw(e.target.value)} aria-describedby="r-pw-hint" />
          <p id="r-pw-hint" className="hint">At least {MIN_PASSWORD} characters.</p>
        </div>
        <div className="field">
          <label className="label" htmlFor="r-pw2">Password again</label>
          <input id="r-pw2" className="input" type="password" autoComplete="new-password" value={confirm} onChange={e => setConfirm(e.target.value)} />
        </div>
        {touched && problem && <p className="error-text" role="alert">{problem}</p>}
        {error && <p className="error-text" role="alert">{error}</p>}
        <p className="hint">There's no password reset by email. If you forget your password, the server's owner can reset it, but keep your recovery codes safe.</p>
        <button type="submit" className="btn btn-primary btn-block" style={{ marginTop: 12 }} disabled={busy || open === null}>{busy ? 'Creating…' : 'Continue'}</button>
      </form>
      <p className={styles.foot}>Already have an account? <Link to="/login" state={connect && { connect }}>Sign in</Link></p>
    </AuthShell>
  );
}
