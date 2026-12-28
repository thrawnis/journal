import api from '../api/client';

/**
 * Offline writing. What's being written is kept on this device, sealed with the account's drafts public key (from
 * the server): a fresh AES-256-GCM key per draft, wrapped with RSA-OAEP-SHA256, all in IndexedDB. This device can
 * write drafts but can't read them back; only the server can open them, when they're sent (`sync`), and it saves
 * them like any edit, never over a newer version. So a closed tab, a crash or a lost connection loses nothing,
 * and nobody holding the device can read what's waiting.
 *
 * The public key stays in memory while signed in. It's also kept on the device (so "Write while offline" works after
 * a restart without a connection) unless the app lock is on, and it's forgotten on signing out.
 */

export interface DraftInput {
  /** Stays the same while one piece of writing is edited (each save replaces it). */
  id: string;
  /** What the server saves it to: an entry id, a day's date (its first entry), or "new:2026-06-01" for a new entry. */
  key: string;
  /** The entry's period ("2026-06-01", "2026-06"…), so a draft whose entry was deleted can come back as a new one. */
  period: string;
  /** The version the writing started from (0 for new). */
  baseVersion: number;
  text: string;
  /** Words for where it goes ("Monday, June 1, 2026"), to show what's waiting. Dates only, never the writing. */
  label: string;
}

export interface StoredDraft extends Omit<DraftInput, 'text'> { keyId: string; savedAt: number; wrappedKey: string; iv: string; data: string }
interface StoredKey { keyId: string; publicKey: string; savedAt: number }
export interface DraftResult { id: string; status: 'saved' | 'unchanged' | 'new' | 'added' | 'history' | 'later' | 'unreadable'; label?: string | null }

const DB_NAME = 'journal-offline';
let dbPromise: Promise<IDBDatabase> | null = null;

function openDb(): Promise<IDBDatabase> {
  dbPromise ??= new Promise<IDBDatabase>((resolve, reject) => {
    const req = indexedDB.open(DB_NAME, 1);
    req.onupgradeneeded = () => {
      req.result.createObjectStore('drafts', { keyPath: 'id' });
      req.result.createObjectStore('keys', { keyPath: 'keyId' });
    };
    req.onsuccess = () => resolve(req.result);
    req.onerror = () => reject(req.error);
  }).catch(err => { dbPromise = null; throw err; });
  return dbPromise;
}

async function run<T>(store: 'drafts' | 'keys', mode: IDBTransactionMode, fn: (s: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await openDb();
  return new Promise<T>((resolve, reject) => {
    const tx = db.transaction(store, mode);
    const req = fn(tx.objectStore(store));
    tx.oncomplete = () => resolve(req.result);
    tx.onerror = () => reject(tx.error);
    tx.onabort = () => reject(tx.error);
  });
}

const b64 = (buf: ArrayBuffer | Uint8Array) => {
  const bytes = buf instanceof Uint8Array ? buf : new Uint8Array(buf);
  let s = '';
  for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return btoa(s);
};
const unb64 = (s: string) => Uint8Array.from(atob(s), c => c.charCodeAt(0));

const imported = new Map<string, Promise<CryptoKey>>();
function publicKeyOf(k: StoredKey): Promise<CryptoKey> {
  let p = imported.get(k.keyId);
  if (!p) {
    p = crypto.subtle.importKey('spki', unb64(k.publicKey), { name: 'RSA-OAEP', hash: 'SHA-256' }, false, ['encrypt']);
    imported.set(k.keyId, p);
  }
  return p;
}

/** Seals text so only the server can open it (what's bound in must match there: key id, where it goes, base version). */
export async function seal(k: StoredKey, d: Pick<DraftInput, 'key' | 'baseVersion' | 'text'>) {
  const aes = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, true, ['encrypt']);
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const bound = new TextEncoder().encode(`${k.keyId}|${d.key}|${d.baseVersion}`);
  const data = await crypto.subtle.encrypt({ name: 'AES-GCM', iv, additionalData: bound }, aes, new TextEncoder().encode(d.text));
  const wrapped = await crypto.subtle.encrypt({ name: 'RSA-OAEP' }, await publicKeyOf(k), await crypto.subtle.exportKey('raw', aes));
  return { wrappedKey: b64(wrapped), iv: b64(iv), data: b64(data) };
}

let current: StoredKey | null = null;
/** Drafts being written in this tab right now (their editor sends them itself). */
const live = new Set<string>();
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());
/** Writes are one after another, so a draft's newest text always lands last. */
let queue: Promise<unknown> = Promise.resolve();
const enqueue = <T>(fn: () => Promise<T>): Promise<T> => { const p = queue.then(fn, fn); queue = p.catch(() => undefined); return p; };

