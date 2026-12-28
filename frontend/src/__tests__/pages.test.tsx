import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import Ask from '../pages/Ask';
import Search from '../pages/Search';
import AiSection from '../pages/settings/AiSection';
import AppearanceSection from '../pages/settings/AppearanceSection';
import { applyAppearance } from '../utils/appearance';
import Import from '../pages/Import';
import TransferSection from '../pages/settings/TransferSection';
import RecoveryCodes from '../components/RecoveryCodes';
import { aiApi, entriesApi, searchApi, settingsApi, transferApi } from '../api/journal';
import Periods from '../pages/Periods';
import { fakeAuth, httpError, makeEntry, renderApp } from '../test/render';
import { clearAskHistory } from '../utils/askStore';
import { confirmDialog } from '../utils/dialogs';

vi.mock('../api/journal', () => ({
  journalsApi: { privateStatus: vi.fn(async () => ({ count: 0, shownUntil: null })), showPrivate: vi.fn(), hidePrivate: vi.fn(), setPrivate: vi.fn(), setReminder: vi.fn(), setDefault: vi.fn() },
  aiApi: { ask: vi.fn(), retry: vi.fn(), status: vi.fn(async () => ({ serverConfigured: true, semanticSearch: true, enabled: false, entries: 10, processed: 4, failed: 0 })), deleteData: vi.fn() },
  searchApi: { search: vi.fn(), saved: vi.fn(async () => []), setSaved: vi.fn() },
  settingsApi: { update: vi.fn() },
  tagsApi: { list: vi.fn(async () => [{ id: 7, name: 'travel', count: 3, aiCount: 0 }]) },
  transferApi: { export: vi.fn(), import: vi.fn(), template: vi.fn(), parse: vi.fn(), aiStart: vi.fn(), aiStatus: vi.fn(), aiCancel: vi.fn(async () => undefined) },
  entriesApi: { periods: vi.fn(), create: vi.fn(), save: vi.fn(), setPeriod: vi.fn() },
}));

beforeEach(() => { vi.clearAllMocks(); clearAskHistory(); });

