import type { Entry, JournalColor, TagSummary } from '../api/types';
import { fold } from './wildcard';

/**
 * Journal hashtags: a line of its own holding only a journal's hashtag (`#Work`, or several: `#Work #Family`) starts a
 * section that runs to the next such line. The same rules as the server's (Services/JournalSections.cs): the line follows
 * a blank line, another hashtag line, or starts the text, and names only journals the person has (not private ones).
 */
export interface HashJournal { name: string; color?: JournalColor | null }
export interface Section<J extends HashJournal = HashJournal> { journals: J[]; text: string }

/** The journals that can be hashtags: private ones only hide whole entries. */
export const hashJournals = (tags: TagSummary[]) => tags.filter(t => t.kind === 'journal' && !t.private);

/** Whether a text could have hashtag lines at all (cheap, before the journals are known). */
export const mayHaveSections = (text: string) => /^\\?#[^\s#]/m.test(text);

const FENCE = /^ {0,3}(`{3,}|~{3,})(.*)$/;
const lower = (s: string) => s.toLowerCase();

/** The journals a hashtag line names, or null when it isn't one. `plain` lines are shown text (the editor's), not Markdown. */
export function parseHashtags<J extends HashJournal>(line: string, journals: J[], plain = false): J[] | null {
  if (!/^\\?#/.test(line)) return null;
  const s = (plain ? line : line.replace(/\\([!-/:-@[-`{-~])/g, '$1')
    .replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"').replace(/&amp;/g, '&')).trimEnd();
  const found: J[] = [];
  for (const part of s.split(/\s+(?=#)/)) {
    if (part.length < 2 || part[0] !== '#' || /\s/.test(part[1])) return null;
    const name = lower(part.slice(1).replace(/\s+/g, ' '));
    const j = journals.find(x => lower(x.name) === name);
    if (!j) return null;
    if (!found.includes(j)) found.push(j);
  }
  return found;
}

function* readLines<J extends HashJournal>(text: string, journals: J[]): Generator<{ line: string; marker: J[] | null }> {
  let fence: string | null = null, free = true;
  for (const line of text.split('\n')) {
    const f = FENCE.exec(line);
    if (fence) {
      if (f && f[1][0] === fence[0] && f[1].length >= fence.length && !f[2].trim()) fence = null;
      free = false;
      yield { line, marker: null };
      continue;
    }
    if (f && !(f[1][0] === '`' && f[2].includes('`'))) { fence = f[1]; free = false; yield { line, marker: null }; continue; }
    const marker: J[] | null = free ? parseHashtags(line, journals) : null;
    free = !!marker || !line.trim();
    yield { line, marker };
  }
}

/** The entry in sections, in order; the first is the text above any hashtag (left out when there's none). */
export function splitSections<J extends HashJournal>(text: string, journals: J[]): Section<J>[] {
  const out: Section<J>[] = [];
  let current: J[] = [], lines: string[] = [];
  const close = () => {
    const body = lines.join('\n').replace(/^\n+|\n+$/g, '');
    if (current.length || body.trim()) out.push({ journals: current, text: body });
    lines = [];
  };
  for (const { line, marker } of readLines(text, journals)) {
    if (!marker) { lines.push(line); continue; }
    close();
    current = marker;
  }
  close();
  return out;
}

/** The hashtag line for these journals, as Markdown. */
export const hashtagLine = (names: string[]) => names.map(n => `#${n.replace(/\\/g, '\\\\').replace(/&/g, '&amp;').replace(/([*_`[\]~])/g, '\\$1').replace(/</g, '&lt;')}`).join(' ');

/** The writing alone, without its hashtag lines. */
export function withoutHashtags(text: string, journals: HashJournal[]): string {
  if (!journals.length || !mayHaveSections(text)) return text;
  return [...readLines(text, journals)].filter(l => !l.marker).map(l => l.line).join('\n').replace(/^\n+/, '');
}

/**
 * Puts an entry in a journal by writing its hashtag: over all of it when it has no hashtags yet (`whole`), otherwise as a
 * new part at the end, to write in. Null when it's in that journal already.
 */
export function addJournal(text: string, journals: HashJournal[], name: string): { text: string; whole: boolean } | null {
  const line = hashtagLine([name]);
  if (!text.trim()) return { text: `${line}\n`, whole: false };
  const sections = splitSections(text, journals);
  if (sections.some(s => s.journals.some(j => fold(j.name) === fold(name)))) return null;
  if (sections.every(s => !s.journals.length)) return { text: `${line}\n\n${text.replace(/^\n+/, '')}`, whole: true };
  return { text: `${text.trimEnd()}\n\n${line}\n`, whole: false };
}

/**
 * The text without a journal's hashtags, or null when that would put writing in another journal (a part with no hashtag
 * of its own runs on from the one before it): then it's for the person to sort out in the text.
 */
export function removeJournal(text: string, journals: HashJournal[], name: string): string | null {
  const out: string[] = [];
  let filed = false, bare = false;   // the part above is in a journal; and it runs on into the part whose hashtag was just taken out
  for (const { line, marker } of readLines(text, journals)) {
    if (!marker) {
      if (bare && line.trim()) return null;
      out.push(line);
      continue;
    }
    const rest = marker.filter(j => fold(j.name) !== fold(name));
    bare = !rest.length && filed;
    if (rest.length === marker.length) out.push(line);
    else if (rest.length) out.push(hashtagLine(rest.map(j => j.name)));
    if (rest.length) filed = true;
  }
  return out.join('\n').replace(/^\n+/, '');
}

/** The start of new writing in this journal, over text (a template, say) that has no hashtag of its own at the top. */
export const startIn = (name: string, journals: HashJournal[], text = '') =>
  (splitSections(text, journals)[0]?.journals.length ? text : `${hashtagLine([name])}\n${text ? `\n${text}` : ''}`);

/** Puts a blank line after each hashtag line, so the rich editor keeps it as a line of its own. */
export function separateHashtags(text: string, journals: HashJournal[]): string {
  if (!journals.length || !mayHaveSections(text)) return text;
  const out: string[] = [];
  let after = false;
  for (const { line, marker } of readLines(text, journals)) {
    if (after && line.trim()) out.push('');
    out.push(line);
    after = !!marker;
  }
  return out.join('\n');
}

/** The text with a new part for a journal started at the end, or null when that's where writing at the end goes already. */
export function startPart(content: string, journals: HashJournal[], name: string, ticked: boolean): string | null {
  const last = splitSections(content, journals).at(-1);
  const there = last?.journals.length ? last.journals.some(j => fold(j.name) === fold(name)) : ticked;
  return there ? null : `${content.trimEnd()}\n\n${hashtagLine([name])}\n`.trimStart();
}

/** Days that still have separate entries from before a day had one (entries in private journals are apart). */
export function separateDays(entries: Entry[], tags: TagSummary[]): Set<string> {
  const hidden = new Set(tags.filter(t => t.private).map(t => t.id));
  const seen = new Set<string>(), several = new Set<string>();
  for (const e of entries) {
    if (e.precision !== 'day' || e.tags.some(t => hidden.has(t.id))) continue;
    if (seen.has(e.date)) several.add(e.date);
    seen.add(e.date);
  }
  return several;
}

/**
 * The part of an entry that belongs to one journal: its hashtag's sections and, when the journal is ticked (a private one),
 * the text above the first hashtag. Null when that's all of it (or there's nothing to go by): show the whole entry.
 */
export function journalPart(content: string, journals: HashJournal[], name: string, ticked: boolean): string | null {
  if (!mayHaveSections(content)) return null;
  const sections = splitSections(content, journals);
  const mine = sections.filter(s => (s.journals.length ? s.journals.some(j => fold(j.name) === fold(name)) : ticked));
  if (mine.length === 0 || mine.length === sections.length) return null;
  return mine.map(s => (s.journals.length ? `${hashtagLine(s.journals.map(j => j.name))}\n\n${s.text}` : s.text)).join('\n\n');
}
