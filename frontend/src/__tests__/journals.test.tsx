import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import TagEditor from '../components/TagEditor';
import JournalSwitcher from '../components/JournalSwitcher';
import JournalsSection from '../pages/settings/JournalsSection';
import TagsSection from '../pages/settings/TagsSection';
import { entriesApi, tagsApi } from '../api/journal';
import type { Tag, TagSummary } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { journalsFirst, nextColor } from '../utils/journals';
import { httpError, makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  entriesApi: { setTags: vi.fn() },
  tagsApi: { list: vi.fn(), newJournal: vi.fn(), setColor: vi.fn(), rename: vi.fn(), remove: vi.fn(), setKind: vi.fn(), merge: vi.fn() },
}));

const travel: TagSummary = { id: 9, name: 'Travel', count: 3, aiCount: 0, kind: 'journal', color: 'teal' };
const work: TagSummary = { id: 8, name: 'Work', count: 0, aiCount: 0, kind: 'journal', color: 'blue' };
const family: TagSummary = { id: 1, name: 'family', count: 5, aiCount: 0, kind: 'topic' };

beforeEach(async () => {
  vi.clearAllMocks();
  vi.mocked(tagsApi.list).mockResolvedValue([family, travel, work]);
  await tagStore.refresh();
});

describe('journals', () => {
  it('puts journals first, then the other tags', () => {
    const tags: Tag[] = [{ id: 1, name: 'b', source: 'user' }, { id: 2, name: 'Z', source: 'user', journal: true }, { id: 3, name: 'a', source: 'user', journal: true }];
    expect(journalsFirst(tags).map(t => t.name)).toEqual(['a', 'Z', 'b']);
    expect(nextColor([{ color: 'blue' }, { color: 'green' }])).toBe('teal');
  });

  it('shows an entry\'s journals as coloured chips before its tags, linking to the journal', async () => {
    const tags: Tag[] = [{ id: 1, name: 'family', source: 'user' }, { id: 9, name: 'Travel', source: 'user', journal: true, color: 'teal' }];
    renderApp(<TagEditor date="2026-06-01" tags={tags} onChange={() => {}} />);
    const links = screen.getAllByRole('link');
    expect(links.map(l => l.textContent)).toEqual(['Travel', 'family']);
    expect(links[0]).toHaveAttribute('href', '/?journal=9');
    expect(links[0].parentElement?.getAttribute('style')).toContain('--journal-teal');
    expect(screen.getByRole('button', { name: 'Take out of the Travel journal' })).toBeInTheDocument();
  });

  it('adds an entry to a journal from the list, or to a new one', async () => {
    const onChange = vi.fn();
    vi.mocked(entriesApi.setTags).mockResolvedValue(makeEntry('2026-06-01', 'x'));
    vi.mocked(tagsApi.newJournal).mockResolvedValue({ id: 10, name: 'Dreams', kind: 'journal', color: 'green' });
    renderApp(<TagEditor date="2026-06-01" tags={[{ id: 9, name: 'Travel', source: 'user', journal: true, color: 'teal' }]} onChange={onChange} />);
    const pick = screen.getByRole('combobox', { name: 'Add to a journal' });
    // Journals it's already in aren't offered again; tags aren't journals.
    expect(within(pick).getAllByRole('option').map(o => o.textContent)).toEqual(['+ Journal', 'Work', 'New journal…']);
    await userEvent.selectOptions(pick, 'Work');
    expect(entriesApi.setTags).toHaveBeenCalledWith('2026-06-01', ['Travel', 'Work']);

    await userEvent.selectOptions(screen.getByRole('combobox', { name: 'Add to a journal' }), 'New journal…');
    await userEvent.type(await screen.findByRole('textbox'), 'Dreams');
    await userEvent.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(tagsApi.newJournal).toHaveBeenCalledWith('Dreams', 'green'));
    await waitFor(() => expect(entriesApi.setTags).toHaveBeenLastCalledWith('2026-06-01', ['Travel', 'Dreams']));
  });

  it('switches the feed between all journals and one', async () => {
    const onChange = vi.fn();
    renderApp(<JournalSwitcher value={null} onChange={onChange} />);
    const select = screen.getByRole('combobox', { name: 'Journal' });
    expect(within(select).getAllByRole('option').map(o => o.textContent)).toEqual(['All journals', 'Travel', 'Work']);
    await userEvent.selectOptions(select, 'Travel');
    expect(onChange).toHaveBeenCalledWith(9);
  });

  it('is hidden until there is a journal', async () => {
    vi.mocked(tagsApi.list).mockResolvedValue([family]);
    await tagStore.refresh();
    renderApp(<JournalSwitcher value={null} onChange={() => {}} />);
    expect(screen.queryByRole('combobox', { name: 'Journal' })).not.toBeInTheDocument();
  });

  it('makes journals and changes their colour in Settings; the Tags screen leaves them out', async () => {
    vi.mocked(tagsApi.newJournal).mockResolvedValue({ id: 10, name: 'Dreams', kind: 'journal', color: 'purple' });
    vi.mocked(tagsApi.setColor).mockResolvedValue({ id: 9, color: 'red' });
    renderApp(<JournalsSection />);
    expect(await screen.findByText('3 entries')).toHaveAttribute('href', '/?journal=9');
    await userEvent.click(within(screen.getByRole('group', { name: 'Colour of Travel' })).getByRole('radio', { name: 'Red' }));
    expect(tagsApi.setColor).toHaveBeenCalledWith(9, 'red');

    await userEvent.type(screen.getByLabelText('Name'), 'Dreams');
    await userEvent.click(within(screen.getByRole('group', { name: 'Colour' })).getByRole('radio', { name: 'Purple' }));
    await userEvent.click(screen.getByRole('button', { name: 'Create journal' }));
    await waitFor(() => expect(tagsApi.newJournal).toHaveBeenCalledWith('Dreams', 'purple'));
  });

  it('asks before making an existing tag a journal, and shows why one could not be made', async () => {
    vi.mocked(tagsApi.newJournal).mockRejectedValue(httpError(409, { message: 'There\'s already a journal called "family".' }));
    renderApp(<JournalsSection />);
    await userEvent.type(await screen.findByLabelText('Name'), 'Family');
    await userEvent.click(screen.getByRole('button', { name: 'Create journal' }));
    expect(await screen.findByText(/Its 5 entries go into the journal/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Make it a journal' }));
    expect(await screen.findByText(/already a journal called/)).toBeInTheDocument();
  });

  it('confirms before deleting a journal', async () => {
    vi.mocked(tagsApi.remove).mockResolvedValue(undefined as never);
    renderApp(<JournalsSection />);
    const row = (await screen.findByText('Travel')).closest('li')!;
    await userEvent.click(within(row).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText(/Its 3 entries stay in your journal/)).toBeInTheDocument();
    expect(tagsApi.remove).not.toHaveBeenCalled();
    await userEvent.click(screen.getAllByRole('button', { name: 'Delete' }).at(-1)!);
    await waitFor(() => expect(tagsApi.remove).toHaveBeenCalledWith(9));
  });

  it('keeps journals off the Tags screen', async () => {
    renderApp(<TagsSection />);
    expect(await screen.findByText('family')).toBeInTheDocument();
    expect(screen.queryByText('Travel')).not.toBeInTheDocument();
  });
});