describe('Ask AI', () => {
  it('explains when the server has no AI', () => {
    renderApp(<Ask />, { auth: fakeAuth({}, { aiServerConfigured: false }) });
    expect(screen.getByText("AI isn't set up on this server")).toBeInTheDocument();
  });

  it('is off until the person turns AI on, and says where', () => {
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: false }) });
    expect(screen.getByText('Ask AI is turned off')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Settings → AI' })).toHaveAttribute('href', '/settings/ai');
    expect(screen.queryByLabelText('Your question')).not.toBeInTheDocument();
  });

  it('respects "don\'t let AI read my journal"', () => {
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true, aiSearch: false }) });
    expect(screen.getByText('Ask AI is turned off')).toBeInTheDocument();
  });

  it('answers with links to the days it used, and sends earlier turns for follow-ups', async () => {
    const user = userEvent.setup();
    vi.mocked(aiApi.ask)
      .mockResolvedValueOnce({ answer: 'You went to the beach [2026-08-10].', sources: [{ date: '2026-08-10', snippet: 'swam in the ocean', summary: null, score: 0.9, id: 'e1', precision: 'day', title: null }], from: null, to: null, method: 'semantic' })
      .mockResolvedValueOnce({ answer: 'With Sam [2026-08-10].', sources: [], from: null, to: null, method: 'semantic' });
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.type(screen.getByLabelText('Your question'), 'When was I at the beach?{Enter}');
    expect(await screen.findByText('You went to the beach')).toBeInTheDocument();
    const cite = screen.getAllByRole('link').find(a => a.getAttribute('href') === '/day/2026-08-10');
    expect(cite).toBeDefined();
    await user.click(screen.getByRole('button', { name: /Show the 1 entry it read/ }));
    expect(screen.getByText(/swam in the ocean/)).toBeInTheDocument();
    await user.type(screen.getByLabelText('Your question'), 'Who with?{Enter}');
    await screen.findByText(/With Sam/);
    expect(vi.mocked(aiApi.ask).mock.calls[1][1]).toEqual([{ question: 'When was I at the beach?', answer: 'You went to the beach [2026-08-10].' }]);
  });

  it('links citations of month and year entries to those entries', async () => {
    const user = userEvent.setup();
    vi.mocked(aiApi.ask).mockResolvedValueOnce({ answer: 'You moved [2019-06]. Also [2017].', sources: [
      { date: '2019-06', snippet: 'boxes', summary: null, score: 0.9, id: 'm1', precision: 'month', title: 'Moving house' },
    ], from: null, to: null, method: 'keywords' });
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.type(screen.getByLabelText('Your question'), 'When did I move?{Enter}');
    const cite = await screen.findByRole('link', { name: /June 2019 · Moving house/ });
    expect(cite).toHaveAttribute('href', '/entry/m1');
    expect(screen.getByText('[2017]')).toBeInTheDocument();   // nothing read for it: left as text
  });

  it('shows progress while it reads, then how much of the journal the answer rests on', async () => {
    const user = userEvent.setup();
    let finish!: (r: Awaited<ReturnType<typeof aiApi.ask>>) => void;
    vi.mocked(aiApi.ask).mockImplementationOnce((_q, _h, opts) => {
      opts?.onProgress?.({ stage: 'Reading your journal', done: 3, total: 12 });
      return new Promise(r => { finish = r; });
    });
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.click(screen.getByRole('button', { name: 'Dates and options' }));
    await user.click(screen.getByLabelText(/Read every entry/));
    await user.type(screen.getByLabelText('Your question'), 'Summarize my year{Enter}');
    expect(await screen.findByText(/Reading your journal \(part 3 of 12\)/)).toBeInTheDocument();
    expect(vi.mocked(aiApi.ask).mock.calls[0][2]).toMatchObject({ readAll: true });
    finish({ answer: 'A full year [2026-01-02].', sources: [], from: '2026-01-01', to: '2026-12-31', method: 'keywords',
      coverage: { approach: 'all', read: 212, matched: 212, parts: 12, summaries: false, ratings: true } });
    expect(await screen.findByText(/Read all 212 entries from .* in 12 parts, with your day ratings\./)).toBeInTheDocument();
  });

  it('keeps answering while the person looks at other pages, and Stop stops it', async () => {
    const user = userEvent.setup();
    let signal: AbortSignal | undefined;
    vi.mocked(aiApi.ask).mockImplementation((_q, _h, opts) => { signal = opts?.signal; return new Promise(() => {}); });
    const { unmount } = renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.type(screen.getByLabelText('Your question'), 'How was my year?{Enter}');
    unmount();
    expect(signal?.aborted).toBe(false);
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    expect(screen.getByText('How was my year?')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Stop' }));
    expect(signal?.aborted).toBe(true);
  });

  it('shows errors with a retry', async () => {
    const user = userEvent.setup();
    vi.mocked(aiApi.ask).mockRejectedValueOnce(httpError(502, { message: 'The AI service is not responding.' }))
      .mockResolvedValueOnce({ answer: 'Fine now.', sources: [], from: null, to: null, method: 'keyword' });
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.click(screen.getByRole('button', { name: 'Summarize my month' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('not responding');
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Fine now.')).toBeInTheDocument();
  });
});

describe('Search', () => {
  it('searches as you type and highlights matches', async () => {
    const user = userEvent.setup();
    vi.mocked(searchApi.search).mockResolvedValue({ total: 1, truncated: false, results: [
      { date: '2026-05-01', snippet: 'by the lake with Sam', highlights: [[7, 4]], score: 3, wordCount: 5, tags: [{ id: 7, name: 'travel', source: 'user' }], summary: null, id: 'e1', precision: 'day', period: '2026-05-01', title: null, starred: false, mood: null },
    ] });
    renderApp(<Search />);
    expect(screen.getByText(/exact phrase/)).toBeInTheDocument();
    await user.type(screen.getByLabelText('Search your journal'), 'lake');
    expect(await screen.findByText('1 day')).toBeInTheDocument();
    expect(screen.getByText('lake').tagName).toBe('MARK');
    expect(screen.getByRole('link', { name: /lake/ })).toHaveAttribute('href', '/day/2026-05-01');
    expect(vi.mocked(searchApi.search).mock.calls.at(-1)?.[0]).toMatchObject({ q: 'lake', sort: 'date' });
  });

  it('filters by tag and date from the URL', async () => {
    vi.mocked(searchApi.search).mockResolvedValue({ total: 0, truncated: false, results: [] });
    renderApp(<Search />, { path: '/search?tags=7&from=2026-01-01' });
    expect(await screen.findByText('No days match.')).toBeInTheDocument();
    expect(searchApi.search).toHaveBeenCalledWith(expect.objectContaining({ tags: [7], from: '2026-01-01' }), expect.anything());
    expect(await screen.findByRole('button', { name: /travel/, pressed: true })).toBeInTheDocument();
  });

  it('finds days by rating and star, and shows them on the results', async () => {
    vi.mocked(searchApi.search).mockResolvedValue({ total: 1, truncated: false, results: [
      { date: '2025-03-01', snippet: 'Rough.', highlights: [], score: 0, wordCount: 1, tags: [], summary: null, id: 'e1', precision: 'day', period: '2025-03-01', title: null, starred: true, mood: 2 },
    ] });
    renderApp(<Search />, { path: '/search?moodMin=1&moodMax=2&starred=1&from=2025-01-01&to=2025-12-31', auth: fakeAuth({}, { moodEnabled: true }) });
    expect(await screen.findByTitle('Rated 2 · Bad')).toHaveTextContent('2 · Bad');
    expect(screen.getByRole('img', { name: 'Starred' })).toBeInTheDocument();
    expect(searchApi.search).toHaveBeenCalledWith(expect.objectContaining({ moodMin: 1, moodMax: 2, starred: true }), expect.anything());
    expect(screen.getByLabelText('Lowest rating')).toHaveValue('1');
    expect(screen.getByRole('checkbox', { name: 'Starred only' })).toBeChecked();
  });

  it('saves, opens and removes searches', async () => {
    const user = userEvent.setup();
    vi.mocked(searchApi.search).mockResolvedValue({ total: 0, truncated: false, results: [] });
    vi.mocked(searchApi.saved).mockResolvedValue([{ name: 'Beach', query: 'q=beach&starred=1' }]);
    vi.mocked(searchApi.setSaved).mockImplementation(async list => list);
    renderApp(<Search />, { path: '/search?q=lake' });

    await user.click(await screen.findByRole('button', { name: 'Save this search' }));
    const input = within(screen.getByRole('dialog')).getByRole('textbox');
    await user.clear(input);
    await user.type(input, 'Lake days');
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'OK' }));
    await waitFor(() => expect(searchApi.setSaved).toHaveBeenCalledWith([{ name: 'Beach', query: 'q=beach&starred=1' }, { name: 'Lake days', query: 'q=lake' }]));
    expect(await screen.findByRole('button', { name: 'Lake days' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Save this search' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Beach' }));
    await waitFor(() => expect(searchApi.search).toHaveBeenLastCalledWith(expect.objectContaining({ q: 'beach', starred: true }), expect.anything()));
    expect(screen.getByLabelText('Search your journal')).toHaveValue('beach');

    await user.click(screen.getByRole('button', { name: 'Remove the saved search Beach' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(searchApi.setSaved).toHaveBeenLastCalledWith([{ name: 'Lake days', query: 'q=lake' }]));
  });
});

describe('Appearance settings', () => {
  it('saves a wider page to the account, and the page widens', async () => {
    const user = userEvent.setup();
    const auth = fakeAuth();
    vi.mocked(settingsApi.update).mockResolvedValue({ ...auth.settings!, pageWidth: 'wider' });
    renderApp(<AppearanceSection />, { auth });
    const select = screen.getByRole('combobox', { name: 'Page width' });
    expect(select).toHaveValue('normal');
    await user.selectOptions(select, 'Extra wide');
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ pageWidth: 'wider' }));
    expect(auth.setSettings).toHaveBeenCalledWith(expect.objectContaining({ pageWidth: 'wider' }));
  });

  it('applies the width to the page and remembers it on this device', () => {
    applyAppearance('system', 'medium', 'full');
    expect(document.documentElement.dataset.pageWidth).toBe('full');
    delete document.documentElement.dataset.pageWidth;
    applyAppearance();   // as at start-up, before the settings load
    expect(document.documentElement.dataset.pageWidth).toBe('full');
    applyAppearance('system', 'medium', 'normal');
    expect(document.documentElement.dataset.pageWidth).toBeUndefined();
    applyAppearance('system', 'medium', 'bogus');
    expect(document.documentElement.dataset.pageWidth).toBeUndefined();
  });
});

