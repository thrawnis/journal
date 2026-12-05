import { describe, expect, it } from 'vitest';
import { NO_FILTER, describeFilter, filterKey, isFiltered, parseFilter, withFilter } from '../utils/feedFilter';

describe('feed filters', () => {
  it('reads and writes the address, keeping the old ?tag= working', () => {
    const f = parseFilter(new URLSearchParams('tag=3&tags=5,3&starred=1&kind=days&nosummary=1&date=2019-06'));
    expect(f).toEqual({ tags: [3, 5], starred: true, kind: 'days', noSummary: true });
    const p = withFilter(new URLSearchParams('tag=3&date=2019-06'), f);
    expect(p.get('date')).toBe('2019-06');
    expect(p.get('tag')).toBeNull();
    expect(parseFilter(p)).toEqual(f);
    expect(withFilter(p, NO_FILTER).toString()).toBe('date=2019-06');
    expect(parseFilter(new URLSearchParams('kind=weeks&tags=x,-1')).kind).toBe('all');
    expect(isFiltered(parseFilter(new URLSearchParams('kind=weeks&tags=x,-1')))).toBe(false);
    expect(filterKey(f)).not.toBe(filterKey(NO_FILTER));
  });

  it('describes a filter in words', () => {
    const name = (id: number) => ({ 1: 'work', 2: 'family', 3: 'Sam' } as Record<number, string>)[id];
    expect(describeFilter({ ...NO_FILTER, tags: [1] }, name)).toBe('Entries tagged work');
    expect(describeFilter({ ...NO_FILTER, starred: true, kind: 'days', tags: [1, 2, 3] }, name)).toBe('Starred days tagged work, family and Sam');
    expect(describeFilter({ ...NO_FILTER, kind: 'periods', noSummary: true }, name)).toBe('Month and year entries, without an AI summary');
  });
});
