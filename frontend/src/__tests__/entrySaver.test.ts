import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ConflictError, EntrySaver, RefusedError, type SaveOutcome, type SaveState } from '../utils/entrySaver';
import type { Entry } from '../api/types';

const entry = (content: string, version: number): Entry => ({
  id: 'e', date: '2026-12-02', content, version, wordCount: 1, createdAt: '', updatedAt: '', tags: [],
  summary: null, aiStale: false, aiProcessedAt: null, aiError: null, starred: false, mood: null, precision: 'day', period: '2026-12-02', title: null,
});

/** A fake server that remembers versions like the real one. */
function server(initial = { content: '', version: 0 }) {
  const state = { ...initial };
  const calls: { content: string; base: number }[] = [];
  let fail: Error | null = null;
  let hold: Promise<void> | null = null;
  const save = vi.fn(async (content: string, base: number): Promise<SaveOutcome> => {
    calls.push({ content, base });
    if (hold) await hold;
    if (fail) { const f = fail; fail = null; throw f; }
    if (base !== state.version) throw new ConflictError(entry(state.content, state.version));
    if (content === state.content) return { status: 'unchanged', entry: entry(state.content, state.version) };
    state.content = content; state.version++;
    return { status: 'saved', entry: entry(content, state.version) };
  });
  return {
    save, calls, state,
    failNext: (e: Error) => { fail = e; },
    holdNext: () => { let release!: () => void; hold = new Promise(r => { release = () => { hold = null; r(); }; }); return release; },
    otherDevice: (content: string) => { state.content = content; state.version++; },
  };
}

