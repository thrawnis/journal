import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest';
import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import FeedPage from '../pages/Feed';
import EntryPreview from '../components/EntryPreview';
import { entriesApi } from '../api/journal';
import type { Photo } from '../api/types';
import { makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  journalsApi: { privateStatus: vi.fn(async () => ({ count: 0, shownUntil: null })), showPrivate: vi.fn(), hidePrivate: vi.fn(), setPrivate: vi.fn(), setReminder: vi.fn(), setDefault: vi.fn() },
  entriesApi: {
    feed: vi.fn(), stats: vi.fn(), onThisDay: vi.fn(), dates: vi.fn(), periodDates: vi.fn(),
    save: vi.fn(), remove: vi.fn(), setTags: vi.fn(), get: vi.fn(),
  },
  aiApi: { process: vi.fn() },
  photosApi: { picture: vi.fn(async () => new Blob()) },
  tagsApi: { list: vi.fn(async () => []) },
}));

const observers: { cb: IntersectionObserverCallback; el?: Element }[] = [];

beforeEach(() => {
  vi.clearAllMocks();
  observers.length = 0;
  vi.stubGlobal('IntersectionObserver', class {
    cb: IntersectionObserverCallback;
    constructor(cb: IntersectionObserverCallback) { this.cb = cb; }
    observe(el: Element) { observers.push({ cb: this.cb, el }); }
    disconnect() { for (let i = observers.length - 1; i >= 0; i--) if (observers[i].cb === this.cb) observers.splice(i, 1); }
  });
  vi.mocked(entriesApi.stats).mockResolvedValue({ entries: 3, words: 3, streak: 0, first: null });
  vi.mocked(entriesApi.onThisDay).mockResolvedValue([]);
  vi.mocked(entriesApi.dates).mockResolvedValue([]);
  vi.mocked(entriesApi.feed).mockImplementation(async ({ before, after } = {}) => {
    if (after === '2019-06-10') return { entries: [makeEntry('2019-06-20', 'Later in June.')], hasMore: true, nextAfter: '2019-06-20~0~id-2019-06-20' };
    if (after) return { entries: [makeEntry('2026-12-01', 'Recently.')], hasMore: false, nextAfter: '2026-12-01~0~id-2026-12-01' };
    if (before === '2019-06-11') return { entries: [makeEntry('2019-06-02', 'Early June.')], hasMore: true, nextBefore: '2019-06-02~0~id-2019-06-02' };
    return { entries: [makeEntry('2026-12-01', 'Recently.')], hasMore: false, nextBefore: null };
  });
});
afterEach(() => vi.unstubAllGlobals());

/** Pretends the top of the feed scrolled into view. */
const reachTop = () => act(async () => {
  for (const o of [...observers]) o.cb([{ isIntersecting: true, target: o.el! } as IntersectionObserverEntry], {} as IntersectionObserver);
});

describe('opening the journal at a date', () => {
  it('shows the entries either side of the day, with a card for the day itself', async () => {
    renderApp(<FeedPage />, { path: '/?date=2019-06-10' });
    expect(await screen.findByText('Early June.')).toBeInTheDocument();
    expect(entriesApi.feed).toHaveBeenCalledWith(expect.objectContaining({ before: '2019-06-11' }));
    expect(entriesApi.feed).toHaveBeenCalledWith(expect.objectContaining({ after: '2019-06-10' }));
    expect(screen.getByText('Later in June.')).toBeInTheDocument();
    expect(screen.getByText(/From/)).toHaveTextContent('From Monday, June 10, 2019');
    // The day itself can be written in...
    expect(screen.getByRole('article', { name: 'Monday, June 10, 2019' })).toBeInTheDocument();
    // ...but today isn't shown until the newest entries are loaded.
    expect(screen.queryByText('Recently.')).not.toBeInTheDocument();
    expect(screen.queryByRole('article', { name: /December 2, 2026/ })).not.toBeInTheDocument();
  });

  it('loads newer entries on the way up, then today', async () => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-02T12:00:00Z') });
    try {
      renderApp(<FeedPage />, { path: '/?date=2019-06-10' });
      await screen.findByText('Early June.');
      await reachTop();
      expect(entriesApi.feed).toHaveBeenCalledWith(expect.objectContaining({ after: '2019-06-20~0~id-2019-06-20' }));
      expect(await screen.findByText('Recently.')).toBeInTheDocument();
      expect(screen.getByRole('article', { name: /December 2, 2026/ })).toBeInTheDocument();
      const names = screen.getAllByRole('article').map(a => a.getAttribute('aria-label'));
      expect(names.indexOf('Thursday, June 20, 2019')).toBeLessThan(names.indexOf('Monday, June 10, 2019'));
      expect(names.indexOf('Tuesday, December 1, 2026')).toBeLessThan(names.indexOf('Thursday, June 20, 2019'));
    } finally {
      vi.useRealTimers();
    }
  });

  it('opens at a month or a year too', async () => {
    renderApp(<FeedPage />, { path: '/?date=2019-06' });
    await waitFor(() => expect(entriesApi.feed).toHaveBeenCalledWith(expect.objectContaining({ before: '2019-06-02' })));
    expect(entriesApi.feed).toHaveBeenCalledWith(expect.objectContaining({ after: '2019-06-01' }));
    expect(await screen.findByText(/From/)).toHaveTextContent('From June 2019');
  });

  it('goes back to today', async () => {
    const { router } = renderApp(<FeedPage />, { path: '/?date=2019-06-10' });
    await screen.findByText('Early June.');
    await userEvent.click(screen.getByRole('button', { name: 'Back to today' }));
    expect(router.state.location.search).toBe('');
    expect(await screen.findByText('Recently.')).toBeInTheDocument();
  });

  it('"Go to a day" opens the journal at that day', async () => {
    const { router } = renderApp(<FeedPage />);
    await screen.findByText('Recently.');
    await userEvent.click(screen.getByRole('button', { name: 'Go to a day' }));
    const input = screen.getByLabelText('Date');
    await userEvent.clear(input);
    await userEvent.type(input, '2019-06-10');
    await userEvent.click(screen.getByRole('button', { name: 'Open' }));
    expect(router.state.location.search).toBe('?date=2019-06-10');
    expect(await screen.findByText('Early June.')).toBeInTheDocument();
  });

  it('ignores a date that is not one', async () => {
    renderApp(<FeedPage />, { path: '/?date=June' });
    expect(await screen.findByText('Recently.')).toBeInTheDocument();
    expect(screen.queryByText(/^From/)).not.toBeInTheDocument();
  });
});

