import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { searchApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { SearchResponse } from '../api/types';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { tagStore } from '../utils/tagStore';
import { highlightPieces } from '../utils/highlight';
import { longDate } from '../utils/dates';
import { periodLabel } from '../utils/period';
import { wildcardMatcher } from '../utils/wildcard';
import Icon from '../components/Icon';
import styles from './Search.module.css';

/** Keyword / date / tag search. The query lives in the URL so Back returns to the same results. */
export default function Search() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const [params, setParams] = useSearchParams();
  const q = params.get('q') ?? '';
  const from = params.get('from') ?? '';
  const to = params.get('to') ?? '';
  const sort = (params.get('sort') as 'date' | 'relevance') ?? 'date';
  const tagIds = useMemo(() => (params.get('tags') ?? '').split(',').map(Number).filter(n => n > 0), [params]);
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const [text, setText] = useState(q);
  // Each answer is kept with the query it's for; while they differ, a search is running.
  const [answer, setAnswer] = useState<{ key: string; result?: SearchResponse; error?: string }>({ key: '' });
  const [showFilters, setShowFilters] = useState(!!(from || to || tagIds.length));
  const [tagFilter, setTagFilter] = useState('');
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => { tagStore.ensure(); inputRef.current?.focus(); }, []);

  const set = (patch: Record<string, string>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
    setParams(next, { replace: true });
  };

  // Typing searches after a short pause.
  useEffect(() => {
    if (text === q) return;
    const t = setTimeout(() => set({ q: text }), 350);
    return () => clearTimeout(t);
  }, [text]); // eslint-disable-line react-hooks/exhaustive-deps

  const active = !!(q.trim() || from || to || tagIds.length);
  const key = JSON.stringify([q, from, to, tagIds, sort]);
  useEffect(() => {
    if (!active) return;
    const ctl = new AbortController();
    searchApi.search({ q, from, to, tags: tagIds, sort }, ctl.signal)
      .then(r => setAnswer({ key, result: r }))
      .catch(err => { if (!ctl.signal.aborted) setAnswer({ key, error: errorMessage(err, "The search didn't work.") }); });
    return () => ctl.abort();
  }, [key]); // eslint-disable-line react-hooks/exhaustive-deps
  const loading = active && answer.key !== key;
  // Keep showing the previous results while the next ones load (less flicker as you type).
  const result = answer.result;
  const error = answer.key === key ? answer.error : undefined;

  const toggleTag = (id: number) => {
    const next = tagIds.includes(id) ? tagIds.filter(t => t !== id) : [...tagIds, id];
    set({ tags: next.join(',') });
  };
  const match = wildcardMatcher(tagFilter);
  const shownTags = tags.filter(t => tagIds.includes(t.id) || match(t.name));
  const aiAsk = settings?.aiEnabled && settings.aiServerConfigured && settings.aiSearch;

  return (
    <div className={styles.page}>
      <form className={styles.searchBox} role="search" onSubmit={e => { e.preventDefault(); set({ q: text }); }}>
        <Icon name="search" />
        <label htmlFor="q" className="sr-only">Search your journal</label>
        <input id="q" ref={inputRef} type="search" className={styles.input} placeholder="Search your journal" value={text}
          onChange={e => setText(e.target.value)} autoComplete="off" enterKeyHint="search" />
        {loading && <span className="spinner" aria-label="Searching" />}
      </form>
      <div className={styles.tools}>
        <button type="button" className={`btn btn-small ${showFilters ? 'btn-primary' : ''}`} aria-expanded={showFilters} onClick={() => setShowFilters(s => !s)}>
          Dates & tags{(from || to || tagIds.length) ? ' •' : ''}
        </button>
        <label className={styles.sort}>
          <span className="sr-only">Sort</span>
          <select className="select" value={sort} onChange={e => set({ sort: e.target.value === 'relevance' ? 'relevance' : '' })}>
            <option value="date">Newest first</option>
            <option value="relevance">Best match first</option>
          </select>
        </label>
        {aiAsk && <Link to={q ? `/ask?q=${encodeURIComponent(q)}` : '/ask'} className="btn btn-small btn-ghost"><Icon name="ask" size={16} /> Ask AI instead</Link>}
      </div>

      {showFilters && (
        <div className={`card ${styles.filters}`}>
          <div className={styles.dates}>
            <div><label className="label" htmlFor="from">From</label><input id="from" type="date" className="input" value={from} max={to || undefined} onChange={e => set({ from: e.target.value })} /></div>
            <div><label className="label" htmlFor="to">To</label><input id="to" type="date" className="input" value={to} min={from || undefined} onChange={e => set({ to: e.target.value })} /></div>
          </div>
          {tags.length > 0 && (
            <>
              <div className="row" style={{ marginTop: 12 }}>
                <span className="label" style={{ margin: 0 }}>Tags</span>
                {tags.length > 12 && <input className="input" style={{ maxWidth: 200, minHeight: 34, padding: '4px 10px' }} placeholder="Filter tags" aria-label="Filter tags" value={tagFilter} onChange={e => setTagFilter(e.target.value)} />}
              </div>
              <div className={styles.tagList}>
                {shownTags.map(t => (
                  <button key={t.id} type="button" aria-pressed={tagIds.includes(t.id)} className={`${styles.tag} ${tagIds.includes(t.id) ? styles.tagOn : ''}`} onClick={() => toggleTag(t.id)}>
                    {t.name} <span className={styles.tagCount}>{t.count}</span>
                  </button>
                ))}
              </div>
            </>
          )}
          {(from || to || tagIds.length > 0) && <button type="button" className="btn btn-small btn-ghost" onClick={() => set({ from: '', to: '', tags: '' })}>Clear filters</button>}
        </div>
      )}

      {active && error && <p className="notice notice-danger" role="alert">{error}</p>}
      {!active && (
        <div className={`muted ${styles.help}`}>
          <p>Search every day you've written. Tips:</p>
          <ul>
            <li><code>"exact phrase"</code> for words together</li>
            <li><code>-word</code> to leave out days with a word</li>
            <li><code>run*</code> matches run, running, runner</li>
            <li><code>#tag</code> to search a tag</li>
          </ul>
          <p>Accents and capitals don't matter: <em>cafe</em> finds <em>Café</em>.</p>
        </div>
      )}
      {active && result && (
        <>
          <p className="muted" role="status" aria-live="polite">
            {result.total === 0 ? 'No days match.' : `${result.total.toLocaleString()} ${result.results.some(r => r.precision !== 'day') ? (result.total === 1 ? 'entry' : 'entries') : (result.total === 1 ? 'day' : 'days')}`}
            {result.truncated && ` (showing the first ${result.results.length})`}
          </p>
          <ol className={styles.results}>
            {result.results.map(r => (
              <li key={r.id}>
                <Link to={r.precision === 'day' ? `/day/${r.date}` : `/entry/${r.id}`} className={`card ${styles.result}`}>
                  <span className={styles.date}>
                    {r.precision === 'day' ? longDate(r.date) : <>{periodLabel(r.precision, r.date)}{r.title ? ` · ${r.title}` : ''}</>}
                  </span>
                  <span className={styles.snippet}>
                    {highlightPieces(r.snippet, r.highlights).map((p, i) => p.hit ? <mark key={i}>{p.text}</mark> : <span key={i}>{p.text}</span>)}
                  </span>
                  {r.tags.length > 0 && <span className={styles.rtags}>{r.tags.map(t => <span key={t.id}>#{t.name}</span>)}</span>}
                </Link>
              </li>
            ))}
          </ol>
        </>
      )}
    </div>
  );
}
