import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import Ask from '../pages/Ask';
import Search from '../pages/Search';
import AiSection from '../pages/settings/AiSection';
import TransferSection from '../pages/settings/TransferSection';
import RecoveryCodes from '../components/RecoveryCodes';
import { aiApi, searchApi, settingsApi, transferApi } from '../api/journal';
import { fakeAuth, httpError, renderApp } from '../test/render';
import { clearAskHistory } from '../utils/askStore';
import { confirmDialog } from '../utils/dialogs';

vi.mock('../api/journal', () => ({
  aiApi: { ask: vi.fn(), status: vi.fn(async () => ({ serverConfigured: true, semanticSearch: true, enabled: false, entries: 10, processed: 4, failed: 0 })), deleteData: vi.fn() },
  searchApi: { search: vi.fn() },
  settingsApi: { update: vi.fn() },
  tagsApi: { list: vi.fn(async () => [{ id: 7, name: 'travel', count: 3, aiCount: 0 }]) },
  transferApi: { export: vi.fn(), import: vi.fn() },
  entriesApi: {},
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
    expect(screen.getByRole('link', { name: 'Settings → AI' })).toHaveAttribute('href', '/settings#ai');
    expect(screen.queryByLabelText('Your question')).not.toBeInTheDocument();
  });

  it('respects "don\'t let AI read my journal"', () => {
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true, aiSearch: false }) });
    expect(screen.getByText('Ask AI is turned off')).toBeInTheDocument();
  });

  it('answers with links to the days it used, and sends earlier turns for follow-ups', async () => {
    const user = userEvent.setup();
    vi.mocked(aiApi.ask)
      .mockResolvedValueOnce({ answer: 'You went to the beach [2026-08-10].', sources: [{ date: '2026-08-10', snippet: 'swam in the ocean', summary: null, score: 0.9 }], from: null, to: null, method: 'semantic' })
      .mockResolvedValueOnce({ answer: 'With Sam [2026-08-10].', sources: [], from: null, to: null, method: 'semantic' });
    renderApp(<Ask />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.type(screen.getByLabelText('Your question'), 'When was I at the beach?{Enter}');
    expect(await screen.findByText('You went to the beach')).toBeInTheDocument();
    const cite = screen.getAllByRole('link').find(a => a.getAttribute('href') === '/day/2026-08-10');
    expect(cite).toBeDefined();
    await user.click(screen.getByRole('button', { name: /Show the 1 day it read/ }));
    expect(screen.getByText(/swam in the ocean/)).toBeInTheDocument();
    await user.type(screen.getByLabelText('Your question'), 'Who with?{Enter}');
    await screen.findByText(/With Sam/);
    expect(vi.mocked(aiApi.ask).mock.calls[1][1]).toEqual([{ question: 'When was I at the beach?', answer: 'You went to the beach [2026-08-10].' }]);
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
      { date: '2026-05-01', snippet: 'by the lake with Sam', highlights: [[7, 4]], score: 3, wordCount: 5, tags: [{ id: 7, name: 'travel', source: 'user' }], summary: null },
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

describe('Import', () => {
  it('previews first, then imports', async () => {
    const user = userEvent.setup();
    const preview = { created: 2, appended: 0, replaced: 1, skipped: 0, unchanged: 0, warnings: [], dryRun: true,
      days: [{ date: '2026-06-01', words: 3, action: 'create', tags: 0, preview: 'Up the mountain' }, { date: '2026-06-02', words: 2, action: 'create', tags: 0, preview: 'Rest' }, { date: '2026-06-03', words: 1, action: 'replace', tags: 0, preview: 'x' }] };
    vi.mocked(transferApi.import).mockResolvedValueOnce(preview).mockResolvedValueOnce({ ...preview, dryRun: false });
    renderApp(<TransferSection />);
    const file = new File(['# 2026-06-01\n\nUp the mountain'], 'journal.md', { type: 'text/markdown' });
    await user.upload(screen.getByLabelText('File'), file);
    await user.selectOptions(screen.getByLabelText(/already has writing/), 'replace');
    await user.click(screen.getByRole('button', { name: 'Preview' }));
    expect(transferApi.import).toHaveBeenCalledWith(file, 'replace', true, undefined);
    expect(await screen.findByText('Up the mountain')).toBeInTheDocument();
    expect(screen.getByText(/Nothing has changed yet/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Import 3 days' }));
    // Replacing asks first.
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Replace' }));
    await waitFor(() => expect(transferApi.import).toHaveBeenLastCalledWith(file, 'replace', false, undefined));
    expect(await screen.findByText(/Imported: 2 new days/)).toBeInTheDocument();
  });

  it('shows why a file was refused', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.import).mockRejectedValue(httpError(400, { message: 'No dates were found. Choose a day for text without a date.' }));
    renderApp(<TransferSection />);
    await user.upload(screen.getByLabelText('File'), new File(['hi'], 'notes.txt', { type: 'text/plain' }));
    await user.click(screen.getByRole('button', { name: 'Preview' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('No dates were found');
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
