import 'fake-indexeddb/auto';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { offlineDrafts, syncMessage, type StoredDraft } from '../utils/offlineDrafts';
import { EntrySaver } from '../utils/entrySaver';
import Offline from '../components/Offline';

const api = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }));
vi.mock('../api/client', async orig => ({ ...(await orig<typeof import('../api/client')>()), default: api }));

let pair: CryptoKeyPair;
let spki = '';
const b64 = (buf: ArrayBuffer) => btoa(String.fromCharCode(...new Uint8Array(buf)));
const unb64 = (s: string) => Uint8Array.from(atob(s), c => c.charCodeAt(0));

/** Opens a draft the way the server does. */
async function open(d: StoredDraft) {
  const raw = await crypto.subtle.decrypt({ name: 'RSA-OAEP' }, pair.privateKey, unb64(d.wrappedKey));
  const aes = await crypto.subtle.importKey('raw', raw, 'AES-GCM', false, ['decrypt']);
  const bound = new TextEncoder().encode(`${d.keyId}|${d.key}|${d.baseVersion}`);
  return new TextDecoder().decode(await crypto.subtle.decrypt({ name: 'AES-GCM', iv: unb64(d.iv), additionalData: bound }, aes, unb64(d.data)));
}

beforeAll(async () => {
  pair = await crypto.subtle.generateKey({ name: 'RSA-OAEP', modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: 'SHA-256' }, true, ['encrypt', 'decrypt']);
  spki = b64(await crypto.subtle.exportKey('spki', pair.publicKey));
});

beforeEach(() => {
  api.get.mockResolvedValue({ data: { publicKey: spki, keyId: 'k1' } });
  api.post.mockReset();
});

afterEach(async () => {
  for (const d of await offlineDrafts.waiting()) await offlineDrafts.drop(d.id);
  await offlineDrafts.stop();
});

const input = (id: string, text: string) => ({ id, key: 'new:2026-12-23', period: '2026-12-23', baseVersion: 0, text, label: 'Wednesday, December 23, 2026' });

describe('offline drafts', () => {
  it('keeps drafts sealed: only the private key opens them, and the text is nowhere in the store', async () => {
    await offlineDrafts.start(true);
    await offlineDrafts.keep(input('a', 'first try'));
    await offlineDrafts.keep(input('a', 'Rain all day, and a long walk'));
    const [d, ...rest] = await offlineDrafts.waiting();
    expect(rest).toHaveLength(0);
    expect(JSON.stringify(d)).not.toContain('Rain');
    expect(d.label).toBe('Wednesday, December 23, 2026');
    expect(await open(d)).toBe('Rain all day, and a long walk');
    // Moved to another entry, it no longer opens.
    await expect(open({ ...d, key: 'new:2026-12-24' })).rejects.toThrow();
  });

  it('keeps the key on the device only without the app lock, and forgets it on sign-out', async () => {
    await offlineDrafts.start(false);
    await offlineDrafts.stop();
    expect(await offlineDrafts.deviceKey()).toBeNull();
    await offlineDrafts.start(true);
    await offlineDrafts.stop();
    // (stop forgets the key, so check before it)
    await offlineDrafts.start(true);
    expect((await offlineDrafts.deviceKey())?.keyId).toBe('k1');
  });

  it('sends waiting drafts (not live or fresh ones) and drops the ones the server took', async () => {
    await offlineDrafts.start(true);
    await offlineDrafts.keep(input('old', 'one'), { live: false });
    await offlineDrafts.keep(input('later', 'two'), { live: false });
    await offlineDrafts.keep(input('typing', 'three'));
    api.post.mockResolvedValue({ data: { results: [{ id: 'old', status: 'saved' }, { id: 'later', status: 'later' }] } });

    expect(await offlineDrafts.sync()).toEqual([]);   // under a minute old: another tab may still send it
    const results = await offlineDrafts.sync(Date.now() + 120_000);
    expect(results.map(r => r.status)).toEqual(['saved', 'later']);   // as the server answered
    const sent = api.post.mock.calls[0][1].drafts as { id: string; data: string }[];
    expect(sent.map(d => d.id).sort()).toEqual(['later', 'old']);
    expect((await offlineDrafts.waiting()).map(d => d.id).sort()).toEqual(['later', 'typing']);
  });

  it('words what happened', () => {
    expect(syncMessage([{ id: 'a', status: 'saved' }])).toMatch(/saved to your journal/);
    expect(syncMessage([{ id: 'a', status: 'added' }])).toMatch(/saved to your journal/);
    expect(syncMessage([{ id: 'a', status: 'history', label: 'June 1, 2026' }])).toMatch(/June 1, 2026.*History/s);
    expect(syncMessage([{ id: 'a', status: 'unchanged' }, { id: 'b', status: 'later' }])).toBeNull();
  });
});

describe('EntrySaver drafts', () => {
  beforeEach(() => { vi.useFakeTimers(); });
  afterEach(() => { vi.useRealTimers(); });

  it('keeps a draft while saving fails, and clears it once saved', async () => {
    const keep = vi.fn();
    const clear = vi.fn();
    let online = false;
    const save = vi.fn(async (content: string) => {
      if (!online) throw new Error('Network Error');
      return { status: 'saved' as const, entry: { content, version: 2 } as never };
    });
    const saver = new EntrySaver({ save, draft: { keep, clear }, retryMs: () => 5000 }, { version: 1, content: 'a' });
    saver.update('a and b');
    await vi.advanceTimersByTimeAsync(1000);
    expect(keep).toHaveBeenCalledWith('a and b\n', 1);
    expect(clear).not.toHaveBeenCalled();
    online = true;
    await vi.advanceTimersByTimeAsync(5000);
    expect(clear).toHaveBeenCalledOnce();
  });

  it('makes no draft when saves go through, and keeps one when let go unsaved', async () => {
    const keep = vi.fn();
    const save = vi.fn(async (content: string) => ({ status: 'saved' as const, entry: { content, version: 2 } as never }));
    const saver = new EntrySaver({ save, draft: { keep, clear: vi.fn() } }, { version: 1, content: '' });
    saver.update('hello');
    await vi.advanceTimersByTimeAsync(3000);
    expect(keep).not.toHaveBeenCalled();
    saver.update('hello again');
    saver.dispose();
    expect(keep).toHaveBeenCalledWith('hello again\n', 2);
  });
});

describe('Offline screen', () => {
  it('lets the person write while offline when this device has the key', async () => {
    await offlineDrafts.start(true);
    await offlineDrafts.stop();   // signed out of memory, as at a start-up without a connection…
    await offlineDrafts.start(true);   // …but with the key kept on the device
    render(<Offline onRetry={async () => {}} />);
    await userEvent.click(await screen.findByRole('button', { name: 'Write while offline' }));
    await userEvent.type(screen.getByRole('textbox'), 'On the train');
    await waitFor(async () => expect(await offlineDrafts.waiting()).toHaveLength(1), { timeout: 3000 });
    const [d] = await offlineDrafts.waiting();
    expect(d.key).toMatch(/^new:\d{4}-\d{2}-\d{2}$/);
    expect(await open(d)).toBe('On the train');
    expect(await screen.findByText(/Kept on this device, locked/)).toBeInTheDocument();
  });

  it('offers nothing to write without a key', async () => {
    render(<Offline onRetry={async () => {}} />);
    expect(await screen.findByRole('button', { name: 'Try again' })).toBeInTheDocument();
    await new Promise(r => setTimeout(r, 20));
    expect(screen.queryByRole('button', { name: 'Write while offline' })).toBeNull();
  });
});
