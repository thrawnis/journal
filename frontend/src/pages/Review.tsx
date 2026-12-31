import { useEffect, useMemo, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { aiApi, reviewApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { AskProgress, AskResponse, Review as ReviewData, ReviewTag } from '../api/types';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { todayIn } from '../utils/dates';
import { feedPath, periodLabel, periodStart } from '../utils/period';
import { change, parseReview, recapQuestion, reviewLabel, reviewNoun, reviewPeriod, shiftReview, type ReviewKind } from '../utils/review';
import { progressText } from '../utils/askText';
import { journalColor } from '../utils/journals';
import { moodColor, moodWord } from '../utils/mood';
import Icon from '../components/Icon';
import AskAnswer from '../components/AskAnswer';
import ReviewHeatmap from '../components/ReviewHeatmap';
import styles from './Review.module.css';

const KINDS: { id: ReviewKind; label: string }[] = [{ id: 'week', label: 'Week' }, { id: 'month', label: 'Month' }, { id: 'year', label: 'Year' }];
const WEEKDAYS = Array.from({ length: 7 }, (_, i) => new Date(Date.UTC(2023, 0, 1 + i)).toLocaleDateString(undefined, { weekday: 'short', timeZone: 'UTC' }));

/** A look back at a week, month or year: how much was written, when, about what and whom, and (with AI on) a recap. */
export default function Review() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const weekStartsOn = settings?.weekStartsOn ?? 0;
  const today = todayIn(settings?.timeZoneId);
  const [params, setParams] = useSearchParams();
  const period = useMemo(() => parseReview(params.get('p'), today, weekStartsOn), [params, today, weekStartsOn]);
  const before = useMemo(() => shiftReview(period, -1, weekStartsOn), [period, weekStartsOn]);
  const after = shiftReview(period, 1, weekStartsOn);
  // What was loaded, and for which period (another period's data is never shown while the new one loads).
  const [loaded, setLoaded] = useState<{ key: string; data?: ReviewData; error?: string }>();

  useEffect(() => {
    let live = true;
    reviewApi.get(period.from, period.to, { from: before.from, to: before.to })
      .then(data => { if (live) setLoaded({ key: period.key, data }); })
      .catch(err => { if (live) setLoaded({ key: period.key, error: errorMessage(err, "The review couldn't be loaded.") }); });
    return () => { live = false; };
  }, [period, before]);
  const data = loaded?.key === period.key ? loaded.data ?? null : null;
  const error = loaded?.key === period.key ? loaded.error : undefined;

  const go = (p: { key: string }) => setParams({ p: p.key }, { replace: true });
  const words = useMemo(() => new Map((data?.perDay ?? []).map(d => [d.date, d.words])), [data]);
  const aiOn = !!settings?.aiEnabled && !!settings.aiSearch && !!settings.aiServerConfigured;
  const noun = reviewNoun(period, today, weekStartsOn);

  return (
    <div className={styles.page}>
      <header className={styles.head}>
        <h1><Icon name="chart" /> Review</h1>
        <div className={styles.kinds} role="group" aria-label="Look back on a">
          {KINDS.map(k => (
            <button key={k.id} type="button" className={`btn btn-small ${period.kind === k.id ? 'btn-primary' : ''}`} aria-pressed={period.kind === k.id}
              onClick={() => go(reviewPeriod(k.id, period.from <= today && today <= period.to ? today : period.from, weekStartsOn))}>
              {k.label}
            </button>
          ))}
        </div>
      </header>
      <nav className={styles.nav} aria-label="Choose the period">
        <button type="button" className="btn btn-small btn-ghost" onClick={() => go(before)} aria-label={`Before: ${reviewLabel(before)}`}><Icon name="back" size={18} /></button>
        <h2 className={styles.label}>{reviewLabel(period)}</h2>
        <button type="button" className="btn btn-small btn-ghost" onClick={() => go(after)} disabled={after.from > today} aria-label={`After: ${reviewLabel(after)}`}><Icon name="forward" size={18} /></button>
      </nav>

      {error && <p className="error-text" role="alert">{error}</p>}
      {!data && !error && <p className="muted" role="status"><span className="spinner" /> Loading…</p>}
      {data && (data.entries === 0
        ? <div className={`card ${styles.empty}`}><p>Nothing written {noun}.</p></div>
        : <>
            <div className={styles.tiles}>
              <Tile label="Days written" value={data.daysWritten} of={Math.min(data.days, Math.max(0, daysUpTo(period.from, period.to, today)))} change={change(data.daysWritten, data.previous?.daysWritten)} />
              <Tile label="Entries" value={data.entries} change={change(data.entries, data.previous?.entries)} />
              <Tile label="Words" value={data.words} change={change(data.words, data.previous?.words)} />
              <Tile label="Longest streak" value={data.longestStreak} unit={data.longestStreak === 1 ? 'day' : 'days'} />
            </div>
            {data.previous && <p className={styles.hint}>Changes are compared with {reviewNoun(before, today, weekStartsOn)}.</p>}

            <section className={styles.section} aria-labelledby="rv-days">
              <h3 id="rv-days" className={styles.heading}>When you wrote</h3>
              <ReviewHeatmap period={period} words={words} weekStartsOn={weekStartsOn} today={today} />
              {period.kind !== 'week' && <Weekdays words={data.wordsByWeekday} weekStartsOn={weekStartsOn} />}
            </section>

            {aiOn && <Recap key={period.key} question={recapQuestion(period, today, weekStartsOn)} from={period.from} to={period.to} />}

            <TagSection id="rv-journals" title="Journals" tags={data.journals} />
            <TagSection id="rv-tags" title="Most-used tags" tags={data.tags} />
            <TagSection id="rv-people" title="People" tags={data.people} />
            <TagSection id="rv-places" title="Places" tags={data.places} />

            {settings?.moodEnabled && data.averageMood !== null && (
              <section className={styles.section} aria-labelledby="rv-moods">
                <h3 id="rv-moods" className={styles.heading}>How the days felt</h3>
                <p>Average rating <strong>{data.averageMood}</strong> ({moodWord(Math.round(data.averageMood))})</p>
                <div className={styles.moodBar} role="img" aria-label={Object.entries(data.moods).map(([m, n]) => `${n} rated ${moodWord(Number(m))}`).join(', ')}>
                  {Object.entries(data.moods).map(([m, n]) => <span key={m} style={{ flexGrow: n, background: moodColor(Number(m)) }} title={`${moodWord(Number(m))}: ${n}`} />)}
                </div>
              </section>
            )}

            {data.starred.length > 0 && (
              <section className={styles.section} aria-labelledby="rv-starred">
                <h3 id="rv-starred" className={styles.heading}>Starred</h3>
                <ul className={styles.starred}>
                  {data.starred.map(s => {
                    const date = periodStart(s.precision, s.period);
                    const end = s.precision === 'range' ? s.period.split('/')[1] : undefined;
                    return <li key={s.id}><Icon name="star" size={16} filled /> <Link to={feedPath({ precision: s.precision, date, id: s.id, period: s.period })}>{periodLabel(s.precision, date, end)}{s.title ? ` · ${s.title}` : ''}</Link></li>;
                  })}
                </ul>
              </section>
            )}
          </>)}
    </div>
  );
}

/** Days of the period up to today (a period still going counts only the days so far). */
function daysUpTo(from: string, to: string, today: string) {
  const end = today < to ? today : to;
  return end < from ? 0 : Math.round((Date.parse(`${end}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000) + 1;
}

function Tile({ label, value, of, unit, change }: { label: string; value: number; of?: number; unit?: string; change?: string }) {
  return (
    <div className={`card ${styles.tile}`}>
      <span className={styles.tileLabel}>{label}</span>
      <span className={styles.tileValue}>{value.toLocaleString()}{of ? <small> of {of.toLocaleString()}</small> : unit ? <small> {unit}</small> : null}</span>
      {change && <span className={styles.change} data-up={change.startsWith('+') || change === 'new' || undefined}>{change === 'new' ? 'new' : change}</span>}
    </div>
  );
}

function Weekdays({ words, weekStartsOn }: { words: number[]; weekStartsOn: number }) {
  const max = Math.max(1, ...words);
  const order = Array.from({ length: 7 }, (_, i) => (i + weekStartsOn) % 7);
  return (
    <div className={styles.weekdays} aria-label="Words by day of the week">
      {order.map(d => (
        <div key={d} className={styles.weekday} title={`${WEEKDAYS[d]}: ${words[d].toLocaleString()} words`}>
          <span className={styles.bar} style={{ height: `${Math.round((words[d] / max) * 100)}%` }} />
          <span className={styles.weekdayName}>{WEEKDAYS[d]}</span>
        </div>
      ))}
    </div>
  );
}

function TagSection({ id, title, tags }: { id: string; title: string; tags: ReviewTag[] }) {
  if (tags.length === 0) return null;
  return (
    <section className={styles.section} aria-labelledby={id}>
      <h3 id={id} className={styles.heading}>{title}</h3>
      <ul className={styles.chips}>
        {tags.map(t => (
          <li key={t.id}>
            <Link to={t.kind === 'journal' ? `/?journal=${t.id}` : `/?tags=${t.id}`} className={styles.chip}>
              {t.kind === 'journal' && <span className={styles.dot} style={{ background: journalColor(t.color) }} />}
              {t.name} <span className={styles.count}>{t.count}</span>
            </Link>
          </li>
        ))}
      </ul>
    </section>
  );
}

/** The AI's recap of the period (people who opted in): written on request, kept only on this page. */
function Recap({ question, from, to }: { question: string; from: string; to: string }) {
  const [state, setState] = useState<{ answer?: AskResponse; progress?: AskProgress; error?: string; busy?: boolean }>({});
  const abort = useRef<AbortController | null>(null);
  useEffect(() => () => abort.current?.abort(), []);

  const write = async () => {
    abort.current?.abort();
    const ctl = new AbortController();
    abort.current = ctl;
    setState({ busy: true });
    try {
      const answer = await aiApi.ask(question, [], { from, to, readAll: true, signal: ctl.signal, onProgress: progress => setState(s => ({ ...s, progress })) });
      setState({ answer });
    } catch (err) {
      if (!ctl.signal.aborted) setState({ error: errorMessage(err, "The AI couldn't write a recap right now.") });
    }
  };
  const stop = () => { abort.current?.abort(); setState({}); };

  return (
    <section className={`card ${styles.recap}`} aria-labelledby="rv-recap">
      <h3 id="rv-recap" className={styles.heading}><Icon name="sparkle" size={16} /> Recap</h3>
      {!state.busy && !state.answer && (
        <>
          <p className="muted">The AI can read this period and write a short recap. It isn't saved.</p>
          {state.error && <p className="error-text" role="alert">{state.error}</p>}
          <button type="button" className="btn" onClick={() => void write()}>Write a recap</button>
        </>
      )}
      {state.busy && (
        <p className="muted" role="status"><span className="spinner" /> {progressText(state.progress)} <button type="button" className="btn btn-small btn-ghost" onClick={stop}>Stop</button></p>
      )}
      {state.answer && (
        <>
          <AskAnswer answer={state.answer.answer} sources={state.answer.sources} className={styles.recapText} />
          <button type="button" className="btn btn-small btn-ghost" onClick={() => void write()}>Write it again</button>
        </>
      )}
    </section>
  );
}
