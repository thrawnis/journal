import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import DayCard from '../components/DayCard';
import TagEditor from '../components/TagEditor';
import AiSection from '../pages/settings/AiSection';
import { aiApi, entriesApi, settingsApi } from '../api/journal';
import type { Tag } from '../api/types';
import { fakeAuth, makeEntry, renderApp } from '../test/render';
import { dialogStore } from '../utils/dialogs';

vi.mock('../api/journal', () => ({
  entriesApi: { save: vi.fn(), setTags: vi.fn(), star: vi.fn(), moods: vi.fn(async () => []), mood: vi.fn() },
  aiApi: { status: vi.fn(async () => ({ serverConfigured: true, semanticSearch: false, enabled: true, entries: 1, processed: 1, failed: 0, lastError: null })), redoTags: vi.fn(), deleteTags: vi.fn(async () => undefined) },
  settingsApi: { update: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
}));

const diary: Tag = { id: 7, name: 'Diary', source: 'user', journal: true, color: 'purple', private: true, kind: 'journal' };

beforeEach(() => { vi.clearAllMocks(); dialogStore.clearAll(); });

describe('entries in private journals', () => {
  const entry = makeEntry('2026-12-01', 'My secret plans', 1, { tags: [diary, { id: 2, name: 'health', source: 'ai' }], summary: 'You planned in secret.' });
  const card = (props = {}) => renderApp(<DayCard date="2026-12-01" entry={entry} today="2026-12-02" onEntryChange={vi.fn()} {...props} />);

  it('start closed, with only the date and journal, in the journal\'s color', async () => {
    const user = userEvent.setup();
    const { container } = card();
    const article = container.querySelector('article')!;
    expect(article).toHaveTextContent('Diary');
    expect(article.innerHTML).not.toMatch(/secret plans|in secret|health/);
    expect(article.getAttribute('style')).toContain('--journal-purple');
    expect(screen.queryByRole('button', { name: /^Write for/ })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /Show the private entry/ }));
    expect(screen.getByText('My secret plans')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    await user.click(screen.getByRole('menuitem', { name: 'Close this entry' }));
    expect(screen.queryByText('My secret plans')).not.toBeInTheDocument();
  });

  it('start open where that entry was asked for', () => {
    card({ open: true });
    expect(screen.getByText('My secret plans')).toBeInTheDocument();
  });

  it('don\'t show a month entry\'s title while closed', () => {
    const month = makeEntry('2026-11-01', 'x', 1, { precision: 'month', period: '2026-11', title: 'The affair', tags: [diary] });
    const { container } = renderApp(<DayCard date="2026-11-01" entry={month} today="2026-12-02" onEntryChange={vi.fn()} />);
    expect(container.innerHTML).toContain('November 2026');
    expect(container.innerHTML).not.toContain('affair');
  });

  it('other entries are open as always', () => {
    card({ entry: { ...entry, tags: [{ ...diary, private: false }] } });
    expect(screen.getByText('My secret plans')).toBeInTheDocument();
  });
});

describe('AI tags', () => {
  it('folds the people and places the AI noticed, and keeps them when another tag is removed', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.setTags).mockResolvedValue(makeEntry('2026-12-01', 'x'));
    const tags: Tag[] = [{ id: 1, name: 'family', source: 'ai', kind: 'topic' }, { id: 2, name: 'Sam', source: 'ai', kind: 'person' }, { id: 3, name: 'Alex', source: 'ai', kind: 'person' },
      { id: 4, name: 'Lisbon', source: 'ai', kind: 'place' }, { id: 5, name: 'Grandma', source: 'user', kind: 'person' }];
    renderApp(<TagEditor date="2026-12-01" tags={tags} onChange={vi.fn()} onJournal={vi.fn()} />);
    expect(screen.getAllByRole('link').map(l => l.textContent)).toEqual(['family', 'Grandma']);
    await user.click(screen.getByRole('button', { name: 'Remove tag family' }));
    expect(entriesApi.setTags).toHaveBeenCalledWith('2026-12-01', expect.arrayContaining(['Sam', 'Alex', 'Lisbon', 'Grandma']));
    await user.click(screen.getByRole('button', { name: '2 people, 1 place' }));
    expect(screen.getByRole('link', { name: 'Lisbon' })).toBeInTheDocument();
  });

  it('clears and redoes the AI\'s tags after asking, with imported ones only if ticked', async () => {
    const user = userEvent.setup();
    const st = { serverConfigured: true, semanticSearch: false, enabled: true, entries: 9, processed: 9, failed: 0, lastError: null, importedTags: 4 };
    vi.mocked(aiApi.status).mockResolvedValueOnce({ ...st, retagging: 0 }).mockResolvedValueOnce({ ...st, retagging: 9 });
    vi.mocked(aiApi.redoTags).mockResolvedValue({ queued: 9 });
    renderApp(<AiSection />, { auth: fakeAuth({}, { aiEnabled: true, aiAutoTags: true }) });
    const imported = await screen.findByRole('checkbox', { name: /the 4 tags that came with imports/ });
    expect(imported).not.toBeChecked();
    await user.click(imported);
    await user.click(screen.getByRole('button', { name: 'Redo AI tags' }));
    expect(aiApi.redoTags).not.toHaveBeenCalled();
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Clear and redo' }));
    expect(await screen.findByText(/9 entries are waiting for new ones/)).toBeInTheDocument();
    expect(aiApi.redoTags).toHaveBeenCalledWith(true);
    expect(screen.getByText(/entries still to be tagged again/)).toBeInTheDocument();
  });

  it('offers to remove the AI\'s tags when they\'re turned off', async () => {
    const user = userEvent.setup();
    const auth = fakeAuth({}, { aiEnabled: true, aiAutoTags: true });
    vi.mocked(settingsApi.update).mockResolvedValue({ ...auth.settings!, aiAutoTags: false });
    renderApp(<AiSection />, { auth });
    await user.click(screen.getByRole('switch', { name: 'Tag entries by theme' }));
    await user.click(await screen.findByRole('button', { name: 'Keep them' }));
    expect(aiApi.deleteTags).not.toHaveBeenCalled();
    await user.click(screen.getByRole('switch', { name: 'Tag entries by theme' }));
    await user.click(await screen.findByRole('button', { name: 'Remove AI tags' }));
    await waitFor(() => expect(aiApi.deleteTags).toHaveBeenCalled());
  });
});
