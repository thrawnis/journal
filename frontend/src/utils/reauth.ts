/**
 * "Confirm it's you" before sensitive changes (security settings, deleting
 * the account). requestReauth() opens the dialog (ReauthHost) and resolves
 * with a short-lived single-use token, or null if cancelled.
 */
type Pending = { id: number; reason: string; resolve: (token: string | null) => void };
let current: Pending | null = null;
let nextId = 1;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

export const reauthStore = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => current,
  finish(token: string | null) { const c = current; current = null; emit(); c?.resolve(token); },
};

export function requestReauth(reason: string): Promise<string | null> {
  current?.resolve(null);
  return new Promise(resolve => { current = { id: nextId++, reason, resolve }; emit(); });
}
