import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import type { Entry } from '../api/types';
import FeedPage from '../pages/Feed';
import Layout from '../components/Layout';
import Day from '../pages/Day';
import Periods from '../pages/Periods';
import FeedCalendar from '../components/FeedCalendar';
import { buildFeed } from '../utils/feed';
import { moodStore } from '../utils/moodStore';
import { compareNewestFirst, entryName, labelOf, parseAnchor, periodKey, validPeriod } from '../utils/period';
import { precisionPatch, reviewKey, rowProblem, toImportFile, type ReviewDay } from '../utils/importReview';
import { fakeAuth, makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  journalsApi: { privateStatus: vi.fn(async () => ({ count: 0, shownUntil: null })), showPrivate: vi.fn(), hidePrivate: vi.fn(), setPrivate: vi.fn(), setReminder: vi.fn(), setDefault: vi.fn() },
  entriesApi: {
    feed: vi.fn(), stats: vi.fn(), onThisDay: vi.fn(), dates: vi.fn(), periodDates: vi.fn(), periods: vi.fn(),
    save: vi.fn(), remove: vi.fn(), setTags: vi.fn(), get: vi.fn(), create: vi.fn(), day: vi.fn(), setPeriod: vi.fn(),
    backlinks: vi.fn(async () => []), mood: vi.fn(), moods: vi.fn(async () => []), star: vi.fn(),
  },
  aiApi: { process: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
}));

const range = (start: string, end: string, patch: Partial<Entry> = {}) =>
  makeEntry(start, 'Trip.', 1, { id: `r-${start}`, precision: 'range', period: `${start}/${end}`, title: null, ...patch });

beforeEach(() => {
  vi.clearAllMocks();
  moodStore.clear();
  vi.stubGlobal('IntersectionObserver', class { observe() {} disconnect() {} });
  vi.mocked(entriesApi.stats).mockResolvedValue({ entries: 0, words: 0, streak: 0, first: null });
  vi.mocked(entriesApi.onThisDay).mockResolvedValue([]);
  vi.mocked(entriesApi.dates).mockResolvedValue([]);
  vi.mocked(entriesApi.periodDates).mockResolvedValue([]);
});
afterEach(() => vi.unstubAllGlobals());

describe('ranges and dates', () => {
  it('names, orders and reads ranges', () => {
    const r = range('2026-06-01', '2026-06-05');
    expect(labelOf(r)).toMatch(/June 1.*5, 2026/);
    expect(labelOf(range('2025-12-28', '2026-01-03'))).toMatch(/December 28, 2025.*January 3, 2026/);
    expect(entryName({ ...r, title: 'Coast' })).toBe('Coast');
    expect(periodKey('range', '2026-06-01', '2026-06-05')).toBe('2026-06-01/2026-06-05');
    expect(parseAnchor('2026-06-01/2026-06-05')).toEqual({ precision: 'range', start: '2026-06-01', end: '2026-06-05' });
    expect(parseAnchor('2026-06-05/2026-06-01')).toBeNull();
    expect(validPeriod('range', '2026-06-01', '2026-06-01')).toBe(false);
    expect(validPeriod('range', '2026-06-01', '2026-06-02')).toBe(true);

    // At the same first day: the day's entries, then ranges, then the month.
    const month = makeEntry('2026-06-01', 'M', 1, { id: 'm', precision: 'month', period: '2026-06' });
    const day = makeEntry('2026-06-01', 'D');
    expect([month, r, day].sort(compareNewestFirst).map(e => e.precision)).toEqual(['day', 'range', 'month']);
  });

  it('keeps a day\'s entries apart in the feed; the first keeps the date as its key and carries the rating', () => {
    const first = makeEntry('2026-06-02', 'Morning', 1, { id: 'a', createdAt: '2026-06-02T08:00:00Z' });
    const second = makeEntry('2026-06-02', 'Evening', 1, { id: 'b', createdAt: '2026-06-02T20:00:00Z' });
    const items = buildFeed([first, second, range('2026-06-01', '2026-06-05')], '2026-06-02', true);
    const rows = items.filter(i => i.kind === 'entry');
    expect(rows.map(i => i.key)).toEqual(['b', '2026-06-02', 'r-2026-06-01']);
    expect(rows.map(i => i.kind === 'entry' && i.firstOfDay)).toEqual([false, true, false]);
  });

  it('the calendar shades a range across its days and links to it', async () => {
    const onPick = vi.fn();
    renderApp(<FeedCalendar today="2026-06-20" weekStartsOn={0} seen={[]} onPick={onPick}
      marks={{ days: new Map(), periods: new Map([['2026-06-03/2026-06-05', 1]]) }} />);
    expect(screen.getByRole('button', { name: /June 4, 2026, in a range/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Saturday, June 6, 2026$/ })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /1 entry for June 3.*5, 2026/ }));
    expect(onPick).toHaveBeenCalledWith('range', '2026-06-03', '2026-06-05');
  });
});

