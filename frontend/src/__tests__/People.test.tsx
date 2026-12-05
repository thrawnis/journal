import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import People from '../pages/People';
import { aiApi, tagsApi } from '../api/journal';
import type { PersonOrPlace } from '../api/types';
import { fakeAuth, httpError, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  tagsApi: { people: vi.fn(), setKind: vi.fn() },
  aiApi: { peoplePlaces: vi.fn() },
}));

const sam: PersonOrPlace = { id: 1, name: 'Sam', kind: 'person', byUser: false, count: 12, first: '2019-06-10', last: '2026-12-01' };
const alex: PersonOrPlace = { id: 2, name: 'Alex', kind: 'person', byUser: false, count: 1, first: '2019', last: '2019' };
const lisbon: PersonOrPlace = { id: 3, name: 'Lisbon', kind: 'place', byUser: false, count: 2, first: '2024-05', last: '2025-02-03' };
const aiOn = () => fakeAuth({}, { aiEnabled: true });

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(tagsApi.people).mockResolvedValue([sam, alex, lisbon]);
});

describe('People & places', () => {
  it('lists people and places with counts and first and last entries, each opening the filtered journal', async () => {
    renderApp(<People />, { auth: aiOn() });
    const people = await screen.findByRole('region', { name: 'People' });
    expect(within(people).getByRole('link', { name: 'Sam' })).toHaveAttribute('href', '/?tags=1');
    expect(people).toHaveTextContent('12 entries · first');
    expect(people).toHaveTextContent('1 entry · 2019');
    const places = screen.getByRole('region', { name: 'Places' });
    expect(within(places).getByRole('link', { name: 'Lisbon' })).toHaveAttribute('href', '/?tags=3');
    expect(places).toHaveTextContent('first May 2024');
  });

  it('filters by name with wildcards', async () => {
    renderApp(<People />, { auth: aiOn() });
    await screen.findByRole('link', { name: 'Sam' });
    await userEvent.type(screen.getByLabelText('Find a name'), 'lis*');
    expect(screen.queryByRole('link', { name: 'Sam' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Lisbon' })).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'People' })).getByText('None match.')).toBeInTheDocument();
  });

  it('lets the person say what a tag is, or take it off the list', async () => {
    vi.mocked(tagsApi.setKind).mockImplementation(async (id, kind) => ({ id, kind }));
    renderApp(<People />, { auth: aiOn() });
    await userEvent.selectOptions(await screen.findByLabelText('What “Alex” is'), 'place');
    expect(tagsApi.setKind).toHaveBeenCalledWith(2, 'place');
    expect(within(screen.getByRole('region', { name: 'Places' })).getByRole('link', { name: 'Alex' })).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText('What “Sam” is'), 'topic');
    expect(screen.queryByRole('link', { name: 'Sam' })).not.toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('“Sam” is no longer listed here');
  });

  it('asks the AI to look through older tags, then reloads', async () => {
    vi.mocked(aiApi.peoplePlaces).mockResolvedValue({ people: 2, places: 1 });
    renderApp(<People />, { auth: aiOn() });
    await screen.findByRole('link', { name: 'Sam' });
    await userEvent.click(screen.getByRole('button', { name: 'Look through my tags' }));
    expect(await screen.findByRole('status')).toHaveTextContent('Found 2 people and 1 place among your tags.');
    expect(tagsApi.people).toHaveBeenCalledTimes(2);
  });

  it('says when looking through failed', async () => {
    vi.mocked(aiApi.peoplePlaces).mockRejectedValue(httpError(502, { message: 'The AI service is not responding.' }));
    renderApp(<People />, { auth: aiOn() });
    await userEvent.click(await screen.findByRole('button', { name: 'Look through my tags' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('The AI service is not responding.');
  });

  it('with AI off, says so and sends nothing to the AI', async () => {
    vi.mocked(tagsApi.people).mockResolvedValue([]);
    renderApp(<People />);
    expect(await screen.findByText(/AI is turned off/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Settings → AI' })).toHaveAttribute('href', '/settings/ai');
    expect(screen.queryByRole('button', { name: 'Look through my tags' })).not.toBeInTheDocument();
    await waitFor(() => expect(tagsApi.people).toHaveBeenCalled());
  });
});
