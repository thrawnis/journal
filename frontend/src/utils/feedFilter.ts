import type { FeedFilter } from '../api/types';

export const NO_FILTER: FeedFilter = { tags: [], starred: false, kind: 'all', noSummary: false };

/** The feed's filter from its address (?tags=1,2&starred=1&kind=days&nosummary=1; ?tag=1 still works). */
export function parseFilter(p: URLSearchParams): FeedFilter {
  const tags = [...(p.get('tags') ?? '').split(','), p.get('tag') ?? '']
    .map(Number).filter(n => Number.isInteger(n) && n > 0);
  const kind = p.get('kind');
  return {
    tags: [...new Set(tags)].sort((a, b) => a - b),
    starred: p.get('starred') === '1',
    kind: kind === 'days' || kind === 'periods' ? kind : 'all',
    noSummary: p.get('nosummary') === '1',
  };
}

/** The address with this filter (anything else in it, like ?date=, is kept). */
export function withFilter(p: URLSearchParams, f: FeedFilter): URLSearchParams {
  const next = new URLSearchParams(p);
  for (const k of ['tag', 'tags', 'starred', 'kind', 'nosummary']) next.delete(k);
  if (f.tags.length) next.set('tags', f.tags.join(','));
  if (f.starred) next.set('starred', '1');
  if (f.kind !== 'all') next.set('kind', f.kind);
  if (f.noSummary) next.set('nosummary', '1');
  return next;
}

export const isFiltered = (f: FeedFilter) => f.tags.length > 0 || f.starred || f.kind !== 'all' || f.noSummary;

export const filterKey = (f: FeedFilter) => `${f.tags.join(',')}|${f.starred ? 1 : 0}|${f.kind}|${f.noSummary ? 1 : 0}`;

/** "Starred days tagged work and family, without an AI summary". */
export function describeFilter(f: FeedFilter, tagName: (id: number) => string | undefined): string {
  const noun = f.kind === 'days' ? 'days' : f.kind === 'periods' ? 'month and year entries' : 'entries';
  const names = f.tags.map(id => tagName(id) ?? '…');
  const tagged = names.length ? ` tagged ${names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}` : names[0]}` : '';
  const text = `${f.starred ? 'Starred ' : ''}${f.starred ? noun : noun[0].toUpperCase() + noun.slice(1)}${tagged}${f.noSummary ? ', without an AI summary' : ''}`;
  return text;
}