export const offlineDrafts = {
  available: () => typeof indexedDB !== 'undefined' && typeof crypto !== 'undefined' && !!crypto.subtle,
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  ready: () => current !== null,

  /** After signing in: the account's key, in memory, and on the device too when `persist` (app lock off). */
  async start(persist: boolean) {
    if (!offlineDrafts.available()) return;
    const r = await api.get<{ publicKey: string; keyId: string }>('/drafts/key');
    current = { keyId: r.data.keyId, publicKey: r.data.publicKey, savedAt: Date.now() };
    try {
      if (persist) await run('keys', 'readwrite', s => s.put(current!));
      else await run('keys', 'readwrite', s => s.clear());
    } catch { /* no storage: drafts just aren't kept */ }
    emit();
  },

  /** Signing out: forget the key (drafts already waiting stay, sealed, until this account signs in again). */
  async stop() {
    current = null;
    live.clear();
    try { if (offlineDrafts.available()) await run('keys', 'readwrite', s => s.clear()); } catch { /* nothing kept */ }
    emit();
  },

  /** The key kept on this device for writing after a restart without a connection, if any. */
  async deviceKey(): Promise<StoredKey | null> {
    if (current) return current;
    if (!offlineDrafts.available()) return null;
    try {
      const keys = await run<StoredKey[]>('keys', 'readonly', s => s.getAll() as IDBRequest<StoredKey[]>);
      return keys.sort((a, b) => b.savedAt - a.savedAt)[0] ?? null;
    } catch { return null; }
  },

  /** Keeps (or replaces) a draft, sealed. Does nothing without a key. */
  keep(d: DraftInput, opts: { live?: boolean } = {}): Promise<void> {
    if (opts.live !== false) live.add(d.id);
    return enqueue(async () => {
      const k = current ?? await offlineDrafts.deviceKey();
      if (!k || !offlineDrafts.available()) return;
      const sealed = await seal(k, d);
      const row: StoredDraft = { id: d.id, key: d.key, period: d.period, baseVersion: d.baseVersion, label: d.label, keyId: k.keyId, savedAt: Date.now(), ...sealed };
      await run('drafts', 'readwrite', s => s.put(row));
      emit();
    }).catch(() => undefined);
  },

  /** The writing reached the server: the draft isn't needed. */
  drop(id: string): Promise<void> {
    live.delete(id);
    return enqueue(async () => {
      if (!offlineDrafts.available()) return;
      await run('drafts', 'readwrite', s => s.delete(id));
      emit();
    }).catch(() => undefined);
  },

  /** No longer being written in this tab (it may still be waiting). */
  release(id: string) { live.delete(id); },

  /** Drafts waiting on this device (for `keyId`'s account, or all). */
  async waiting(keyId?: string): Promise<StoredDraft[]> {
    if (!offlineDrafts.available()) return [];
    try {
      const all = await run<StoredDraft[]>('drafts', 'readonly', s => s.getAll() as IDBRequest<StoredDraft[]>);
      return all.filter(d => !keyId || d.keyId === keyId).sort((a, b) => a.savedAt - b.savedAt);
    } catch { return []; }
  },

  /**
   * Sends this account's waiting drafts (not ones being written in this tab, nor ones touched in the last minute,
   * which another tab may still be sending itself) and removes the ones the server took. Returns what became of them.
   */
  async sync(now = Date.now()): Promise<DraftResult[]> {
    if (!current) return [];
    const keyId = current.keyId;
    const due = (await offlineDrafts.waiting(keyId)).filter(d => !live.has(d.id) && now - d.savedAt > 60_000).slice(0, 50);
    if (due.length === 0) return [];
    const r = await api.post<{ results: DraftResult[] }>('/drafts/sync', {
      drafts: due.map(d => ({ id: d.id, key: d.key, period: d.period, baseVersion: d.baseVersion, wrappedKey: d.wrappedKey, iv: d.iv, data: d.data, keyId: d.keyId })),
    });
    for (const res of r.data.results) if (res.status !== 'later') await offlineDrafts.drop(res.id);
    return r.data.results;
  },
};

/** What to tell the person after drafts were sent (null when there's nothing worth saying). */
export function syncMessage(results: DraftResult[]): string | null {
  const saved = results.filter(r => ['saved', 'new', 'added'].includes(r.status));
  const history = results.filter(r => r.status === 'history');
  const unreadable = results.filter(r => r.status === 'unreadable');
  const lines: string[] = [];
  if (saved.length) lines.push(`${saved.length === 1 ? 'Writing kept on this device was' : `${saved.length} pieces of writing kept on this device were`} saved to your journal.`);
  if (history.length) {
    lines.push(`${history.length === 1 ? 'One draft was' : `${history.length} drafts were`} written on an older version of ${history.length === 1 ? 'an entry' : 'entries'} that changed since (${history.map(h => h.label ?? 'an entry').join(', ')}). `
      + 'To keep a newer version safe, each draft was put in its entry\'s history (⋯ → History), where you can restore it.');
  }
  if (unreadable.length) lines.push(`${unreadable.length === 1 ? 'One draft' : `${unreadable.length} drafts`} couldn't be opened (made for another account or an old key) and ${unreadable.length === 1 ? 'was' : 'were'} removed.`);
  return lines.length ? lines.join('\n\n') : null;
}

export const newDraftId = () => (crypto.randomUUID?.() ?? `${Date.now()}-${Math.random().toString(36).slice(2)}`);

/** Bumped when drafts were saved to the journal, so the journal shows them (keys the feed). */
let syncedVersion = 0;
const syncedListeners = new Set<() => void>();
export const draftsSynced = {
  subscribe(l: () => void) { syncedListeners.add(l); return () => { syncedListeners.delete(l); }; },
  version: () => syncedVersion,
  bump() { syncedVersion++; syncedListeners.forEach(l => l()); },
};
