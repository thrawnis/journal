import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import DayCard from '../components/DayCard';
import TemplatesSection from '../pages/settings/TemplatesSection';
import { aiApi, entriesApi, settingsApi, templatesApi } from '../api/journal';
import { fakeAuth, makeEntry, renderApp } from '../test/render';
import { unsaved } from '../utils/unsaved';
import { BUILT_IN_TEMPLATES, forgetAiPrompts, nextPrompt, promptMarkdown, templateChoices, templateStore } from '../utils/templates';
import { toImportFile } from '../utils/importReview';

vi.mock('../api/journal', () => ({
  entriesApi: { save: vi.fn(), get: vi.fn(), moods: vi.fn(async () => []) },
  aiApi: { process: vi.fn(), prompts: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
  templatesApi: { list: vi.fn(async () => []), create: vi.fn(), update: vi.fn(), remove: vi.fn(async () => ({})) },
  settingsApi: { update: vi.fn() },
}));

const save = vi.mocked(entriesApi.save);
const mine = { id: '7d3c1f6e-0000-4000-8000-000000000001', name: 'Evening', content: '## Best part\n\n- ' };

beforeEach(() => {
  vi.clearAllMocks();
  unsaved.clear();
  templateStore.clear();
  forgetAiPrompts();
  vi.mocked(templatesApi.list).mockResolvedValue([]);
  localStorage.setItem('journal.editorMode', 'markdown');
  save.mockImplementation(async (date, content) => ({ status: 'saved', entry: makeEntry(date, content, 1) }));
});

describe('template helpers', () => {
  it('lists your own templates first and leaves out app ones you have by name', () => {
    const list = templateChoices([mine, { id: 'x', name: 'gratitude', content: 'mine' }]);
    expect(list[0].name).toBe('Evening');
    expect(list.filter(t => t.name.toLowerCase() === 'gratitude')).toHaveLength(1);
    expect(list.length).toBe(BUILT_IN_TEMPLATES.length + 1);
  });

  it('gives a different prompt each time, written as a quote', () => {
    expect(nextPrompt(['a', 'b', 'c'], 'a')).toBe('b');
    expect(nextPrompt(['a', 'b', 'c'], 'c')).toBe('a');
    expect(promptMarkdown('  What   made you smile? ')).toBe('> What made you smile?');
  });

  it('puts templates in the reviewed import file', async () => {
    const file = toImportFile([], undefined, [{ name: 'Evening', content: 'x' }]);
    expect(JSON.parse(await file.text()).templates).toEqual([{ name: 'Evening', content: 'x' }]);
    expect(JSON.parse(await toImportFile([]).text()).templates).toBeUndefined();
  });
});

describe('starting a blank day', () => {
  it('puts a template in the entry and saves it', async () => {
    const user = userEvent.setup();
    renderApp(<DayCard date="2026-12-02" entry={null} today="2026-12-02" onEntryChange={vi.fn()} />);
    await user.click(screen.getByRole('button', { name: /Use a template/ }));
    await user.click(within(screen.getByRole('menu', { name: 'Templates' })).getByRole('menuitem', { name: 'Gratitude' }));
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ });
    expect((box as HTMLTextAreaElement).value).toContain("Three things I'm grateful for");
    await waitFor(() => expect(save).toHaveBeenCalledWith('2026-12-02', expect.stringContaining("## Three things I'm grateful for"), 0), { timeout: 3000 });
    // Writing has started: the help goes away.
    expect(screen.queryByRole('button', { name: /Use a template/ })).not.toBeInTheDocument();
  });

  it('offers your default template first', async () => {
    vi.mocked(templatesApi.list).mockResolvedValue([mine]);
    renderApp(<DayCard date="2026-12-02" entry={null} today="2026-12-02" onEntryChange={vi.fn()} />, { auth: fakeAuth({}, { defaultTemplate: mine.id }) });
    await userEvent.click(await screen.findByRole('button', { name: 'Start with Evening' }));
    expect(((await screen.findByRole('textbox', { name: /Journal entry for/ })) as HTMLTextAreaElement).value).toContain('## Best part');
  });

  it('shows no help on a day already written in', () => {
    renderApp(<DayCard date="2026-12-02" entry={makeEntry('2026-12-02', 'Hello')} today="2026-12-02" onEntryChange={vi.fn()} />);
    expect(screen.queryByRole('button', { name: /Use a template/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Need an idea/ })).not.toBeInTheDocument();
  });

  it("suggests prompts (the AI's when it's on) and writes about one", async () => {
    const user = userEvent.setup();
    vi.mocked(aiApi.prompts).mockResolvedValue(['How did the hike go?', 'What are you looking forward to?']);
    renderApp(<DayCard date="2026-12-02" entry={null} today="2026-12-02" onEntryChange={vi.fn()} />,
      { auth: fakeAuth({}, { aiEnabled: true, aiServerConfigured: true, timeZoneId: 'UTC' }) });
    await user.click(screen.getByRole('button', { name: /Need an idea/ }));
    expect(await screen.findByText('How did the hike go?')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Another idea/ }));
    expect(screen.getByText('What are you looking forward to?')).toBeInTheDocument();
    expect(aiApi.prompts).toHaveBeenCalledTimes(1);
    await user.click(screen.getByRole('button', { name: 'Write about this' }));
    const box = await screen.findByRole('textbox', { name: /Journal entry for/ }) as HTMLTextAreaElement;
    expect(box.value).toBe('> What are you looking forward to?\n\n');
  });

  it('uses the app\'s prompts without AI', async () => {
    renderApp(<DayCard date="2026-12-02" entry={null} today="2026-12-02" onEntryChange={vi.fn()} />);
    await userEvent.click(screen.getByRole('button', { name: /Need an idea/ }));
    expect(screen.getByRole('button', { name: 'Write about this' })).toBeInTheDocument();
    expect(aiApi.prompts).not.toHaveBeenCalled();
  });
});

describe('Settings → Templates', () => {
  it('makes a template from one of the app\'s and sets the default', async () => {
    const user = userEvent.setup();
    vi.mocked(templatesApi.create).mockImplementation(async (name, content) => ({ id: 'new-1', name, content }));
    vi.mocked(settingsApi.update).mockImplementation(async s => ({ ...fakeAuth().settings!, ...s }));
    const auth = fakeAuth();
    renderApp(<TemplatesSection />, { auth });
    await user.click(screen.getByRole('button', { name: 'Weekly review' }));
    expect(screen.getByLabelText('Name')).toHaveValue('Weekly review');
    await user.clear(screen.getByLabelText('Name'));
    await user.type(screen.getByLabelText('Name'), 'My week');
    await user.click(screen.getByRole('button', { name: 'Add template' }));
    await waitFor(() => expect(templatesApi.create).toHaveBeenCalledWith('My week', expect.stringContaining('Highlights of the week')));
    expect(await screen.findByRole('button', { name: 'Edit' })).toBeInTheDocument();
    await user.selectOptions(screen.getByLabelText('Offer first on a blank day'), 'My week');
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ defaultTemplate: 'new-1' }));
    expect(auth.setSettings).toHaveBeenCalled();
  });

  it('confirms before deleting one', async () => {
    const user = userEvent.setup();
    vi.mocked(templatesApi.list).mockResolvedValue([mine]);
    renderApp(<TemplatesSection />);
    await user.click(await screen.findByRole('button', { name: 'Delete' }));
    const dialog = await screen.findByRole('alertdialog');
    await user.click(within(dialog).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(templatesApi.remove).toHaveBeenCalledWith(mine.id));
  });
});
