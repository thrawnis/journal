import { describe, expect, it } from 'vitest';
import { buildFeed, gapText, mergeEntries } from '../utils/feed';
import { citationPieces, highlightPieces } from '../utils/highlight';
import { mergeTagNames, normalizeTag } from '../utils/tags';
import { fold, wildcardMatcher } from '../utils/wildcard';
import { passwordProblem, USERNAME } from '../utils/passwords';
import { askStore, clearAskHistory, historyFor } from '../utils/askStore';
import type { Entry } from '../api/types';
import { entryKey, entryName, parseAnchor, periodKey, periodLabel, periodStart } from '../utils/period';
import { daysPerMonth, stepView, viewFor, visibleCards, withDay } from '../utils/feedCalendar';

const e = (date: string, content = 'x'): Entry => ({
  id: date, date, content, version: 1, wordCount: 1, createdAt: '', updatedAt: '', tags: [], summary: null, aiStale: false, aiProcessedAt: null, aiError: null, starred: false, mood: null, precision: 'day', period: '2026-12-02', title: null,
});

describe('feed', () => {
  it('always shows today, newest first, with gaps noted', () => {
    const items = buildFeed([e('2026-11-20'), e('2026-12-01'), e('2026-11-30')], '2026-12-02', true);
    expect(items.map(i => (i.kind === 'entry' ? i.date : `gap:${i.days}`))).toEqual(['2026-12-02', '2026-12-01', '2026-11-30', 'gap:9', '2026-11-20']);
    expect(items[0]).toMatchObject({ kind: 'entry', entry: null });
  });
  it('puts days written ahead above today', () => {
    const items = buildFeed([e('2026-12-25'), e('2026-12-01')], '2026-12-02', true);
    expect(items.filter(i => i.kind === 'entry').map(i => i.kind === 'entry' && i.date)).toEqual(['2026-12-25', '2026-12-02', '2026-12-01']);
  });
  it('leaves today out when filtering by tag', () => {
    expect(buildFeed([], '2026-12-02', false)).toEqual([]);
  });
  it('a one-day gap is not worth mentioning', () => {
    expect(buildFeed([e('2026-12-02'), e('2026-11-30')], '2026-12-02', true).some(i => i.kind === 'gap')).toBe(false);
  });
  it('merges pages without duplicates; newer data wins', () => {
    const merged = mergeEntries([e('2026-12-02', 'old'), e('2026-12-01')], [e('2026-12-02', 'new'), e('2026-11-01')]);
    expect(merged.map(x => x.date)).toEqual(['2026-12-02', '2026-12-01', '2026-11-01']);
    expect(merged[0].content).toBe('new');
  });
  it('puts month and year entries at the start of their period, newest made first, without gap notes beside them', () => {
    const p = (precision: 'month' | 'year', date: string, id: string, createdAt: string): Entry => ({ ...e(date), id, precision, title: id, createdAt });
    const items = buildFeed([
      e('2019-07-02'), p('month', '2019-06-01', 'june-a', '2026-01-01'), e('2019-06-10'), p('year', '2019-01-01', 'year', '2026-01-01'),
      p('month', '2019-06-01', 'june-b', '2026-02-01'), e('2019-06-01'), e('2018-12-01'),
    ], '2026-12-02', false);
    expect(items.map(i => (i.kind === 'entry' ? i.key : 'gap'))).toEqual(
      ['2019-07-02', 'gap', '2019-06-10', 'gap', '2019-06-01', 'june-b', 'june-a', 'year', '2018-12-01']);
  });
  it('keeps a month entry apart from the day it starts on', () => {
    const month: Entry = { ...e('2019-06-01'), id: 'm1', precision: 'month', period: '2019-06' };
    const merged = mergeEntries([e('2019-06-01')], [month]);
    expect(merged.map(entryKey)).toEqual(['2019-06-01', 'm1']);
  });
  it('describes gaps in friendly units', () => {
    expect(gapText(3)).toBe('3 days without writing');
    expect(gapText(21)).toBe('3 weeks without writing');
    expect(gapText(95)).toBe('3 months without writing');
    expect(gapText(1100)).toBe('3 years without writing');
  });
});

