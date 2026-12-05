import { useEffect, useId, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Link } from 'react-router-dom';
import { transferApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { ImportDay, ImportResult, ParsedImport, Precision } from '../api/types';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import { alertDialog, confirmDialog, promptDialog } from '../utils/dialogs';
import { downloadBlob } from '../utils/download';
import { isValidDate, longDate } from '../utils/dates';
import {
  importDayKey, monthOf, precisionPatch, reviewKey, rowProblem, tagList, toImportFile, toReview, wordCount, yearOf, type ReviewDay,
  flaggedToMonths, isEmptyRow, leaveOutEmpty, markAllChecked, tagIncluded,
} from '../utils/importReview';
import { monthNames, periodLabel, validPeriod } from '../utils/period';
import { tagStore } from '../utils/tagStore';
import { isJournal } from '../utils/journals';
import MarkdownView from '../components/MarkdownView';
import Icon from '../components/Icon';
import { MOODS, moodLabel } from '../utils/mood';
import styles from './Import.module.css';

type Conflict = 'append' | 'replace' | 'skip';
type Step =
  | { kind: 'choose' }
  | { kind: 'reading'; done: number; total: number }
  | { kind: 'review' }
  | { kind: 'finished'; result: ImportResult };

const actionText: Record<string, string> = {
  create: 'New day', append: 'Added to the end of the day', replace: 'Replaces the day', skip: 'Skipped (already written)', unchanged: 'Already in your journal',
};

/**
 * Import in three steps: read a file (by its date headings, or with the AI
 * for a loosely structured document), review and fix every day, then import.
 * Nothing is saved until the last step, and the days live only in this page.
 */
export default function Import() {
  usePageTitle('Journal');
  const { settings } = useAuth();
  const aiReady = !!settings?.aiServerConfigured && !!settings?.aiEnabled;
  const [step, setStep] = useState<Step>({ kind: 'choose' });
  const [file, setFile] = useState<File | null>(null);
  const [useAi, setUseAi] = useState(false);
  const journalListId = useId();
  const allTags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const [defaultDate, setDefaultDate] = useState('');
  const [year, setYear] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [days, setDays] = useState<ReviewDay[]>([]);
  const [warnings, setWarnings] = useState<string[]>([]);
  const [conflict, setConflict] = useState<Conflict>('append');
  const [check, setCheck] = useState<ImportResult | null>(null);
  const [editing, setEditing] = useState<number | null>(null);
  const [onlyToCheck, setOnlyToCheck] = useState(false);
  const job = useRef<{ id: string; stop: boolean } | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  useUnsavedChanges((step.kind === 'review' && days.length > 0 && !busy) || step.kind === 'reading');

  // Stop an AI reading still in progress when leaving the page.
  useEffect(() => () => {
    if (job.current) { job.current.stop = true; void transferApi.aiCancel(job.current.id).catch(() => undefined); }
  }, []);

  const startReview = (parsed: ParsedImport) => {
    setDays(toReview(parsed));
    tagStore.ensure();
    setWarnings(parsed.warnings);
    setCheck(null);
    setEditing(null);
    setOnlyToCheck(false);
    setStep({ kind: 'review' });
  };

  const read = async () => {
    if (!file) { setError('Choose a file first.'); return; }
    setError(undefined);
    if (useAi) {
      if (!(await confirmDialog(
        `Send the text of “${file.name}” to the AI service this server uses?\n\nThe AI only works out where each day starts and its date. Your text is taken from the file as it is, and you'll review every day before anything is saved.`,
        { confirmLabel: 'Use AI', title: 'Read with AI' }))) return;
      const y = Number(year);
      setStep({ kind: 'reading', done: 0, total: 0 });
      try {
        const { id } = await transferApi.aiStart(file, year && y >= 1800 && y <= 2299 ? y : undefined);
        job.current = { id, stop: false };
        for (;;) {
          await new Promise(r => setTimeout(r, 1500));
          if (job.current?.stop) return;
          const s = await transferApi.aiStatus(id);
          if (s.status === 'running') setStep({ kind: 'reading', done: s.done, total: s.total });
          else {
            job.current = null;
            if (s.status === 'failed') { setError(s.error); setStep({ kind: 'choose' }); }
            else startReview(s);
            return;
          }
        }
      } catch (err) {
        job.current = null;
        setError(errorMessage(err, "The AI couldn't read that file."));
        setStep({ kind: 'choose' });
      }
      return;
    }
    setBusy(true);
    try { startReview(await transferApi.parse(file, isValidDate(defaultDate) ? defaultDate : undefined)); }
    catch (err) { setError(errorMessage(err, "That file couldn't be read.")); }
    finally { setBusy(false); }
  };

  const stopReading = () => {
    if (job.current) { job.current.stop = true; void transferApi.aiCancel(job.current.id).catch(() => undefined); job.current = null; }
    setStep({ kind: 'choose' });
  };

  const change = (key: number, patch: Partial<ReviewDay>) => {
    setDays(ds => ds.map(d => (d.key === key ? { ...d, ...patch } : d)));
    setCheck(null);   // what would happen may have changed
  };

  const included = days.filter(d => d.include);
  const problems = useMemo(() => new Map(days.map(d => [d.key, rowProblem(d)] as const).filter(([, p]) => p)), [days]);
  const actions = useMemo(() => new Map<string, ImportDay>((check?.days ?? []).map(d => [importDayKey(d), d])), [check]);
  const toCheck = days.filter(d => d.note).length;
  const flaggedNotMonths = days.filter(d => d.note && d.precision !== 'month').length;
  const emptyIncluded = days.filter(d => d.include && isEmptyRow(d)).length;
  const bulk = (f: (ds: ReviewDay[]) => ReviewDay[]) => { setDays(f); setCheck(null); };
  const tagAll = async () => {
    const tag = await promptDialog('Add a tag to every entry being imported', { placeholder: 'e.g. old diary' });
    if (tag?.trim()) bulk(ds => tagIncluded(ds, tag));
  };
  const shown = onlyToCheck && toCheck > 0 ? days.filter(d => d.note) : days;
  const noun = (n: number) => (days.some(d => d.precision !== 'day') ? (n === 1 ? 'entry' : 'entries') : (n === 1 ? 'day' : 'days'));
  const months = useMemo(() => monthNames(), []);

  const runCheck = async () => {
    setBusy(true); setError(undefined);
    try { setCheck(await transferApi.import(toImportFile(days), conflict, true)); }
    catch (err) { setError(errorMessage(err, "The days couldn't be checked.")); }
    finally { setBusy(false); }
  };

  const doImport = async () => {
    if (problems.size > 0) { setError('Fix or leave out the days marked below first.'); return; }
    setBusy(true); setError(undefined);
    try {
      const preview = check ?? await transferApi.import(toImportFile(days), conflict, true);
      setCheck(preview);
      if (conflict === 'replace' && preview.replaced > 0 && !(await confirmDialog(
        `Replace what's written on ${preview.replaced} ${preview.replaced === 1 ? 'day' : 'days'}?\n\nThe current text is kept in each day's earlier versions.`,
        { confirmLabel: 'Replace', danger: true }))) return;
      const result = await transferApi.import(toImportFile(days), conflict, false);
      void tagStore.refresh().catch(() => undefined);
      setDays([]);
      setStep({ kind: 'finished', result });
    } catch (err) {
      setError(errorMessage(err, "The import didn't work."));
    } finally { setBusy(false); }
  };

  const startOver = async () => {
    if (days.length && !(await confirmDialog('Start again? The changes you made here will be lost.', { confirmLabel: 'Start again' }))) return;
    setDays([]); setWarnings([]); setCheck(null); setFile(null); setError(undefined);
    if (fileRef.current) fileRef.current.value = '';
    setStep({ kind: 'choose' });
  };

  const template = async (format: 'md' | 'docx' | 'json') => {
    try { const t = await transferApi.template(format); downloadBlob(t.blob, t.fileName); }
    catch (err) { await alertDialog(errorMessage(err, "The template couldn't be downloaded.")); }
  };

  if (step.kind === 'finished') {
    const r = step.result;
    return (
      <div className={styles.page}>
        <section className={`card ${styles.card}`}>
          <h1>Import finished</h1>
          <p>{r.created} new {r.created === 1 ? 'day' : 'days'}, {r.appended} added to, {r.replaced} replaced, {r.skipped + r.unchanged} left as they were.</p>
          <div className="row">
            <Link className="btn btn-primary" to="/">Open my journal</Link>
            <button type="button" className="btn" onClick={() => setStep({ kind: 'choose' })}>Import another file</button>
          </div>
        </section>
      </div>
    );
  }

  if (step.kind === 'reading') {
    return (
      <div className={styles.page}>
        <section className={`card ${styles.card}`} aria-live="polite">
          <h1>Reading with AI…</h1>
          <p><span className="spinner" /> {step.total > 0 ? `Part ${Math.min(step.done + 1, step.total)} of ${step.total}` : 'Starting'}. Long documents take a few minutes.</p>
          {step.total > 0 && <progress className={styles.progress} max={step.total} value={step.done} />}
          <button type="button" className="btn" onClick={stopReading}>Stop</button>
        </section>
      </div>
    );
  }

  if (step.kind === 'choose') {
    return (
      <div className={styles.page}>
        <p><Link to="/settings/transfer">← Import &amp; export</Link></p>
        <section className={`card ${styles.card}`}>
          <h1>Import</h1>
          <p className={styles.lead}>Bring in writing from a file. You'll see every day, and can fix anything, before it's added to your journal.</p>

          <div className="field">
            <label className="label" htmlFor="imp-file">File</label>
            <input id="imp-file" ref={fileRef} type="file" className="input" accept=".docx,.md,.markdown,.txt,.zip,.json,text/markdown,text/plain"
              onChange={e => { setFile(e.target.files?.[0] ?? null); setError(undefined); }} />
            <p className="hint">Word (.docx), Markdown (.md), text (.txt), a .zip of Markdown files, or a Journal backup (.json).</p>
          </div>

          <fieldset className={styles.methods}>
            <legend className="label">How should the days be found?</legend>
            <label className={styles.method}>
              <input type="radio" name="method" checked={!useAi} onChange={() => setUseAi(false)} />
              <span><strong>From date headings</strong><small>Each day starts with a line that is just its date, like “Monday, June 1, 2026” or “2026-06-01” (see the templates below).</small></span>
            </label>
            <label className={`${styles.method} ${aiReady ? '' : styles.disabled}`}>
              <input type="radio" name="method" checked={useAi} disabled={!aiReady} onChange={() => setUseAi(true)} />
              <span><strong>Let the AI find the days</strong><small>
                {aiReady
                  ? 'For a loosely structured document, such as a Word file where dates are written in different ways. The AI only marks where each day starts; your words are kept exactly.'
                  : settings?.aiServerConfigured ? 'Turn on AI in Settings → AI to use this.' : "AI isn't set up on this server."}
              </small></span>
            </label>
          </fieldset>

          {useAi ? (
            <div className="field">
              <label className="label" htmlFor="imp-year">Year, if the document leaves it out (optional)</label>
              <input id="imp-year" className="input" inputMode="numeric" maxLength={4} style={{ maxWidth: 140 }} value={year} onChange={e => setYear(e.target.value.replace(/\D/g, ''))} placeholder="2024" />
            </div>
          ) : (
            <div className="field">
              <label className="label" htmlFor="imp-date">Day for text without a date (optional)</label>
              <input id="imp-date" type="date" className="input" style={{ maxWidth: 220 }} value={defaultDate} onChange={e => setDefaultDate(e.target.value)} />
            </div>
          )}

          {error && <p className="error-text" role="alert">{error}</p>}
          <button type="button" className="btn btn-primary" disabled={!file || busy} onClick={() => void read()}>{busy ? 'Reading…' : 'Read the file'}</button>
        </section>

        <section className={`card ${styles.card}`}>
          <h2>Templates</h2>
          <p className={styles.lead}>Examples of the structure imports read. Put your writing in one, or use it as a guide for your own document.</p>
          <div className="row">
            <button type="button" className="btn btn-small" onClick={() => void template('docx')}>Word template</button>
            <button type="button" className="btn btn-small" onClick={() => void template('md')}>Markdown template</button>
            <button type="button" className="btn btn-small" onClick={() => void template('json')}>JSON template</button>
          </div>
          <ul className={`hint ${styles.rules}`}>
            <li>Each day starts with a heading that is only its date.</li>
            <li>Optional: a line like <code>Tags: family, travel</code> just under the date.</li>
            <li>Everything up to the next date belongs to that day. Formatting (bold, lists, checklists, quotes, links) is kept.</li>
          </ul>
        </section>
      </div>
    );
  }

  // ── Review ──
  return (
    <div className={styles.page}>
      <datalist id={journalListId}>{allTags.filter(isJournal).map(j => <option key={j.id} value={j.name} />)}</datalist>
      <section className={`card ${styles.card}`}>
        <h1>Review before importing</h1>
        <p className={styles.lead}>
          {days.length} {noun(days.length)} found{file ? ` in ${file.name}` : ''}. Check the dates and text, fix anything that looks off, and untick anything you don't want. Nothing is saved yet.
        </p>
        {toCheck > 0 && (
          <div className={`notice notice-warn ${styles.toCheck}`} role="status">
            <strong>{toCheck} {toCheck === 1 ? 'entry needs' : 'entries need'} a look.</strong> Their dates were missing, a range, or only part of a date.
            They're marked below: pick a day, a range of days, a month or a year for each, then choose “Looks right”.
            <div className="row">
              <button type="button" className="btn btn-small" onClick={() => setOnlyToCheck(o => !o)}>{onlyToCheck ? 'Show all' : 'Show only these'}</button>
              {flaggedNotMonths > 0 && (
                <button type="button" className="btn btn-small" onClick={() => bulk(flaggedToMonths)}>Make {flaggedNotMonths === 1 ? 'it a month entry' : `all ${flaggedNotMonths} month entries`}</button>
              )}
              <button type="button" className="btn btn-small" onClick={() => { bulk(markAllChecked); setOnlyToCheck(false); }}>Mark all as checked</button>
            </div>
          </div>
        )}
        {warnings.length > 0 && <ul className={`notice notice-warn ${styles.warnings}`}>{warnings.slice(0, 10).map((w, i) => <li key={i}>{w}</li>)}</ul>}
        <div className={styles.toolbar}>
          <div className="row">
            <button type="button" className="btn btn-small" onClick={() => { setDays(ds => ds.map(d => ({ ...d, include: true }))); setCheck(null); }}>Include all</button>
            <button type="button" className="btn btn-small" onClick={() => { setDays(ds => ds.map(d => ({ ...d, include: false }))); setCheck(null); }}>Include none</button>
            {emptyIncluded > 0 && <button type="button" className="btn btn-small" onClick={() => bulk(leaveOutEmpty)}>Leave out {emptyIncluded} empty</button>}
            <button type="button" className="btn btn-small" onClick={() => void tagAll()}><Icon name="tag" size={16} /> Tag everything</button>
          </div>
          <div>
            <label className="label" htmlFor="imp-mode">When a day already has writing</label>
            <select id="imp-mode" className="select" value={conflict} onChange={e => { setConflict(e.target.value as Conflict); setCheck(null); }}>
              <option value="append">Add the imported text to the end</option>
              <option value="skip">Keep what's there, skip it</option>
              <option value="replace">Replace with the imported text</option>
            </select>
          </div>
        </div>
      </section>

      <ol className={styles.days}>
        {shown.map(d => {
          const problem = problems.get(d.key);
          const action = d.include && validPeriod(d.precision, d.date, d.end) ? actions.get(reviewKey(d)) : undefined;
          const when = !d.date ? 'Text without a date'
            : d.precision === 'day' ? (isValidDate(d.date) ? longDate(d.date) : 'No date')
            : validPeriod(d.precision, d.date, d.end) ? periodLabel(d.precision, d.date, d.end) : 'No date';
          const setYear = (v: string) => {
            const y = v.replace(/\D/g, '').slice(0, 4);
            change(d.key, { note: null, date: d.precision === 'year' ? `${y}-01-01` : `${y}-${String(monthOf(d.date)).padStart(2, '0')}-01` });
          };
          return (
            <li key={d.key} className={`card ${styles.day} ${d.include ? '' : styles.excluded} ${d.note ? styles.flagged : ''}`}
              aria-label={d.precision !== 'day' && d.title.trim() ? `${when} · ${d.title.trim()}` : when}>
              <div className={styles.dayHead}>
                <label className="check" style={{ margin: 0 }}>
                  <input type="checkbox" checked={d.include} onChange={e => change(d.key, { include: e.target.checked })} />
                  <span>Include</span>
                </label>
                <label className="sr-only" htmlFor={`prec-${d.key}`}>Dated to</label>
                <select id={`prec-${d.key}`} className={`select ${styles.precision}`} value={d.precision}
                  onChange={e => change(d.key, precisionPatch(d, e.target.value as Precision))}>
                  <option value="day">A day</option>
                  <option value="range">A range of days</option>
                  <option value="month">A month</option>
                  <option value="year">A year</option>
                </select>
                {d.precision === 'day' && <>
                  <label className="sr-only" htmlFor={`date-${d.key}`}>Date</label>
                  <input id={`date-${d.key}`} type="date" className={`input ${styles.date}`} value={d.date} onChange={e => change(d.key, { date: e.target.value, note: null })} />
                </>}
                {d.precision === 'range' && <>
                  <label className="sr-only" htmlFor={`date-${d.key}`}>First day</label>
                  <input id={`date-${d.key}`} type="date" className={`input ${styles.date}`} value={d.date} onChange={e => change(d.key, { date: e.target.value, note: null })} />
                  <span aria-hidden="true">–</span>
                  <label className="sr-only" htmlFor={`end-${d.key}`}>Last day</label>
                  <input id={`end-${d.key}`} type="date" className={`input ${styles.date}`} value={d.end} min={d.date || undefined} onChange={e => change(d.key, { end: e.target.value, note: null })} />
                </>}
                {d.precision === 'month' && <>
                  <label className="sr-only" htmlFor={`month-${d.key}`}>Month</label>
                  <select id={`month-${d.key}`} className="select" value={monthOf(d.date)}
                    onChange={e => change(d.key, { note: null, date: `${yearOf(d.date)}-${String(e.target.value).padStart(2, '0')}-01` })}>
                    {months.map((m, i) => <option key={m} value={i + 1}>{m}</option>)}
                  </select>
                </>}
                {(d.precision === 'month' || d.precision === 'year') && <>
                  <label className="sr-only" htmlFor={`year-${d.key}`}>Year</label>
                  <input id={`year-${d.key}`} className={`input ${styles.year}`} inputMode="numeric" maxLength={4} placeholder="Year"
                    value={yearOf(d.date)} onChange={e => setYear(e.target.value)} />
                </>}
                <span className="muted">{when} · {wordCount(d.content).toLocaleString()} words</span>
                <button type="button" className={`btn btn-small btn-ghost ${d.starred ? styles.starOn : ''}`} aria-pressed={!!d.starred}
                  aria-label={d.starred ? 'Starred' : 'Star'} title={d.starred ? 'Starred' : 'Star'} onClick={() => change(d.key, { starred: !d.starred })}>
                  <Icon name="star" size={16} filled={!!d.starred} />
                </button>
                {d.precision === 'day' && (d.mood || settings?.moodEnabled) && <>
                  <label className="sr-only" htmlFor={`mood-${d.key}`}>Rating</label>
                  <select id={`mood-${d.key}`} className={`select ${styles.precision}`} value={d.mood ?? ''}
                    onChange={e => change(d.key, { mood: e.target.value ? Number(e.target.value) : null })}>
                    <option value="">No rating</option>
                    {MOODS.map(m => <option key={m} value={m}>{moodLabel(m)}</option>)}
                  </select>
                </>}
                {action && <span className={styles.action}>{actionText[action.action] ?? action.action}</span>}
              </div>
              {d.note && (
                <p className={styles.note}>
                  <strong>Check this:</strong> {d.note}{' '}
                  <button type="button" className="btn btn-small" onClick={() => change(d.key, { note: null })}>Looks right</button>
                </p>
              )}
              {d.precision !== 'day' && (
                <div className={styles.tagsRow}>
                  <label className="label" htmlFor={`title-${d.key}`}>Title</label>
                  <input id={`title-${d.key}`} className="input" maxLength={200} value={d.title} placeholder="Optional" onChange={e => change(d.key, { title: e.target.value })} />
                </div>
              )}
              <div className={styles.tagsRow}>
                <label className="label" htmlFor={`tags-${d.key}`}>Tags</label>
                <input id={`tags-${d.key}`} className="input" value={d.tags} placeholder="comma, separated" onChange={e => change(d.key, { tags: e.target.value })}
                  onBlur={() => change(d.key, { tags: tagList(d.tags).join(', ') })} />
              </div>
              <div className={styles.tagsRow}>
                <label className="label" htmlFor={`journals-${d.key}`}>Journals</label>
                <input id={`journals-${d.key}`} className="input" value={d.journals} placeholder="Optional: the journals it goes in" list={journalListId}
                  onChange={e => change(d.key, { journals: e.target.value })}
                  onBlur={() => change(d.key, { journals: tagList(d.journals).join(', ') })} />
              </div>
              {editing === d.key ? (
                <>
                  <label className="sr-only" htmlFor={`text-${d.key}`}>Text</label>
                  <textarea id={`text-${d.key}`} className={`input ${styles.text}`} value={d.content} rows={Math.min(20, Math.max(6, d.content.split('\n').length + 1))}
                    onChange={e => change(d.key, { content: e.target.value })} autoFocus />
                  <p className="hint">Markdown: **bold**, *italic*, - lists, &gt; quotes.</p>
                  <button type="button" className="btn btn-small" onClick={() => setEditing(null)}>Done editing</button>
                </>
              ) : (
                <>
                  <div className={styles.preview}>{d.content.trim() ? <MarkdownView markdown={d.content} /> : <p className="muted">No text.</p>}</div>
                  <button type="button" className="btn btn-small btn-ghost" onClick={() => setEditing(d.key)}>Edit text</button>
                </>
              )}
              {problem && <p className="error-text" role="alert">{problem}</p>}
            </li>
          );
        })}
      </ol>

      <section className={`card ${styles.card} ${styles.footer}`}>
        {check && (
          <p aria-live="polite">Importing will make <b>{check.created}</b> new, add to <b>{check.appended}</b>, replace <b>{check.replaced}</b> and leave <b>{check.skipped + check.unchanged}</b> as they are.</p>
        )}
        {error && <p className="error-text" role="alert">{error}</p>}
        <div className="row">
          <button type="button" className="btn btn-primary" disabled={busy || included.length === 0 || problems.size > 0} onClick={() => void doImport()}>
            {busy ? 'Working…' : `Import ${included.length} ${noun(included.length)}`}
          </button>
          <button type="button" className="btn" disabled={busy || included.length === 0 || problems.size > 0} onClick={() => void runCheck()}>Check against my journal</button>
          <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void startOver()}>Start again</button>
        </div>
      </section>
    </div>
  );
}
