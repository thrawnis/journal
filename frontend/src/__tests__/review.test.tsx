import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { aiApi, reviewApi } from '../api/journal';
import type { Review as ReviewData } from '../api/types';
import Review from '../pages/Review';
import { change, heatLevel, parseReview, recapQuestion, reviewLabel, reviewNoun, reviewPeriod, shiftReview } from '../utils/review';
import { fakeAuth, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  reviewApi: { get: vi.fn() },
  aiApi: { ask: vi.fn() },
}));

describe('review periods', () => {
  it('finds the week, month or year around a day', () => {
    expect(reviewPeriod('week', '2026-12-23', 0)).toEqual({ kind: 'week', from: '2026-12-20', to: '2026-12-26', key: '2026-12-20/2026-12-26' });
    expect(reviewPeriod('week', '2026-12-23', 1).from).toBe('2026-12-21');
    expect(reviewPeriod('month', '2024-02-10')).toMatchObject({ from: '2024-02-01', to: '2024-02-29', key: '2024-02' });
    expect(reviewPeriod('year', '2026-12-23')).toMatchObject({ from: '2026-01-01', to: '2026-12-31', key: '2026' });
  });

  it('reads the address, falling back to this month', () => {
    expect(parseReview('2025', '2026-12-23').kind).toBe('year');
    expect(parseReview('2025-02', '2026-12-23').to).toBe('2025-02-28');
    expect(parseReview('2026-12-16/2026-12-22', '2026-12-23', 0).from).toBe('2026-12-13');
    expect(parseReview('2026-13', '2026-12-23').key).toBe('2026-12');
    expect(parseReview(null, '2026-12-23').key).toBe('2026-12');
  });

  it('steps back and forward, across year ends', () => {
    expect(shiftReview(reviewPeriod('month', '2026-01-05'), -1).key).toBe('2025-12');
    expect(shiftReview(reviewPeriod('month', '2025-12-05'), 1).key).toBe('2026-01');
    expect(shiftReview(reviewPeriod('year', '2026-06-01'), -1).key).toBe('2025');
    expect(shiftReview(reviewPeriod('week', '2026-12-30'), 1).from).toBe('2027-01-03');
  });

  it('names periods for headings and sentences', () => {
    expect(reviewLabel(reviewPeriod('year', '2026-01-01'))).toBe('2026');
    expect(reviewLabel(reviewPeriod('week', '2026-12-23'))).toMatch(/^Week of /);
    expect(reviewNoun(reviewPeriod('month', '2026-12-01'), '2026-12-23')).toBe('this month');
    expect(reviewNoun(reviewPeriod('month', '2026-11-01'), '2026-12-23')).toBe('last month');
    expect(reviewNoun(reviewPeriod('year', '2020-01-01'), '2026-12-23')).toBe('2020');
    expect(recapQuestion(reviewPeriod('month', '2026-11-01'), '2026-12-23')).toContain('last month (2026-11-01 to 2026-11-30)');
  });

  it('shades days and compares with the period before', () => {
    expect([0, 10, 30, 60, 100].map(w => heatLevel(w, 100))).toEqual([0, 1, 2, 3, 4]);
    expect(change(12, 10)).toBe('+20%');
    expect(change(5, 10)).toBe('−50%');
    expect(change(3, 0)).toBe('new');
    expect(change(3, 3)).toBe('');
    expect(change(3, undefined)).toBe('');
  });
});

const review = (patch: Partial<ReviewData> = {}): ReviewData => ({
  from: '2026-11-01', to: '2026-11-30', days: 30, daysWritten: 4, entries: 5, words: 1234, longestStreak: 3,
  wordsByWeekday: [100, 200, 0, 0, 0, 0, 50],
  perDay: [{ date: '2026-11-01', words: 100, entries: 1 }, { date: '2026-11-02', words: 400, entries: 1 }],
  tags: [{ id: 1, name: 'hiking', kind: 'topic', count: 2, color: null }],
  people: [{ id: 2, name: 'Sam', kind: 'person', count: 1, color: null }], places: [],
  journals: [{ id: 3, name: 'Travel', kind: 'journal', count: 2, color: 'green' }],
  starred: [{ id: 'e1', period: '2026-11-03', precision: 'day', title: null }],
  moods: { 4: 1, 5: 1 }, averageMood: 4.5,
  previous: { daysWritten: 2, words: 1000, entries: 2 },
  ...patch,
});

