import { describe, expect, it } from 'vitest';
import { addDays, cardDate, daysBetween, isValidDate, monthGrid, parseDate, relativeDay, timeAgo, todayIn } from '../utils/dates';

describe('dates', () => {
  it('heads cards without this year\'s year', () => {
    expect(cardDate('2026-12-15', '2026-12-16')).toMatch(/^Tuesday, December 15$/);
    expect(cardDate('2025-12-15', '2026-12-16')).toMatch(/^Monday, December 15, 2025$/);
  });

  it('works out today in a given time zone, not the browser\'s', () => {
    const instant = new Date('2026-12-02T03:30:00Z');
    expect(todayIn('UTC', instant)).toBe('2026-12-02');
    expect(todayIn('America/Los_Angeles', instant)).toBe('2026-12-01');
    expect(todayIn('Asia/Tokyo', instant)).toBe('2026-12-02');
    expect(todayIn('Pacific/Kiritimati', new Date('2026-12-01T11:00:00Z'))).toBe('2026-12-02');
  });

  it('falls back to the browser clock for an unknown zone', () => {
    expect(todayIn('Not/AZone', new Date(2026, 0, 5, 12))).toBe('2026-01-05');
  });

  it('validates calendar dates strictly', () => {
    expect(isValidDate('2026-02-28')).toBe(true);
    expect(isValidDate('2024-02-29')).toBe(true);
    expect(isValidDate('2026-02-29')).toBe(false);
    expect(isValidDate('2026-13-01')).toBe(false);
    expect(isValidDate('2026-1-01')).toBe(false);
    expect(isValidDate('1799-12-31')).toBe(false);
    expect(isValidDate('2300-01-01')).toBe(false);
    expect(parseDate('nonsense')).toBeNull();
  });

  it('adds days across months, years and DST changes', () => {
    expect(addDays('2026-12-31', 1)).toBe('2027-01-01');
    expect(addDays('2024-03-01', -1)).toBe('2024-02-29');
    expect(addDays('2026-03-08', 1)).toBe('2026-03-09');
    expect(addDays('2026-11-01', 1)).toBe('2026-11-02');
    expect(daysBetween('2026-01-01', '2027-01-01')).toBe(365);
    expect(daysBetween('2026-03-07', '2026-03-09')).toBe(2);
  });

  it('labels nearby days', () => {
    expect(relativeDay('2026-12-02', '2026-12-02')).toBe('Today');
    expect(relativeDay('2026-12-01', '2026-12-02')).toBe('Yesterday');
    expect(relativeDay('2026-12-03', '2026-12-02')).toBe('Tomorrow');
    expect(relativeDay('2026-11-28', '2026-12-02')).toBe('4 days ago');
    expect(relativeDay('2025-12-02', '2026-12-02')).toBe('A year ago today');
    expect(relativeDay('2021-12-02', '2026-12-02')).toBe('5 years ago today');
    expect(relativeDay('2026-10-02', '2026-12-02')).toBe('');
  });

  it('builds month grids starting on Sunday or Monday', () => {
    // December 2026 starts on a Tuesday.
    const sun = monthGrid(2026, 12, 0);
    expect(sun[0]).toEqual([null, null, '2026-12-01', '2026-12-02', '2026-12-03', '2026-12-04', '2026-12-05']);
    const mon = monthGrid(2026, 12, 1);
    expect(mon[0][0]).toBeNull();
    expect(mon[0][1]).toBe('2026-12-01');
    expect(sun.flat().filter(Boolean)).toHaveLength(31);
    expect(sun.every(w => w.length === 7)).toBe(true);
    expect(monthGrid(2024, 2, 0).flat().filter(Boolean)).toHaveLength(29);
  });

  it('describes how long ago something was saved', () => {
    const now = Date.parse('2026-12-02T12:00:00Z');
    expect(timeAgo('2026-12-02T11:59:40Z', now)).toBe('just now');
    expect(timeAgo('2026-12-02T11:50:00Z', now)).toBe('10 min ago');
  });
});
