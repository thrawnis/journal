import { beforeEach, describe, expect, it, vi } from 'vitest';
import { act, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import DayCard from '../components/DayCard';
import { entriesApi, aiApi } from '../api/journal';
import { httpError, makeEntry, renderApp, fakeAuth } from '../test/render';
import { unsaved } from '../utils/unsaved';
import { moodStore } from '../utils/moodStore';
import type { Entry } from '../api/types';

vi.mock('../api/journal', () => ({
  entriesApi: { save: vi.fn(), remove: vi.fn(), setTags: vi.fn(), revisions: vi.fn(), revision: vi.fn(), restore: vi.fn(), get: vi.fn(), setPeriod: vi.fn(), star: vi.fn(), mood: vi.fn(), moods: vi.fn(async () => []) },
  aiApi: { process: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
}));

const save = vi.mocked(entriesApi.save);

function setup(entry: Entry | null, date = '2026-12-02') {
  const onChange = vi.fn();
  const utils = renderApp(<DayCard date={date} entry={entry} today="2026-12-02" onEntryChange={onChange} />);
  return { onChange, ...utils };
}

beforeEach(() => {
  vi.clearAllMocks();
  unsaved.clear();
  localStorage.setItem('journal.editorMode', 'markdown');   // a plain textarea is easiest to type into in tests
});

describe('DayCard', () => {
  it('invites writing on an empty day', () => {
    setup(null);
    expect(screen.getByText('Today')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /How was today\? Tap to write/ })).toBeInTheDocument();
  });

  it('shows the day\'s writing, tags and word count', () => {
    setup(makeEntry('2026-12-02', 'Went **hiking**', 3, { tags: [{ id: 1, name: 'outdoors', source: 'user' }, { id: 2, name: 'Sam', source: 'ai' }] }));
    expect(screen.getByText('hiking').tagName).toBe('STRONG');
    expect(screen.getByRole('link', { name: 'outdoors' })).toHaveAttribute('href', '/?tag=1');
    expect(screen.getByRole('img', { name: 'Added by AI' })).toBeInTheDocument();
    expect(screen.getByText(/2 words/)).toBeInTheDocument();
  });

  it('autosaves as you type, with the version it loaded', async () => {
    const user = userEvent.setup();
    save.mockImplementation(async (date, content) => ({ status: 'saved', entry: makeEntry(date, content, 1) }));
    const { onChange } = setup(null);
    await user.click(screen.getByRole('button', { name: /Tap to write/ }));
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ });
    await user.type(box, 'Dear diary');
    await waitFor(() => expect(save).toHaveBeenCalledWith('2026-12-02', 'Dear diary\n', 0), { timeout: 3000 });
    expect(await screen.findByText('Saved')).toBeInTheDocument();
    expect(onChange).toHaveBeenCalledWith('2026-12-02', expect.objectContaining({ content: 'Dear diary\n', version: 1 }));
  });

  it('Done saves straight away and closes the editor', async () => {
    const user = userEvent.setup();
    save.mockImplementation(async (date, content) => ({ status: 'saved', entry: makeEntry(date, content, 2) }));
    setup(makeEntry('2026-12-02', 'Hi', 1));
    await user.click(screen.getByRole('button', { name: /Write for/ }));
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ });
    await user.type(box, ' there');
    await user.click(screen.getByRole('button', { name: 'Done' }));
    expect(save).toHaveBeenCalledWith('id-2026-12-02', 'Hi there\n', 1);
    await waitFor(() => expect(screen.queryByRole('textbox', { name: /Journal entry for/ })).not.toBeInTheDocument());
  });

  it('when another device saved first, asks which text to keep', async () => {
    const user = userEvent.setup();
    const theirs = makeEntry('2026-12-02', 'Written on my phone', 2);
    save.mockRejectedValueOnce(httpError(409, { message: 'changed', current: theirs }))
      .mockImplementation(async (date, content, base) => ({ status: 'saved', entry: makeEntry(date, content, base + 1) }));
    setup(makeEntry('2026-12-02', 'Start', 1));
    await user.click(screen.getByRole('button', { name: /Write for/ }));
    await user.type(await screen.findByRole('textbox', { name: /Journal entry for/ }), ' from laptop');
    expect(await screen.findByText('This entry was changed on another device.', {}, { timeout: 3000 })).toBeInTheDocument();
    await user.click(screen.getByText('See the other version'));
    expect(screen.getByText('Written on my phone')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Keep what I wrote' }));
    await waitFor(() => expect(save).toHaveBeenLastCalledWith('id-2026-12-02', 'Start from laptop\n', 2));
    expect(screen.queryByText('This entry was changed on another device.')).not.toBeInTheDocument();
  });

  it('can switch to the other device\'s version', async () => {
    const user = userEvent.setup();
    const theirs = makeEntry('2026-12-02', 'Phone text', 2);
    save.mockRejectedValueOnce(httpError(409, { current: theirs }));
    const { onChange } = setup(makeEntry('2026-12-02', 'Start', 1));
    await user.click(screen.getByRole('button', { name: /Write for/ }));
    await user.type(await screen.findByRole('textbox', { name: /Journal entry for/ }), '!');
    await user.click(await screen.findByRole('button', { name: 'Use the other version' }, { timeout: 3000 }));
    expect(onChange).toHaveBeenCalledWith('id-2026-12-02', theirs);
    expect(save).toHaveBeenCalledTimes(1);
  });

  it('shows "offline" and keeps the text when the server can\'t be reached', async () => {
    const user = userEvent.setup();
    save.mockRejectedValue(Object.assign(new Error('Network Error'), { code: 'ERR_NETWORK' }));
    setup(null);
    await user.click(screen.getByRole('button', { name: /Tap to write/ }));
    await user.type(await screen.findByRole('textbox', { name: /Journal entry for/ }), 'Keep me');
    expect(await screen.findByText(/Offline/, {}, { timeout: 3000 })).toBeInTheDocument();
    expect(unsaved.any()).toBe(true);
    // Done doesn't close the editor while the text isn't saved.
    await user.click(screen.getByRole('button', { name: 'Done' }));
    expect(screen.getByRole('textbox', { name: /Journal entry for/ })).toHaveValue('Keep me');
  });

  it('shows a refusal from the server and offers to try again', async () => {
    const user = userEvent.setup();
    save.mockRejectedValueOnce(httpError(400, { message: 'Entries can be at most 1,000,000 characters.' }))
      .mockImplementation(async (date, content) => ({ status: 'saved', entry: makeEntry(date, content, 1) }));
    setup(null);
    await user.click(screen.getByRole('button', { name: /Tap to write/ }));
    await user.type(await screen.findByRole('textbox', { name: /Journal entry for/ }), 'x');
    expect(await screen.findByText(/at most 1,000,000/, {}, { timeout: 3000 })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Saved')).toBeInTheDocument();
  });

  it('asks before deleting an entry', async () => {
    const user = userEvent.setup();
    vi.mocked(entriesApi.remove).mockResolvedValue({} as never);
    const { onChange } = setup(makeEntry('2026-12-01', 'Bye', 1), '2026-12-01');
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    await user.click(screen.getByRole('menuitem', { name: /Delete this entry/ }));
    expect(screen.getByRole('alertdialog')).toHaveTextContent(/Delete this entry for.*Trash/s);
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(entriesApi.remove).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    await user.click(screen.getByRole('menuitem', { name: /Delete this entry/ }));
    await user.click(screen.getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith('id-2026-12-01', null));
    expect(entriesApi.remove).toHaveBeenCalledWith('id-2026-12-01');
  });

  it('adds and removes tags', async () => {
    const user = userEvent.setup();
    const e = makeEntry('2026-12-02', 'Text', 1, { tags: [{ id: 1, name: 'work', source: 'user' }] });
    vi.mocked(entriesApi.setTags).mockImplementation(async (_date, names) => ({ ...e, tags: names.map((n, i) => ({ id: i + 1, name: n, source: 'user' as const })) }));
    const { onChange } = setup(e);
    await user.click(screen.getByRole('button', { name: 'Add tag' }));
    await user.type(screen.getByRole('combobox', { name: 'New tag' }), '#Family, WORK{Enter}');
    expect(entriesApi.setTags).toHaveBeenCalledWith('id-2026-12-02', ['work', 'Family']);
    await user.click(screen.getByRole('button', { name: 'Remove tag work' }));
    expect(entriesApi.setTags).toHaveBeenLastCalledWith('id-2026-12-02', []);
    expect(onChange).toHaveBeenCalled();
  });

  it('lets an unwritten day be tagged', async () => {
    const user = userEvent.setup();
    const tagged = makeEntry('2026-12-02', '', 0, { tags: [{ id: 7, name: 'travel', source: 'user' }] });
    vi.mocked(entriesApi.setTags).mockResolvedValue(tagged);
    const { onChange } = setup(null);
    await user.click(screen.getByRole('button', { name: 'Add tags' }));
    await user.type(screen.getByRole('combobox', { name: 'New tag' }), 'travel{Enter}');
    expect(entriesApi.setTags).toHaveBeenCalledWith('2026-12-02', ['travel']);
    await waitFor(() => expect(onChange).toHaveBeenCalledWith('2026-12-02', tagged));
  });

  it('offers "Summarize now" only when AI is on', async () => {
    const user = userEvent.setup();
    const e = makeEntry('2026-12-02', 'Text', 1);
    const off = setup(e);
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    expect(screen.queryByRole('menuitem', { name: /Summarize/ })).not.toBeInTheDocument();
    off.unmount();

    vi.mocked(aiApi.process).mockResolvedValue({} as never);
    vi.mocked(entriesApi.get).mockResolvedValue({ ...e, summary: 'A quiet day.' });
    renderApp(<DayCard date="2026-12-02" entry={e} today="2026-12-02" onEntryChange={vi.fn()} />, { auth: fakeAuth({}, { aiEnabled: true }) });
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    await user.click(screen.getByRole('menuitem', { name: /Summarize now/ }));
    await waitFor(() => expect(aiApi.process).toHaveBeenCalledWith('id-2026-12-02'));
  });

  it('registers unsaved work so closing the tab warns', async () => {
    const user = userEvent.setup();
    let release!: () => void;
    save.mockImplementation(() => new Promise(r => { release = () => r({ status: 'saved', entry: makeEntry('2026-12-02', 'x\n', 1) }); }));
    setup(null);
    await user.click(screen.getByRole('button', { name: /Tap to write/ }));
    await user.type(await screen.findByRole('textbox', { name: /Journal entry for/ }), 'x');
    expect(unsaved.any()).toBe(true);
    await waitFor(() => expect(save).toHaveBeenCalled(), { timeout: 3000 });
    await act(async () => { release(); });
    await waitFor(() => expect(unsaved.any()).toBe(false));
  });

  describe('a month or year entry', () => {
    const month = (patch: Partial<Entry> = {}) =>
      makeEntry('2019-06-01', 'Boxes everywhere', 4, { id: 'm1', precision: 'month', period: '2019-06', title: 'Moving house', ...patch });

    it('is headed by its title and month, not a day', () => {
      setup(month(), '2019-06-01');
      expect(screen.getByRole('heading', { name: 'Moving house' })).toBeInTheDocument();
      expect(screen.getByText(/June 2019 · no exact day/)).toBeInTheDocument();
      expect(screen.queryByText('Today')).not.toBeInTheDocument();
    });

    it('saves by its id', async () => {
      const user = userEvent.setup();
      save.mockResolvedValue({ status: 'saved', entry: month({ content: 'Boxes everywhere!', version: 5 }) });
      const { onChange } = setup(month(), '2019-06-01');
      await user.click(screen.getByRole('button', { name: 'Write for Moving house' }));
      await user.type(await screen.findByRole('textbox', { name: /Journal entry for Moving house/ }), '!');
      await act(async () => { await unsaved.flushAll(); });
      expect(save).toHaveBeenCalledWith('m1', 'Boxes everywhere!\n', 4);
      await waitFor(() => expect(onChange).toHaveBeenCalledWith('m1', expect.objectContaining({ version: 5 })));
    });

    it('can be moved to another month or year and retitled', async () => {
      const user = userEvent.setup();
      vi.mocked(entriesApi.setPeriod).mockResolvedValue(month({ date: '2018-01-01', precision: 'year', period: '2018', title: 'Packing' }));
      const { onChange } = setup(month(), '2019-06-01');
      await user.click(screen.getByRole('button', { name: 'More for this entry' }));
      await user.click(screen.getByRole('menuitem', { name: /Date and title/ }));
      await user.click(screen.getByLabelText('A year'));
      const year = screen.getByLabelText('Year');
      await user.clear(year);
      await user.type(year, '2018');
      const title = screen.getByLabelText('Title (optional)');
      await user.clear(title);
      await user.type(title, 'Packing');
      await user.click(screen.getByRole('button', { name: 'Save' }));
      expect(entriesApi.setPeriod).toHaveBeenCalledWith('m1', '2018', 'Packing');
      await waitFor(() => expect(onChange).toHaveBeenCalledWith('m1', expect.objectContaining({ period: '2018' })));
    });

    it('asks before it is deleted, naming it', async () => {
      const user = userEvent.setup();
      vi.mocked(entriesApi.remove).mockResolvedValue(undefined as never);
      const { onChange } = setup(month(), '2019-06-01');
      await user.click(screen.getByRole('button', { name: 'More for this entry' }));
      await user.click(screen.getByRole('menuitem', { name: /Delete this entry/ }));
      expect(await screen.findByRole('alertdialog')).toHaveTextContent('Delete “Moving house”?');
      await user.click(screen.getByRole('button', { name: 'Delete' }));
      await waitFor(() => expect(entriesApi.remove).toHaveBeenCalledWith('m1'));
      expect(onChange).toHaveBeenCalledWith('m1', null);
    });
  });

  describe('AI summaries', () => {
    const aiAuth = (autoSummary = true) => fakeAuth({}, { aiEnabled: true, aiServerConfigured: true, aiAutoSummary: autoSummary });

    it('never shows a summary of an earlier version, and picks up the new one once it is made', async () => {
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'], now: new Date('2026-12-02T10:00:30Z') });
      try {
        const stale = makeEntry('2026-12-02', 'Changed text', 2, { aiStale: true, summary: null, updatedAt: '2026-12-02T10:00:00Z' });
        const fresh = { ...stale, aiStale: false, summary: 'A quiet day.' };
        vi.mocked(entriesApi.get).mockResolvedValueOnce(stale).mockResolvedValueOnce(fresh);
        const onChange = vi.fn();
        renderApp(<DayCard date="2026-12-02" entry={stale} today="2026-12-02" onEntryChange={onChange} />, { auth: aiAuth() });
        expect(screen.getByText(/new AI summary is made a couple of minutes after you stop writing/)).toBeInTheDocument();

        // Not before the server has had time to make it.
        await act(async () => { await vi.advanceTimersByTimeAsync(2 * 60_000); });
        expect(entriesApi.get).not.toHaveBeenCalled();
        // Still being made at the first look: looks again a minute later, and passes on the new summary.
        await act(async () => { await vi.advanceTimersByTimeAsync(60_000); });
        expect(entriesApi.get).toHaveBeenCalledTimes(1);
        expect(onChange).not.toHaveBeenCalled();
        await act(async () => { await vi.advanceTimersByTimeAsync(60_000); });
        expect(entriesApi.get).toHaveBeenCalledTimes(2);
        expect(onChange).toHaveBeenCalledWith('id-2026-12-02', fresh);
      } finally {
        vi.useRealTimers();
      }
    });

    it('says nothing is coming when summaries are off', () => {
      const stale = makeEntry('2026-12-02', 'Changed text', 2, { aiStale: true, summary: null });
      renderApp(<DayCard date="2026-12-02" entry={stale} today="2026-12-02" onEntryChange={vi.fn()} />, { auth: aiAuth(false) });
      expect(screen.queryByText(/new AI summary/)).not.toBeInTheDocument();
    });
  });

  it('stars and unstars without touching the text', async () => {
    const user = userEvent.setup();
    const e = makeEntry('2026-12-01', 'Nice', 4);
    vi.mocked(entriesApi.star).mockResolvedValue({ ...e, starred: true });
    const { onChange } = setup(e, '2026-12-01');
    await user.click(screen.getByRole('button', { name: /^Star / }));
    expect(entriesApi.star).toHaveBeenCalledWith('id-2026-12-01', true);
    expect(onChange).toHaveBeenCalledWith('id-2026-12-01', expect.objectContaining({ starred: true, version: 4 }));
    expect(save).not.toHaveBeenCalled();
  });

  it('puts the star back if it could not be saved', async () => {
    const user = userEvent.setup();
    const e = makeEntry('2026-12-01', 'Nice', 4);
    vi.mocked(entriesApi.star).mockRejectedValue(httpError(500));
    const { onChange } = setup(e, '2026-12-01');
    await user.click(screen.getByRole('button', { name: /^Star / }));
    expect(await screen.findByRole('dialog')).toHaveTextContent(/couldn't be changed/);
    expect(onChange).toHaveBeenLastCalledWith('id-2026-12-01', e);
  });

  it('shows the rating only when rating days is turned on', () => {
    setup(makeEntry('2026-12-01', 'Nice'), '2026-12-01');
    expect(screen.queryByRole('group', { name: /How was/ })).not.toBeInTheDocument();
  });

  it('rates the day (a rating belongs to the day, not the entry)', async () => {
    const user = userEvent.setup();
    moodStore.clear();
    vi.mocked(entriesApi.moods).mockResolvedValue([{ date: '2026-12-01', mood: 4 }]);
    vi.mocked(entriesApi.mood).mockImplementation(async (date, mood) => ({ date, mood }));
    const e = makeEntry('2026-12-01', 'Nice', 1);
    const onChange = vi.fn();
    renderApp(<DayCard date="2026-12-01" entry={e} today="2026-12-02" onEntryChange={onChange} />, { auth: fakeAuth({}, { moodEnabled: true }) });
    expect(await screen.findByRole('button', { name: '4 · Good', pressed: true })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '2 · Bad' }));
    expect(entriesApi.mood).toHaveBeenLastCalledWith('2026-12-01', 2);
    expect(screen.getByRole('button', { name: '2 · Bad', pressed: true })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '2 · Bad' }));
    expect(entriesApi.mood).toHaveBeenLastCalledWith('2026-12-01', null);
    expect(onChange).not.toHaveBeenCalled();
  });

  it('shows the rating on one card of the day only', () => {
    renderApp(<DayCard date="2026-12-01" entry={makeEntry('2026-12-01', 'Nice')} today="2026-12-02" onEntryChange={vi.fn()} showRating={false} />,
      { auth: fakeAuth({}, { moodEnabled: true }) });
    expect(screen.queryByRole('group', { name: /How was/ })).not.toBeInTheDocument();
  });

  it('focus mode hides everything but the entry being written, by button or Ctrl+Shift+F', async () => {
    const user = userEvent.setup();
    const { container } = renderApp(<div><p>Other things</p><DayCard date="2026-12-02" entry={makeEntry('2026-12-02', 'Hi')} today="2026-12-02" onEntryChange={vi.fn()} /></div>);
    expect(screen.queryByRole('button', { name: 'Focus mode' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /^Write for/ }));
    await user.click(await screen.findByRole('button', { name: 'Focus mode' }));
    expect(document.documentElement).toHaveAttribute('data-focus');
    expect(container.querySelector('article')).toHaveAttribute('data-focused');
    expect(container.querySelector('article')!.parentElement).toHaveAttribute('data-focus-path');
    await user.keyboard('{Escape}');
    expect(document.documentElement).not.toHaveAttribute('data-focus');
    expect(document.querySelector('[data-focus-path]')).toBeNull();

    await user.click(await screen.findByLabelText(/Journal entry for/));
    await user.keyboard('{Control>}{Shift>}F{/Shift}{/Control}');
    expect(document.documentElement).toHaveAttribute('data-focus');
    await user.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(document.documentElement).not.toHaveAttribute('data-focus'));
  });
});
