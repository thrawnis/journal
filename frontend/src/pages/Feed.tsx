import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, FeedPage } from '../api/types';
import { useAuth } from '../contexts/auth';
import { useToday } from '../hooks/useToday';
import { usePageTitle } from '../hooks/usePageTitle';
import { buildFeed, gapText, mergeEntries } from '../utils/feed';
import { tagStore } from '../utils/tagStore';
import { ISO_DATE, shortDate } from '../utils/dates';
import DayCard from '../components/DayCard';
import CalendarDialog from '../components/CalendarDialog';
import FeedCalendar from '../components/FeedCalendar';
import { useMediaQuery } from '../hooks/useMediaQuery';
import { type CalendarMarks, type SeenCard, visibleCards, withDay } from '../utils/feedCalendar';
import type { Precision } from '../api/types';
import { entryKey, entryName } from '../utils/period';
import Icon from '../components/Icon';
import styles from './Feed.module.css';

const PAGE = 15;
/** Wide enough for the calendar beside the feed (see Feed.module.css). */
const WIDE = '(min-width: 1100px)';

/** The feed is keyed by its tag filter, so changing the filter starts fresh. */
export default function FeedPage() {
  const [params] = useSearchParams();
  return <Feed key={params.get('tag') ?? ''} />;
}

function Feed() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const today = useToday();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const tagId = params.get('tag') ? Number(params.get('tag')) : undefined;
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const tagName = tagId ? tags.find(t => t.id === tagId)?.name : undefined;

  const [entries, setEntries] = useState<Entry[]>([]);
  const [next, setNext] = useState<string | null>(null);
  const [hasMore, setHasMore] = useState(true);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string>();
  const [calendar, setCalendar] = useState(false);
  const [stats, setStats] = useState<{ entries: number; words: number; streak: number } | null>(null);
  const [onThisDay, setOnThisDay] = useState<Entry[]>([]);
  const sentinel = useRef<HTMLDivElement>(null);
  const feedRef = useRef<HTMLDivElement>(null);
  const wide = useMediaQuery(WIDE);
  const wideRef = useRef(wide);
  const [marks, setMarks] = useState<CalendarMarks>({ days: new Map(), periods: new Map() });
  const [seen, setSeen] = useState<SeenCard[]>([]);
  const gen = useRef(0);
  const loadingRef = useRef(false);

  const apply = useCallback((before: string | null, g: number, p: Promise<FeedPage>) => {
    loadingRef.current = true;
    p.then(page => {
      if (g !== gen.current) return;
      setEntries(cur => (before === null ? page.entries : mergeEntries(cur, page.entries)));
      setNext(page.nextBefore);
      setHasMore(page.hasMore);
    }).catch(err => {
      if (g === gen.current) setError(errorMessage(err, "Your journal couldn't be loaded."));
    }).finally(() => {
      if (g === gen.current) { loadingRef.current = false; setLoading(false); }
    });
  }, []);

  const loadMore = useCallback((reset = false) => {
    if (loadingRef.current && !reset) return;
    setLoading(true); setError(undefined);
    const before = reset ? null : next;
    apply(before, reset ? ++gen.current : gen.current, entriesApi.feed(before, PAGE, tagId));
  }, [apply, next, tagId]);

  // First page.
  useEffect(() => {
    apply(null, ++gen.current, entriesApi.feed(null, PAGE, tagId));
    if (tagId) tagStore.ensure();
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    entriesApi.stats(today).then(setStats).catch(() => undefined);
    entriesApi.onThisDay(today).then(setOnThisDay).catch(() => undefined);
  }, [today]);

  // Infinite scroll: load the next page as the end comes into view.
  useEffect(() => {
    const el = sentinel.current;
    if (!el || !hasMore || error) return;
    const io = new IntersectionObserver(es => { if (es.some(e => e.isIntersecting)) loadMore(); }, { rootMargin: '1200px 0px' });
    io.observe(el);
    return () => io.disconnect();
  }, [hasMore, loadMore, error, entries.length]);

  // The calendar's marks (large screens only): written days, and how many month and year entries each period has.
  const loadPeriodMarks = useCallback(() => {
    entriesApi.periodDates()
      .then(p => setMarks(m => ({ ...m, periods: new Map(p.map(x => [x.period, x.count])) })))
      .catch(() => undefined);
  }, []);
  useEffect(() => {
    wideRef.current = wide;
    if (!wide) return;
    entriesApi.dates().then(d => setMarks(m => ({ ...m, days: new Map(d.map(x => [x.date, x.words])) }))).catch(() => undefined);
    loadPeriodMarks();
  }, [wide, loadPeriodMarks]);

  const onEntryChange = useCallback((key: string, e: Entry | null) => {
    // A month or year entry may have moved: drop it under its key, then put it back where it now belongs.
    setEntries(cur => { const rest = cur.filter(x => entryKey(x) !== key); return e ? mergeEntries(rest, [e]) : rest; });
    if (!wideRef.current) return;
    if (ISO_DATE.test(key)) setMarks(m => ({ ...m, days: withDay(m.days, key, e && e.content.trim() ? e.wordCount : null) }));
    else loadPeriodMarks();
  }, [loadPeriodMarks]);

  const items = buildFeed(entries, today, !tagId);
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

  /** From the calendar: scroll to the card if it's loaded; otherwise open the day (or the month and year page). */
  const goTo = useCallback((precision: Precision, date: string) => {
    const el = feedRef.current?.querySelector<HTMLElement>(`article[data-precision="${precision}"][data-date="${date}"]`);
    if (el) {
      const smooth = !window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
      el.scrollIntoView?.({ behavior: smooth ? 'smooth' : 'auto', block: 'start' });
    } else navigate(precision === 'day' ? `/day/${date}` : '/periods');
  }, [navigate]);

  return (
    <div className={styles.layout}>
      <div className={styles.feed} ref={feedRef}>
        <div className={styles.bar}>
          <div className={styles.barText}>
            {tagId
              ? <span className={styles.filter}>Days tagged <strong>{tagName ?? '…'}</strong>
                  <button type="button" className="btn btn-small btn-ghost" onClick={() => setParams({})} aria-label="Show all days"><Icon name="close" size={16} /></button>
                </span>
              : stats && stats.entries > 0 && (
                  <span className="muted">
                    {stats.entries.toLocaleString()} {stats.entries === 1 ? 'day' : 'days'} · {stats.words.toLocaleString()} words
                    {stats.streak > 1 && <> · <strong className={styles.streak}>{stats.streak}-day streak</strong></>}
                  </span>
                )}
          </div>
          <div className="row">
            <button type="button" className="btn" onClick={() => setCalendar(true)}><Icon name="calendar" size={18} /> Go to a day</button>
            <Link className="btn btn-ghost" to="/periods" title="Entries for a month or a year, without an exact day">Month &amp; year</Link>
          </div>
        </div>

        {!tagId && onThisDay.length > 0 && (
          <aside className={`card ${styles.otd}`} aria-label="On this day">
            <h2 className={styles.otdTitle}>On this day</h2>
            <ul>
              {onThisDay.slice(0, 5).map(e => (
                <li key={e.date}>
                  <Link to={`/day/${e.date}`}><strong>{e.date.slice(0, 4)}</strong> — {e.summary ?? previewOf(e.content)}</Link>
                </li>
              ))}
            </ul>
          </aside>
        )}

        {items.map(it => it.kind === 'gap'
          ? <div key={it.key} className={styles.gap} aria-hidden="true">{gapText(it.days)}</div>
          : <DayCard key={it.key} date={it.date} entry={it.entry} today={today} onEntryChange={onEntryChange} linkDate highlightToday />)}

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
          {!loading && !hasMore && entries.length === 0 && tagId && <span className="muted">No days have this tag.</span>}
        </div>

        {calendar && (
          <CalendarDialog today={today} weekStartsOn={settings?.weekStartsOn ?? 0} onClose={() => setCalendar(false)}
            onPick={d => { setCalendar(false); navigate(`/day/${d}`); }} />
        )}
      </div>
      {wide && (
        <div className={styles.side}>
          <FeedCalendar today={today} weekStartsOn={settings?.weekStartsOn ?? 0} seen={seen} marks={marks} onPick={goTo} />
        </div>
      )}
    </div>
  );
}

const beginning = (e: Entry) => (e.precision === 'day' ? shortDate(e.date) : entryName(e));

function previewOf(md: string): string {
  const t = md.replace(/[#*_>`~[\]()|-]/g, ' ').replace(/<\/?u>/g, '').replace(/\s+/g, ' ').trim();
  return t.length > 110 ? `${t.slice(0, 107)}…` : t;
}