describe('EntrySaver', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });

  it('saves after a pause in typing, once', async () => {
    const s = server();
    const states: SaveState[] = [];
    const saver = new EntrySaver({ save: s.save, onState: st => states.push(st), delayMs: 500 }, { version: 0, content: '' });
    saver.update('H'); saver.update('He'); saver.update('Hello');
    expect(saver.dirty).toBe(true);
    await vi.advanceTimersByTimeAsync(400);
    expect(s.save).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(200);
    expect(s.calls).toEqual([{ content: 'Hello\n', base: 0 }]);
    expect(saver.state).toBe('saved');
    expect(saver.dirty).toBe(false);
    expect(saver.currentVersion).toBe(1);
    expect(states).toEqual(['pending', 'pending', 'pending', 'saving', 'saved']);
  });

  it('still saves regularly during long bursts of typing', async () => {
    const s = server();
    const saver = new EntrySaver({ save: s.save, delayMs: 1000, maxWaitMs: 3000 }, { version: 0, content: '' });
    let text = '';
    for (let i = 0; i < 40; i++) { text += 'a'; saver.update(text); await vi.advanceTimersByTimeAsync(200); }
    expect(s.calls.length).toBeGreaterThanOrEqual(2);
    await vi.advanceTimersByTimeAsync(1100);
    expect(s.state.content).toBe(text + '\n');
  });

  it('sends one request at a time, then the latest text', async () => {
    const s = server();
    const saver = new EntrySaver({ save: s.save, delayMs: 100 }, { version: 0, content: '' });
    const release = s.holdNext();
    saver.update('one');
    await vi.advanceTimersByTimeAsync(150);
    expect(s.calls).toHaveLength(1);
    saver.update('one two');
    saver.update('one two three');
    await vi.advanceTimersByTimeAsync(500);
    expect(s.calls).toHaveLength(1);   // still waiting for the first
    release();
    await vi.advanceTimersByTimeAsync(10);
    expect(s.calls.map(c => [c.content, c.base])).toEqual([['one\n', 0], ['one two three\n', 1]]);
    expect(saver.state).toBe('saved');
  });

  it('does nothing when the text only differs in whitespace the server would trim', async () => {
    const s = server({ content: 'Hi\n', version: 3 });
    const saver = new EntrySaver({ save: s.save, delayMs: 100 }, { version: 3, content: 'Hi\n' });
    saver.update('Hi\n\n\n');
    await vi.advanceTimersByTimeAsync(500);
    expect(s.save).not.toHaveBeenCalled();
    expect(saver.dirty).toBe(false);
  });

  it('typing back to the saved text cancels the pending save', async () => {
    const s = server({ content: 'Hi\n', version: 1 });
    const saver = new EntrySaver({ save: s.save, delayMs: 300 }, { version: 1, content: 'Hi\n' });
    saver.update('Hi!');
    saver.update('Hi');
    await vi.advanceTimersByTimeAsync(1000);
    expect(s.save).not.toHaveBeenCalled();
    expect(saver.state).toBe('saved');
  });

  it('flush() saves immediately', async () => {
    const s = server();
    const saver = new EntrySaver({ save: s.save, delayMs: 10_000 }, { version: 0, content: '' });
    saver.update('now');
    await saver.flush();
    expect(s.state.content).toBe('now\n');
  });

  it('keeps retrying while offline, without losing text', async () => {
    const s = server();
    const states: SaveState[] = [];
    const saver = new EntrySaver({ save: s.save, onState: st => states.push(st), delayMs: 100, retryMs: () => 1000 }, { version: 0, content: '' });
    s.failNext(new Error('Network Error'));
    saver.update('important');
    await vi.advanceTimersByTimeAsync(150);
    expect(saver.state).toBe('offline');
    expect(saver.dirty).toBe(true);
    saver.update('important words');   // typing continues while offline
    await vi.advanceTimersByTimeAsync(1100);
    expect(s.state.content).toBe('important words\n');
    expect(saver.state).toBe('saved');
    expect(states).toContain('offline');
  });

  it('stops on a refusal and can be retried', async () => {
    const s = server();
    const saver = new EntrySaver({ save: s.save, delayMs: 100 }, { version: 0, content: '' });
    s.failNext(new RefusedError('Entries can be at most 1,000,000 characters.'));
    saver.update('x');
    await vi.advanceTimersByTimeAsync(150);
    expect(saver.state).toBe('error');
    await vi.advanceTimersByTimeAsync(60_000);
    expect(s.calls).toHaveLength(1);
    saver.retry();
    await vi.advanceTimersByTimeAsync(10);
    expect(saver.state).toBe('saved');
  });

  it('never overwrites another device: conflicts wait for a choice', async () => {
    const s = server({ content: 'start\n', version: 1 });
    const onConflict = vi.fn();
    const saver = new EntrySaver({ save: s.save, onConflict, delayMs: 100 }, { version: 1, content: 'start\n' });
    s.otherDevice('from my phone\n');
    saver.update('from my laptop');
    await vi.advanceTimersByTimeAsync(150);
    expect(saver.state).toBe('conflict');
    expect(onConflict).toHaveBeenCalledWith(expect.objectContaining({ content: 'from my phone\n', version: 2 }), 'from my laptop');
    expect(s.state.content).toBe('from my phone\n');
    // Further typing is held, not sent.
    saver.update('from my laptop, more');
    await vi.advanceTimersByTimeAsync(1000);
    expect(s.calls).toHaveLength(1);
    // Keep mine: saved on top of the other version.
    saver.keepMine(onConflict.mock.calls[0][0]);
    await vi.advanceTimersByTimeAsync(10);
    expect(s.state).toEqual({ content: 'from my laptop, more\n', version: 3 });
    expect(saver.state).toBe('saved');
  });

  it('can take the other device\'s version instead', async () => {
    const s = server({ content: 'a\n', version: 1 });
    const saver = new EntrySaver({ save: s.save, delayMs: 100 }, { version: 1, content: 'a\n' });
    s.otherDevice('b\n');
    saver.update('c');
    await vi.advanceTimersByTimeAsync(150);
    saver.useTheirs(entry('b\n', 2));
    expect(saver.dirty).toBe(false);
    expect(saver.state).toBe('saved');
    saver.update('b and more');
    await vi.advanceTimersByTimeAsync(150);
    expect(s.state).toEqual({ content: 'b and more\n', version: 3 });
  });

  it('adopts versions from other changes on the page (tags, restores)', async () => {
    const s = server({ content: 'x\n', version: 1 });
    const saver = new EntrySaver({ save: s.save, delayMs: 100 }, { version: 1, content: 'x\n' });
    s.otherDevice('x\n');   // e.g. a restore bumped the version
    saver.adopt(entry('x\n', 2));
    saver.update('x y');
    await vi.advanceTimersByTimeAsync(150);
    expect(s.state).toEqual({ content: 'x y\n', version: 3 });
  });

  it('stops after dispose', async () => {
    const s = server();
    const saver = new EntrySaver({ save: s.save, delayMs: 100 }, { version: 0, content: '' });
    saver.update('bye');
    saver.dispose();
    await vi.advanceTimersByTimeAsync(500);
    expect(s.save).not.toHaveBeenCalled();
  });
});
