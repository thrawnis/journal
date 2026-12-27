import { beforeEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Editor as CoreEditor } from '@tiptap/core';
import DayCard from '../components/DayCard';
import Editor from '../components/Editor';
import TagEditor from '../components/TagEditor';
import Combine from '../pages/Combine';
import { editorExtensions, roundTrip } from '../components/editorExtensions';
import { entriesApi, journalsApi, tagsApi } from '../api/journal';
import type { CombineDay, TagSummary } from '../api/types';
import { renderMarkdown } from '../utils/markdown';
import { hashtagLine, journalPart, separateHashtags, splitSections } from '../utils/sections';
import { tagStore } from '../utils/tagStore';
import { makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  journalsApi: { combinePreview: vi.fn(), combine: vi.fn(), undoCombine: vi.fn() },
  entriesApi: { setTags: vi.fn(), get: vi.fn() },
  tagsApi: { list: vi.fn() },
  aiApi: {}, photosApi: {}, voiceApi: {}, templatesApi: { list: vi.fn(async () => []) },
}));

const work: TagSummary = { id: 1, name: 'Work', count: 0, aiCount: 0, kind: 'journal', color: 'green' };
const family: TagSummary = { id: 2, name: 'Family', count: 0, aiCount: 0, kind: 'journal', color: 'pink' };
const odd: TagSummary = { id: 3, name: 'R&D_x', count: 0, aiCount: 0, kind: 'journal', color: 'blue' };
const secret: TagSummary = { id: 4, name: 'Secret', count: 0, aiCount: 0, kind: 'journal', color: 'red', private: true };
const J = [work, family, odd];
const show = (t: string) => splitSections(t, J).map(s => `${s.journals.map(j => j.name).join('+')}:${s.text.replace(/\n/g, '/')}`).join(' | ');

beforeEach(async () => {
  vi.clearAllMocks();
  vi.mocked(tagsApi.list).mockResolvedValue([...J, secret]);
  await tagStore.refresh();
});

describe('journal hashtags', () => {
  // The same cases as the server's JournalSectionTests.
  it.each([
    ['Intro.\n\n#Work\n\nBudget.\n\n#family\nDinner.\n', ':Intro. | Work:Budget. | Family:Dinner.'],
    ['#Family #Work\n\nParty.\n', 'Family+Work:Party.'],
    ['\\#Work\n\nx', 'Work:x'],
    ['#R&amp;D\\_x\n\nLab.\n', 'R&D_x:Lab.'],
    ['#Wrok\n\nx', ':#Wrok//x'], ['#Work is hard', ':#Work is hard'], ['# Work\n\nx', ':# Work//x'], ['text\n#Work', ':text/#Work'],
    ['```\n\n#Work\n```\n\n#Family\n\ny', ':```//#Work/``` | Family:y'],
  ])('reads %j', (text, expected) => expect(show(text)).toBe(expected));

  it('picks out one journal\'s part', () => {
    const t = 'Up early.\n\n#Work\n\nBudget.\n\n#Family\n\nDinner.\n';
    expect(journalPart(t, J, 'Work', false)).toBe('#Work\n\nBudget.');
    expect(journalPart(t, J, 'Work', true)).toBe('Up early.\n\n#Work\n\nBudget.');
    expect(journalPart('No hashtags', J, 'Work', true)).toBeNull();
    expect(journalPart('#Work\n\nAll of it', J, 'Work', false)).toBeNull();
  });

  it('shows hashtags as colored labels, never from HTML in the writing', () => {
    const html = renderMarkdown('#Work\n\nBudget **now**.\n\n#Secret\n\nx', { journals: J });
    expect(html).toContain('<section class="journal-section" data-color="green">');
    expect(html).toContain('<span class="journal-hash" data-color="green">#Work</span>');
    expect(html).toContain('<strong>now</strong>');
    expect(html).toContain('<p>#Secret</p>');
    expect(renderMarkdown('<span class="journal-hash" data-color="red">x</span>', { journals: J })).not.toContain('journal-hash');
    // Blurred entries hide the journals' names too.
    expect(renderMarkdown('#Work\n\nBudget', { journals: J, whole: true })).not.toContain('Work');
  });

  it('highlights them in the rich editor, which keeps them as they are', () => {
    expect(roundTrip('#Work\n\nDone')).toBe('#Work\n\nDone');
    expect(show(roundTrip(`${hashtagLine(['R&D_x', 'Work'])}\n\nLab`))).toBe('R&D_x+Work:Lab');
    expect(separateHashtags('#Work\nBudget', J)).toBe('#Work\n\nBudget');
    const e = new CoreEditor({ extensions: editorExtensions(), content: 'Hi\n\n#Work #Family\n\n#Nope', contentType: 'markdown' });
    expect([...e.view.dom.querySelectorAll('.journal-hash')].map(x => [x.textContent, x.getAttribute('data-color')])).toEqual([['#Work', 'green'], ['#Family', 'pink']]);
    e.destroy();
  });

  it('offers the journals after # and writes the chosen one', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    render(<Editor initial="Up early." onChange={onChange} mode="rich" onModeChange={() => {}} label="Entry" />);
    await user.click(await screen.findByRole('button', { name: 'Journal hashtag' }));
    const menu = await screen.findByRole('listbox', { name: 'Journals' });
    expect(within(menu).getAllByRole('option').map(o => o.textContent)).toEqual(['#Work', '#Family', '#R&D_x']);
    await user.click(within(menu).getByRole('option', { name: '#Family' }));
    expect(onChange.mock.lastCall![0].trim()).toMatch(/^Up early\.\n\n#Family/);
    await waitFor(() => expect(screen.queryByRole('listbox')).not.toBeInTheDocument());
  });

  it('shows only the part for the journal being viewed, and the rest on request', async () => {
    const user = userEvent.setup();
    const entry = makeEntry('2026-03-01', '#Work\n\nBudget.\n\n#Family\n\nDinner.\n', 1, { tags: [{ id: 1, name: 'Work', source: 'section', journal: true, color: 'green' }] });
    renderApp(<DayCard date="2026-03-01" entry={entry} today="2026-03-05" onEntryChange={() => {}} journal={work} />);
    expect(screen.getByText('Budget.')).toBeInTheDocument();
    expect(screen.queryByText('Dinner.')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Show the whole entry' }));
    expect(screen.getByText('Dinner.')).toBeInTheDocument();
  });

  it('never sends hashtag journals as ticked ones, and doesn\'t offer to take them out', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.setTags).mockResolvedValue(makeEntry('2026-03-01', 'x'));
    renderApp(<TagEditor date="2026-03-01" onChange={() => {}} tags={[{ id: 1, name: 'Work', source: 'section', journal: true, color: 'green' }, { id: 9, name: 'food', source: 'user' }]} />);
    expect(screen.queryByRole('button', { name: /Take out of the Work/ })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /journal/i }));
    await user.click(screen.getByRole('menuitemcheckbox', { name: 'Family' }));
    expect(entriesApi.setTags).toHaveBeenLastCalledWith('2026-03-01', ['food', 'Family']);
  });
});

