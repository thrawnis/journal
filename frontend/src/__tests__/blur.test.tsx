import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import DayCard from '../components/DayCard';
import MarkdownView from '../components/MarkdownView';
import BlurredText from '../components/BlurredText';
import BlurAgain from '../components/BlurAgain';
import AiSection from '../pages/settings/AiSection';
import { entriesApi, photosApi, settingsApi } from '../api/journal';
import { fakeAuth, makeEntry, renderApp } from '../test/render';
import { renderMarkdown } from '../utils/markdown';
import { blurQuotes, hasMarks, isBlurred, scramble, wrapInMarks } from '../utils/blurText';
import { blurReveal } from '../utils/blur';
import { reauthStore } from '../utils/reauth';
import { dialogStore } from '../utils/dialogs';
import { richEditorKeeps, roundTrip } from '../components/editorExtensions';
import type { Entry } from '../api/types';

vi.mock('../api/journal', () => ({
  entriesApi: {
    save: vi.fn(), remove: vi.fn(), setTags: vi.fn(), revisions: vi.fn(async () => []), get: vi.fn(), star: vi.fn(), mood: vi.fn(), moods: vi.fn(async () => []),
    blur: vi.fn(), dismissBlurSuggestion: vi.fn(async () => undefined), showBlurred: vi.fn(async () => ({ minutes: 30 })),
  },
  aiApi: { process: vi.fn(), status: vi.fn(async () => ({ serverConfigured: true, semanticSearch: true, enabled: true, entries: 0, processed: 0, failed: 0 })) },
  tagsApi: { list: vi.fn(async () => []) },
  photosApi: { add: vi.fn(), picture: vi.fn(), remove: vi.fn(), order: vi.fn() },
  settingsApi: { update: vi.fn() },
}));

beforeEach(() => {
  vi.clearAllMocks();
  blurReveal.hide();
  dialogStore.clearAll();
  URL.createObjectURL = vi.fn(() => 'blob:photo');
  URL.revokeObjectURL = vi.fn();
  vi.mocked(photosApi.picture).mockResolvedValue(new Blob(['x'], { type: 'image/jpeg' }));
});
afterEach(() => { reauthStore.finish(null); });

/** Confirms it's the person when the app asks. */
async function confirmItsMe(token: string | null = 'token-1') {
  await waitFor(() => expect(reauthStore.get()).not.toBeNull());
  act(() => reauthStore.finish(token));
}

describe('blur marks', () => {
  it('are found like the server finds them', () => {
    expect(hasMarks('a ||secret|| b')).toBe(true);
    expect(hasMarks('||x||')).toBe(true);
    expect(hasMarks('|| spaced ||')).toBe(false);
    expect(hasMarks('a || b || c')).toBe(false);
    expect(hasMarks('||across\n\nparagraphs||')).toBe(false);
    expect(isBlurred({ content: 'plain', blurred: true })).toBe(true);
    expect(isBlurred({ content: 'plain' })).toBe(false);
  });

  it('wraps quoted passages where they aren\'t blurred yet', () => {
    const md = 'I saw the doctor. ||I saw the doctor.|| Then lunch.\n';
    expect(blurQuotes(md, ['I saw the doctor.', 'Then lunch.', 'Not in it.'])).toBe('||I saw the doctor.|| ||I saw the doctor.|| ||Then lunch.||\n');
  });

  it('wraps a selection, keeping its spaces outside', () => {
    expect(wrapInMarks('one two three', 3, 8)).toEqual({ text: 'one ||two|| three', start: 6, end: 9 });
    expect(wrapInMarks('one two', 3, 4).text).toBe('one two');
  });

  it('never puts hidden words on the page', () => {
    const html = renderMarkdown('Fine. ||My **secret** and [[2026-01-01|a link]]|| ok', { hideMarks: true });
    expect(html).not.toMatch(/secret|link|2026/);
    expect(html).toContain('class="blurred"');
    expect(html).toContain('Fine.');
    const whole = renderMarkdown('All of it ![x](data:image/png;base64,AA==)', { whole: true });
    expect(whole).not.toMatch(/All|<img/);
    expect(renderMarkdown('a ||shown|| b')).toContain('<span data-blur="">shown</span>');
    expect(scramble('Dr. Lee, 2pm')).toBe('xx. xxx, 0xx');
  });

  it('keep their marks in the rich editor', () => {
    const md = 'A day. ||The private part|| and **||bold secret||**.\n';
    const back = roundTrip(md);
    expect(back).toContain('||The private part||');
    expect(richEditorKeeps(md, back)).toBe(true);
  });
});

describe('showing blurred text', () => {
  it('asks the person to confirm it\'s them, then shows everything blurred until "Blur again"', async () => {
    const user = userEvent.setup();
    renderApp(<><MarkdownView markdown={'Dinner. ||The diagnosis.||'} /><BlurredText text="A summary" blurred /><BlurAgain /></>);
    expect(screen.queryByText(/diagnosis/)).toBeNull();
    expect(screen.queryByText('A summary')).toBeNull();

    // Saying no keeps it hidden.
    void user.click(screen.getAllByRole('button', { name: /Blurred text/ })[0]);
    await confirmItsMe(null);
    expect(entriesApi.showBlurred).not.toHaveBeenCalled();
    expect(screen.queryByText(/diagnosis/)).toBeNull();

    void user.click(screen.getAllByRole('button', { name: /Blurred text/ })[1]);
    await confirmItsMe('token-1');
    await waitFor(() => expect(screen.getByText('The diagnosis.')).toBeInTheDocument());
    expect(entriesApi.showBlurred).toHaveBeenCalledWith('token-1');
    expect(screen.getByText('A summary')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /Blur again/ }));
    expect(screen.queryByText(/diagnosis/)).toBeNull();
    expect(screen.queryByRole('button', { name: /Blur again/ })).toBeNull();
  });
});

