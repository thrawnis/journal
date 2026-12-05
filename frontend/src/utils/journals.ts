import type { JournalColor, Tag, TagSummary } from '../api/types';

/** The colours a journal can have, in the order the picker shows them (the same list as the server's). */
export const JOURNAL_COLORS: { id: JournalColor; label: string }[] = [
  { id: 'blue', label: 'Blue' }, { id: 'green', label: 'Green' }, { id: 'teal', label: 'Teal' },
  { id: 'purple', label: 'Purple' }, { id: 'pink', label: 'Pink' }, { id: 'red', label: 'Red' },
  { id: 'orange', label: 'Orange' }, { id: 'amber', label: 'Amber' }, { id: 'slate', label: 'Slate' },
];

const known = new Set<string>(JOURNAL_COLORS.map(c => c.id));
export const validColor = (c: string | null | undefined): JournalColor => (c && known.has(c) ? c as JournalColor : 'blue');

/** A journal chip's background (its text uses --journal-text, readable on every journal colour). */
export const journalColor = (c: string | null | undefined) => `var(--journal-${validColor(c)})`;

/** The colour a new journal gets: the first one no journal uses yet. */
export function nextColor(journals: Pick<TagSummary, 'color'>[]): JournalColor {
  const used = new Set(journals.map(j => validColor(j.color)));
  return JOURNAL_COLORS.find(c => !used.has(c.id))?.id ?? 'blue';
}

export const isJournal = (t: Pick<TagSummary, 'kind'>) => t.kind === 'journal';

/** An entry's tags with its journals first (each group by name), as the server sends them. */
export const journalsFirst = <T extends Pick<Tag, 'journal' | 'name'>>(tags: T[]) =>
  [...tags].sort((a, b) => Number(!!b.journal) - Number(!!a.journal) || a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));
