import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, FeedPage } from '../api/types';
import { useAuth } from '../contexts/auth';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import { buildFeed, gapText, mergeEntries } from '../utils/feed';
import { separateDays } from '../utils/sections';
import { tagStore } from '../utils/tagStore';
import { moodStore } from '../utils/moodStore';
import { NO_FILTER, describeFilter, filterKey, isFiltered, parseFilter, withFilter } from '../utils/feedFilter';
import JournalSwitcher from '../components/JournalSwitcher';
import PrivateToggle from '../components/PrivateToggle';
import { privateJournals } from '../utils/privateJournals';
import { draftsSynced } from '../utils/offlineDrafts';
import FeedFilters from '../components/FeedFilters';
import { addDays, shortDate } from '../utils/dates';
import DayCard from '../components/DayCard';
import CalendarDialog from '../components/CalendarDialog';
import EntryPreview from '../components/EntryPreview';
import FeedCalendar from '../components/FeedCalendar';
import { useMediaQuery } from '../hooks/useMediaQuery';
import { type CalendarMarks, type SeenCard, visibleCards, withDay } from '../utils/feedCalendar';
import type { Precision } from '../api/types';
import { entryName, parseAnchor, periodLabel } from '../utils/period';
import { previewOf } from '../utils/preview';
import { privateJournalOf } from '../utils/privateEntry';
import PrivateLabel from '../components/PrivateLabel';
import Icon from '../components/Icon';
import Goals from '../components/Goals';
import type { GoalProgress } from '../utils/goals';
import styles from './Feed.module.css';
import BlurredText from '../components/BlurredText';
import { isBlurred } from '../utils/blurText';

const PAGE = 15;
/** Wide enough for the calendar beside the feed (see Feed.module.css). */
const WIDE = '(min-width: 1100px)';

/** The feed is keyed by its filter and the date it opens at, so changing either starts fresh. */
export default function FeedPage() {
  const [params] = useSearchParams();
  // Showing or hiding private journals starts fresh too.
  const privacy = useSyncExternalStore(privateJournals.subscribe, privateJournals.version);
  const synced = useSyncExternalStore(draftsSynced.subscribe, draftsSynced.version);
  return <Feed key={`${filterKey(parseFilter(params))}|${params.get('date') ?? ''}|${privacy}|${synced}`} />;
}