describe('AI settings', () => {
  it('turning AI on asks first; declining changes nothing', async () => {
    const user = userEvent.setup();
    const auth = fakeAuth({}, { aiEnabled: false });
    vi.mocked(settingsApi.update).mockResolvedValue({ ...auth.settings!, aiEnabled: true });
    renderApp(<AiSection />, { auth });
    const toggle = screen.getByRole('switch', { name: 'Use AI with my journal' });
    expect(screen.getByRole('switch', { name: 'Summarize each day' })).toBeDisabled();
    await user.click(toggle);
    expect(screen.getByRole('alertdialog')).toHaveTextContent(/Your entries will be sent/);
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(settingsApi.update).not.toHaveBeenCalled();
    await user.click(toggle);
    await user.click(screen.getByRole('button', { name: 'Turn on AI' }));
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ aiEnabled: true }));
    expect(auth.setSettings).toHaveBeenCalledWith(expect.objectContaining({ aiEnabled: true }));
  });

  it('says why entries could not be processed', async () => {
    vi.mocked(aiApi.status).mockResolvedValueOnce({ serverConfigured: true, semanticSearch: true, enabled: true, entries: 10, processed: 4, failed: 6,
      lastError: "The AI server couldn't reach its model (Ollama isn't answering). Check that Ollama is running and reachable." });
    renderApp(<AiSection />, { auth: fakeAuth({}, { aiEnabled: true }) });
    expect(await screen.findByText(/Latest problem: The AI server couldn't reach its model \(Ollama isn't answering\)/)).toBeInTheDocument();
    vi.mocked(aiApi.retry).mockResolvedValue({ queued: 6 });
    await userEvent.click(screen.getByRole('button', { name: 'Retry failed entries now' }));
    expect(await screen.findByRole('dialog')).toHaveTextContent('6 entries will be tried again');
    expect(aiApi.retry).toHaveBeenCalled();
  });

  it('turning AI off happens at once', async () => {
    const user = userEvent.setup();
    const auth = fakeAuth({}, { aiEnabled: true });
    vi.mocked(settingsApi.update).mockResolvedValue({ ...auth.settings!, aiEnabled: false });
    renderApp(<AiSection />, { auth });
    await user.click(screen.getByRole('switch', { name: 'Use AI with my journal' }));
    expect(settingsApi.update).toHaveBeenCalledWith({ aiEnabled: false });
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });

  it('deleting AI data asks first', async () => {
    const user = userEvent.setup();
    vi.mocked(aiApi.deleteData).mockResolvedValue({ entries: 4 });
    renderApp(<AiSection />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.click(screen.getByRole('button', { name: 'Delete all AI data' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(aiApi.deleteData).toHaveBeenCalled());
    expect(await screen.findByText(/removed from 4 days/)).toBeInTheDocument();
  });
});

describe('Export', () => {
  it('includes tags and AI summaries unless they are unchecked', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.export).mockResolvedValue({ blob: new Blob(['x']), fileName: 'journal.docx' });
    renderApp(<TransferSection />);
    expect(screen.getByLabelText('Include AI summaries')).toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Download' }));
    expect(transferApi.export).toHaveBeenLastCalledWith(expect.objectContaining({ tags: true, summaries: true }));
    await user.click(screen.getByLabelText('Include AI summaries'));
    await user.click(screen.getByRole('button', { name: 'Download' }));
    await waitFor(() => expect(transferApi.export).toHaveBeenLastCalledWith(expect.objectContaining({ summaries: false })));
  });
});

