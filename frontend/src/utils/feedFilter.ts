import type { FeedFilter } from '../api/types';

export const NO_FILTER: FeedFilter = { tags: [], starred: false, kind: 'all', noSummary: false, journal: null };

/** The feed's filter from its address (?tags=1,2&starred=1&kind=days&nosummary=1&journal=3; ?tag=1 still works). */
export function parseFilter(p: URLSearchParams): FeedFilter {
  const tags = [...(p.get('tags') ?? '').split(','), p.get('tag') ?? '']
    .map(Number).filter(n => Number.isInteger(n) && n > 0);
  const kind = p.get('kind');
  const journal = Number(p.get('journal'));
  return {
    tags: [...new Set(tags)].sort((a, b) => a - b),
    starred: p.get('starred') === '1',
    kind: kind === 'days' || kind === 'periods' ? kind : 'all',
    noSummary: p.get('nosummary') === '1',
    journal: Number.isInteger(journal) && journal > 0 ? journal : null,
  };
}

/** The address with this filter (anything else in it, like ?date=, is kept). */
export function withFilter(p: URLSearchParams, f: FeedFilter): URLSearchParams {
  const next = new URLSearchParams(p);
  for (const k of ['tag', 'tags', 'starred', 'kind', 'nosummary', 'journal']) next.delete(k);
  if (f.tags.length) next.set('tags', f.tags.join(','));
  if (f.starred) next.set('starred', '1');
  if (f.kind !== 'all') next.set('kind', f.kind);
  if (f.noSummary) next.set('nosummary', '1');
  if (f.journal) next.set('journal', String(f.journal));
  return next;
}

export const isFiltered = (f: FeedFilter) => f.tags.length > 0 || f.starred || f.kind !== 'all' || f.noSummary || f.journal !== null;

/** Whether anything is chosen in the Filter panel (the journal has its own switcher). */
export const hasPanelFilters = (f: FeedFilter) => f.tags.length > 0 || f.starred || f.kind !== 'all' || f.noSummary;

export const filterKey = (f: FeedFilter) => `${f.tags.join(',')}|${f.starred ? 1 : 0}|${f.kind}|${f.noSummary ? 1 : 0}|${f.journal ?? ''}`;

/** "Starred days in Travel, tagged work and family, without an AI summary". */
export function describeFilter(f: FeedFilter, tagName: (id: number) => string | undefined): string {
  const noun = f.kind === 'days' ? 'days' : f.kind === 'periods' ? 'range, month and year entries' : 'entries';
  const names = f.tags.map(id => tagName(id) ?? '…');
  const tagged = names.length ? ` tagged ${names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}` : names[0]}` : '';
  const journal = f.journal ? ` in ${tagName(f.journal) ?? '…'}` : '';
  const text = `${f.starred ? 'Starred ' : ''}${f.starred ? noun : noun[0].toUpperCase() + noun.slice(1)}${journal}${journal && tagged ? ',' : ''}${tagged}${f.noSummary ? ', without an AI summary' : ''}`;
  return text;
}
