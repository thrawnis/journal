import { describe, expect, it } from 'vitest';
import {
  actionsByRow, flaggedToMonths, importable, isEmptyRow, leftOutReason, markInJournal, repeats, leaveOutEmpty, markAllChecked, precisionPatch, reviewKey, rowProblem, tagIncluded, tagList, toImportFile, toReview, wordCount, type ReviewDay,
} from '../utils/importReview';

const day = (over: Partial<ReviewDay> = {}): ReviewDay => ({ key: 1, date: '2026-06-01', end: '', precision: 'day', title: '', content: 'Hello', tags: '', journals: '', include: true, note: null, ...over });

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
    expect(body.entries).toEqual([{ date: '2026-06-01', content: 'Hello', tags: ['trip'], summary: 'Sum', ref: '1' }]);
  });

  it('carries stars and day ratings into the import file', async () => {
    const rows = toReview({ days: [
      { date: '2026-06-01', content: 'A', tags: [], words: 1, starred: true, mood: 4 },
      { date: '2019-06-01', content: 'M', tags: [], words: 1, precision: 'month', starred: true, mood: 2 },
    ], warnings: [], undated: null });
    expect(rows[0]).toMatchObject({ starred: true, mood: 4 });
    const body = JSON.parse(await toImportFile(rows).text());
    expect(body.entries[0]).toMatchObject({ starred: true, mood: 4 });
    expect(body.entries[1]).toMatchObject({ starred: true });
    expect(body.entries[1].mood).toBeUndefined();
    expect(rowProblem(day({ content: '', starred: true }))).toBeUndefined();
  });

  it('keeps the review notes and titles of month and year entries', () => {
    const rows = toReview({ days: [{ date: '2019-06-01', content: 'Trip', tags: [], words: 1, precision: 'month', title: 'June 1–5, 2019', note: 'A range.' }], warnings: [], undated: null });
    expect(rows[0]).toMatchObject({ precision: 'month', title: 'June 1–5, 2019', note: 'A range.' });
    expect(toReview({ days: [], warnings: [], undated: 'Intro' })[0].note).toMatch(/before the first date/);
  });

  it('checks month and year entries by their year; a title alone is enough', () => {
    expect(rowProblem(day({ precision: 'year', date: '2019-01-01' }))).toBeUndefined();
    expect(rowProblem(day({ precision: 'year', date: '20-01-01' }))).toMatch(/year between/);
    expect(rowProblem(day({ precision: 'month', date: '' }))).toMatch(/year between/);
    expect(rowProblem(day({ precision: 'month', date: '2019-06-01', content: '', title: 'Moving' }))).toBeUndefined();
    expect(rowProblem(day({ precision: 'day', content: '', title: 'Moving' }))).toMatch(/empty/);
  });

  it('changes precision, keeping a title as the first line when it becomes a day', () => {
    const m = day({ precision: 'month', date: '2019-06-01', title: ' June 1–5,  2019 ', content: 'Trip\n', note: 'x' });
    expect(precisionPatch(m, 'year')).toEqual({ precision: 'year', note: null, end: '', date: '2019-01-01' });
    expect(precisionPatch(m, 'day')).toEqual({ precision: 'day', title: '', note: null, end: '', date: '2019-06-01', content: '**June 1–5, 2019**\n\nTrip\n' });
    expect(precisionPatch(day({ date: '2019-06-10' }), 'month')).toMatchObject({ date: '2019-06-01' });
    expect(precisionPatch(day({ date: '' }), 'year')).toMatchObject({ date: '' });
  });

  it('matches rows to the dry run by period and title', () => {
    expect(reviewKey(day())).toBe('2026-06-01');
    expect(reviewKey(day({ precision: 'month', date: '2019-06-01', title: ' Moving  House ' }))).toBe('2019-06|moving house');
  });

  it('matches the dry run back to rows by their ref', () => {
    const m = actionsByRow([
      { date: '2019-06', words: 1, action: 'create', tags: 0, preview: '', ref: '7' },
      { date: '2026-06-01', words: 1, action: 'unchanged', tags: 0, preview: '', ref: '8' },
      { date: '2026-06-02', words: 1, action: 'create', tags: 0, preview: '' },
    ]);
    expect([...m.keys()]).toEqual([7, 8]);
    const rows = markInJournal([day({ key: 7 }), day({ key: 8 })], m);
    expect(rows.map(r => [r.include, !!r.inJournal])).toEqual([[true, false], [false, true]]);
    expect(leftOutReason(rows[1], new Map())).toBe('inJournal');
  });

  it('leaves out empty entries and repeats of an earlier entry when the file is read', () => {
    const rows = toReview({ warnings: [], undated: '', days: [
      { date: '2026-06-01', content: 'Same  text\n', tags: [], summary: null, words: 2 },
      { date: '2026-06-01', content: 'Same text', tags: [], summary: null, words: 2 },
      { date: '2026-06-01', content: 'Other text', tags: [], summary: null, words: 2 },
      { date: '2026-06-02', content: 'Same text', tags: [], summary: null, words: 2 },
      { date: '2026-06-03', content: '  ', tags: [], summary: null, words: 0 },
    ] });
    expect(rows.map(r => r.include)).toEqual([true, false, true, true, false]);
    const dups = repeats(rows);
    expect(dups.get(rows[1].key)).toBe(rows[0].key);
    expect(rows.map(r => leftOutReason(r, dups))).toEqual([null, 'repeat', null, null, 'empty']);
    expect(importable(rows[1])).toBe(true);
    expect(importable(rows[4])).toBe(false);
  });

  it('sends each row with its key as ref', async () => {
    const body = JSON.parse(await toImportFile([day({ key: 3 }), day({ key: 4, include: false })]).text());
    expect(body.entries.map((e: { ref: string }) => e.ref)).toEqual(['3']);
    const all = JSON.parse(await toImportFile([day({ key: 3 }), day({ key: 4, include: false })], () => true).text());
    expect(all.entries).toHaveLength(2);
  });

  it('sends month and year entries as their period, with the title', async () => {
    const f = toImportFile([day({ precision: 'year', date: '2019-01-01', title: ' The  year ', content: 'Y' }), day({ precision: 'month', date: '2019-06-01', content: 'M' })]);
    const body = JSON.parse(await f.text());
    expect(body.entries).toEqual([
      { date: '2019', content: 'Y', tags: [], summary: null, title: 'The year', ref: '1' },
      { date: '2019-06', content: 'M', tags: [], summary: null, ref: '1' },
    ]);
  });

  it('changes many entries at once', () => {
    const rows = [
      day({ key: 1, note: 'A range.', date: '2019-06-05' }),
      day({ key: 2, note: 'Only a year.', precision: 'year', date: '2019-01-01' }),
      day({ key: 3, content: ' ', tags: '' }),
      day({ key: 4, content: '', starred: true }),
      day({ key: 5, include: false, tags: 'x' }),
    ];
    expect(markAllChecked(rows).every(d => d.note === null)).toBe(true);
    const months = flaggedToMonths(rows);
    expect(months[0]).toMatchObject({ precision: 'month', date: '2019-06-01', note: null });
    expect(months[1]).toMatchObject({ precision: 'month', date: '2019-01-01', note: null });
    expect(months[2]).toBe(rows[2]);
    expect(rows.map(isEmptyRow)).toEqual([false, false, true, false, false]);
    expect(leaveOutEmpty(rows).map(d => d.include)).toEqual([true, true, false, true, false]);
    const tagged = tagIncluded(rows, ' old diary ');
    expect(tagged.map(d => d.tags)).toEqual(['old diary', 'old diary', 'old diary', 'old diary', 'x']);
    expect(tagIncluded([day({ tags: 'Old Diary' })], 'old diary')[0].tags).toBe('Old Diary');
    expect(tagIncluded(rows, '  ')).toBe(rows);
  });

  it('carries journals, with the colors the file gave them, into the import file', async () => {
    const rows = toReview({ days: [{ date: '2026-06-01', content: 'A', tags: [], words: 1, journals: [{ name: 'Travel', color: 'teal' }] }], warnings: [], undated: null });
    expect(rows[0].journals).toBe('Travel');
    const edited = [{ ...rows[0], journals: 'travel, Work ,travel' }];
    const json = JSON.parse(await toImportFile(edited).text());
    expect(json.entries[0].journals).toEqual([{ name: 'travel', color: 'teal' }, { name: 'Work', color: null }]);
    expect(JSON.parse(await toImportFile([day()]).text()).entries[0].journals).toBeUndefined();
    // An entry in a journal isn't empty.
    expect(isEmptyRow(day({ content: '', journals: 'Travel' }))).toBe(false);
    expect(rowProblem(day({ content: '', journals: 'Travel' }))).toBeUndefined();
  });
});
