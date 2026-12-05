import { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { remindersApi } from '../api/journal';
import { errorMessage } from '../api/client';
import { usePageTitle } from '../hooks/usePageTitle';
import AuthShell from './auth/AuthShell';

/**
 * Opened from the "turn reminders off" link in a reminder email. Works
 * without signing in. Turning off takes a click (not just opening the page),
 * so mail scanners that open links can't switch reminders off by accident.
 */
export default function RemindersOff() {
  usePageTitle('Journal');
  const [params] = useSearchParams();
  const u = params.get('u') ?? '';
  const t = params.get('t') ?? '';
  const [state, setState] = useState<'ask' | 'busy' | 'done'>('ask');
  const [error, setError] = useState<string>();

  const turnOff = async () => {
    setState('busy'); setError(undefined);
    try {
      await remindersApi.unsubscribe(u, t);
      setState('done');
    } catch (err) {
      setError(errorMessage(err, "Reminders couldn't be turned off. Try again, or turn them off in Settings."));
      setState('ask');
    }
  };

  if (!u || !t) {
    return (
      <AuthShell title="Reminder emails">
        <p>This link is incomplete. You can turn reminders off in <Link to="/settings/reminders">Settings</Link>.</p>
      </AuthShell>
    );
  }
  return (
    <AuthShell title="Reminder emails">
      {state === 'done' ? (
        <>
          <p role="status">Reminder emails are off. You can turn them back on any time in Settings.</p>
          <Link className="btn" to="/settings/reminders">Open Settings</Link>
        </>
      ) : (
        <>
          <p>Stop getting emails when you haven't written about the day before?</p>
          <button type="button" className="btn btn-primary" disabled={state === 'busy'} onClick={() => void turnOff()}>Turn reminders off</button>
          {error && <p className="error-text" role="alert">{error}</p>}
        </>
      )}
    </AuthShell>
  );
}
