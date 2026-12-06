import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import FeedCalendar from '../components/FeedCalendar';
import FeedPage from '../pages/Feed';
import { entriesApi } from '../api/journal';
import { makeEntry, renderApp } from '../test/render';
import type { CalendarMarks, SeenCard } from '../utils/feedCalendar';

vi.mock('../api/journal', () => ({
  journalsApi: { privateStatus: vi.fn(async () => ({ count: 0, shownUntil: null })), showPrivate: vi.fn(), hidePrivate: vi.fn(), setPrivate: vi.fn(), setReminder: vi.fn(), setDefault: vi.fn() },
  entriesApi: {
    feed: vi.fn(), stats: vi.fn(), onThisDay: vi.fn(), dates: vi.fn(), periodDates: vi.fn(),
    save: vi.fn(), remove: vi.fn(), setTags: vi.fn(), get: vi.fn(),
  },
  aiApi: { process: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
}));

const marks = (days: string[] = [], periods: [string, number][] = []): CalendarMarks =>
  ({ days: new Map(days.map(d => [d, 10])), periods: new Map(periods) });
const day = (date: string): SeenCard => ({ key: date, date, precision: 'day' });

function show(seen: SeenCard[], m = marks(), onPick = vi.fn()) {
  const utils = render(<FeedCalendar today="2026-12-04" weekStartsOn={0} seen={seen} marks={m} onPick={onPick} />);
  return { onPick, ...utils };
}

describe('FeedCalendar', () => {
  it('shows the month at the top of the screen, marking written days and the days on screen', () => {
    show([day('2019-06-12'), day('2019-06-10')], marks(['2019-06-10', '2019-06-12', '2019-06-20', '2019-07-01']));
    expect(screen.getByRole('button', { name: /June 2019/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /June 12, 2019, written, on screen/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /June 20, 2019, written$/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /June 11, 2019$/ })).toBeInTheDocument();
    expect(screen.getByText('3 days written')).toBeInTheDocument();
  });

  it('follows the feed, but arrows look elsewhere until the top card changes', async () => {
    const { rerender, onPick } = show([day('2019-06-12')]);
    await userEvent.click(screen.getByRole('button', { name: 'Previous month' }));
    expect(screen.getByRole('button', { name: /May 2019/ })).toBeInTheDocument();
    // The same card still at the top: the chosen month stays.
    rerender(<FeedCalendar today="2026-12-04" weekStartsOn={0} seen={[day('2019-06-12'), day('2019-06-11')]} marks={marks()} onPick={onPick} />);
    expect(screen.getByRole('button', { name: /May 2019/ })).toBeInTheDocument();
    // Scrolled on: back to following.
    rerender(<FeedCalendar today="2026-12-04" weekStartsOn={0} seen={[day('2019-05-02')]} marks={marks()} onPick={onPick} />);
    expect(screen.getByRole('button', { name: /May 2019/ })).toBeInTheDocument();
    rerender(<FeedCalendar today="2026-12-04" weekStartsOn={0} seen={[day('2018-12-31')]} marks={marks()} onPick={onPick} />);
    expect(screen.getByRole('button', { name: /December 2018/ })).toBeInTheDocument();
  });

  it('picks a day', async () => {
    const { onPick } = show([day('2019-06-12')]);
    await userEvent.click(screen.getByRole('button', { name: /June 3, 2019/ }));
    expect(onPick).toHaveBeenCalledWith('day', '2019-06-03');
  });

  it('says which months and years have entries of their own, and opens them', async () => {
    const { onPick } = show([day('2019-06-12')], marks([], [['2019-06', 2], ['2019', 1]]));
    expect(screen.getByRole('button', { name: /June 2019, 2 entries for the month/ })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /2 entries for June 2019/ }));
    expect(onPick).toHaveBeenLastCalledWith('month', '2019-06-01');
    await userEvent.click(screen.getByRole('button', { name: /1 entry for 2019/ }));
    expect(onPick).toHaveBeenLastCalledWith('year', '2019-01-01');
  });

  it('shows the whole year for a year entry, with the months that have writing', async () => {
    show([{ key: 'y1', date: '2019-01-01', precision: 'year' }, { key: 'm1', date: '2019-06-01', precision: 'month' }],
      marks(['2019-03-04', '2019-03-05'], [['2019', 1], ['2019-06', 1]]));
    expect(screen.getByText('2019').closest('div')).toHaveTextContent('1 entry for the year');
    expect(screen.getByRole('button', { name: 'March 2019, 2 days written' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'June 2019, 1 entry for the month, on screen' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'April 2019' })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /March 2019/ }));
    expect(screen.getByRole('button', { name: /March 4, 2019, written/ })).toBeInTheDocument();
    // The month's title goes back to the year.
    await userEvent.click(screen.getByRole('button', { name: /^March 2019/ }));
    expect(screen.getByRole('button', { name: 'Next year' })).toBeInTheDocument();
  });

  it('goes back to this month', async () => {
    show([day('2019-06-12')]);
    await userEvent.click(screen.getByRole('button', { name: 'This month' }));
    expect(screen.getByRole('button', { name: /December 2026/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'This month' })).not.toBeInTheDocument();
  });
});