describe('Import', () => {
  const parsed = {
    days: [
      { date: '2026-06-01', content: 'Up the mountain\n', tags: ['travel'], summary: null, words: 3 },
      { date: '2026-06-02', content: 'Rest day\n', tags: [], summary: null, words: 2 },
    ],
    warnings: [], undated: null,
  };
  const result = (over: object = {}) => ({ created: 2, appended: 0, replaced: 0, skipped: 0, unchanged: 0, warnings: [], dryRun: true, days: [], ...over });
  beforeEach(() => { vi.mocked(transferApi.import).mockReset(); });
  const sentJson = async (call: number) => JSON.parse(await (vi.mocked(transferApi.import).mock.calls[call][0] as File).text());
  // Dry runs (the check made on reading, and the ones made as the review changes) answer `dry`; the import itself, `real`.
  const answer = (dry: object, real: object = result({ dryRun: false })) =>
    vi.mocked(transferApi.import).mockImplementation(async (_f, _c, preview) => (preview ? dry : real) as never);
  const imported = () => vi.mocked(transferApi.import).mock.calls.filter(c => c[2] === false);
  const importedJson = async () => JSON.parse(await (imported().at(-1)![0] as File).text());
  const strip = (entries: { ref?: string }[]) => entries.map(e => { const c = { ...e }; delete c.ref; return c; });

  it('reads a file, lets each day be fixed, then imports exactly what was reviewed', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue(parsed);
    answer(result());
    renderApp(<Import />);
    const file = new File(['# 2026-06-01'], 'journal.docx');
    await user.upload(screen.getByLabelText('File'), file);
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    expect(transferApi.parse).toHaveBeenCalledWith(file, undefined);
    expect(await screen.findByText('Review before importing')).toBeInTheDocument();
    expect(screen.getByText('Up the mountain')).toBeInTheDocument();
    // Only a dry run so far, to find what's already in the journal.
    await waitFor(() => expect(transferApi.import).toHaveBeenCalled());
    expect(imported()).toHaveLength(0);
    expect(vi.mocked(transferApi.import).mock.calls[0].slice(1)).toEqual(['separate', true]);

    const second = screen.getByRole('listitem', { name: /June 2, 2026/ });
    const date = within(second).getByLabelText('Date');
    await user.clear(date);
    await user.type(date, '2026-06-03');
    await user.click(within(second).getByRole('button', { name: 'Edit text' }));
    const text = within(second).getByLabelText('Text');
    await user.clear(text);
    await user.type(text, 'Rested well');
    await user.click(within(second).getByRole('button', { name: 'Done editing' }));
    const tags = within(second).getByLabelText('Tags');
    await user.type(tags, 'home, Home');
    await user.tab();
    expect(tags).toHaveValue('home');

    await user.click(screen.getByRole('button', { name: 'Import 2 entries' }));
    await waitFor(() => expect(imported()).toHaveLength(1));
    expect(imported()[0].slice(1)).toEqual(['separate', false]);
    const body = await importedJson();
    expect(body.format).toBe('journal-export');
    expect(strip(body.entries)).toEqual([
      { date: '2026-06-01', content: 'Up the mountain\n', tags: ['travel'], summary: null },
      { date: '2026-06-03', content: 'Rested well', tags: ['home'], summary: null },
    ]);
    expect(await screen.findByText('Import finished')).toBeInTheDocument();
  });

  it('leaves out unchecked days and asks before replacing', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue(parsed);
    answer(result({ created: 0, replaced: 1 }));
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['x'], 'j.md'));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    await screen.findByText('Review before importing');
    expect(screen.getByRole('radio', { name: /Keep both/ })).toBeChecked();
    await user.click(within(screen.getByRole('listitem', { name: /June 2, 2026/ })).getByLabelText('Include'));
    await user.click(screen.getByRole('radio', { name: /Replace the existing entry/ }));
    await user.click(screen.getByRole('button', { name: 'Import 1 entry' }));
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog).toHaveTextContent('Replace the text of 1 entry already in your journal?');
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(imported()).toHaveLength(0);
    const last = vi.mocked(transferApi.import).mock.calls.at(-1)!;
    expect(last[1]).toBe('replace');
    expect((await sentJson(vi.mocked(transferApi.import).mock.calls.length - 1)).entries.map((e: { date: string }) => e.date)).toEqual(['2026-06-01']);
    expect(screen.getByText('Review before importing')).toBeInTheDocument();
  });

  it('tags everything being imported, and leaves out empty entries from the start', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue({ ...parsed, days: [...parsed.days, { date: '2026-06-04', content: '', tags: [], summary: null, words: 0 }] });
    answer(result());
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['x'], 'j.md'));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    await screen.findByText('Review before importing');
    const empty = screen.getByRole('listitem', { name: /June 4, 2026/ });
    expect(within(empty).getByLabelText('Include')).not.toBeChecked();
    expect(within(empty).getByText('Empty')).toBeInTheDocument();
    expect(screen.getByText(/Left out for you: 1 is empty/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Tag everything' }));
    await user.type(within(screen.getByRole('dialog')).getByRole('textbox'), 'old diary');
    await user.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'OK' }));
    expect(within(screen.getByRole('listitem', { name: /June 1, 2026/ })).getByLabelText('Tags')).toHaveValue('travel, old diary');
    await user.click(screen.getByRole('button', { name: 'Import 2 entries' }));
    await waitFor(() => expect(imported()).toHaveLength(1));
    expect((await importedJson()).entries.map((e: { tags: string[] }) => e.tags)).toEqual([['travel', 'old diary'], ['old diary']]);
  });

  it('leaves out entries repeated in the file and ones already in the journal, and filters the list', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue({ ...parsed, days: [...parsed.days, { date: '2026-06-01', content: 'Up the  mountain', tags: [], summary: null, words: 3 }] });
    // The check made on reading finds the second entry already in the journal.
    vi.mocked(transferApi.import).mockImplementation(async (f, _c, preview) => {
      const refs = JSON.parse(await (f as File).text()).entries.map((e: { ref: string }) => e.ref);
      return { ...result({ created: 1, unchanged: 1, dryRun: !!preview }),
        days: refs.map((ref: string, i: number) => ({ date: '2026-06-0' + (i + 1), words: 1, action: i === 1 ? 'unchanged' : 'create', tags: 0, preview: '', ref })) } as never;
    });
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['x'], 'j.md'));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    await screen.findByText('Review before importing');
    const rest = await screen.findByRole('listitem', { name: /June 2, 2026/ });
    await waitFor(() => expect(within(rest).getByLabelText('Include')).not.toBeChecked());
    expect(within(rest).getByText('Already in your journal')).toBeInTheDocument();
    const [first, repeat] = screen.getAllByRole('listitem', { name: /June 1, 2026/ });
    expect(within(first).getByLabelText('Include')).toBeChecked();
    expect(within(repeat).getByLabelText('Include')).not.toBeChecked();
    expect(within(repeat).getByText('Repeats an entry above')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Import 1 entry' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /^Left out/ }));
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
    await user.click(screen.getByRole('button', { name: /^To import/ }));
    expect(screen.getAllByRole('listitem')).toHaveLength(1);
    expect(await within(screen.getByRole('listitem')).findByText('New entry')).toBeInTheDocument();
  });

  it('turns every entry marked for a look into a month entry, or marks them all checked', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue({ ...parsed, days: [
      { date: '2019-06-01', content: 'Trip', tags: [], words: 1, precision: 'day', note: 'A range: June 1–5, 2019.' },
      { date: '2019-01-01', content: 'Year', tags: [], words: 1, precision: 'year', note: 'Only a year.' },
    ] });
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['x'], 'j.md'));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    await screen.findByText('Review before importing');
    await user.click(screen.getByRole('button', { name: 'Make all 2 month entries' }));
    expect(screen.getAllByLabelText('Dated to').map(s => (s as HTMLSelectElement).value)).toEqual(['month', 'month']);
    expect(screen.queryByText(/need a look/)).not.toBeInTheDocument();
  });

  it('keeps text without a date out until it is given a day', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue({ ...parsed, undated: 'A preface\n' });
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['x'], 'j.md'));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    const row = await screen.findByRole('listitem', { name: 'Text without a date' });
    expect(within(row).getByLabelText('Include')).not.toBeChecked();
    await user.click(within(row).getByLabelText('Include'));
    expect(within(row).getByRole('alert')).toHaveTextContent('Choose the day');
    expect(screen.getByRole('button', { name: 'Import 3 entries' })).toBeDisabled();
    await user.type(within(row).getByLabelText('Date'), '2026-05-31');
    expect(screen.getByRole('button', { name: 'Import 3 entries' })).toBeEnabled();
  });

  it('shows why a file was refused', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockRejectedValue(httpError(400, { message: 'No dates were found. Choose a day for text without a date.' }));
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['hi'], 'notes.txt', { type: 'text/plain' }));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('No dates were found');
  });

  it('offers the AI only to people who turned it on', () => {
    renderApp(<Import />, { auth: fakeAuth({}, { aiServerConfigured: true, aiEnabled: false }) });
    expect(screen.getByLabelText(/Let the AI find the days/)).toBeDisabled();
    expect(screen.getByText(/Turn on AI in Settings/)).toBeInTheDocument();
  });

  it('asks before sending to the AI, shows progress, then reviews what it found', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    try {
      const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime });
      vi.mocked(transferApi.aiStart).mockResolvedValue({ id: 'job1' });
      vi.mocked(transferApi.aiStatus)
        .mockResolvedValueOnce({ status: 'running', done: 1, total: 3 })
        .mockResolvedValueOnce({ status: 'done', ...parsed, warnings: ['Check June 2.'] });
      renderApp(<Import />, { auth: fakeAuth({}, { aiServerConfigured: true, aiEnabled: true }) });
      const file = new File(['Monday the 1st...'], 'diary.docx');
      await user.upload(screen.getByLabelText('File'), file);
      await user.click(screen.getByLabelText(/Let the AI find the days/));
      await user.type(screen.getByLabelText(/Year/), '2026');
      await user.click(screen.getByRole('button', { name: 'Read the file' }));
      const dialog = await screen.findByRole('alertdialog');
      expect(dialog).toHaveTextContent('diary.docx');
      expect(transferApi.aiStart).not.toHaveBeenCalled();
      await user.click(within(dialog).getByRole('button', { name: 'Use AI' }));
      await waitFor(() => expect(transferApi.aiStart).toHaveBeenCalledWith(file, 2026));
      await vi.advanceTimersByTimeAsync(1600);
      expect(await screen.findByText(/Part 2 of 3/)).toBeInTheDocument();
      await vi.advanceTimersByTimeAsync(1600);
      expect(await screen.findByText('Review before importing')).toBeInTheDocument();
      expect(screen.getByText('Check June 2.')).toBeInTheDocument();
      expect(transferApi.aiStatus).toHaveBeenCalledWith('job1');
    } finally { vi.useRealTimers(); }
  });

  it('points out entries with part of a date or a range, and imports them as month and year entries', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.parse).mockResolvedValue({
      days: [
        { date: '2019-06-01', content: 'A trip.\n', tags: [], summary: null, words: 2, precision: 'month', title: 'June 1–5, 2019', note: 'The heading gives a range (June 1–5, 2019).' },
        { date: '2019-01-01', content: 'The year.\n', tags: [], summary: null, words: 2, precision: 'year', title: null, note: 'Only a year was given.' },
        { date: '2019-07-01', content: 'A day.\n', tags: [], summary: null, words: 2, precision: 'day', title: null, note: null },
      ],
      warnings: [], undated: null,
    });
    answer(result({ created: 3 }), result({ created: 3, dryRun: false }));
    renderApp(<Import />);
    await user.upload(screen.getByLabelText('File'), new File(['x'], 'j.md'));
    await user.click(screen.getByRole('button', { name: 'Read the file' }));
    expect(await screen.findByText('2 entries need a look.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /^Needs a look/ }));
    expect(screen.queryByRole('listitem', { name: /July 1, 2019/ })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /^All/ }));

    const trip = screen.getByRole('listitem', { name: /June 1–5, 2019/ });
    expect(within(trip).getByText(/gives a range/)).toBeInTheDocument();
    expect(within(trip).getByLabelText('Title')).toHaveValue('June 1–5, 2019');
    await user.click(within(trip).getByRole('button', { name: 'Looks right' }));
    expect(within(trip).queryByText(/gives a range/)).not.toBeInTheDocument();

    // The year entry becomes a day.
    const year = screen.getByRole('listitem', { name: '2019' });
    await user.selectOptions(within(year).getByLabelText('Dated to'), 'day');
    const date = within(screen.getByRole('listitem', { name: /January 1, 2019/ })).getByLabelText('Date');
    await user.clear(date);
    await user.type(date, '2019-03-02');

    await user.click(screen.getByRole('button', { name: 'Import 3 entries' }));
    await waitFor(() => expect(imported()).toHaveLength(1));
    expect(strip((await importedJson()).entries)).toEqual([
      { date: '2019-06', content: 'A trip.\n', tags: [], summary: null, title: 'June 1–5, 2019' },
      { date: '2019-03-02', content: 'The year.\n', tags: [], summary: null },
      { date: '2019-07-01', content: 'A day.\n', tags: [], summary: null },
    ]);
  });

  it('downloads templates', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.template).mockResolvedValue({ blob: new Blob(['x']), fileName: 'journal-import-template.docx' });
    renderApp(<Import />);
    await user.click(screen.getByRole('button', { name: 'Word template' }));
    expect(transferApi.template).toHaveBeenCalledWith('docx');
  });
});

