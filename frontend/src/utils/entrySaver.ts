import type { Entry } from '../api/types';
import { normalizeMarkdown } from './markdown';

export type SaveState =
  | 'idle'      // nothing to save
  | 'pending'   // typed, waiting for a pause
  | 'saving'
  | 'saved'
  | 'offline'   // couldn't reach the server; retrying
  | 'error'     // the server refused (e.g. too long); not retrying
  | 'conflict'; // another device saved first; waiting for the person to choose

export interface SaveOutcome { status: 'saved' | 'unchanged'; entry: Entry | null }
export class ConflictError extends Error {
  readonly current: Entry | null;
  constructor(current: Entry | null) { super('conflict'); this.current = current; }
}
export class RefusedError extends Error {}

export interface SaverDeps {
  save: (content: string, baseVersion: number) => Promise<SaveOutcome>;
  onState?: (s: SaveState, detail?: string) => void;
  onSaved?: (entry: Entry | null) => void;
  onConflict?: (current: Entry | null, mine: string) => void;
  delayMs?: number;
  /** Longest a burst of typing can go unsaved. */
  maxWaitMs?: number;
  retryMs?: (attempt: number) => number;
  /** Keeps unsaved writing on the device (offline writing): `keep` a moment after typing, while it can't be sent, and when let go
   * unsaved; `clear` once the server has it all. */
  draft?: { keep: (content: string, baseVersion: number) => void; clear: () => void };
  /** How long after typing the draft is kept. */
  draftMs?: number;
}

/**
 * Autosave for one day. Saves after a pause in typing (and at least every few
 * seconds while typing continues), one request at a time, always with the
 * version it last saw so a different device's save is never silently
 * overwritten. Network failures retry with backoff; nothing is lost while the
 * page stays open.
 */
export class EntrySaver {
  private version: number;
  private savedText: string;
  private latest: string;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private draftTimer: ReturnType<typeof setTimeout> | null = null;
  private drafted = false;
  private firstPendingAt = 0;
  private inFlight: Promise<void> | null = null;
  private attempt = 0;
  private stateValue: SaveState = 'idle';
  private disposed = false;
  private readonly delay: number;
  private readonly maxWait: number;

  private readonly deps: SaverDeps;

  constructor(deps: SaverDeps, initial: { version: number; content: string }) {
    this.deps = deps;
    this.version = initial.version;
    this.savedText = normalizeMarkdown(initial.content);
    this.latest = this.savedText;
    this.delay = deps.delayMs ?? 900;
    this.maxWait = deps.maxWaitMs ?? 8000;
  }

  get state() { return this.stateValue; }
  get currentVersion() { return this.version; }
  /** The newest text it was given (saved or not). */
  get text() { return this.latest; }
  /** True while something typed hasn't reached the server. */
  get dirty() { return normalizeMarkdown(this.latest) !== this.savedText; }

  private set(s: SaveState, detail?: string) {
    this.stateValue = s;
    this.deps.onState?.(s, detail);
  }

  /** Call on every change. */
  update(content: string) {
    if (this.disposed) return;
    this.latest = content;
    if (this.stateValue === 'conflict') return;   // wait for the person to resolve it
    if (!this.dirty) {
      if (this.timer) { clearTimeout(this.timer); this.timer = null; }
      if (!this.inFlight && this.stateValue === 'pending') this.set('saved');
      return;
    }
    this.scheduleDraft();
    const now = Date.now();
    if (!this.timer) this.firstPendingAt = now;
    if (this.stateValue !== 'saving' && this.stateValue !== 'offline') this.set('pending');
    if (this.timer) clearTimeout(this.timer);
    const wait = Math.max(0, Math.min(this.delay, this.firstPendingAt + this.maxWait - now));
    this.timer = setTimeout(() => { this.timer = null; void this.flush(); }, wait);
  }

  /** Save now (on blur, navigation, page hide). Resolves when everything typed so far is saved or has failed. */
  async flush(): Promise<void> {
    if (this.timer) { clearTimeout(this.timer); this.timer = null; }
    while (this.inFlight) await this.inFlight;
    if (this.disposed || this.stateValue === 'conflict' || this.stateValue === 'error' || !this.dirty) return;
    this.inFlight = this.send().finally(() => { this.inFlight = null; });
    await this.inFlight;
  }

  private async send() {
    const text = normalizeMarkdown(this.latest);
    this.set('saving');
    try {
      const r = await this.deps.save(text, this.version);
      if (this.disposed) return;
      this.attempt = 0;
      this.savedText = r.entry ? normalizeMarkdown(r.entry.content) : text;
      if (r.entry) this.version = r.entry.version;
      this.deps.onSaved?.(r.entry);
      if (this.dirty) { this.set('pending'); this.schedule(0); }
      else { this.set('saved'); this.clearDraft(); }
    } catch (err) {
      if (this.disposed) return;
      if (err instanceof ConflictError) {
        this.keepDraft();   // until the person chooses
        this.set('conflict');
        this.deps.onConflict?.(err.current, this.latest);
      } else if (err instanceof RefusedError) {
        this.set('error', err.message);
      } else {
        this.attempt++;
        this.keepDraft();
        this.set('offline');
        this.schedule(this.deps.retryMs?.(this.attempt) ?? Math.min(30_000, 1000 * 2 ** Math.min(this.attempt, 5)));
      }
    }
  }

  private scheduleDraft() {
    if (!this.deps.draft) return;
    if (this.draftTimer) clearTimeout(this.draftTimer);
    this.draftTimer = setTimeout(() => { this.draftTimer = null; if (this.dirty) this.keepDraft(); }, this.deps.draftMs ?? 1500);
  }

  private keepDraft() {
    if (!this.deps.draft || this.disposed) return;
    this.drafted = true;
    this.deps.draft.keep(normalizeMarkdown(this.latest), this.version);
  }

  private clearDraft() {
    if (this.draftTimer) { clearTimeout(this.draftTimer); this.draftTimer = null; }
    if (!this.drafted || !this.deps.draft) return;
    this.drafted = false;
    this.deps.draft.clear();
  }

  private schedule(ms: number) {
    if (this.timer) clearTimeout(this.timer);
    this.timer = setTimeout(() => { this.timer = null; void this.flush(); }, ms);
  }

  /** Keep my text: save it over the other device's version. */
  keepMine(current: Entry | null) {
    this.version = current?.version ?? 0;
    this.savedText = current ? normalizeMarkdown(current.content) : '';
    this.set('pending');
    void this.flush();
  }

  /** Use the other device's version (mine is discarded; the server keeps earlier versions). */
  useTheirs(current: Entry | null) {
    this.version = current?.version ?? 0;
    this.savedText = current ? normalizeMarkdown(current.content) : '';
    this.latest = this.savedText;
    this.set('saved');
    this.clearDraft();
  }

  /** The server accepted a change made elsewhere on this page (tags, restore): adopt its version. */
  adopt(entry: Entry | null) {
    if (!entry) return;
    const wasDirty = this.dirty;
    this.version = entry.version;
    this.savedText = normalizeMarkdown(entry.content);
    if (!wasDirty) this.latest = this.savedText;
  }

  /** Try again after an error the server gave (e.g. after shortening the text). */
  retry() {
    if (this.stateValue === 'error') { this.set('pending'); void this.flush(); }
  }

  /** Done with (the editor closed). Writing not saved yet stays on the device as a draft. */
  dispose() {
    if (this.dirty && this.stateValue !== 'error') this.keepDraft();
    this.disposed = true;
    if (this.timer) clearTimeout(this.timer);
    if (this.draftTimer) clearTimeout(this.draftTimer);
  }
}
