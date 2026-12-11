import { beforeEach, describe, expect, it, vi } from 'vitest';
import { aiApi } from '../api/journal';
import api from '../api/client';
import { coverageText } from '../utils/askText';

vi.mock('../api/client', () => ({ default: { post: vi.fn(), get: vi.fn(), delete: vi.fn(async () => ({})) } }));

const result = { answer: 'Done.', sources: [], from: null, to: null, method: 'keywords' };

describe('asking in the background', () => {
  beforeEach(() => { vi.clearAllMocks(); vi.useFakeTimers(); });

  it('starts the question, passes progress on, and returns the answer', async () => {
    vi.mocked(api.post).mockResolvedValueOnce({ data: { id: 'job1' } });
    vi.mocked(api.get)
      .mockResolvedValueOnce({ data: { state: 'working', stage: 'Reading your journal', done: 1, total: 3 } })
      .mockResolvedValueOnce({ data: { state: 'done', result } });
    const progress = vi.fn();
    const p = aiApi.ask('How was March?', [], { readAll: true, from: '2026-03-01', onProgress: progress });
    await vi.runAllTimersAsync();
    expect(await p).toEqual(result);
    expect(vi.mocked(api.post).mock.calls[0][1]).toMatchObject({ question: 'How was March?', readAll: true, from: '2026-03-01', to: null });
    expect(vi.mocked(api.get).mock.calls[0][0]).toBe('/ai/ask/job1');
    expect(progress).toHaveBeenCalledWith({ stage: 'Reading your journal', done: 1, total: 3 });
  });

  it("reports the server's error", async () => {
    vi.mocked(api.post).mockResolvedValueOnce({ data: { id: 'job2' } });
    vi.mocked(api.get).mockResolvedValueOnce({ data: { state: 'error', message: 'The AI model took too long to answer.' } });
    const p = aiApi.ask('q', []);
    const caught = p.then(() => new Error("resolved"), (e: Error) => e);
    await vi.runAllTimersAsync();
    expect((await caught).message).toBe('The AI model took too long to answer.');
  });

  it('stopping it stops it on the server too', async () => {
    vi.mocked(api.post).mockResolvedValueOnce({ data: { id: 'job3' } });
    const ctl = new AbortController();
    const p = aiApi.ask('q', [], { signal: ctl.signal });
    const caught = p.then(() => new Error("resolved"), (e: Error) => e);
    await vi.advanceTimersByTimeAsync(100);
    ctl.abort();
    expect((await caught).name).toBe('AbortError');
    expect(api.delete).toHaveBeenCalledWith('/ai/ask/job3');
    expect(api.get).not.toHaveBeenCalled();
  });
});

describe('what an answer rests on', () => {
  it('says how much was read', () => {
    expect(coverageText({ approach: 'lookup', read: 40, matched: 1400, parts: 2, summaries: false, ratings: false }))
      .toBe('Read the 40 best matches of 1,400 entries, in 2 parts.');
    expect(coverageText({ approach: 'all', read: 900, matched: 1400, parts: 40, summaries: true, ratings: false }))
      .toBe('Read the 900 most relevant of 1,400 entries (too many to read them all), in 40 parts, using entry summaries where there were any.');
    expect(coverageText({ approach: 'all', read: 1, matched: 1, parts: 1, summaries: false, ratings: false })).toBe('Read all 1 entry.');
  });
});
