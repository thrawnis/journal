import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { aiApi } from '../api/journal';
import { errorMessage } from '../api/client';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { askStore, clearAskHistory, historyFor, startAsking, stopAsking, type AskMessage } from '../utils/askStore';
import { citationPieces } from '../utils/highlight';
import { shortDate } from '../utils/dates';
import { periodLabel, periodStart } from '../utils/period';
import type { AskSource } from '../api/types';
import { coverageText, progressText } from '../utils/askText';
import Icon from '../components/Icon';
import styles from './Ask.module.css';
import BlurredText from '../components/BlurredText';

const examples = [
  'What did I do last weekend?',
  'When did I last feel really happy, and why?',
  'Summarize my month',
  'What have I written about work lately?',
  'Who have I spent the most time with this year?',
];

/** Ask questions about your own journal. The conversation is kept only in this tab. */
export default function Ask() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const [params, setParams] = useSearchParams();
  const messages = useSyncExternalStore(askStore.subscribe, askStore.get);
  const [question, setQuestion] = useState(params.get('q') ?? '');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [readAll, setReadAll] = useState(false);
  const [showRange, setShowRange] = useState(false);
  const busy = messages.some(m => m.pending);
  const endRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLTextAreaElement>(null);

  useEffect(() => { if (params.get('q')) setParams({}, { replace: true }); }, []); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { endRef.current?.scrollIntoView({ block: 'end', behavior: 'smooth' }); }, [messages.length, busy]);

  if (!settings?.aiServerConfigured) {
    return <Blocked title="AI isn't set up on this server">The server's owner can connect an AI service (for example a local Ollama or any OpenAI-compatible API) in the server's settings.</Blocked>;
  }
  if (!settings.aiEnabled || !settings.aiSearch) {
    return (
      <Blocked title="Ask AI is turned off">
        {settings.aiEnabled
          ? 'You\'ve chosen not to let the AI read your journal to answer questions.'
          : 'AI is off for your account, so nothing you write is sent to it.'}
        {' '}You can turn it on (and off again) any time in <Link to="/settings/ai">Settings → AI</Link>.
      </Blocked>
    );
  }

  const ask = async (q: string) => {
    const text = q.trim();
    if (!text || busy) return;
    setQuestion('');
    const history = historyFor(askStore.get());
    const m = askStore.add(text);
    const ctl = startAsking();
    try {
      const r = await aiApi.ask(text, history, {
        from: from || undefined, to: to || undefined, readAll, signal: ctl.signal,
        onProgress: progress => askStore.update(m.id, { progress }),
      });
      askStore.update(m.id, { pending: false, progress: undefined, answer: r.answer, sources: r.sources, range: { from: r.from, to: r.to }, method: r.method, coverage: r.coverage });
    } catch (err) {
      if (ctl.signal.aborted) { askStore.remove(m.id); return; }
      askStore.update(m.id, { pending: false, progress: undefined, error: errorMessage(err, "The AI couldn't answer right now.") });
    } finally {
      inputRef.current?.focus();
    }
  };

  return (
    <div className={styles.page}>
      <div className={styles.head}>
        <h1 className={styles.title}><Icon name="ask" /> Ask your journal</h1>
        {messages.length > 0 && <button type="button" className="btn btn-small btn-ghost" onClick={() => clearAskHistory()}>New conversation</button>}
      </div>

      {messages.length === 0 && (
        <div className={styles.intro}>
          <p className="muted">Ask about anything you've written. Answers come only from your journal and link to the days they used. This conversation isn't saved; it's gone when you sign out or close the tab.</p>
          <div className={styles.examples}>
            {examples.map(e => <button key={e} type="button" className={styles.example} onClick={() => void ask(e)}>{e}</button>)}
          </div>
        </div>
      )}

      <div className={styles.thread} aria-live="polite">
        {messages.map(m => <Turn key={m.id} m={m} onRetry={() => { askStore.remove(m.id); void ask(m.question); }} />)}
        <div ref={endRef} />
      </div>

      <form className={styles.composer} onSubmit={e => { e.preventDefault(); void ask(question); }}>
        {showRange && (
          <div className={styles.range}>
            <label>From <input type="date" className="input" value={from} onChange={e => setFrom(e.target.value)} max={to || undefined} /></label>
            <label>To <input type="date" className="input" value={to} onChange={e => setTo(e.target.value)} min={from || undefined} /></label>
            {(from || to) && <button type="button" className="btn btn-small btn-ghost" onClick={() => { setFrom(''); setTo(''); }}>Any time</button>}
            <label className={styles.readAll}>
              <input type="checkbox" checked={readAll} onChange={e => setReadAll(e.target.checked)} />
              Read every entry{from || to ? ' in these dates' : ''} (slower, but nothing is missed)
            </label>
          </div>
        )}
        <div className={styles.inputRow}>
          <button type="button" className={`${styles.iconBtn} ${from || to || readAll ? styles.on : ''}`} aria-label="Dates and options" aria-expanded={showRange} title="Dates and options" onClick={() => setShowRange(s => !s)}>
            <Icon name="calendar" />
          </button>
          <label htmlFor="ask-q" className="sr-only">Your question</label>
          <textarea id="ask-q" ref={inputRef} className={styles.input} rows={1} maxLength={2000} placeholder="Ask about your journal…" value={question}
            onChange={e => setQuestion(e.target.value)} enterKeyHint="send"
            onKeyDown={e => { if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); void ask(question); } }} />
          {busy
            ? <button type="button" className={styles.send} onClick={stopAsking} aria-label="Stop"><Icon name="close" /></button>
            : <button type="submit" className={styles.send} disabled={!question.trim()} aria-label="Ask"><Icon name="send" /></button>}
        </div>
        <p className={styles.disclaimer}>AI can get things wrong. Check the linked days.</p>
      </form>
    </div>
  );
}

