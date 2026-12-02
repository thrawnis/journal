import { createContext, useContext } from 'react';
import type { Settings, Tokens } from '../api/types';

export interface AuthState {
  status: 'loading' | 'signedOut' | 'signedIn';
  userName: string | null;
  role: string | null;
  settings: Settings | null;
  /** Called with tokens from any sign-in path. */
  signedIn: (t: Tokens) => Promise<void>;
  signOut: (everywhere?: boolean) => Promise<void>;
  /** Forget the session locally (after the server already ended it). */
  dropSession: () => void;
  setSettings: (s: Settings) => void;
}

export const AuthCtx = createContext<AuthState | null>(null);

export function useAuth(): AuthState {
  const c = useContext(AuthCtx);
  if (!c) throw new Error('useAuth outside AuthProvider');
  return c;
}
