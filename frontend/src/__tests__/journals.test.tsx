import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import TagEditor from '../components/TagEditor';
import JournalSwitcher from '../components/JournalSwitcher';
import PeriodDialog from '../components/PeriodDialog';
import JournalsSection from '../pages/settings/JournalsSection';
import TagsSection from '../pages/settings/TagsSection';
import { entriesApi, tagsApi } from '../api/journal';
import type { Tag, TagSummary } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { journalsFirst, nextColor } from '../utils/journals';
import { httpError, makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  journalsApi: { privateStatus: vi.fn(async () => ({ count: 0, shownUntil: null })), showPrivate: vi.fn(), hidePrivate: vi.fn(), setPrivate: vi.fn(), setReminder: vi.fn(), setDefault: vi.fn() },
  remindersApi: { get: vi.fn(async () => ({ serverConfigured: true, email: 'me@example.com', emailVerified: true, codePending: false, enabled: true, hour: 9, minute: 0, timeZoneId: null, lastSentAt: null, lastError: null, daily: true })) },
  entriesApi: { setTags: vi.fn(), create: vi.fn() },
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

  it('shows an entry\'s journals as colored chips before its tags, linking to the journal', async () => {
    const tags: Tag[] = [{ id: 1, name: 'family', source: 'user' }, { id: 9, name: 'Travel', source: 'user', journal: true, color: 'teal' }];
    renderApp(<TagEditor date="2026-06-01" tags={tags} onChange={() => {}} />);
    const links = screen.getAllByRole('link');
    expect(links.map(l => l.textContent)).toEqual(['Travel', 'family']);
    expect(links[0]).toHaveAttribute('href', '/?journal=9');
    expect(links[0].parentElement?.getAttribute('style')).toContain('--journal-teal');
    expect(screen.getByRole('button', { name: 'Take out of the Travel journal' })).toBeInTheDocument();
  });

  it('ticks journals on and off from the journal menu, or makes a new one there', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    vi.mocked(entriesApi.setTags).mockResolvedValue(makeEntry('2026-06-01', 'x'));
    vi.mocked(tagsApi.newJournal).mockResolvedValue({ id: 10, name: 'Dreams', kind: 'journal', color: 'green' });
    renderApp(<TagEditor date="2026-06-01" tags={[{ id: 1, name: 'family', source: 'user' }, { id: 9, name: 'Travel', source: 'user', journal: true, color: 'teal' }]} onChange={onChange} />);
    await user.click(screen.getByRole('button', { name: 'Journals' }));
    const menu = screen.getByRole('menu', { name: 'Journals' });
    // Every journal, ticked where the entry is in it; tags aren't journals.
    const items = within(menu).getAllByRole('menuitemcheckbox');
    expect(items.map(i => [i.textContent, i.getAttribute('aria-checked')])).toEqual([['Travel', 'true'], ['Work', 'false']]);
    await user.click(items[1]);
    expect(entriesApi.setTags).toHaveBeenLastCalledWith('2026-06-01', ['family', 'Travel', 'Work']);
    await user.click(within(menu).getByRole('menuitemcheckbox', { name: 'Travel' }));
    expect(entriesApi.setTags).toHaveBeenLastCalledWith('2026-06-01', ['family']);

    await user.type(within(menu).getByLabelText('New journal name'), 'Dreams');
    await user.click(within(menu).getByRole('button', { name: 'Add' }));
    await waitFor(() => expect(tagsApi.newJournal).toHaveBeenCalledWith('Dreams', 'green'));
    await waitFor(() => expect(entriesApi.setTags).toHaveBeenLastCalledWith('2026-06-01', ['family', 'Travel', 'Dreams']));
    expect(within(menu).getByLabelText('New journal name')).toHaveValue('');

    await user.keyboard('{Escape}');
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
  });

  it('offers to make the first journal from an entry', async () => {
    const user = userEvent.setup();
    vi.mocked(tagsApi.list).mockResolvedValue([family]);
    await tagStore.refresh();
    vi.mocked(entriesApi.setTags).mockResolvedValue(makeEntry('2026-06-01', 'x'));
    vi.mocked(tagsApi.newJournal).mockResolvedValue({ id: 10, name: 'Travel', kind: 'journal', color: 'blue' });
    renderApp(<TagEditor date="2026-06-01" tags={[]} onChange={() => {}} />);
    await user.click(screen.getByRole('button', { name: 'Add to a journal' }));
    expect(screen.getByRole('menu')).toHaveTextContent('Name your first one');
    await user.type(screen.getByLabelText('New journal name'), 'Travel{Enter}');
    await waitFor(() => expect(entriesApi.setTags).toHaveBeenCalledWith('2026-06-01', ['Travel']));
  });

  it('puts a new entry in the journal being viewed, unless that is unticked', async () => {
    const user = userEvent.setup();
    const made = makeEntry('2026-06-01', '', 0, { id: 'n1' });
    const tagged = { ...made, tags: [{ id: 9, name: 'Travel', source: 'user' as const, journal: true, color: 'teal' as const }] };
    vi.mocked(entriesApi.create).mockResolvedValue(made);
    vi.mocked(entriesApi.setTags).mockResolvedValue(tagged);
    const onSaved = vi.fn();
    renderApp(<PeriodDialog defaultDate="2026-06-01" journal={travel} onClose={() => {}} onSaved={onSaved} />);
    expect(screen.getByRole('checkbox', { name: /Put it in the Travel journal/ })).toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(tagged));
    expect(entriesApi.setTags).toHaveBeenCalledWith('n1', ['Travel']);
  });

  it('leaves a new entry out of the journal being viewed when that is unticked', async () => {
    const user = userEvent.setup();
    const made = makeEntry('2026-06-01', '', 0, { id: 'n1' });
    vi.mocked(entriesApi.create).mockResolvedValue(made);
    const onSaved = vi.fn();
    renderApp(<PeriodDialog defaultDate="2026-06-01" journal={travel} onClose={() => {}} onSaved={onSaved} />);
    await user.click(screen.getByRole('checkbox', { name: /Put it in the Travel journal/ }));
    await user.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(made));
    expect(entriesApi.setTags).not.toHaveBeenCalled();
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

  it('makes journals and changes their color in Settings; the Tags screen leaves them out', async () => {
    vi.mocked(tagsApi.newJournal).mockResolvedValue({ id: 10, name: 'Dreams', kind: 'journal', color: 'purple' });
    vi.mocked(tagsApi.setColor).mockResolvedValue({ id: 9, color: 'red' });
    renderApp(<JournalsSection />);
    expect(await screen.findByText('3 entries')).toHaveAttribute('href', '/?journal=9');
    await userEvent.click(within(screen.getByRole('group', { name: 'Color of Travel' })).getByRole('radio', { name: 'Red' }));
    expect(tagsApi.setColor).toHaveBeenCalledWith(9, 'red');

    await userEvent.type(screen.getByLabelText('Name'), 'Dreams');
    await userEvent.click(within(screen.getByRole('group', { name: 'Color' })).getByRole('radio', { name: 'Purple' }));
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
