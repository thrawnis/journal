import { describe, expect, it } from 'vitest';
import { rowProblem, tagList, toImportFile, toReview, wordCount, type ReviewDay } from '../utils/importReview';

const day = (over: Partial<ReviewDay> = {}): ReviewDay => ({ key: 1, date: '2026-06-01', content: 'Hello', tags: '', include: true, ...over });

describe('importReview', () => {
  it('puts text without a date first, left out', () => {
    const rows = toReview({ days: [{ date: '2026-06-01', content: 'A', tags: ['x', 'y'], summary: 'S', words: 1 }], warnings: [], undated: 'Preface\n' });
    expect(rows.map(r => [r.date, r.content, r.tags, r.include])).toEqual([['', 'Preface\n', '', false], ['2026-06-01', 'A', 'x, y', true]]);
    expect(new Set(rows.map(r => r.key)).size).toBe(2);
    expect(toReview({ days: [], warnings: [], undated: '  \n' })).toEqual([]);
  });

  it('cleans tags and spots problems', () => {
    expect(tagList(' a, , B ,a,b ')).toEqual(['a', 'B']);
    expect(rowProblem(day())).toBeUndefined();
    expect(rowProblem(day({ include: false, date: '' }))).toBeUndefined();
    expect(rowProblem(day({ date: '' }))).toMatch(/Choose the day/);
    expect(rowProblem(day({ date: '2026-02-30' }))).toMatch(/isn't valid/);
    expect(rowProblem(day({ content: ' ' }))).toMatch(/empty/);
    expect(rowProblem(day({ content: '', tags: 'trip' }))).toBeUndefined();
  });

  it('counts words', () => {
    expect(wordCount("It's a **bold** day — 3 things")).toBe(6);
  });

  it('builds the app\'s JSON format from the included days only', async () => {
    const f = toImportFile([day({ tags: 'trip, Trip', summary: 'Sum' }), day({ key: 2, date: '2026-06-02', include: false })]);
    expect(f.name).toBe('reviewed-import.json');
    const body = JSON.parse(await f.text());
    expect(body).toMatchObject({ format: 'journal-export', version: 1 });
    expect(body.entries).toEqual([{ date: '2026-06-01', content: 'Hello', tags: ['trip'], summary: 'Sum' }]);
  });
});
