import type { AskCoverage, AskProgress, AskSource } from '../api/types';
import { shortDate } from './dates';
import { periodLabel, periodStart } from './period';

/** What the AI is doing while it answers. */
export function progressText(p?: AskProgress) {
  if (!p) return 'Reading your journal…';
  return p.total > 1 ? `${p.stage} (part ${p.done} of ${p.total})…` : `${p.stage}…`;
}

/** What the answer rests on, so the person knows how complete it is. */
export function coverageText(c: AskCoverage, range?: { from: string | null; to: string | null }) {
  const n = (k: number) => k.toLocaleString();
  const span = range && (range.from || range.to)
    ? ` from ${range.from ? shortDate(range.from) : 'the start'} to ${range.to ? shortDate(range.to) : 'today'}` : '';
  const what = c.approach === 'all'
    ? c.read === c.matched
      ? `Read all ${n(c.read)} ${c.read === 1 ? 'entry' : 'entries'}${span}`
      : `Read the ${n(c.read)} most relevant of ${n(c.matched)} entries${span} (too many to read them all)`
    : `Read the ${n(c.read)} best ${c.read === 1 ? 'match' : 'matches'} of ${n(c.matched)} ${c.matched === 1 ? 'entry' : 'entries'}${span}`;
  const how = [c.parts > 1 ? `in ${c.parts} parts` : '', c.summaries ? 'using entry summaries where there were any' : '', c.ratings ? 'with your day ratings' : '']
    .filter(Boolean).join(', ');
  return `${what}${how ? `, ${how}` : ''}.`;
}

/** Where a source the AI read opens: the day, or the range, month or year entry. */
export const sourceLink = (s: AskSource) => (s.precision === 'day' ? `/day/${s.date}` : `/entry/${s.id}`);
/** A source's name: its date, or its period and title. */
export const sourceName = (s: AskSource) => (s.precision === 'day' ? shortDate(s.date) : `${periodLabel(s.precision, periodStart(s.precision, s.date), s.date.slice(11))}${s.title ? ` · ${s.title}` : ''}`);