describe('on this day', () => {
  it('lists other years by their summary, opens the whole entry to read, and goes to it in the journal, picked out', async () => {
    const user = userEvent.setup();
    const old = makeEntry('2019-06-02', 'A long day at the lake with everyone.', 1, { id: 'lake', summary: 'A day at the lake.' });
    vi.mocked(entriesApi.onThisDay).mockResolvedValue([old]);
    const scrolled = vi.fn();
    const was = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = function (this: Element) { scrolled(this.getAttribute('data-key')); };
    onTestFinished(() => { Element.prototype.scrollIntoView = was; });
    vi.mocked(entriesApi.feed).mockImplementation(async ({ before, after } = {}) => {
      if (after) return { entries: [], hasMore: false, nextAfter: null };
      if (before === '2019-06-03') return { entries: [old, makeEntry('2019-06-02', 'Another that day.', 1, { id: 'other' })], hasMore: false, nextBefore: null };
      return { entries: [makeEntry('2026-12-01', 'Recently.')], hasMore: false, nextBefore: null };
    });
    const { router } = renderApp(<FeedPage />);
    const aside = await screen.findByRole('complementary', { name: 'On this day' });
    await user.click(await within(aside).findByRole('button', { name: /2019 — A day at the lake\./ }));
    // Read right here: the journal stays where it was.
    const dialog = screen.getByRole('dialog', { name: 'Sunday, June 2, 2019' });
    expect(within(dialog).getByText('A long day at the lake with everyone.')).toBeInTheDocument();
    expect(router.state.location.search).toBe('');
    await user.click(within(dialog).getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await user.click(within(aside).getByRole('button', { name: /A day at the lake/ }));
    const go = screen.getByRole('link', { name: 'Go to this day' });
    expect(go).toHaveAttribute('href', '/?date=2019-06-02&entry=lake');
    await user.click(go);
    await waitFor(() => expect(router.state.location.search).toBe('?date=2019-06-02&entry=lake'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    await waitFor(() => expect(scrolled).toHaveBeenCalledWith('lake'));
    expect(document.querySelector('article[data-key="lake"]')).toHaveAttribute('data-jumped');
    expect(screen.getByText('A long day at the lake with everyone.')).toBeInTheDocument();
  });

  it('keeps blurred writing hidden in the dialog, and only shows photos', async () => {
    const user = userEvent.setup();
    renderApp(<EntryPreview entry={makeEntry('2019-06-02', 'We met ||Robin|| by the lake.', 1, { photos: [{ id: 'p1', width: 4, height: 3 } as Photo] })} onClose={() => undefined} />);
    const dialog = screen.getByRole('dialog');
    expect(dialog).toHaveTextContent(/We met .+ by the lake\./);
    expect(dialog).not.toHaveTextContent('Robin');
    await user.click(within(dialog).getByRole('button', { name: 'Photo 1 of 1' }));
    expect(screen.getByRole('dialog', { name: 'Photo' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Remove/ })).not.toBeInTheDocument();
  });
});
