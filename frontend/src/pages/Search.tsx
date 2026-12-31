import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { searchApi } from '../api/journal';
import PrivateToggle from '../components/PrivateToggle';
import { privateJournals } from '../utils/privateJournals';
import { errorMessage } from '../api/client';
import type { SavedSearch, SearchResponse } from '../api/types';
import { alertDialog, confirmDialog, promptDialog } from '../utils/dialogs';
import { MOODS, moodColor, moodLabel, moodWord } from '../utils/mood';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { tagStore } from '../utils/tagStore';
import { highlightPieces } from '../utils/highlight';
import { entryPath, labelOf } from '../utils/period';
import { wildcardMatcher } from '../utils/wildcard';
import Icon from '../components/Icon';
import styles from './Search.module.css';
import { journalColor } from '../utils/journals';
import BlurredText from '../components/BlurredText';
import { useBlurShown } from '../utils/blur';

/** Keyword / date / tag search. The query lives in the URL so Back returns to the same results. */
export default function Search() {
  usePageTitle('Journal');
  const blurShown = useBlurShown();
  const { settings } = useAuth();
  const [params, setParams] = useSearchParams();
  const q = params.get('q') ?? '';
  const from = params.get('from') ?? '';
  const to = params.get('to') ?? '';
  const sort = (params.get('sort') as 'date' | 'relevance') ?? 'date';
  const tagIds = useMemo(() => (params.get('tags') ?? '').split(',').map(Number).filter(n => n > 0), [params]);
  const starred = params.get('starred') === '1';
  const kindParam = params.get('kind');
  const kind = kindParam === 'days' || kindParam === 'periods' ? kindParam : 'all';
  const noSummary = params.get('nosummary') === '1';
  const rating = (k: string) => { const n = Number(params.get(k)); return n >= 1 && n <= 5 ? n : null; };
  const moodMin = rating('moodMin');
  const moodMax = rating('moodMax');
  const moodOn = !!settings?.moodEnabled || moodMin !== null || moodMax !== null;
  const aiOn = !!settings?.aiEnabled && !!settings?.aiServerConfigured;
  const narrowed = !!(from || to || tagIds.length || starred || kind !== 'all' || noSummary || moodMin || moodMax);
  const [saved, setSaved] = useState<SavedSearch[]>([]);
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const [text, setText] = useState(q);
  // Each answer is kept with the query it's for; while they differ, a search is running.
  const [answer, setAnswer] = useState<{ key: string; result?: SearchResponse; error?: string }>({ key: '' });
  const [showFilters, setShowFilters] = useState(narrowed);
  const [tagFilter, setTagFilter] = useState('');
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    tagStore.ensure();
    inputRef.current?.focus();
    searchApi.saved().then(setSaved).catch(() => undefined);
  }, []);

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

  const active = !!q.trim() || narrowed;
  // Showing or hiding private journals searches again.
  const privacy = useSyncExternalStore(privateJournals.subscribe, privateJournals.version);
  const key = JSON.stringify([q, from, to, tagIds, sort, starred, kind, noSummary, moodMin, moodMax, privacy]);
  useEffect(() => {
    if (!active) return;
    const ctl = new AbortController();
    searchApi.search({ q, from, to, tags: tagIds, sort, starred, kind, noSummary, moodMin, moodMax }, ctl.signal)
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

  // Saved searches keep the whole search (words and filters) as its address.
  const currentQuery = () => { const p = new URLSearchParams(params); p.delete('sort'); return p.toString(); };
  const saveSearch = async () => {
    const name = await promptDialog('Name this search', { defaultValue: q.trim().slice(0, 60) });
    if (!name?.trim()) return;
    const rest = saved.filter(s => s.name.toLowerCase() !== name.trim().toLowerCase());
    try { setSaved(await searchApi.setSaved([...rest, { name: name.trim(), query: currentQuery() }])); }
    catch (err) { await alertDialog(errorMessage(err, "The search couldn't be saved.")); }
  };
  const removeSaved = async (s: SavedSearch) => {
    if (!(await confirmDialog(`Remove the saved search “${s.name}”?`))) return;
    try { setSaved(await searchApi.setSaved(saved.filter(x => x !== s))); }
    catch (err) { await alertDialog(errorMessage(err, "The search couldn't be removed.")); }
  };
  const openSaved = (s: SavedSearch) => {
    const p = new URLSearchParams(s.query);
    setText(p.get('q') ?? '');
    setParams(p);
    setShowFilters([...p.keys()].some(k => k !== 'q'));
  };
  const isSaved = saved.some(s => s.query === currentQuery());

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
          Filters{narrowed ? ' •' : ''}
        </button>
        <label className={styles.sort}>
          <span className="sr-only">Sort</span>
          <select className="select" value={sort} onChange={e => set({ sort: e.target.value === 'relevance' ? 'relevance' : '' })}>
            <option value="date">Newest first</option>
            <option value="relevance">Best match first</option>
          </select>
        </label>
        {active && !isSaved && <button type="button" className="btn btn-small" onClick={() => void saveSearch()}>Save this search</button>}
        <PrivateToggle className="btn btn-small" />
        {aiAsk && <Link to={q ? `/ask?q=${encodeURIComponent(q)}` : '/ask'} className="btn btn-small"><Icon name="ask" size={16} /> Ask AI instead</Link>}
      </div>

      {saved.length > 0 && (
        <div className={styles.saved} aria-label="Saved searches" role="group">
          {saved.map(s => (
            <span key={s.name} className={`${styles.savedItem} ${s.query === currentQuery() ? styles.savedOn : ''}`}>
              <button type="button" className={styles.savedOpen} onClick={() => openSaved(s)}>{s.name}</button>
              <button type="button" className={styles.savedRemove} aria-label={`Remove the saved search ${s.name}`} onClick={() => void removeSaved(s)}><Icon name="close" size={14} /></button>
            </span>
          ))}
        </div>
      )}

      {showFilters && (
        <div className={`card ${styles.filters}`}>
          <div className={styles.checks}>
            <label className="check"><input type="checkbox" checked={starred} onChange={e => set({ starred: e.target.checked ? '1' : '' })} /><span>Starred only</span></label>
            {aiOn && <label className="check"><input type="checkbox" checked={noSummary} onChange={e => set({ nosummary: e.target.checked ? '1' : '' })} /><span>Without an AI summary</span></label>}
          </div>
          <div className={styles.options}>
            <div>
              <label className="label" htmlFor="kind">Show</label>
              <select id="kind" className="select" value={kind} onChange={e => set({ kind: e.target.value === 'all' ? '' : e.target.value })}>
                <option value="all">Days, months and years</option>
                <option value="days">Only days</option>
                <option value="periods">Only ranges, months and years</option>
              </select>
            </div>
            {moodOn && (
              <div>
                <span className="label" id="rating-label">Days rated</span>
                <div className="row" role="group" aria-labelledby="rating-label">
                  <select className="select" aria-label="Lowest rating" value={moodMin ?? ''} onChange={e => set({ moodMin: e.target.value })}>
                    <option value="">Any</option>
                    {MOODS.map(m => <option key={m} value={m}>{moodLabel(m)}</option>)}
                  </select>
                  <span>to</span>
                  <select className="select" aria-label="Highest rating" value={moodMax ?? ''} onChange={e => set({ moodMax: e.target.value })}>
                    <option value="">Any</option>
                    {MOODS.filter(m => !moodMin || m >= moodMin).map(m => <option key={m} value={m}>{moodLabel(m)}</option>)}
                  </select>
                </div>
              </div>
            )}
          </div>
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
          {narrowed && <button type="button" className="btn btn-small btn-ghost" onClick={() => set({ from: '', to: '', tags: '', starred: '', kind: '', nosummary: '', moodMin: '', moodMax: '' })}>Clear filters</button>}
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
                <Link to={entryPath(r)} className={`card ${styles.result}`}>
                  <span className={styles.date}>
                    {r.starred && <span className={styles.star}><Icon name="star" size={15} filled label="Starred" /></span>}
                    {labelOf(r)}{r.precision !== 'day' && r.title ? ` · ${r.title}` : ''}
                    {r.mood && <span className={styles.rating} style={{ background: moodColor(r.mood) }} title={`Rated ${moodLabel(r.mood)}`}>{r.mood} · {moodWord(r.mood)}</span>}
                  </span>
                  <span className={styles.snippet}>
                    {r.blurred && !blurShown
                      ? <BlurredText text={r.snippet} blurred />
                      : highlightPieces(r.snippet, r.highlights).map((p, i) => p.hit ? <mark key={i}>{p.text}</mark> : <span key={i}>{p.text}</span>)}
                  </span>
                  {r.tags.length > 0 && (
                    <span className={styles.rtags}>
                      {r.tags.map(t => t.journal
                        ? <span key={t.id} className={styles.rjournal} style={{ background: journalColor(t.color) }} title={`${t.private ? 'Private journal' : 'Journal'}: ${t.name}`}>{t.private && <Icon name="lock" size={11} label="Private" />}{t.private && ' '}{t.name}</span>
                        : <span key={t.id}>#{t.name}</span>)}
                    </span>
                  )}
                </Link>
              </li>
            ))}
          </ol>
        </>
      )}
    </div>
  );
}
