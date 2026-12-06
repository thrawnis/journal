import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import JournalsSection from '../pages/settings/JournalsSection';
import PrivateToggle from '../components/PrivateToggle';
import { journalsApi, remindersApi, tagsApi } from '../api/journal';
import type { ReminderStatus, TagSummary } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { dialogStore } from '../utils/dialogs';
import { privateJournals } from '../utils/privateJournals';
import { reauthStore } from '../utils/reauth';
import { renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  journalsApi: { privateStatus: vi.fn(), showPrivate: vi.fn(), hidePrivate: vi.fn(), setPrivate: vi.fn(), setReminder: vi.fn(), setDefault: vi.fn() },
  remindersApi: { get: vi.fn() },
  tagsApi: { list: vi.fn(), newJournal: vi.fn(), setColor: vi.fn(), rename: vi.fn(), remove: vi.fn(), setKind: vi.fn() },
}));

const reminders = (patch: Partial<ReminderStatus> = {}): ReminderStatus => ({
  serverConfigured: true, email: 'me@example.com', emailVerified: true, codePending: false, enabled: true, hour: 9, minute: 0,
  timeZoneId: null, lastSentAt: null, lastError: null, daily: true, ...patch,
});
const travel: TagSummary = { id: 9, name: 'Travel', count: 3, aiCount: 0, kind: 'journal', color: 'teal' };
const diary: TagSummary = { id: 7, name: 'Diary', count: 2, aiCount: 0, kind: 'journal', color: 'purple', private: true };

beforeEach(async () => {
  vi.clearAllMocks();
  dialogStore.clearAll();
  privateJournals.clear();
  vi.mocked(tagsApi.list).mockResolvedValue([travel, diary]);
  vi.mocked(remindersApi.get).mockResolvedValue(reminders());
  vi.mocked(journalsApi.privateStatus).mockResolvedValue({ count: 1, shownUntil: null });
  await tagStore.refresh();
});

async function answerConfirm(ok: boolean) {
  await waitFor(() => expect(dialogStore.current()).toBeDefined());
  const d = dialogStore.current()!;
  if (d.kind === 'confirm') d.resolve(ok);
  dialogStore.close(d.id);
}

describe('journal settings', () => {
  it('chooses the default journal, which a private journal can\'t be', async () => {
    const user = userEvent.setup();
    renderApp(<JournalsSection />);
    const travelOptions = await screen.findByRole('group', { name: 'Settings for Travel' });
    const diaryOptions = screen.getByRole('group', { name: 'Settings for Diary' });
    expect(within(diaryOptions).getByRole('checkbox', { name: 'New entries go here' })).toBeDisabled();
    vi.mocked(tagsApi.list).mockResolvedValue([{ ...travel, isDefault: true }, diary]);
    await user.click(within(travelOptions).getByRole('checkbox', { name: 'New entries go here' }));
    expect(journalsApi.setDefault).toHaveBeenCalledWith(9);
    await waitFor(() => expect(within(screen.getByRole('group', { name: 'Settings for Travel' })).getByRole('checkbox', { name: 'New entries go here' })).toBeChecked());
    // The default can't be made private.
    expect(within(screen.getByRole('group', { name: 'Settings for Travel' })).getByRole('checkbox', { name: /Private/ })).toBeDisabled();
  });

  it('makes a journal private after asking, and needs it shown to make it not private', async () => {
    const user = userEvent.setup();
    renderApp(<JournalsSection />);
    const travelOptions = await screen.findByRole('group', { name: 'Settings for Travel' });

    void user.click(within(travelOptions).getByRole('checkbox', { name: /Private/ }));
    await answerConfirm(false);
    expect(journalsApi.setPrivate).not.toHaveBeenCalled();
    void user.click(within(travelOptions).getByRole('checkbox', { name: /Private/ }));
    await answerConfirm(true);
    await waitFor(() => expect(journalsApi.setPrivate).toHaveBeenCalledWith(9, true));

    // Hidden now: un-private-ing Diary asks the person to confirm it's them first, and stops if they don't.
    void user.click(within(screen.getByRole('group', { name: 'Settings for Diary' })).getByRole('checkbox', { name: /Private/ }));
    await waitFor(() => expect(reauthStore.get()).not.toBeNull());
    reauthStore.finish(null);
    await waitFor(() => expect(reauthStore.get()).toBeNull());
    expect(journalsApi.setPrivate).not.toHaveBeenCalledWith(7, false);
  });

  it('sets a journal\'s reminder, once email reminders are on', async () => {
    const user = userEvent.setup();
    renderApp(<JournalsSection />);
    const select = within(await screen.findByRole('group', { name: 'Settings for Travel' })).getByRole('combobox');
    await waitFor(() => expect(select).toBeEnabled());
    await user.selectOptions(select, '7');
    expect(journalsApi.setReminder).toHaveBeenCalledWith(9, 7);
  });

  it('says to turn on email reminders first', async () => {
    vi.mocked(remindersApi.get).mockResolvedValue(reminders({ enabled: false }));
    renderApp(<JournalsSection />);
    expect(await screen.findByRole('link', { name: 'email reminders' })).toHaveAttribute('href', '/settings/reminders');
    expect(within(screen.getByRole('group', { name: 'Settings for Travel' })).getByRole('combobox')).toBeDisabled();
  });
});

describe('showing private journals', () => {
  it('is offered only to someone with a private journal', async () => {
    vi.mocked(journalsApi.privateStatus).mockResolvedValue({ count: 0, shownUntil: null });
    const { container } = renderApp(<PrivateToggle />);
    await waitFor(() => expect(journalsApi.privateStatus).toHaveBeenCalled());
    expect(container.querySelector('button')).toBeNull();
  });

  it('shows them after the person confirms it\'s them, and hides them again', async () => {
    const user = userEvent.setup();
    const until = new Date(Date.now() + 30 * 60_000).toISOString();
    vi.mocked(journalsApi.showPrivate).mockResolvedValue({ shownUntil: until });
    renderApp(<PrivateToggle />);
    const before = privateJournals.version();

    await user.click(await screen.findByRole('button', { name: 'Show private' }));
    await waitFor(() => expect(reauthStore.get()).not.toBeNull());
    reauthStore.finish('token-1');
    await waitFor(() => expect(journalsApi.showPrivate).toHaveBeenCalledWith('token-1'));
    expect(await screen.findByRole('button', { name: 'Hide private' })).toHaveAttribute('aria-pressed', 'true');
    // Pages that list entries load them again.
    expect(privateJournals.version()).toBeGreaterThan(before);

    await user.click(screen.getByRole('button', { name: 'Hide private' }));
    expect(journalsApi.hidePrivate).toHaveBeenCalled();
    expect(await screen.findByRole('button', { name: 'Show private' })).toBeInTheDocument();
  });

  it('stays hidden when the person doesn\'t confirm', async () => {
    const user = userEvent.setup();
    renderApp(<PrivateToggle />);
    await user.click(await screen.findByRole('button', { name: 'Show private' }));
    await waitFor(() => expect(reauthStore.get()).not.toBeNull());
    reauthStore.finish(null);
    await waitFor(() => expect(screen.getByRole('button', { name: 'Show private' })).toBeEnabled());
    expect(journalsApi.showPrivate).not.toHaveBeenCalled();
  });
});