describe('the feed on a large screen', () => {
  const realMatchMedia = window.matchMedia;
  const realRect = HTMLElement.prototype.getBoundingClientRect;

  beforeEach(() => {
    vi.clearAllMocks();
    window.matchMedia = vi.fn((q: string) => ({
      matches: q.includes('min-width'), media: q, addEventListener: vi.fn(), removeEventListener: vi.fn(),
    })) as unknown as typeof window.matchMedia;
    vi.stubGlobal('IntersectionObserver', class { observe() {} disconnect() {} });
    Object.defineProperty(window, 'innerHeight', { configurable: true, value: 800 });
    // Each card is 300px tall, one after another below the 56px top bar.
    HTMLElement.prototype.getBoundingClientRect = function (this: HTMLElement) {
      const cards = [...document.querySelectorAll('article[data-key]')];
      const i = cards.indexOf(this);
      const top = 60 + i * 300;
      return { top, bottom: top + 300, left: 0, right: 0, width: 0, height: 300, x: 0, y: top, toJSON: () => ({}) } as DOMRect;
    };
    vi.mocked(entriesApi.feed).mockResolvedValue({
      entries: [makeEntry('2026-12-03', 'Yesterday.'), makeEntry('2026-11-20', 'Earlier.'), makeEntry('2026-10-01', 'Long ago.')],
      nextBefore: null, hasMore: false,
    });
    vi.mocked(entriesApi.stats).mockResolvedValue({ entries: 3, words: 3, streak: 1, first: '2026-10-01' });
    vi.mocked(entriesApi.onThisDay).mockResolvedValue([]);
    vi.mocked(entriesApi.dates).mockResolvedValue([{ date: '2026-12-03', words: 1 }, { date: '2026-11-20', words: 1 }, { date: '2026-10-01', words: 1 }]);
    vi.mocked(entriesApi.periodDates).mockResolvedValue([{ period: '2026-11', precision: 'month', count: 1 }]);
  });
  afterEach(() => {
    window.matchMedia = realMatchMedia;
    HTMLElement.prototype.getBoundingClientRect = realRect;
    vi.unstubAllGlobals();
  });

  it('shows a calendar beside the feed that marks the days on screen', async () => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-04T12:00:00Z') });
    try {
      renderApp(<FeedPage />);
      const cal = await screen.findByRole('complementary', { name: 'Calendar' });
      // Today, yesterday and Nov 20 fit on screen; Oct 1 is below it.
      await waitFor(() => expect(within(cal).getByRole('button', { name: /December 3, 2026, written, on screen/ })).toBeInTheDocument());
      expect(within(cal).getByRole('button', { name: /December 4, 2026, on screen, today/ })).toBeInTheDocument();
      expect(entriesApi.periodDates).toHaveBeenCalled();

      await userEvent.click(within(cal).getByRole('button', { name: 'Previous month' }));
      expect(within(cal).getByRole('button', { name: /November 20, 2026, written, on screen/ })).toBeInTheDocument();
      expect(within(cal).getByRole('button', { name: /1 entry for November 2026/ })).toBeInTheDocument();
    } finally {
      vi.useRealTimers();
    }
  });
});