function Feed() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const today = useToday();
  const [params, setParams] = useSearchParams();
  // Read once: the page is remounted when the filter changes (see FeedPage).
  const [filter] = useState(() => parseFilter(params));
  const filtered = isFiltered(filter);
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const aiOn = !!settings?.aiEnabled && !!settings?.aiServerConfigured;
  // Opened at a date (?date=2019-06-10, 2019-06 or 2019): entries around it, with newer ones loaded on the way up.
  const anchor = parseAnchor(params.get('date'));
  // …and, from "On this day" and the like, the one entry to show there.
  const [jumpTo] = useState(() => params.get('entry'));

  const [entries, setEntries] = useState<Entry[]>([]);
  const [next, setNext] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(true);
  const [newer, setNewer] = useState<string | null>(null);
  const [hasNewer, setHasNewer] = useState(!!anchor);
  const [loadingNewer, setLoadingNewer] = useState(false);
  const topSentinel = useRef<HTMLDivElement>(null);
  const keepPlace = useRef<{ key: string; top: number } | null>(null);
  const scrolledToAnchor = useRef(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string>();
  const [calendar, setCalendar] = useState(false);
  const [stats, setStats] = useState<{ entries: number; words: number; streak: number; goal?: GoalProgress | null } | null>(null);
  const [onThisDay, setOnThisDay] = useState<Entry[]>([]);
  // The "On this day" entry open to read.
  const [reading, setReading] = useState<Entry | null>(null);
  const stopReading = useCallback(() => setReading(null), []);
  const sentinel = useRef<HTMLDivElement>(null);
  const feedRef = useRef<HTMLDivElement>(null);
  const wide = useMediaQuery(WIDE);
  const wideRef = useRef(wide);
  const moodOn = !!settings?.moodEnabled;
  const moods = useSyncExternalStore(moodStore.subscribe, moodStore.get);
  const [marks, setMarks] = useState<CalendarMarks>({ days: new Map(), periods: new Map() });
  const [seen, setSeen] = useState<SeenCard[]>([]);
  const gen = useRef(0);
  const loadingRef = useRef(false);

  const apply = useCallback((before: string | null, g: number, p: Promise<FeedPage>) => {
    loadingRef.current = true;
    p.then(page => {
      if (g !== gen.current) return;
      setEntries(cur => (before === null ? page.entries : mergeEntries(cur, page.entries)));
      setNext(page.nextBefore ?? null);
      setHasMore(page.hasMore);
    }).catch(err => {
      if (g === gen.current) setError(errorMessage(err, "Your journal couldn't be loaded."));
    }).finally(() => {
      if (g === gen.current) { loadingRef.current = false; setLoading(false); }
    });
  }, []);

  /** The first page: the newest entries, or for a feed opened at a date, the entries either side of it. */
  const loadFirst = useCallback((g: number) => {
    if (!anchor) { apply(null, g, entriesApi.feed({ limit: PAGE, filter })); return; }
    // Everything on or before the day (or the period's first day, where its own entries sit), and the entries after it.
    const end = anchor.start;
    const older = entriesApi.feed({ before: end < '2299-12-31' ? addDays(end, 1) : null, limit: PAGE, filter });
    const newerFirst = entriesApi.feed({ after: end, limit: 5, filter });
    apply(null, g, Promise.all([older, newerFirst]).then(([o, n]) => {
      if (g === gen.current) { setNewer(n.nextAfter ?? null); setHasNewer(n.hasMore); }
      return { ...o, entries: mergeEntries(o.entries, n.entries) };
    }));
  }, [apply, anchor?.precision, anchor?.start, filter]); // eslint-disable-line react-hooks/exhaustive-deps

  const loadMore = useCallback((reset = false) => {
    if (loadingRef.current && !reset) return;
    setLoading(true); setError(undefined);
    if (reset) loadFirst(++gen.current);
    else apply(next, gen.current, entriesApi.feed({ before: next, limit: PAGE, filter }));
  }, [apply, loadFirst, next, filter]);

  // First page.
  useEffect(() => {
    loadFirst(++gen.current);
    if (filter.tags.length || filter.journal) tagStore.ensure();
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  // A feed opened at a date: once it's loaded, start there.
  useLayoutEffect(() => {
    if (!anchor || loading || scrolledToAnchor.current || !feedRef.current) return;
    scrolledToAnchor.current = true;
    const cards = [...feedRef.current.querySelectorAll<HTMLElement>('article[data-key]')];
    const entry = jumpTo ? cards.find(el => el.dataset.key === jumpTo) : undefined;
    const target = entry
      ?? cards.find(el => el.dataset.precision === anchor.precision && el.dataset.date === anchor.start)
      ?? cards.find(el => (el.dataset.date ?? '') <= anchor.start);
    target?.scrollIntoView?.({ block: 'start' });
    if (entry) {
      // Picked out for a moment, so it's clear which entry this is.
      entry.dataset.jumped = '';
      setTimeout(() => { delete entry.dataset.jumped; }, 2500);
    }
  }, [anchor, loading, jumpTo]);

  /** Newer entries, above the ones shown, without moving what's on screen. */
  const loadNewer = useCallback(() => {
    if (loadingNewer || !hasNewer || !newer) return;
    setLoadingNewer(true);
    const g = gen.current;
    entriesApi.feed({ after: newer, limit: PAGE, filter }).then(page => {
      if (g !== gen.current) return;
      const first = feedRef.current?.querySelector<HTMLElement>('article[data-key]');
      if (first) keepPlace.current = { key: first.dataset.key!, top: first.getBoundingClientRect().top };
      setEntries(cur => mergeEntries(cur, page.entries));
      setNewer(page.nextAfter ?? newer);
      setHasNewer(page.hasMore);
    }).catch(err => {
      if (g === gen.current) setError(errorMessage(err, "Your journal couldn't be loaded."));
    }).finally(() => { if (g === gen.current) setLoadingNewer(false); });
  }, [hasNewer, loadingNewer, newer, filter]);

  // Entries added above: put back the card that was at the top where it was.
  useLayoutEffect(() => {
    const keep = keepPlace.current;
    if (!keep || !feedRef.current) return;
    keepPlace.current = null;
    const el = feedRef.current.querySelector<HTMLElement>(`article[data-key="${CSS.escape(keep.key)}"]`);
    if (el) window.scrollBy(0, el.getBoundingClientRect().top - keep.top);
  }, [entries]);

  useEffect(() => {
    const el = topSentinel.current;
    if (!el || !hasNewer || loadingNewer || error || loading) return;
    const io = new IntersectionObserver(es => { if (es.some(e => e.isIntersecting)) loadNewer(); }, { rootMargin: '800px 0px' });
    io.observe(el);
    return () => io.disconnect();
  }, [hasNewer, loadingNewer, loadNewer, error, loading]);

  useEffect(() => {
    entriesApi.stats(today).then(setStats).catch(() => undefined);
    entriesApi.onThisDay(today).then(setOnThisDay).catch(() => undefined);
  }, [today]);
  // The counts (and goal progress) follow what's written, a moment after each save.
  const statsTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const refreshStats = useCallback(() => {
    if (statsTimer.current) clearTimeout(statsTimer.current);
    statsTimer.current = setTimeout(() => { entriesApi.stats(today).then(setStats).catch(() => undefined); }, 1500);
  }, [today]);
  useEffect(() => () => { if (statsTimer.current) clearTimeout(statsTimer.current); }, []);

  // Infinite scroll: load the next page as the end comes into view.
  useEffect(() => {
    const el = sentinel.current;
    if (!el || !hasMore || error) return;
    const io = new IntersectionObserver(es => { if (es.some(e => e.isIntersecting)) loadMore(); }, { rootMargin: '1200px 0px' });
    io.observe(el);
    return () => io.disconnect();
  }, [hasMore, loadMore, error, entries.length]);

  // The calendar's marks (large screens only): written days, and how many range, month and year entries each period has.
  const loadPeriodMarks = useCallback(() => {
    entriesApi.periodDates()
      .then(p => setMarks(m => ({ ...m, periods: new Map(p.map(x => [x.period, x.count])) })))
      .catch(() => undefined);
  }, []);
  useEffect(() => {
    wideRef.current = wide;
    if (!wide) return;
    entriesApi.dates().then(d => setMarks(m => ({ ...m, days: new Map(d.map(x => [x.date, x.words])) }))).catch(() => undefined);
    if (moodOn) moodStore.ensure();
    loadPeriodMarks();
  }, [wide, loadPeriodMarks, moodOn]);

  // Days whose entries changed: their words are counted again from the loaded entries (all of a day's entries load together).
  const touchedDays = useRef(new Set<string>());
  const entriesRef = useRef(entries);
  useEffect(() => {
    entriesRef.current = entries;
    if (!touchedDays.current.size) return;
    const days = [...touchedDays.current];
    touchedDays.current.clear();
    setMarks(m => {
      let next = m.days;
      for (const d of days) {
        const words = entries.filter(x => x.precision === 'day' && x.date === d && x.content.trim()).reduce((n, x) => n + x.wordCount, 0);
        next = withDay(next, d, words || null);
      }
      return next === m.days ? m : { ...m, days: next };
    });
  }, [entries]);

  const onEntryChange = useCallback((key: string, e: Entry | null) => {
    // `key` is the entry's id, or a day's date before its first save. An entry may have moved:
    // drop it, then put it back where it now belongs.
    const old = entriesRef.current.find(x => x.id === key);
    setEntries(cur => { const rest = cur.filter(x => x.id !== key); return e ? mergeEntries(rest, [e]) : rest; });
    refreshStats();
    if (!wideRef.current) return;
    for (const x of [old, e]) if (x?.precision === 'day') touchedDays.current.add(x.date);
    if (!old && !e) touchedDays.current.add(key);
    if ([old, e].some(x => x && x.precision !== 'day')) loadPeriodMarks();
  }, [loadPeriodMarks, refreshStats]);

  const viewing = filter.journal === null ? undefined : tags.find(t => t.id === filter.journal);
  const separate = separateDays(entries, tags);
  // Today's card is shown once the newest entries are loaded; the day a feed was opened at always has one.
  const items = buildFeed(entries, today, !filtered && !hasNewer, !filtered && anchor?.precision === 'day' ? anchor.start : undefined);
  const itemKeys = items.map(i => i.key).join('|');

  // Which cards are on screen, for the calendar: measured on scroll, resize, and when cards change size.
  useEffect(() => {
    const root = feedRef.current;
    if (!wide || !root) return;
    let frame = 0;
    const measure = () => {
      frame = 0;
      const navHeight = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--nav-height')) || 56;
      const cards = [...root.querySelectorAll<HTMLElement>('article[data-key]')].map(el => {
        const r = el.getBoundingClientRect();
        return { top: r.top, bottom: r.bottom, key: el.dataset.key!, date: el.dataset.date!, precision: (el.dataset.precision ?? 'day') as Precision };
      });
      const next = visibleCards(cards, navHeight, window.innerHeight);
      setSeen(cur => (cur.map(c => c.key).join('|') === next.map(c => c.key).join('|') ? cur : next));
    };
    const schedule = () => { if (!frame) frame = requestAnimationFrame(measure); };
    measure();
    window.addEventListener('scroll', schedule, { passive: true });
    window.addEventListener('resize', schedule);
    const ro = typeof ResizeObserver === 'function' ? new ResizeObserver(schedule) : null;
    ro?.observe(root);
    return () => {
      window.removeEventListener('scroll', schedule);
      window.removeEventListener('resize', schedule);
      ro?.disconnect();
      if (frame) cancelAnimationFrame(frame);
    };
  }, [wide, itemKeys]);

  /** Scroll to a card if it's loaded; otherwise open the journal at that day, range, month or year. */
  const goTo = useCallback((precision: Precision, date: string, end?: string) => {
    const el = feedRef.current?.querySelector<HTMLElement>(`article[data-precision="${precision}"][data-date="${date}"]`);
    if (el) {
      const smooth = !window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
      el.scrollIntoView?.({ behavior: smooth ? 'smooth' : 'auto', block: 'start' });
      return;
    }
    const next = new URLSearchParams(params);
    next.delete('entry');
    next.set('date', precision === 'day' ? date : precision === 'range' ? `${date}/${end ?? date}` : precision === 'month' ? date.slice(0, 7) : date.slice(0, 4));
    setParams(next);
    window.scrollTo(0, 0);
  }, [params, setParams]);

  return (
    <div className={styles.layout}>
      <div className={styles.feed} ref={feedRef}>
        <div className={styles.bar}>
          <div className={styles.barText}>
            {filtered
              ? <span className={styles.filter}><strong>{describeFilter(filter, id => tags.find(t => t.id === id)?.name)}</strong>
                  <button type="button" className="btn btn-small btn-ghost" onClick={() => setParams(withFilter(params, NO_FILTER))} aria-label="Show everything"><Icon name="close" size={16} /></button>
                </span>
              : stats && stats.entries > 0 && (
                  <Link to="/review" className={`muted ${styles.statsLink}`} title="Look back on this week, month or year">
                    {stats.entries.toLocaleString()} {stats.entries === 1 ? 'day' : 'days'} · {stats.words.toLocaleString()} words
                    {stats.streak > 1 && <> · <strong className={styles.streak}>{stats.streak}-day streak</strong></>}
                  </Link>
                )}
            {!filtered && stats && <Goals goal={stats.goal} />}
          </div>
          <div className={`row ${styles.tools}`}>
            <JournalSwitcher value={filter.journal} onChange={journal => { setParams(withFilter(params, { ...filter, journal })); window.scrollTo(0, 0); }} />
            <FeedFilters filter={filter} aiOn={aiOn} onChange={f => { setParams(withFilter(params, f)); window.scrollTo(0, 0); }} />
            <PrivateToggle />
            <button type="button" className="btn" onClick={() => setCalendar(true)} aria-label="Go to a day" title="Go to a day"><Icon name="calendar" size={18} /> <span className={styles.wideOnly}>Go to a day</span></button>
            <Link className="btn" to="/periods" aria-label="Ranges, months & years" title="Entries for a range of days, a month or a year"><Icon name="list" size={18} /> <span className={styles.wideOnly}>Ranges &amp; months</span></Link>
            {aiOn && <Link className="btn" to="/people" aria-label="People & places" title="The people and places your journal mentions"><Icon name="user" size={18} /> <span className={styles.wideOnly}>People &amp; places</span></Link>}
          </div>
        </div>

        {anchor && (
          <div className={styles.jumped}>
            <span>From <strong>{periodLabel(anchor.precision, anchor.start, anchor.end)}</strong></span>
            <button type="button" className="btn btn-small btn-ghost"
              onClick={() => { const next = new URLSearchParams(params); next.delete('date'); next.delete('entry'); setParams(next); window.scrollTo(0, 0); }}>
              Back to today
            </button>
          </div>
        )}
        {anchor && hasNewer && (
          <div ref={topSentinel} className={styles.sentinel}>
            {loadingNewer && <span className="muted"><span className="spinner" /> Loading newer entries…</span>}
          </div>
        )}

        {!anchor && !filtered && onThisDay.length > 0 && (
          <aside className={`card ${styles.otd}`} aria-label="On this day">
            <h2 className={styles.otdTitle}>On this day</h2>
            <ul>
              {onThisDay.slice(0, 5).map(e => (
                <li key={e.id}>
                  <button type="button" title="Read the whole entry" onClick={() => setReading(e)}><strong>{e.date.slice(0, 4)}</strong> — {privateJournalOf(e) ? <PrivateLabel journal={privateJournalOf(e)!} /> : <BlurredText text={e.summary ?? previewOf(e.content)} blurred={isBlurred(e)} />}</button>
                </li>
              ))}
            </ul>
          </aside>
        )}

        {items.map((it, i) => it.kind === 'gap'
          ? <div key={it.key} className={styles.gap} aria-hidden="true">{gapText(it.days)}</div>
          : <DayCard key={it.key} date={it.date} entry={it.entry} today={today} onEntryChange={onEntryChange} linkDate highlightToday journal={viewing} showRating={it.firstOfDay}
              continued={sameDayAbove(items, i)} separate={separate.has(it.date)}
              open={(!!it.entry && it.entry.id === jumpTo) || (!!viewing && viewing.id === privateJournalOf(it.entry)?.id)} />)}

        {error && (
          <div className="notice notice-danger" role="alert">
            {error} <button type="button" className="btn btn-small" onClick={() => loadMore(entries.length === 0)}>Try again</button>
          </div>
        )}
        <div ref={sentinel} className={styles.sentinel}>
          {loading && <span className="muted"><span className="spinner" /> Loading…</span>}
          {!loading && !hasMore && entries.length > 0 && (
            <span className="muted">That's the beginning{entries.length ? ` — ${beginning(entries[entries.length - 1])}` : ''}.</span>
          )}
          {!loading && !hasMore && entries.length === 0 && filtered && <span className="muted">Nothing matches these filters.</span>}
        </div>

        {reading && <EntryPreview entry={reading} onClose={stopReading} />}
        {calendar && (
          <CalendarDialog today={today} weekStartsOn={settings?.weekStartsOn ?? 0} onClose={() => setCalendar(false)}
            onPick={d => { setCalendar(false); goTo('day', d); }} />
        )}
      </div>
      {wide && (
        <div className={styles.side}>
          <FeedCalendar today={today} weekStartsOn={settings?.weekStartsOn ?? 0} seen={seen} marks={moodOn ? { ...marks, moods } : marks} onPick={goTo} />
        </div>
      )}
    </div>
  );
}

const beginning = (e: Entry) => (e.precision === 'day' ? shortDate(e.date) : entryName(e));

/** Whether the card above this one is another entry for the same day (both day entries). */
function sameDayAbove(items: ReturnType<typeof buildFeed>, i: number) {
  const it = items[i], above = items[i - 1];
  return it.kind === 'entry' && above?.kind === 'entry' && above.date === it.date
    && (it.entry?.precision ?? 'day') === 'day' && (above.entry?.precision ?? 'day') === 'day';
}