describe('blurring on an entry', () => {
  const suggested = (patch: Partial<Entry> = {}) => makeEntry('2026-12-02', 'Lunch. I got the diagnosis back. Then home.', 3, {
    blurSuggestion: { whole: false, parts: [{ quote: 'I got the diagnosis back.', topic: 'health' }] }, ...patch,
  });

  it('offers to blur what the AI found, and blurs it with a normal save', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const saved = makeEntry('2026-12-02', 'Lunch. ||I got the diagnosis back.|| Then home.', 4);
    vi.mocked(entriesApi.save).mockResolvedValue({ status: 'saved', entry: saved });
    renderApp(<DayCard date="2026-12-02" entry={suggested()} today="2026-12-02" onEntryChange={onChange} />);

    const offer = screen.getByRole('region', { name: 'Blur suggestion' });
    expect(offer).toHaveTextContent('Part of this entry may be sensitive (health)');
    await user.click(within(offer).getByRole('button', { name: 'Blur it' }));
    expect(entriesApi.save).toHaveBeenCalledWith('id-2026-12-02', 'Lunch. ||I got the diagnosis back.|| Then home.', 3);
    expect(onChange).toHaveBeenCalledWith('id-2026-12-02', saved);
  });

  it('can blur the whole entry instead, or be turned down', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    vi.mocked(entriesApi.blur).mockResolvedValue(suggested({ blurred: true, blurSuggestion: null }));
    const { unmount } = renderApp(<DayCard date="2026-12-02" entry={suggested()} today="2026-12-02" onEntryChange={onChange} />);
    await user.click(screen.getByRole('button', { name: 'Blur the whole entry' }));
    expect(entriesApi.blur).toHaveBeenCalledWith('id-2026-12-02', true);
    expect(entriesApi.dismissBlurSuggestion).toHaveBeenCalledWith('id-2026-12-02');
    expect(onChange).toHaveBeenLastCalledWith('id-2026-12-02', expect.objectContaining({ blurred: true }));
    unmount();

    renderApp(<DayCard date="2026-12-02" entry={suggested()} today="2026-12-02" onEntryChange={onChange} />);
    await user.click(screen.getByRole('button', { name: 'No thanks' }));
    expect(entriesApi.dismissBlurSuggestion).toHaveBeenCalledTimes(2);
    expect(onChange).toHaveBeenLastCalledWith('id-2026-12-02', expect.objectContaining({ blurSuggestion: null }));
    expect(entriesApi.save).not.toHaveBeenCalled();
  });

  it('hides a blurred entry, its summary and photos, and opens it to edit only once it\'s shown', async () => {
    const user = userEvent.setup();
    const entry = makeEntry('2026-12-02', 'Everything about the appointment.', 2, { blurred: true, summary: 'You went to the doctor.', photos: [{ id: 'p1', width: 4, height: 3 }] });
    renderApp(<DayCard date="2026-12-02" entry={entry} today="2026-12-02" onEntryChange={vi.fn()} />, { auth: fakeAuth({}, { aiEnabled: true }) });
    expect(screen.queryByText(/appointment/)).toBeNull();
    expect(screen.getByRole('button', { name: 'Blurred photo 1 of 1' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /AI summary/ }));
    expect(screen.queryByText(/doctor/)).toBeNull();

    // Edit: not without confirming.
    void user.click(screen.getByRole('button', { name: /Edit|Write for/ }));
    await confirmItsMe(null);
    expect(screen.queryByRole('textbox')).toBeNull();
    void user.click(screen.getByRole('button', { name: /Write for/ }));
    await confirmItsMe('token-2');
    expect(await screen.findByRole('textbox', { name: /Journal entry/ }, { timeout: 4000 })).toBeInTheDocument();
    expect(screen.getByText('You went to the doctor.')).toBeInTheDocument();
  });

  it('blurs and unblurs a whole entry from its menu (unblurring needs it shown first)', async () => {
    const user = userEvent.setup();
    const entry = makeEntry('2026-12-02', 'Words.', 2);
    vi.mocked(entriesApi.blur).mockResolvedValue({ ...entry, blurred: true });
    const { unmount } = renderApp(<DayCard date="2026-12-02" entry={entry} today="2026-12-02" onEntryChange={vi.fn()} />);
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    await user.click(screen.getByRole('menuitem', { name: 'Blur this entry' }));
    expect(entriesApi.blur).toHaveBeenCalledWith('id-2026-12-02', true);
    unmount();

    renderApp(<DayCard date="2026-12-02" entry={{ ...entry, blurred: true }} today="2026-12-02" onEntryChange={vi.fn()} />);
    await user.click(screen.getByRole('button', { name: 'More for this entry' }));
    void user.click(screen.getByRole('menuitem', { name: 'Stop blurring this entry' }));
    await confirmItsMe(null);
    expect(entriesApi.blur).toHaveBeenCalledTimes(1);
  });
});

describe('AI settings', () => {
  it('chooses which topics the AI suggests blurring', async () => {
    const user = userEvent.setup();
    const auth = fakeAuth({}, { aiEnabled: true, aiBlurTopics: ['health', 'sexual', 'mental', 'other'] });
    vi.mocked(settingsApi.update).mockImplementation(async s => ({ ...auth.settings!, ...s }));
    renderApp(<AiSection />, { auth });
    expect(screen.getByRole('switch', { name: 'Suggest parts to blur' })).toBeChecked();
    await user.click(screen.getByRole('checkbox', { name: 'Sex and intimacy' }));
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ aiBlurTopics: ['health', 'mental', 'other'] }));
  });
});