describe('the review page', () => {
  beforeEach(() => { vi.clearAllMocks(); vi.mocked(reviewApi.get).mockResolvedValue(review()); });

  it('shows the counts, changes, tags and starred entries for the chosen month', async () => {
    renderApp(<Review />, { path: '/review?p=2026-11', auth: fakeAuth({}, { timeZoneId: 'UTC', moodEnabled: true }) });
    expect(await screen.findByText('1,234')).toBeInTheDocument();
    expect(reviewApi.get).toHaveBeenCalledWith('2026-11-01', '2026-11-30', { from: '2026-10-01', to: '2026-10-31' });
    expect(screen.getByRole('heading', { name: /November 2026/ })).toBeInTheDocument();
    expect(screen.getByText('+23%')).toBeInTheDocument();   // words vs October
    expect(screen.getByRole('link', { name: /hiking/ })).toHaveAttribute('href', '/?tags=1');
    expect(screen.getByRole('link', { name: /Travel/ })).toHaveAttribute('href', '/?journal=3');
    expect(screen.getByRole('link', { name: /Sam/ })).toBeInTheDocument();
    expect(screen.getByText('4.5')).toBeInTheDocument();
    const starred = screen.getByRole('heading', { name: 'Starred' }).closest('section')!;
    expect(within(starred).getByRole('link')).toHaveAttribute('href', expect.stringContaining('entry=e1'));
    // Each day with words links to that day.
    expect(screen.getByRole('link', { name: /Nov 2, 2026: 400 words/ })).toHaveAttribute('href', '/day/2026-11-02');
    // No AI recap unless the person opted in.
    expect(screen.queryByRole('button', { name: 'Write a recap' })).not.toBeInTheDocument();
  });

  it('moves to the month before and switches to the year', async () => {
    renderApp(<Review />, { path: '/review?p=2026-11', auth: fakeAuth({}, { timeZoneId: 'UTC' }) });
    await screen.findByText('1,234');
    await userEvent.click(screen.getByRole('button', { name: /Before: October 2026/ }));
    await waitFor(() => expect(reviewApi.get).toHaveBeenLastCalledWith('2026-10-01', '2026-10-31', { from: '2026-09-01', to: '2026-09-30' }));
    await userEvent.click(screen.getByRole('button', { name: 'Year' }));
    await waitFor(() => expect(reviewApi.get).toHaveBeenLastCalledWith('2026-01-01', '2026-12-31', { from: '2025-01-01', to: '2025-12-31' }));
  });

  it('says when nothing was written', async () => {
    vi.mocked(reviewApi.get).mockResolvedValue(review({ entries: 0, daysWritten: 0, words: 0, perDay: [], tags: [], people: [], journals: [], starred: [], moods: {}, averageMood: null }));
    renderApp(<Review />, { path: '/review?p=2026-11', auth: fakeAuth({}, { timeZoneId: 'UTC' }) });
    expect(await screen.findByText(/Nothing written/)).toBeInTheDocument();
  });

  it('writes an AI recap on request for people who opted in', async () => {
    vi.mocked(aiApi.ask).mockResolvedValue({ answer: 'A busy month of hikes [2026-11-02].', sources: [], from: '2026-11-01', to: '2026-11-30', method: 'all' });
    renderApp(<Review />, { path: '/review?p=2026-11', auth: fakeAuth({}, { timeZoneId: 'UTC', aiEnabled: true, aiSearch: true, aiServerConfigured: true }) });
    await userEvent.click(await screen.findByRole('button', { name: 'Write a recap' }));
    expect(await screen.findByText(/A busy month of hikes/)).toBeInTheDocument();
    expect(aiApi.ask).toHaveBeenCalledWith(expect.stringContaining('2026-11-01 to 2026-11-30'), [], expect.objectContaining({ from: '2026-11-01', to: '2026-11-30', readAll: true }));
    expect(screen.getByRole('link', { name: 'Nov 2, 2026' })).toHaveAttribute('href', '/day/2026-11-02');
  });
});
