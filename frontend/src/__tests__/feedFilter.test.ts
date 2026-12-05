import { describe, expect, it } from 'vitest';
import { NO_FILTER, describeFilter, filterKey, hasPanelFilters, isFiltered, parseFilter, withFilter } from '../utils/feedFilter';

describe('feed filters', () => {
  it('reads and writes the address, keeping the old ?tag= working', () => {
    const f = parseFilter(new URLSearchParams('tag=3&tags=5,3&starred=1&kind=days&nosummary=1&date=2019-06'));
    expect(f).toEqual({ tags: [3, 5], starred: true, kind: 'days', noSummary: true, journal: null });
    const p = withFilter(new URLSearchParams('tag=3&date=2019-06'), f);
    expect(p.get('date')).toBe('2019-06');
    expect(p.get('tag')).toBeNull();
    expect(parseFilter(p)).toEqual(f);
    expect(withFilter(p, NO_FILTER).toString()).toBe('date=2019-06');
    expect(parseFilter(new URLSearchParams('kind=weeks&tags=x,-1')).kind).toBe('all');
    expect(isFiltered(parseFilter(new URLSearchParams('kind=weeks&tags=x,-1')))).toBe(false);
    expect(filterKey(f)).not.toBe(filterKey(NO_FILTER));
  });

  it('keeps the chosen journal in the address, apart from the Filter panel', () => {
    const f = parseFilter(new URLSearchParams('journal=7&starred=1'));
    expect(f.journal).toBe(7);
    expect(isFiltered({ ...NO_FILTER, journal: 7 })).toBe(true);
    expect(hasPanelFilters({ ...NO_FILTER, journal: 7 })).toBe(false);
    expect(hasPanelFilters(f)).toBe(true);
    expect(withFilter(new URLSearchParams(), f).get('journal')).toBe('7');
    expect(withFilter(new URLSearchParams('journal=7'), { ...f, journal: null }).get('journal')).toBeNull();
    expect(parseFilter(new URLSearchParams('journal=abc')).journal).toBeNull();
    expect(filterKey({ ...NO_FILTER, journal: 7 })).not.toBe(filterKey(NO_FILTER));
  });

  it('describes a filter in words', () => {
    const name = (id: number) => ({ 1: 'work', 2: 'family', 3: 'Sam' } as Record<number, string>)[id];
    expect(describeFilter({ ...NO_FILTER, tags: [1] }, name)).toBe('Entries tagged work');
    expect(describeFilter({ ...NO_FILTER, starred: true, kind: 'days', tags: [1, 2, 3] }, name)).toBe('Starred days tagged work, family and Sam');
    expect(describeFilter({ ...NO_FILTER, kind: 'periods', noSummary: true }, name)).toBe('Range, month and year entries, without an AI summary');
    const withJournal = (id: number) => ({ 1: 'work', 9: 'Travel' } as Record<number, string>)[id];
    expect(describeFilter({ ...NO_FILTER, journal: 9 }, withJournal)).toBe('Entries in Travel');
    expect(describeFilter({ ...NO_FILTER, journal: 9, starred: true, tags: [1] }, withJournal)).toBe('Starred entries in Travel, tagged work');
  });
});