describe('making entries', () => {
  it('makes a range with a title from the Ranges, months & years page', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.periods).mockResolvedValue([]);
    vi.mocked(entriesApi.create).mockImplementation(async (period, title) => range('2026-06-01', '2026-06-05', { period, title, content: '' }));
    renderApp(<Periods />);
    await user.click(await screen.findByRole('button', { name: /New entry/ }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByLabelText('A range of days')).toBeChecked();
    await user.clear(within(dialog).getByLabelText('First day'));
    await user.type(within(dialog).getByLabelText('First day'), '2026-06-05');
    await user.type(within(dialog).getByLabelText('Last day'), '2026-06-01');
    await user.click(within(dialog).getByRole('button', { name: 'Create' }));
    expect(within(dialog).getByRole('alert')).toHaveTextContent('The last day must come after the first.');
    await user.clear(within(dialog).getByLabelText('First day'));
    await user.type(within(dialog).getByLabelText('First day'), '2026-06-01');
    await user.clear(within(dialog).getByLabelText('Last day'));
    await user.type(within(dialog).getByLabelText('Last day'), '2026-06-05');
    await user.type(within(dialog).getByLabelText('Title (optional)'), 'Coast');
    await user.click(within(dialog).getByRole('button', { name: 'Create' }));
    expect(entriesApi.create).toHaveBeenCalledWith('2026-06-01/2026-06-05', 'Coast', undefined);
    expect(await screen.findByRole('heading', { name: 'Coast' })).toBeInTheDocument();
  });

  const withLayout = (path = '/') => renderApp(
    <Routes><Route element={<Layout />}><Route path="/" element={<FeedPage />} /><Route path="/periods" element={<Periods />} /><Route path="*" element={<p>elsewhere</p>} /></Route></Routes>,
    { path });

  it('the top bar\'s "+" opens a day\'s new entry ready to write', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.feed).mockResolvedValue({ entries: [], hasMore: false });
    vi.mocked(entriesApi.create).mockResolvedValue(makeEntry('2026-06-02', '', 0, { id: 'new' }));
    const { router } = withLayout();
    // The feed itself no longer has its own button.
    expect(screen.getAllByRole('button', { name: 'New entry' })).toHaveLength(1);
    await user.click(within(screen.getAllByRole('banner')[0]).getByRole('button', { name: 'New entry' }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByLabelText('A day')).toBeChecked();
    expect(within(dialog).queryByLabelText('Title (optional)')).not.toBeInTheDocument();   // days have no title
    await user.clear(within(dialog).getByLabelText('Date'));
    await user.type(within(dialog).getByLabelText('Date'), '2026-06-02');
    await user.click(within(dialog).getByRole('button', { name: 'Create' }));
    expect(entriesApi.create).toHaveBeenCalledWith('2026-06-02', '', undefined);
    await waitFor(() => expect(router.state.location.pathname + router.state.location.search).toBe('/day/2026-06-02?edit=new'));
  });

  it('the top bar has icons for Ask AI and Search (Settings is in the account menu), and the app\'s name leads home', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.periods).mockResolvedValue([]);
    const { router } = withLayout('/periods');
    const bar = within(screen.getByRole('banner'));
    expect(bar.queryByRole('link', { name: 'Journal' })).not.toBeInTheDocument();
    const names = bar.getAllByRole('link').map(l => l.getAttribute('aria-label'));
    expect(names).toEqual(['Journal home', 'Ask AI', 'Search']);
    expect(bar.getByRole('button', { name: /Account/i })).toBeInTheDocument();
    // The phone tab bar has no Settings either: it's in the account menu.
    const tabbar = screen.getAllByRole('navigation', { name: 'Main' }).at(-1)!;
    expect(within(tabbar).getAllByRole('link').map(l => l.textContent)).toEqual(['Journal', 'Search', 'Ask AI']);
    await user.click(bar.getByRole('link', { name: 'Search' }));
    expect(router.state.location.pathname).toBe('/search');
    await user.click(bar.getByRole('link', { name: 'Journal home' }));
    expect(router.state.location.pathname).toBe('/');
  });
});

