/** Every day being edited registers here, so sign-out, page hide and tab close can save or warn first. */
export interface Flushable { readonly dirty: boolean; readonly state: string; flush(): Promise<void> }

const items = new Set<Flushable>();

export const unsaved = {
  add(f: Flushable) { items.add(f); return () => { items.delete(f); }; },
  any: () => [...items].some(f => f.dirty || f.state === 'saving'),
  flushAll: () => Promise.all([...items].map(f => f.flush().catch(() => undefined))).then(() => undefined),
  /** For tests. */
  clear: () => items.clear(),
};

let installed = false;
export function installUnloadGuard() {
  if (installed || typeof window === 'undefined') return;
  installed = true;
  window.addEventListener('beforeunload', e => { if (unsaved.any()) e.preventDefault(); });
  document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') void unsaved.flushAll(); });
  window.addEventListener('pagehide', () => { void unsaved.flushAll(); });
}
