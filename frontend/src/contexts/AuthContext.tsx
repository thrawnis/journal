import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { AuthCtx, type AuthState } from './auth';
import { isUnreachable, refreshTokens, setSignedOutHandler, setTokens, tokenExpiresAt, onTokens } from '../api/client';
import { authApi } from '../api/auth';
import { settingsApi } from '../api/journal';
import type { Settings, Tokens } from '../api/types';

import { unsaved } from '../utils/unsaved';
import { clearAskHistory } from '../utils/askStore';
import { photoCache } from '../utils/photoCache';
import { blurReveal } from '../utils/blur';
import { privateJournals } from '../utils/privateJournals';
import { dialogStore } from '../utils/dialogs';
import { reauthStore } from '../utils/reauth';

type Resumed = { status: 'signedIn'; settings: Settings | null } | { status: 'signedOut' | 'offline' };

/** Resumes the session from the refresh cookie, telling "signed out" apart from "the server can't be reached". */
async function resume(): Promise<Resumed> {
  try {
    await refreshTokens();
    return { status: 'signedIn', settings: await settingsApi.get().catch(() => null) };
  } catch (err) {
    return { status: isUnreachable(err) ? 'offline' : 'signedOut' };
  }
}

export function AuthProvider({ children }: { children: ReactNode }) {
  const [status, setStatus] = useState<AuthState['status']>('loading');
  const [user, setUser] = useState<{ userName: string; role: string } | null>(null);
  const [settings, setSettings] = useState<Settings | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);

  const dropSession = useCallback(() => {
    setTokens(null);
    setUser(null);
    setSettings(null);
    clearAskHistory();
    photoCache.clear();
    privateJournals.clear();
    blurReveal.hide();
    dialogStore.clearAll();
    reauthStore.finish(null);
    setStatus('signedOut');
  }, []);

  // Refresh a minute before the access token runs out, and whenever the tab comes back.
  // Without a connection, keep the session and try again shortly; sign out only when the server says no.
  const refreshFailed = useCallback((err: unknown) => {
    if (!isUnreachable(err)) { dropSession(); return; }
    if (timer.current) clearTimeout(timer.current);
    function again() {
      refreshTokens().catch(e => {
        if (isUnreachable(e)) timer.current = setTimeout(again, 30_000);
        else dropSession();
      });
    }
    timer.current = setTimeout(again, 30_000);
  }, [dropSession]);

  const schedule = useCallback(() => {
    if (timer.current) clearTimeout(timer.current);
    const ms = tokenExpiresAt() - Date.now() - 60_000;
    timer.current = setTimeout(() => { refreshTokens().catch(refreshFailed); }, Math.max(5_000, ms));
  }, [refreshFailed]);

  useEffect(() => onTokens(t => {
    if (t) { setUser({ userName: t.userName, role: t.role }); schedule(); }
  }), [schedule]);

  const signedIn = useCallback(async (t: Tokens) => {
    setTokens(t);
    try { setSettings(await settingsApi.get()); } catch { /* settings load again on the next page */ }
    setStatus('signedIn');
  }, []);

  // Start-up: resume the session from the refresh cookie. If the server can't be reached, say so (and offer to
  // try again) rather than showing the sign-in page.
  const alive = useRef(true);
  const apply = useCallback((r: Resumed) => {
    if (!alive.current) return;
    if (r.status === 'signedIn') setSettings(r.settings);
    setStatus(r.status);
  }, []);

  useEffect(() => {
    alive.current = true;
    setSignedOutHandler(() => dropSession());
    void resume().then(apply);
    return () => { alive.current = false; };
  }, [dropSession, apply]);

  const retry = useCallback(async () => { if (status === 'offline') apply(await resume()); }, [status, apply]);

  useEffect(() => {
    const onFocus = () => {
      if (status === 'signedIn' && tokenExpiresAt() - Date.now() < 2 * 60_000) refreshTokens().catch(refreshFailed);
    };
    document.addEventListener('visibilitychange', onFocus);
    window.addEventListener('focus', onFocus);
    return () => { document.removeEventListener('visibilitychange', onFocus); window.removeEventListener('focus', onFocus); };
  }, [status, refreshFailed]);

  const signOut = useCallback(async (everywhere = false) => {
    await unsaved.flushAll();
    try { await (everywhere ? authApi.logoutAll() : authApi.logout()); } catch { /* signed out locally regardless */ }
    dropSession();
  }, [dropSession]);

  const value = useMemo<AuthState>(() => ({
    status, userName: user?.userName ?? null, role: user?.role ?? null, settings,
    signedIn, signOut, dropSession, setSettings, retry,
  }), [status, user, settings, signedIn, signOut, dropSession, retry]);

  return <AuthCtx.Provider value={value}>{children}</AuthCtx.Provider>;
}
