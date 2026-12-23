import { createContext, useContext } from 'react';
import type { Settings, Tokens } from '../api/types';

export interface AuthState {
  /** offline: the server couldn't be reached when the app started (see retry). locked: the app lock was on when it started. */
  status: 'loading' | 'signedOut' | 'signedIn' | 'offline' | 'locked';
  /** The app lock closed the app while it was open: the lock screen covers it, and the page underneath keeps its place. */
  locked: boolean;
  /** Locks the app now (open writing is saved first). */
  lock: () => Promise<void>;
  /** The lock screen got fresh tokens. */
  unlocked: (t: Tokens) => Promise<void>;
  userName: string | null;
  role: string | null;
  settings: Settings | null;
  /** Called with tokens from any sign-in path. */
  signedIn: (t: Tokens) => Promise<void>;
  signOut: (everywhere?: boolean) => Promise<void>;
  /** Forget the session locally (after the server already ended it). */
  dropSession: () => void;
  setSettings: (s: Settings) => void;
  /** After 'offline': try to reach the server again. */
  retry: () => Promise<void>;
}

export const AuthCtx = createContext<AuthState | null>(null);

export function useAuth(): AuthState {
  const c = useContext(AuthCtx);
  if (!c) throw new Error('useAuth outside AuthProvider');
  return c;
}