describe('dialogs and recovery codes', () => {
  it('confirmDialog resolves with the choice; Escape cancels', async () => {
    const user = userEvent.setup();
    renderApp(<div />);
    const p1 = confirmDialog('Remove this?');
    await user.click(await screen.findByRole('button', { name: 'Remove' }));
    await expect(p1).resolves.toBe(true);
    const p2 = confirmDialog('Remove that?');
    await screen.findByRole('alertdialog');
    await user.keyboard('{Escape}');
    await expect(p2).resolves.toBe(false);
  });

  it('recovery codes must be acknowledged', async () => {
    const user = userEvent.setup();
    const done = vi.fn();
    renderApp(<RecoveryCodes codes={['a1', 'b2']} onDone={done} />);
    expect(screen.getByRole('list', { name: 'Recovery codes' })).toHaveTextContent('a1b2');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(done).not.toHaveBeenCalled();
    await user.click(screen.getByLabelText("I've saved these codes"));
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(done).toHaveBeenCalled();
  });
});

describe('Month and year entries', () => {
  it('lists them by year and starts a new one', async () => {
    const user = userEvent.setup();
    const old = makeEntry('2018-01-01', 'A year.', 1, { id: 'y1', precision: 'year', period: '2018', title: 'College' });
    vi.mocked(entriesApi.periods).mockResolvedValue([old]);
    vi.mocked(entriesApi.create).mockResolvedValue(makeEntry('2019-06-01', '', 1, { id: 'm1', precision: 'month', period: '2019-06', title: 'Moving house' }));
    renderApp(<Periods />);
    expect(await screen.findByRole('heading', { name: 'College' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: '2018' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /New entry/ }));
    await user.click(screen.getByLabelText('A month'));
    await user.selectOptions(screen.getByLabelText('Month'), '6');
    const year = screen.getByLabelText('Year');
    await user.clear(year);
    await user.type(year, '2019');
    await user.type(screen.getByLabelText('Title (optional)'), 'Moving house');
    await user.click(screen.getByRole('button', { name: 'Create' }));
    expect(entriesApi.create).toHaveBeenCalledWith('2019-06', 'Moving house', undefined);
    expect(await screen.findByRole('heading', { name: 'Moving house' })).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: '2019' })).toBeInTheDocument();
    // It opens ready to write.
    expect(await screen.findByRole('textbox', { name: /Journal entry for Moving house/ })).toBeInTheDocument();
  });

  it('refuses a year out of range', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.periods).mockResolvedValue([]);
    renderApp(<Periods />);
    await user.click(await screen.findByRole('button', { name: /New entry/ }));
    await user.click(screen.getByLabelText('A year'));
    const year = screen.getByLabelText('Year');
    await user.clear(year);
    await user.type(year, '1700');
    await user.click(screen.getByRole('button', { name: 'Create' }));
    expect(screen.getByRole('alert')).toHaveTextContent('between 1800 and 2299');
    expect(entriesApi.create).not.toHaveBeenCalled();
  });
});

