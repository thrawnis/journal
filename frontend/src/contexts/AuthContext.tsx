import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { AuthCtx, type AuthState } from './auth';
import { refreshTokens, setSignedOutHandler, setTokens, tokenExpiresAt, onTokens } from '../api/client';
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
  const schedule = useCallback(() => {
    if (timer.current) clearTimeout(timer.current);
    const ms = tokenExpiresAt() - Date.now() - 60_000;
    timer.current = setTimeout(() => { refreshTokens().catch(() => dropSession()); }, Math.max(5_000, ms));
  }, [dropSession]);

  useEffect(() => onTokens(t => {
    if (t) { setUser({ userName: t.userName, role: t.role }); schedule(); }
  }), [schedule]);

  const signedIn = useCallback(async (t: Tokens) => {
    setTokens(t);
    try { setSettings(await settingsApi.get()); } catch { /* settings load again on the next page */ }
    setStatus('signedIn');
  }, []);

  useEffect(() => {
    setSignedOutHandler(() => dropSession());
    let canceled = false;
    refreshTokens()
      .then(async () => {
        const s = await settingsApi.get().catch(() => null);
        if (canceled) return;
        setSettings(s);
        setStatus('signedIn');
      })
      .catch(() => { if (!canceled) setStatus('signedOut'); });
    return () => { canceled = true; };
  }, [dropSession]);

  useEffect(() => {
    const onFocus = () => {
      if (status === 'signedIn' && tokenExpiresAt() - Date.now() < 2 * 60_000) refreshTokens().catch(() => dropSession());
    };
    document.addEventListener('visibilitychange', onFocus);
    window.addEventListener('focus', onFocus);
    return () => { document.removeEventListener('visibilitychange', onFocus); window.removeEventListener('focus', onFocus); };
  }, [status, dropSession]);

  const signOut = useCallback(async (everywhere = false) => {
    await unsaved.flushAll();
    try { await (everywhere ? authApi.logoutAll() : authApi.logout()); } catch { /* signed out locally regardless */ }
    dropSession();
  }, [dropSession]);

  const value = useMemo<AuthState>(() => ({
    status, userName: user?.userName ?? null, role: user?.role ?? null, settings,
    signedIn, signOut, dropSession, setSettings,
  }), [status, user, settings, signedIn, signOut, dropSession]);

  return <AuthCtx.Provider value={value}>{children}</AuthCtx.Provider>;
}