describe('highlights and citations', () => {
  it('splits snippets into highlighted pieces, merging overlaps', () => {
    expect(highlightPieces('the lake was cold', [[4, 4], [6, 6]])).toEqual([
      { text: 'the ', hit: false }, { text: 'lake was', hit: true }, { text: ' cold', hit: false },
    ]);
    expect(highlightPieces('abc', [[10, 2], [-5, 1]])).toEqual([{ text: 'abc', hit: false }]);
    expect(highlightPieces('abc', [[0, 3]])).toEqual([{ text: 'abc', hit: true }]);
  });
  it('finds [YYYY-MM-DD] citations in answers', () => {
    expect(citationPieces('You swam [2026-08-10] and [2026-08-11].')).toEqual([
      { text: 'You swam ' }, { date: '2026-08-10' }, { text: ' and ' }, { date: '2026-08-11' }, { text: '.' },
    ]);
    expect(citationPieces('No dates [here].')).toEqual([{ text: 'No dates [here].' }]);
  });
});

describe('tags', () => {
  it('normalizes like the server', () => {
    expect(normalizeTag('  #Family  ')).toBe('Family');
    expect(normalizeTag('##two   words')).toBe('two words');
    expect(normalizeTag('a\u0007b')).toBe('ab');
    expect(normalizeTag('x'.repeat(50))).toHaveLength(40);
    expect(normalizeTag('   ')).toBe('');
  });
  it('ignores case-insensitive duplicates and keeps the first spelling', () => {
    expect(mergeTagNames(['Family'], ['family', 'Work', '#work', 'Café', 'cafe'])).toEqual(['Family', 'Work', 'Café']);
  });
  it('caps the number of tags', () => {
    expect(mergeTagNames([], Array.from({ length: 40 }, (_, i) => `t${i}`))).toHaveLength(25);
  });
});

describe('wildcards', () => {
  it('matches case- and accent-insensitively with * and ?', () => {
    expect(fold('Crème BRÛLÉE')).toBe('creme brulee');
    expect(wildcardMatcher('cafe')('Café time')).toBe(true);
    expect(wildcardMatcher('r?n')('RUN')).toBe(true);
    expect(wildcardMatcher('wo*k')('weekend work')).toBe(true);
    expect(wildcardMatcher('a.b')('axb')).toBe(false);
    expect(wildcardMatcher('a.*')('a.b')).toBe(true);
    expect(wildcardMatcher('')('anything')).toBe(true);
  });
});

describe('account rules', () => {
  it('usernames', () => {
    expect(USERNAME.test('alice')).toBe(true);
    expect(USERNAME.test('a.b-c_d9')).toBe(true);
    expect(USERNAME.test('ab')).toBe(false);
    expect(USERNAME.test('has space')).toBe(false);
    expect(USERNAME.test('me@mail.com')).toBe(false);
  });
  it('passwords', () => {
    expect(passwordProblem('short', 'short')).toMatch(/12 characters/);
    expect(passwordProblem('aaaaaaaaaaaaaa', 'aaaaaaaaaaaaaa')).toMatch(/easy/);
    expect(passwordProblem('alice-long-password', 'alice-long-password', 'Alice')).toMatch(/username/);
    expect(passwordProblem('correct horse battery', 'correct horse batery')).toMatch(/match/);
    expect(passwordProblem('correct horse battery', 'correct horse battery', 'alice')).toBeNull();
  });
});

describe('ask conversation', () => {
  it('keeps the conversation in memory and sends recent finished turns as history', () => {
    clearAskHistory();
    for (let i = 0; i < 8; i++) {
      const m = askStore.add(`q${i}`);
      askStore.update(m.id, i === 3 ? { pending: false, error: 'oops' } : { pending: false, answer: `a${i}` });
    }
    askStore.add('pending one');
    const h = historyFor(askStore.get());
    expect(h).toHaveLength(6);
    expect(h[0]).toEqual({ question: 'q1', answer: 'a1' });
    expect(h.some(t => t.question === 'q3')).toBe(false);
    clearAskHistory();
    expect(askStore.get()).toEqual([]);
  });
});

