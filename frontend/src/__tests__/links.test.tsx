import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMemoryRouter, RouterProvider, useLocation } from 'react-router-dom';
import Backlinks from '../components/Backlinks';
import MarkdownView from '../components/MarkdownView';
import EntryPage from '../pages/EntryPage';
import { entriesApi } from '../api/journal';
import { AuthCtx } from '../contexts/auth';
import { fakeAuth, makeEntry, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  entriesApi: { backlinks: vi.fn(), byTitle: vi.fn(), get: vi.fn() },
  aiApi: { status: vi.fn(async () => ({})) },
  tagsApi: { list: vi.fn(async () => []) },
}));

beforeEach(() => vi.clearAllMocks());

function Where() { const l = useLocation(); return <output aria-label="where">{l.pathname + l.search}</output>; }

describe('[[links]] in the reading view', () => {
  it('open in the app, not a new tab', async () => {
    const { router } = renderApp(<MarkdownView markdown="Remember [[2019-06-10|that day]]? And [[Moving house]]." />, { path: '/day/2020-01-01' });
    await userEvent.click(screen.getByRole('link', { name: 'that day' }));
    expect(router.state.location.pathname).toBe('/day/2019-06-10');
    await userEvent.click(screen.getByRole('link', { name: 'Moving house' }));
    expect(router.state.location.pathname).toBe('/entry/Moving%20house');
  });
});

describe('Mentioned in', () => {
  it('lists the entries that link here, with the line that does', async () => {
    vi.mocked(entriesApi.backlinks).mockResolvedValue([
      { id: 'x', date: '2019-06-11', precision: 'day', period: '2019-06-11', title: null, snippet: 'More of [[2019-06-10]].' },
      { id: '7d6f4c1e-0000-4000-8000-000000000001', date: '2019-06-01', precision: 'month', period: '2019-06', title: 'Moving house', snippet: 'Started [[2019-06-10]]' },
    ]);
    renderApp(<Backlinks entryKey="2019-06-10" />);
    const section = await screen.findByRole('region', { name: 'Mentioned in' });
    expect(entriesApi.backlinks).toHaveBeenCalledWith('2019-06-10');
    expect(section).toHaveTextContent('More of 2019-06-10.');
    expect(screen.getByRole('link', { name: /Moving house/ })).toHaveAttribute('href', '/entry/7d6f4c1e-0000-4000-8000-000000000001');
    expect(screen.getByRole('link', { name: /Moving house/ })).toHaveTextContent('Moving house · June 2019');
  });

  it('shows nothing when nothing links here, or it could not be loaded', async () => {
    vi.mocked(entriesApi.backlinks).mockResolvedValueOnce([]).mockRejectedValueOnce(new Error('x'));
    const { unmount } = renderApp(<Backlinks entryKey="2019-06-10" />);
    await waitFor(() => expect(entriesApi.backlinks).toHaveBeenCalledTimes(1));
    expect(screen.queryByText('Mentioned in')).not.toBeInTheDocument();
    unmount();
    renderApp(<Backlinks entryKey="2019-06-12" />);
    await waitFor(() => expect(entriesApi.backlinks).toHaveBeenCalledTimes(2));
    expect(screen.queryByText('Mentioned in')).not.toBeInTheDocument();
  });
});

describe('a [[Title]] link', () => {
  const page = (path: string) => {
    const router = createMemoryRouter([{ path: '/entry/:id', element: <><EntryPage /><Where /></> }], { initialEntries: [path] });
    render(<AuthCtx.Provider value={fakeAuth()}><RouterProvider router={router} /></AuthCtx.Provider>);
    return router;
  };

  it('opens the newest entry with that title, at its own address', async () => {
    const id = '7d6f4c1e-0000-4000-8000-000000000001';
    const entry = makeEntry('2019-06-01', 'Boxes.', 1, { id, precision: 'month', period: '2019-06', title: 'Moving house' });
    vi.mocked(entriesApi.byTitle).mockResolvedValue(entry);
    vi.mocked(entriesApi.get).mockResolvedValue(entry);
    vi.mocked(entriesApi.backlinks).mockResolvedValue([]);
    page('/entry/Moving%20house');
    await waitFor(() => expect(screen.getByLabelText('where')).toHaveTextContent(`/entry/${id}`));
    expect(entriesApi.byTitle).toHaveBeenCalledWith('Moving house');
    expect(await screen.findByText('Boxes.')).toBeInTheDocument();
    await waitFor(() => expect(entriesApi.backlinks).toHaveBeenCalledWith(id));
  });

  it('says so when no entry has that title', async () => {
    vi.mocked(entriesApi.byTitle).mockRejectedValue(Object.assign(new Error('404'), { response: { status: 404, data: {} } }));
    page('/entry/Nowhere');
    expect(await screen.findByText(/No month or year entry is called “Nowhere” yet/)).toBeInTheDocument();
    expect(entriesApi.get).not.toHaveBeenCalled();
  });
});
