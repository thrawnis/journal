import { beforeEach, describe, expect, it, vi } from 'vitest';
import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Editor as CoreEditor } from '@tiptap/core';
import DayCard from '../components/DayCard';
import Editor from '../components/Editor';
import TagEditor from '../components/TagEditor';
import Combine from '../pages/Combine';
import PeriodDialog from '../components/PeriodDialog';
import { editorExtensions, roundTrip } from '../components/editorExtensions';
import { entriesApi, journalsApi, tagsApi } from '../api/journal';
import type { CombineDay, TagSummary } from '../api/types';
import { renderMarkdown } from '../utils/markdown';
import { addJournal, hashtagLine, journalPart, removeJournal, separateDays, startIn, startPart, separateHashtags, splitSections, withoutHashtags } from '../utils/sections';
import { tagStore } from '../utils/tagStore';
import { makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  journalsApi: { combinePreview: vi.fn(), combine: vi.fn(), undoCombine: vi.fn() },
  entriesApi: { setTags: vi.fn(), get: vi.fn(), save: vi.fn(), create: vi.fn(), setPeriod: vi.fn() },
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

  it('starts a journal\'s part at the end, unless writing there is in it already', () => {
    expect(startPart('Up early.\n', J, 'Work', false)).toBe('Up early.\n\n#Work\n');
    expect(startPart('Up early.\n', J, 'Work', true)).toBeNull();
    expect(startPart('#Work\n\nBudget.\n', J, 'Work', false)).toBeNull();
    expect(startPart('#Work\n\nBudget.\n\n#Family\n\nDinner.\n', J, 'Work', false)).toBe('#Work\n\nBudget.\n\n#Family\n\nDinner.\n\n#Work\n');
    expect(startPart('', J, 'R&D_x', false)).toBe('#R&amp;D\\_x\n');
  });

  it('knows which days still have separate entries; private journals\' don\'t count', () => {
    const hidden = makeEntry('2026-03-01', 'x', 1, { id: 'p', tags: [{ id: 4, name: 'Secret', source: 'user', journal: true }] });
    const a = makeEntry('2026-03-01', 'a', 1, { id: 'a' }), b = makeEntry('2026-03-01', 'b', 1, { id: 'b' });
    expect([...separateDays([a, hidden], [work, secret])]).toEqual([]);
    expect([...separateDays([a, hidden, b], [work, secret])]).toEqual(['2026-03-01']);
  });

  it('opens a day already written with a new part for the journal, saved only once something is written', async () => {
    const entry = makeEntry('2026-03-01', 'Up early.\n', 1, { id: 'e1' });
    renderApp(<DayCard date="2026-03-01" entry={entry} today="2026-03-05" onEntryChange={() => {}} startEditing addPart={work} />);
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ });
    await waitFor(() => expect([...box.querySelectorAll('p')].map(p => p.textContent)).toEqual(['Up early.', '#Work', '']));
    await act(() => new Promise(r => setTimeout(r, 1200)));
    expect(entriesApi.save).not.toHaveBeenCalled();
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

  it('writes the hashtag over an entry without any, and otherwise starts a part at the end', () => {
    expect(addJournal('', J, 'Work')).toEqual({ text: '#Work\n', whole: false });
    expect(addJournal('Budget.\n', J, 'Work')).toEqual({ text: '#Work\n\nBudget.\n', whole: true });
    expect(addJournal('#Work\n\nBudget.\n', J, 'Family')).toEqual({ text: '#Work\n\nBudget.\n\n#Family\n', whole: false });
    expect(addJournal('#work\n\nBudget.\n', J, 'Work')).toBeNull();
  });

  it('takes a hashtag out unless its part would end up in another journal', () => {
    expect(removeJournal('#Work\n\nBudget.\n', J, 'Work')).toBe('Budget.\n');
    expect(removeJournal('#Work #Family\n\nParty.\n', J, 'Work')).toBe('#Family\n\nParty.\n');
    expect(removeJournal('#Work\n\nBudget.\n\n#Family\n', J, 'Family')).toBe('#Work\n\nBudget.\n\n');
    expect(removeJournal('#Work\n\nBudget.\n\n#Family\n\nDinner.\n', J, 'Work')).toBe('Budget.\n\n#Family\n\nDinner.\n');
    expect(removeJournal('#Work\n\nBudget.\n\n#Family\n\nDinner.\n', J, 'Family')).toBeNull();
    expect(removeJournal('Up early.\n\n#Work\n\nBudget.\n', J, 'Work')).toBe('Up early.\n\n\nBudget.\n');
    expect(withoutHashtags('#Work\n\nBudget.\n\n#Nope', J)).toBe('Budget.\n\n#Nope');
    expect(startIn('Work', J, '#Family\n\nx')).toBe('#Family\n\nx');
    expect(startIn('Work', J, 'Grateful for:')).toBe('#Work\n\nGrateful for:');
  });

  const section = (t: TagSummary) => ({ id: t.id, name: t.name, source: 'section' as const, journal: true, color: t.color });

  it('chooses a journal under an entry by writing its hashtag, not by a tag', async () => {
    const user = userEvent.setup(), onEntryChange = vi.fn();
    const entry = makeEntry('2026-03-01', 'Budget.\n', 4, { id: 'e1' });
    const saved = makeEntry('2026-03-01', '#Work\n\nBudget.\n', 5, { id: 'e1', tags: [section(work)] });
    vi.mocked(entriesApi.save).mockResolvedValue({ entry: saved } as never);
    renderApp(<DayCard date="2026-03-01" entry={entry} today="2026-03-05" onEntryChange={onEntryChange} />);
    await user.click(screen.getByRole('button', { name: 'Add to a journal' }));
    await user.click(screen.getByRole('menuitemcheckbox', { name: '#Work' }));
    await waitFor(() => expect(entriesApi.save).toHaveBeenCalledWith('e1', '#Work\n\nBudget.\n', 4));
    expect(entriesApi.setTags).not.toHaveBeenCalled();
    await waitFor(() => expect(onEntryChange).toHaveBeenCalledWith('e1', saved));
  });

  it('starts a part for another journal in the editor, and says when a hashtag is for the text to change', async () => {
    const user = userEvent.setup();
    const entry = makeEntry('2026-03-01', '#Work\n\nBudget.\n\n#R&amp;D\\_x\n\nLab.\n', 1, { id: 'e1', tags: [section(work), section(odd)] });
    vi.mocked(entriesApi.save).mockResolvedValue({ entry } as never);
    renderApp(<DayCard date="2026-03-01" entry={entry} today="2026-03-05" onEntryChange={() => {}} />);
    // The labels are the hashtags.
    expect(screen.getAllByRole('link').map(l => l.textContent)).toEqual(expect.arrayContaining(['#R&D_x', '#Work']));
    await user.click(screen.getByRole('button', { name: 'Journals' }));
    expect(screen.getByRole('menuitemcheckbox', { name: /#R&D_x.*change it in the text/ })).toBeDisabled();
    expect(screen.getByRole('menuitemcheckbox', { name: '#Work' })).toBeEnabled();
    await user.click(screen.getByRole('menuitemcheckbox', { name: '#Family' }));
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ });
    await waitFor(() => expect([...box.querySelectorAll('p')].map(p => p.textContent).slice(-2)).toEqual(['#Family', '']));
    await waitFor(() => expect(entriesApi.save).toHaveBeenCalledWith('e1', expect.stringMatching(/Lab\.\n\n#Family\n$/), 1), { timeout: 3000 });
  });

  it('starts new writing under the default journal\'s hashtag, saved only once something is written', async () => {
    vi.mocked(tagsApi.list).mockResolvedValue([{ ...work, isDefault: true }, family]);
    await tagStore.refresh();
    renderApp(<DayCard date="2026-03-01" entry={null} today="2026-03-05" onEntryChange={() => {}} startEditing />);
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ });
    await waitFor(() => expect([...box.querySelectorAll('p')].map(p => p.textContent)).toEqual(['#Work', '']));
    await act(() => new Promise(r => setTimeout(r, 1200)));   // longer than a save waits
    expect(entriesApi.save).not.toHaveBeenCalled();
  });

  it('ticks private journals, which have no hashtag, and takes a journal\'s name typed as a tag for the journal', async () => {
    const user = userEvent.setup(), onJournal = vi.fn();
    vi.mocked(entriesApi.setTags).mockResolvedValue(makeEntry('2026-03-01', 'x'));
    renderApp(<TagEditor date="2026-03-01" onChange={() => {}} onJournal={onJournal} tags={[section(work), { id: 9, name: 'food', source: 'user' }]} />);
    await user.click(screen.getByRole('button', { name: 'Journals' }));
    await user.click(screen.getByRole('menuitemcheckbox', { name: /Secret/ }));
    expect(entriesApi.setTags).toHaveBeenLastCalledWith('2026-03-01', ['food', 'Secret']);
    expect(onJournal).not.toHaveBeenCalled();
    await user.keyboard('{Escape}');
    await user.click(screen.getByRole('button', { name: 'Add tag' }));
    await user.type(screen.getByLabelText('New tag'), 'family{Enter}');
    await waitFor(() => expect(onJournal).toHaveBeenCalledWith('Family', true));
    expect(entriesApi.setTags).toHaveBeenCalledTimes(1);
  });
});

describe('one entry a day', () => {
  const taken = (entry: ReturnType<typeof makeEntry>) => ({ response: { status: 409, data: { code: 'day_taken', message: 'Taken.', entry } } });
  const there = makeEntry('2026-03-01', 'Up early.\n', 3, { id: 'there' });

  it('hands over the entry a day already has, with the journal to add to', async () => {
    const user = userEvent.setup(), onSaved = vi.fn();
    vi.mocked(entriesApi.create).mockRejectedValue(taken(there));
    renderApp(<PeriodDialog defaultDate="2026-03-01" journal={work} onClose={() => {}} onSaved={onSaved} />);
    await user.click(screen.getByRole('button', { name: 'Create' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(there, { journal: work }));
  });

  it('asks before an entry moved to a taken day becomes part of it', async () => {
    const user = userEvent.setup(), onSaved = vi.fn();
    const moving = makeEntry('2026-03-02', 'Call.\n', 1, { id: 'moving' });
    vi.mocked(entriesApi.setPeriod).mockRejectedValueOnce(taken(there)).mockRejectedValueOnce(taken(there)).mockResolvedValue(there);
    renderApp(<PeriodDialog entry={moving} defaultDate="2026-03-02" onClose={() => {}} onSaved={onSaved} />);
    const date = screen.getByLabelText('Date');
    await user.clear(date); await user.type(date, '2026-03-01');
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Cancel' }));
    expect(onSaved).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'Save' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Add it' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledWith(there));
    expect(entriesApi.setPeriod).toHaveBeenLastCalledWith('moving', '2026-03-01', '', true);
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