function Turn({ m, onRetry }: { m: AskMessage; onRetry: () => void }) {
  const [showSources, setShowSources] = useState(false);
  const [shown, setShown] = useState(SOURCES_PAGE);
  return (
    <div className={styles.turn}>
      <div className={styles.q}>{m.question}</div>
      <div className={styles.a}>
        {m.pending && <p className="muted" role="status"><span className="spinner" /> {progressText(m.progress)}</p>}
        {m.error && <p className="error-text" role="alert">{m.error} <button type="button" className="btn btn-small" onClick={onRetry}>Try again</button></p>}
        {m.answer && (
          <div className={styles.answer}>
            {m.answer.split(/\n{2,}/).map((para, i) => (
              <p key={i}>
                {citationPieces(para).map((p, j) => 'date' in p ? <Citation key={j} cited={p.date} sources={m.sources ?? []} /> : <span key={j}>{p.text}</span>)}
              </p>
            ))}
          </div>
        )}
        {m.answer && m.coverage && m.coverage.read > 0 && <p className={styles.coverage}>{coverageText(m.coverage, m.range)}</p>}
        {m.sources && m.sources.length > 0 && (
          <div className={styles.sources}>
            <button type="button" className={styles.sourcesToggle} aria-expanded={showSources} onClick={() => setShowSources(s => !s)}>
              {showSources ? 'Hide' : 'Show'} the {m.sources.length} {m.sources.length === 1 ? 'entry' : 'entries'} it read
              {m.range && (m.range.from || m.range.to) ? ` (${m.range.from ? shortDate(m.range.from) : '…'} – ${m.range.to ? shortDate(m.range.to) : '…'})` : ''}
            </button>
            {showSources && (
              <ul>
                {m.sources.slice(0, shown).map(s => (
                  <li key={s.id}><Link to={sourceLink(s)}><strong>{sourceName(s)}</strong></Link> — <BlurredText text={s.summary ?? s.snippet} blurred={s.blurred} /></li>
                ))}
                {m.sources.length > shown && (
                  <li><button type="button" className="btn btn-small btn-ghost" onClick={() => setShown(n => n + SOURCES_PAGE)}>Show more ({m.sources.length - shown} left)</button></li>
                )}
              </ul>
            )}
          </div>
        )}
        {m.answer && m.sources?.length === 0 && <p className="hint">No days matched this question.</p>}
      </div>
    </div>
  );
}

const SOURCES_PAGE = 40;

function Blocked({ title, children }: { title: string; children: React.ReactNode }) {
  return (
    <div className={styles.page}>
      <div className={`card ${styles.blocked}`}>
        <h1 className={styles.title}><Icon name="ask" /> {title}</h1>
        <p>{children}</p>
      </div>
    </div>
  );
}

const sourceLink = (s: AskSource) => (s.precision === 'day' ? `/day/${s.date}` : `/entry/${s.id}`);
const sourceName = (s: AskSource) => (s.precision === 'day' ? shortDate(s.date) : `${periodLabel(s.precision, periodStart(s.precision, s.date), s.date.slice(11))}${s.title ? ` · ${s.title}` : ''}`);

/** A citation in an answer: a link to the day, or to the range, month or year entry it names (plain text if none was read). */
function Citation({ cited, sources }: { cited: string; sources: AskSource[] }) {
  if (cited.length === 10) return <Link to={`/day/${cited}`} className={styles.cite}>{shortDate(cited)}</Link>;
  const s = sources.find(x => x.precision !== 'day' && x.date === cited);
  return s ? <Link to={sourceLink(s)} className={styles.cite}>{sourceName(s)}</Link> : <span>[{cited}]</span>;
}