describe('combining a day\'s entries', () => {
  const day = (date: string, patch: Partial<CombineDay> = {}): CombineDay => ({
    date, content: '#Work\n\nBudget.\n\n#Family\n\nDinner.\n', blurred: false, photos: 1, voiceNotes: 0, problem: null,
    entries: [{ id: `${date}-a`, version: 1, words: 1, journals: [{ id: 1, name: 'Work', source: 'user', journal: true, color: 'green' }] }, { id: `${date}-b`, version: 2, words: 1, journals: [] }], ...patch,
  });

  it('previews, combines only the ticked days once confirmed, and undoes it', async () => {
    const user = userEvent.setup();
    const two = [day('2026-03-02'), day('2026-03-01'), day('2026-02-01', { problem: 'Too long.' })];
    vi.mocked(journalsApi.combinePreview).mockResolvedValue(two);
    vi.mocked(journalsApi.combine).mockResolvedValue({ combined: [{ date: '2026-03-02', id: 'new', from: ['a', 'b'] }], skipped: [] });
    vi.mocked(journalsApi.undoCombine).mockResolvedValue({ undone: 1, failed: [] });
    renderApp(<Combine />);
    expect(await screen.findByRole('button', { name: 'Combine 2 days' })).toBeEnabled();
    await user.click(screen.getByRole('button', { name: /^Preview .*March 2/ }));
    expect(screen.getByText('Dinner.')).toBeInTheDocument();
    await user.click(screen.getByRole('checkbox', { name: /March 1/ }));
    await user.click(screen.getByRole('button', { name: 'Combine 1 day' }));
    expect(journalsApi.combine).not.toHaveBeenCalled();
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Combine 1 day' }));
    await waitFor(() => expect(journalsApi.combine).toHaveBeenCalledWith([two[0]]));
    await user.click(await screen.findByRole('button', { name: 'Undo' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Undo' }));
    await waitFor(() => expect(journalsApi.undoCombine).toHaveBeenCalledWith([{ date: '2026-03-02', id: 'new', from: ['a', 'b'] }]));
    expect(await screen.findByText(/1 day put back/)).toBeInTheDocument();
    await act(async () => {});
  });
});
