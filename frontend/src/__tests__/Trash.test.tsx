import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import TrashPage from '../pages/Trash';
import { trashApi } from '../api/journal';
import type { TrashedEntry } from '../api/types';
import { makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  trashApi: { list: vi.fn(), restore: vi.fn(), deleteForever: vi.fn(), empty: vi.fn() },
}));

const inDays = (n: number) => new Date(Date.now() + n * 86_400_000 - 60_000).toISOString();
const day: TrashedEntry = {
  id: 'a', date: '2025-04-02', precision: 'day', period: '2025-04-02', title: null,
  preview: 'Walked to the lake.', wordCount: 4, deletedAt: inDays(-2), removedAt: inDays(28),
};
const month: TrashedEntry = {
  id: 'b', date: '2019-06-01', precision: 'month', period: '2019-06', title: 'Moving house',
  preview: 'Boxes.', wordCount: 1, deletedAt: inDays(-1), removedAt: inDays(29),
};

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(trashApi.list).mockResolvedValue([day, month]);
});

describe('Trash page', () => {
  it('lists deleted entries with how long they are kept', async () => {
    renderApp(<TrashPage />);
    expect(await screen.findByText('Walked to the lake.')).toBeInTheDocument();
    expect(screen.getByText(/June 2019 — Moving house/)).toBeInTheDocument();
    expect(screen.getByText('Deleted for good in 28 days')).toBeInTheDocument();
  });

  it('restores an entry and says when it was added to a day written in again', async () => {
    const user = userEvent.setup();
    vi.mocked(trashApi.restore).mockResolvedValue({ entry: makeEntry('2025-04-02', 'Walked to the lake.'), merged: true });
    renderApp(<TrashPage />);
    const item = (await screen.findByText('Walked to the lake.')).closest('li')!;
    await user.click(within(item).getByRole('button', { name: /Restore/ }));
    expect(trashApi.restore).toHaveBeenCalledWith('a');
    expect(await screen.findByRole('status')).toHaveTextContent(/restored text was added below it/);
    expect(screen.queryByText('Walked to the lake.')).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Show it' })).toHaveAttribute('href', '/?date=2025-04-02');
  });

  it('asks before deleting one for good', async () => {
    const user = userEvent.setup();
    vi.mocked(trashApi.deleteForever).mockResolvedValue(undefined as never);
    renderApp(<TrashPage />);
    await user.click(await screen.findByRole('button', { name: /Delete June 2019 — Moving house for good/ }));
    expect(screen.getByRole('alertdialog')).toHaveTextContent(/can't be brought back/);
    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(trashApi.deleteForever).not.toHaveBeenCalled();
    await user.click(screen.getByRole('button', { name: /Delete June 2019 — Moving house for good/ }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    await waitFor(() => expect(trashApi.deleteForever).toHaveBeenCalledWith('b'));
    await waitFor(() => expect(screen.queryByText('Boxes.')).not.toBeInTheDocument());
  });

  it('empties the Trash after confirming', async () => {
    const user = userEvent.setup();
    vi.mocked(trashApi.empty).mockResolvedValue({ deleted: 2 });
    renderApp(<TrashPage />);
    await user.click(await screen.findByRole('button', { name: /Empty the Trash/ }));
    expect(screen.getByRole('alertdialog')).toHaveTextContent(/all 2 entries/);
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete' }));
    expect(await screen.findByText('The Trash is empty.')).toBeInTheDocument();
    expect(trashApi.empty).toHaveBeenCalled();
  });
});
