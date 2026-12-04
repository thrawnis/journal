import { useEffect, useSyncExternalStore } from 'react';
import { authApi } from '../api/auth';
import { passkeysSupported } from './webauthn';

/**
 * Whether passkeys can work at the address this page is open at, and if not,
 * why (in words the person, or the server's owner, can act on). The server
 * decides from APP_ORIGINS; the browser has to support passkeys too.
 * Fetched once per page load. Until it's known, passkeys are assumed to work.
 */
export interface PasskeyAvailability { available: boolean; problem?: string }

let state: PasskeyAvailability | null = null;
let started = false;
const listeners = new Set<() => void>();
const set = (s: PasskeyAvailability) => { state = s; listeners.forEach(l => l()); };

function load() {
  if (started) return;
  started = true;
  if (!passkeysSupported()) {
    set(typeof window !== 'undefined' && !window.isSecureContext
      ? { available: false, problem: 'Passkeys only work over HTTPS. Open this journal at its https:// address to use them.' }
      : { available: false, problem: "This browser can't use passkeys." });
    return;
  }
  authApi.config(window.location.origin)
    .then(c => set({ available: c.passkeysAvailable !== false, problem: c.passkeyProblem ?? undefined }))
    .catch(() => { started = false; });   // try again next time a page asks
}

export function usePasskeys(): PasskeyAvailability {
  useEffect(load, []);
  const s = useSyncExternalStore(l => { listeners.add(l); return () => { listeners.delete(l); }; }, () => state);
  return s ?? { available: passkeysSupported() };
}

/** For tests. */
export function resetPasskeyAvailability() { state = null; started = false; }
