import { useEffect, useId, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import type { FeedFilter } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { wildcardMatcher } from '../utils/wildcard';
import { NO_FILTER, hasPanelFilters } from '../utils/feedFilter';
import { isJournal } from '../utils/journals';
import Icon from './Icon';
import styles from './FeedFilters.module.css';

/** The feed's "Filter" button and its panel: starred, kind of entry, several tags, and (with AI on) missing summaries. The journal is chosen in its own switcher. */
export default function FeedFilters({ filter, onChange, aiOn }: { filter: FeedFilter; onChange: (f: FeedFilter) => void; aiOn: boolean }) {
  const [open, setOpen] = useState(false);
  const [find, setFind] = useState('');
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const wrap = useRef<HTMLDivElement>(null);
  const id = useId();

  useEffect(() => {
    if (!open) return;
    tagStore.ensure();
    const close = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [open]);

  const shown = useMemo(() => {
    const m = wildcardMatcher(find);
    return tags.filter(t => !isJournal(t)).filter(t => t.count > 0 || filter.tags.includes(t.id)).filter(t => !find.trim() || m(t.name) || filter.tags.includes(t.id));
  }, [tags, find, filter.tags]);

  const set = (patch: Partial<FeedFilter>) => onChange({ ...filter, ...patch });
  const toggleTag = (t: number) => set({ tags: filter.tags.includes(t) ? filter.tags.filter(x => x !== t) : [...filter.tags, t].sort((a, b) => a - b) });
  const count = filter.tags.length + (filter.starred ? 1 : 0) + (filter.kind !== 'all' ? 1 : 0) + (filter.noSummary ? 1 : 0);

  return (
    <div className={styles.wrap} ref={wrap}>
      <button type="button" className={`btn ${count ? styles.active : 'btn-ghost'}`} aria-expanded={open} aria-controls={id} onClick={() => setOpen(o => !o)}>
        <Icon name="filter" size={18} /> Filter{count ? ` (${count})` : ''}
      </button>
      {open && (
        <div id={id} className={`card ${styles.panel}`} role="group" aria-label="Filter your journal">
          <label className="check"><input type="checkbox" checked={filter.starred} onChange={e => set({ starred: e.target.checked })} /><span><Icon name="star" size={15} /> Starred only</span></label>
          <div className="field">
            <label className="label" htmlFor={`${id}-kind`}>Show</label>
            <select id={`${id}-kind`} className="select" value={filter.kind} onChange={e => set({ kind: e.target.value as FeedFilter['kind'] })}>
              <option value="all">Days, months and years</option>
              <option value="days">Only days</option>
              <option value="periods">Only ranges, months and years</option>
            </select>
          </div>
          {aiOn && (
            <label className="check"><input type="checkbox" checked={filter.noSummary} onChange={e => set({ noSummary: e.target.checked })} /><span>Only entries without an AI summary</span></label>
          )}
          <div className={styles.tags}>
            <span className="label">Tags {filter.tags.length > 1 && <span className="muted">(entries with all of them)</span>}</span>
            {tags.length > 12 && (
              <input className="input" type="search" placeholder="Find a tag (* and ? work)" aria-label="Find a tag" value={find} onChange={e => setFind(e.target.value)} />
            )}
            <div className={styles.chips}>
              {shown.map(t => (
                <button key={t.id} type="button" className={`${styles.chip} ${filter.tags.includes(t.id) ? styles.on : ''}`}
                  aria-pressed={filter.tags.includes(t.id)} onClick={() => toggleTag(t.id)}>
                  {t.name} <span className={styles.count}>{t.count}</span>
                </button>
              ))}
              {shown.length === 0 && <span className="muted">{tags.length ? 'No tags match.' : 'No tags yet.'}</span>}
            </div>
          </div>
          <div className="row">
            {hasPanelFilters(filter) && <button type="button" className="btn btn-small btn-ghost" onClick={() => onChange({ ...NO_FILTER, journal: filter.journal })}>Clear filters</button>}
            <button type="button" className="btn btn-small" onClick={() => setOpen(false)}>Done</button>
          </div>
        </div>
      )}
    </div>
  );
}
