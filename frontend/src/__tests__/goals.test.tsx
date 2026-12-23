import { describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import Goals from '../components/Goals';
import AppearanceSection from '../pages/settings/AppearanceSection';
import { settingsApi } from '../api/journal';
import { goalLines } from '../utils/goals';
import { fakeAuth, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({ settingsApi: { update: vi.fn() } }));

const g = { daysPerWeek: 4, wordsPerDay: 250, daysThisWeek: 2, wordsToday: 300, weeksInARow: 3, daysMetInARow: 1 };

describe('writing goals', () => {
  it('words each goal that is set, with any run', () => {
    expect(goalLines(null)).toEqual([]);
    const [days, words] = goalLines(g);
    expect(days).toMatchObject({ text: '2 of 4 days this week', met: false, streak: '3 weeks in a row' });
    expect(words).toMatchObject({ text: '300 of 250 words today', met: true, streak: null });
    expect(goalLines({ ...g, wordsPerDay: 0 })).toHaveLength(1);
    expect(goalLines({ ...g, daysPerWeek: 1, daysThisWeek: 1 })[0].text).toBe('1 of 1 day this week');
  });

  it('shows progress at the top of the journal, linking to the setting', () => {
    renderApp(<Goals goal={g} />);
    const link = screen.getByRole('link');
    expect(link).toHaveAttribute('href', '/settings/appearance');
    expect(link).toHaveTextContent('2 of 4 days this week · 3 weeks in a row');
    expect(screen.getByText('300 of 250 words today').closest('[data-met]')).not.toBeNull();
  });

  it('shows nothing without goals', () => {
    const { container } = renderApp(<Goals goal={null} />);
    expect(container.querySelector('a')).toBeNull();
  });

  it('are chosen in Settings', async () => {
    vi.mocked(settingsApi.update).mockImplementation(async s => ({ ...fakeAuth().settings!, ...s }));
    const auth = fakeAuth();
    renderApp(<AppearanceSection />, { auth });
    await userEvent.selectOptions(screen.getByLabelText('Days a week'), '5 days a week');
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ goalDaysPerWeek: 5 }));
    await userEvent.selectOptions(screen.getByLabelText('Words a day'), '250 words');
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ goalWordsPerDay: 250 }));
    expect(auth.setSettings).toHaveBeenCalledTimes(2);
  });
});