describe('a day with several entries', () => {
  const page = (path: string, settings = {}) => renderApp(<Routes><Route path="/day/:date" element={<Day />} /></Routes>, { path, auth: fakeAuth({}, settings) });

  it('shows other years as their AI summary, opening the whole entry to read', async () => {
    vi.mocked(entriesApi.day).mockResolvedValue([makeEntry('2026-06-02', 'Today.')]);
    vi.mocked(entriesApi.onThisDay).mockResolvedValue([
      makeEntry('2024-06-02', 'A long day at the lake with everyone, swimming and then a fire.', 1, { id: 'e1', summary: 'A day at the lake.' }),
      makeEntry('2023-06-02', '**Rain** all day.', 1, { id: 'e2' }),
    ]);
    page('/day/2026-06-02');
    const others = await screen.findByRole('region', { name: 'This date in other years' });
    const links = await within(others).findAllByRole('button');
    expect(links[0]).toHaveTextContent('A day at the lake.');
    expect(links[0]).not.toHaveTextContent('swimming');
    // No summary yet: the start of the text, without the Markdown.
    expect(links[1]).toHaveTextContent('Rain all day.');
    await userEvent.click(links[0]);
    const dialog = screen.getByRole('dialog', { name: 'Sunday, June 2, 2024' });
    expect(dialog).toHaveTextContent('swimming and then a fire');
    expect(within(dialog).getByRole('link', { name: 'Go to this day' })).toHaveAttribute('href', '/?date=2024-06-02&entry=e1');
  });

  it('from before a day had one, are listed oldest first with a way to combine them, and the day is rated once', async () => {
    const a = makeEntry('2026-06-02', 'Morning walk.', 1, { id: 'a' });
    const b = makeEntry('2026-06-02', 'Evening call.', 1, { id: 'b' });
    vi.mocked(entriesApi.day).mockResolvedValue([a, b]);
    page('/day/2026-06-02', { moodEnabled: true });
    const cards = await screen.findAllByRole('article');
    expect(cards.map(c => c.textContent)).toEqual([expect.stringContaining('Morning walk.'), expect.stringContaining('Evening call.')]);
    expect(screen.getAllByRole('group', { name: /How was/ })).toHaveLength(1);
    expect(within(cards[0]).getByRole('group', { name: /How was/ })).toBeInTheDocument();
    // The date is given once: the second entry has a small "Another entry" heading instead.
    expect(within(cards[0]).getByRole('heading').textContent).not.toMatch(/Another entry/);
    expect(within(cards[1]).getByRole('heading')).toHaveTextContent(/^Another entry · Tuesday, June 2/);

    expect(screen.queryByRole('button', { name: /Add another entry/ })).not.toBeInTheDocument();
    expect(within(cards[1]).getByRole('link', { name: 'Combine them' })).toHaveAttribute('href', '/combine');
    expect(screen.getAllByRole('link', { name: 'Combine them' })).toHaveLength(1);
  });

  it('deleting one entry keeps the others', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.day).mockResolvedValue([makeEntry('2026-06-02', 'One.', 1, { id: 'a' }), makeEntry('2026-06-02', 'Two.', 1, { id: 'b' })]);
    vi.mocked(entriesApi.remove).mockResolvedValue({} as never);
    page('/day/2026-06-02');
    const cards = await screen.findAllByRole('article');
    await user.click(within(cards[1]).getByRole('button', { name: 'More for this entry' }));
    await user.click(screen.getByRole('menuitem', { name: /Delete this entry/ }));
    await user.click(screen.getByRole('button', { name: 'Delete' }));
    expect(entriesApi.remove).toHaveBeenCalledWith('b');
    await waitFor(() => expect(screen.getAllByRole('article')).toHaveLength(1));
    expect(screen.getByText('One.')).toBeInTheDocument();
  });

  it('an empty day invites writing, and its first entry is saved by date', async () => {
    vi.mocked(entriesApi.day).mockResolvedValue([]);
    page('/day/2026-06-02');
    expect(await screen.findByRole('button', { name: /Nothing written yet/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Add another entry/ })).not.toBeInTheDocument();
  });
});

describe('import review with ranges', () => {
  const row = (over: Partial<ReviewDay> = {}): ReviewDay => ({ key: 1, date: '2026-06-01', end: '', precision: 'day', title: '', content: 'Hi', tags: '', journals: '', include: true, note: null, ...over });

  it('turns rows into ranges and back, and imports them as ranges', () => {
    expect(precisionPatch(row(), 'range')).toMatchObject({ precision: 'range', date: '2026-06-01', end: '2026-06-02' });
    expect(precisionPatch(row({ precision: 'month', date: '2026-02-01' }), 'range')).toMatchObject({ date: '2026-02-01', end: '2026-02-28' });
    expect(precisionPatch(row({ precision: 'year', date: '2026-01-01' }), 'range')).toMatchObject({ date: '2026-01-01', end: '2026-12-31' });
    expect(precisionPatch(row({ precision: 'range', end: '2026-06-09', title: 'Trip' }), 'day')).toMatchObject({ precision: 'day', end: '', content: '**Trip**\n\nHi' });
    expect(rowProblem(row({ precision: 'range', end: '2026-05-30' }))).toMatch(/last must come after the first/);
    const r = row({ precision: 'range', end: '2026-06-05', title: 'Coast' });
    expect(rowProblem(r)).toBeUndefined();
    expect(reviewKey(r)).toBe('2026-06-01/2026-06-05|coast');
  });

  it('keeps two rows for the same day as two entries', async () => {
    const file = toImportFile([row({ key: 1, content: 'A' }), row({ key: 2, content: 'B' }), row({ key: 3, precision: 'range', end: '2026-06-05' })]);
    const json = JSON.parse(await file.text());
    expect(json.entries.map((e: { date: string }) => e.date)).toEqual(['2026-06-01', '2026-06-01', '2026-06-01/2026-06-05']);
  });
});