describe('periods', () => {
  it('names, keys and starts', () => {
    expect(periodKey('month', '2019-06-01')).toBe('2019-06');
    expect(periodKey('year', '2019-01-01')).toBe('2019');
    expect(periodKey('day', '2019-06-10')).toBe('2019-06-10');
    expect(periodStart('month', '2019-06')).toBe('2019-06-01');
    expect(periodStart('year', '2019')).toBe('2019-01-01');
    expect(periodLabel('year', '2019-01-01')).toBe('2019');
    expect(periodLabel('month', '2019-06-01')).toMatch(/June/);
    const m: Entry = { ...e('2019-06-01'), id: 'm1', precision: 'month', title: '  ' };
    expect(entryName(m)).toMatch(/June.*2019/);
    expect(entryName({ ...m, title: 'Moving' })).toBe('Moving');
  });
  it('finds month and year citations', () => {
    expect(citationPieces('A [2019-06] and [2019] and [2019-06-10].')).toEqual([
      { text: 'A ' }, { date: '2019-06' }, { text: ' and ' }, { date: '2019' }, { text: ' and ' }, { date: '2019-06-10' }, { text: '.' },
    ]);
  });
});

describe('feed calendar', () => {
  const card = (key: string, top: number, bottom: number) => ({ key, date: key, precision: 'day' as const, top, bottom });
  it('finds the cards on screen, ignoring slivers', () => {
    const cards = [card('a', -500, 70), card('b', 70, 400), card('c', 400, 790), card('d', 790, 1200), card('e', 1200, 1500)];
    // a shows 14px under the 56px bar, d shows 10px above the bottom: neither counts.
    expect(visibleCards(cards, 56, 800).map(c => c.key)).toEqual(['b', 'c']);
    expect(visibleCards([card('x', -100, 900)], 56, 800).map(c => c.key)).toEqual(['x']);
    expect(visibleCards([card('tiny', 100, 110)], 56, 800).map(c => c.key)).toEqual(['tiny']);
  });
  it('picks the view for a card and steps through months and years', () => {
    expect(viewFor({ date: '2019-06-10', precision: 'day' }, '2026-12-04')).toEqual({ mode: 'month', y: 2019, m: 6 });
    expect(viewFor({ date: '2019-01-01', precision: 'year' }, '2026-12-04')).toEqual({ mode: 'year', y: 2019 });
    expect(viewFor(undefined, '2026-12-04')).toEqual({ mode: 'month', y: 2026, m: 12 });
    expect(stepView({ mode: 'month', y: 2019, m: 12 }, 1)).toEqual({ mode: 'month', y: 2020, m: 1 });
    expect(stepView({ mode: 'month', y: 2019, m: 1 }, -1)).toEqual({ mode: 'month', y: 2018, m: 12 });
    expect(stepView({ mode: 'year', y: 2019 }, -1)).toEqual({ mode: 'year', y: 2018 });
  });
  it('keeps the marks up to date as days are written or emptied', () => {
    const days = new Map([['2019-06-10', 5]]);
    expect(withDay(days, '2019-06-10', 5)).toBe(days);
    expect(withDay(days, '2019-06-11', null)).toBe(days);
    expect([...withDay(days, '2019-06-11', 3).keys()]).toEqual(['2019-06-10', '2019-06-11']);
    expect(withDay(days, '2019-06-10', null).size).toBe(0);
    expect(daysPerMonth(new Map([['2019-06-10', 1], ['2019-06-11', 1], ['2019-07-01', 1]]))).toEqual(new Map([['2019-06', 2], ['2019-07', 1]]));
  });
});

describe('opening the journal at a date', () => {
  it('reads days, months and years', () => {
    expect(parseAnchor('2019-06-10')).toEqual({ precision: 'day', start: '2019-06-10' });
    expect(parseAnchor('2019-06')).toEqual({ precision: 'month', start: '2019-06-01' });
    expect(parseAnchor('2019')).toEqual({ precision: 'year', start: '2019-01-01' });
    for (const bad of [null, '', 'June', '2019-13', '2019-02-30', '1700', '2019-6']) expect(parseAnchor(bad)).toBeNull();
  });
  it('gives the day it opened at a card', () => {
    const items = buildFeed([e('2019-06-20'), e('2019-06-02')], '2026-12-02', false, '2019-06-10');
    expect(items.filter(i => i.kind === 'entry').map(i => i.kind === 'entry' && [i.date, !!i.entry])).toEqual(
      [['2019-06-20', true], ['2019-06-10', false], ['2019-06-02', true]]);
    // Not twice when it's written.
    expect(buildFeed([e('2019-06-10')], '2026-12-02', false, '2019-06-10').filter(i => i.kind === 'entry')).toHaveLength(1);
  });
});
