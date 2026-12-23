import { useEffect, useId, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Link } from 'react-router-dom';
import { transferApi, type ImportConflict } from '../api/journal';
import { errorMessage } from '../api/client';
import type { ImportResult, ParsedImport, Precision } from '../api/types';
import { useAuth } from '../contexts/auth';
import { usePageTitle } from '../hooks/usePageTitle';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import { alertDialog, confirmDialog, promptDialog } from '../utils/dialogs';
import { downloadBlob } from '../utils/download';
import { isValidDate, longDate } from '../utils/dates';
import {
  actionsByRow, importable, leftOutReason, markInJournal, monthOf, precisionPatch, repeats, rowProblem, tagList, toImportFile, toReview, wordCount, yearOf, preparePhotos,
  flaggedToMonths, isEmptyRow, leaveOutEmpty, markAllChecked, tagIncluded, type LeftOutReason, type ReviewDay,
} from '../utils/importReview';
import { monthNames, periodLabel, validPeriod } from '../utils/period';
import { tagStore } from '../utils/tagStore';
import { templateStore } from '../utils/templates';
import { isJournal } from '../utils/journals';
import MarkdownView from '../components/MarkdownView';
import Icon from '../components/Icon';
import { MOODS, moodLabel } from '../utils/mood';
import styles from './Import.module.css';

type Show = 'all' | 'in' | 'out' | 'check';
type Step =
  | { kind: 'choose' }
  | { kind: 'reading'; done: number; total: number }
  | { kind: 'photos'; done: number; total: number }
  | { kind: 'review' }
  | { kind: 'finished'; result: ImportResult };

/** What the import will do with an included row, from the server's dry run. */
const actionText: Record<string, string> = {
  create: 'New entry', append: 'Added to the end of an existing entry', replace: 'Replaces an existing entry', skip: 'Skipped: an entry is already there',
  unchanged: 'Already in your journal', rated: "Adds the day's rating", empty: 'Nothing to import', photos: 'Adds photos or voice notes to an existing entry',
};
const reasonText: Record<LeftOutReason, string> = {
  empty: 'Empty', repeat: 'Repeats an entry above', inJournal: 'Already in your journal',
};
const autoText: Record<LeftOutReason, (one: boolean) => string> = {
  empty: one => (one ? 'is empty' : 'are empty'),
  repeat: one => (one ? 'repeats an entry above it' : 'repeat entries above them'),
  inJournal: one => (one ? 'is already in your journal' : 'are already in your journal'),
};
const CONFLICTS: { value: ImportConflict; label: string; help: string }[] = [
  { value: 'separate', label: 'Keep both', help: 'Add it as a separate entry. Nothing already in your journal changes.' },
  { value: 'append', label: 'Add to the existing entry', help: 'Put the imported text at the end of the entry that is there.' },
  { value: 'skip', label: 'Keep only the existing entry', help: "Don't import it." },
  { value: 'replace', label: 'Replace the existing entry', help: "Use the imported text instead. The old text stays in that entry's earlier versions." },
];
const plural = (n: number, one: string, many: string) => `${n.toLocaleString()} ${n === 1 ? one : many}`;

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
  // Writing templates in the file (only JSON exports have them): added with the import, skipping names already used.
  const [templates, setTemplates] = useState<{ name: string; content: string }[]>([]);
  const [conflict, setConflict] = useState<ImportConflict>('separate');
  // The dry run for exactly these rows and this choice (anything else is out of date).
  const [check, setCheck] = useState<{ days: ReviewDay[]; conflict: ImportConflict; result: ImportResult } | null>(null);
  const [checking, setChecking] = useState(false);
  const [editing, setEditing] = useState<number | null>(null);
  const [show, setShow] = useState<Show>('all');
  const job = useRef<{ id: string; stop: boolean } | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  useUnsavedChanges((step.kind === 'review' && days.length > 0 && !busy) || step.kind === 'reading' || step.kind === 'photos');

  // Stop an AI reading still in progress when leaving the page.
  useEffect(() => () => {
    if (job.current) { job.current.stop = true; void transferApi.aiCancel(job.current.id).catch(() => undefined); }
  }, []);

  /** Starts the review: empty and repeated entries left out, then (once the server has looked) those already in the journal. */
  const startReview = async (parsed: ParsedImport) => {
    let rows = toReview(parsed);
    if (rows.some(d => d.photos?.length)) {
      setStep({ kind: 'photos', done: 0, total: 0 });
      rows = await preparePhotos(rows, (done, total) => setStep({ kind: 'photos', done, total }));
    }
    setDays(rows);
    tagStore.ensure();
    setWarnings(parsed.warnings);
    setTemplates(parsed.templates ?? []);
    setCheck(null);
    setEditing(null);
    setShow('all');
    setStep({ kind: 'review' });
    if (!rows.some(importable)) return;
    setChecking(true);
    try {
      const found = actionsByRow((await transferApi.import(toImportFile(rows, importable), 'separate', true)).days);
      setDays(cur => markInJournal(cur, found));
    } catch { /* not found: nothing is marked, and the import still never adds text twice */ }
    finally { setChecking(false); }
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
            else void startReview(s);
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
    try { void startReview(await transferApi.parse(file, isValidDate(defaultDate) ? defaultDate : undefined)); }
    catch (err) { setError(errorMessage(err, "That file couldn't be read.")); }
    finally { setBusy(false); }
  };

  const stopReading = () => {
    if (job.current) { job.current.stop = true; void transferApi.aiCancel(job.current.id).catch(() => undefined); job.current = null; }
    setStep({ kind: 'choose' });
  };

  // A change to a row's dates or text makes the server's earlier finding about it out of date.
  const change = (key: number, patch: Partial<ReviewDay>) => {
    const refound = ['content', 'date', 'end', 'precision', 'title'].some(k => k in patch);
    setDays(ds => ds.map(d => (d.key === key ? { ...d, ...patch, ...(refound ? { inJournal: false } : {}) } : d)));
  };

  const included = days.filter(d => d.include);
  const problems = useMemo(() => new Map(days.map(d => [d.key, rowProblem(d)] as const).filter(([, p]) => p)), [days]);
  const dups = useMemo(() => repeats(days), [days]);
  const current = check && check.days === days && check.conflict === conflict ? check.result : null;
  const actions = useMemo(() => actionsByRow(current?.days ?? []), [current]);
  const reasons = useMemo(() => new Map(days.map(d => [d.key, leftOutReason(d, dups)] as const)), [days, dups]);
  const toCheck = days.filter(d => d.note).length;
  const flaggedNotMonths = days.filter(d => d.note && d.precision !== 'month').length;
  const emptyIncluded = days.filter(d => d.include && isEmptyRow(d)).length;
  const leftOut = days.length - included.length;
  const leftOutBy = (r: LeftOutReason) => days.filter(d => !d.include && reasons.get(d.key) === r).length;
  const bulk = (f: (ds: ReviewDay[]) => ReviewDay[]) => setDays(f);
  const tagAll = async () => {
    const tag = await promptDialog('Add a tag to every entry being imported', { placeholder: 'e.g. old diary' });
    if (tag?.trim()) bulk(ds => tagIncluded(ds, tag));
  };
  const shown = show === 'in' ? included : show === 'out' ? days.filter(d => !d.include) : show === 'check' ? days.filter(d => d.note) : days;
  const noun = (n: number) => (n === 1 ? 'entry' : 'entries');
  const months = useMemo(() => monthNames(), []);

  // What importing would do, worked out again (a dry run) a moment after each change.
  useEffect(() => {
    if (step.kind !== 'review' || included.length === 0 || problems.size > 0) return;
    let stale = false;
    const t = setTimeout(() => {
      setChecking(true);
      transferApi.import(toImportFile(days), conflict, true)
        .then(result => { if (!stale) setCheck({ days, conflict, result }); })
        .catch(() => undefined)
        .finally(() => { if (!stale) setChecking(false); });
    }, 500);
    return () => { stale = true; clearTimeout(t); };
  }, [days, conflict, step.kind]); // eslint-disable-line react-hooks/exhaustive-deps -- included/problems follow from days

  const doImport = async () => {
    if (problems.size > 0) { setError('Fix or leave out the entries marked below first.'); return; }
    setBusy(true); setError(undefined);
    try {
      const preview = current ?? await transferApi.import(toImportFile(days), conflict, true);
      if (conflict === 'replace' && preview.replaced > 0 && !(await confirmDialog(
        `Replace the text of ${plural(preview.replaced, 'entry', 'entries')} already in your journal?\n\nThe current text is kept in each entry's earlier versions.`,
        { confirmLabel: 'Replace', danger: true }))) return;
      const result = await transferApi.import(toImportFile(days, undefined, templates), conflict, false);
      if (result.templates) templateStore.clear();
      void tagStore.refresh().catch(() => undefined);
      setDays([]);
      setStep({ kind: 'finished', result });
    } catch (err) {
      setError(errorMessage(err, "The import didn't work."));
    } finally { setBusy(false); }
  };

  const startOver = async () => {
    if (days.length && !(await confirmDialog('Start again? The changes you made here will be lost.', { confirmLabel: 'Start again' }))) return;
    setDays([]); setWarnings([]); setTemplates([]); setCheck(null); setFile(null); setError(undefined);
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
          <p>{plural(r.created, 'new entry', 'new entries')}, {r.appended} added to, {r.replaced} replaced, {r.skipped + r.unchanged} left as they were.{r.photos ? ` ${plural(r.photos, 'photo', 'photos')} added.` : ''}{r.voiceNotes ? ` ${plural(r.voiceNotes, 'voice note', 'voice notes')} added.` : ''}{r.templates ? ` ${plural(r.templates, 'template', 'templates')} added.` : ''}</p>
          <div className="row">
            <Link className="btn btn-primary" to="/">Open my journal</Link>
            <button type="button" className="btn" onClick={() => setStep({ kind: 'choose' })}>Import another file</button>
          </div>
        </section>
      </div>
    );
  }

  if (step.kind === 'photos') {
    return (
      <div className={styles.page}>
        <section className={`card ${styles.card}`} aria-live="polite">
          <h1>Getting photos ready…</h1>
          <p><span className="spinner" /> {step.total > 0 ? `Photo ${Math.min(step.done + 1, step.total)} of ${step.total}` : 'Starting'}. Large photos are made smaller.</p>
          {step.total > 0 && <progress className={styles.progress} max={step.total} value={step.done} />}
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
  const showButton = (value: Show, label: string, n: number) => (
    <button type="button" className={`${styles.showBtn} ${show === value ? styles.showOn : ''}`} aria-pressed={show === value} onClick={() => setShow(value)}>
      {label} <span className={styles.count}>{n.toLocaleString()}</span>
    </button>
  );
  const autoLeftOut = (['empty', 'repeat', 'inJournal'] as const).map(r => [r, leftOutBy(r)] as const).filter(([, n]) => n > 0);
  return (
    <div className={styles.page}>
      <datalist id={journalListId}>{allTags.filter(isJournal).map(j => <option key={j.id} value={j.name} />)}</datalist>
      <section className={`card ${styles.card}`}>
        <h1>Review before importing</h1>
        <p className={styles.lead}>
          {plural(days.length, 'entry', 'entries')} found{file ? ` in ${file.name}` : ''}. Check the dates and text, and fix anything that looks off. Nothing is saved until you choose Import.
        </p>
        <p className={styles.tally} role="status" aria-live="polite">
          <strong>{plural(included.length, 'entry', 'entries')} to import</strong>
          {leftOut > 0 && <> · {leftOut.toLocaleString()} left out</>}
          {checking && !current && <> · <span className="spinner" /> Checking against your journal…</>}
        </p>
        {autoLeftOut.length > 0 && (
          <p className={styles.autoNote}>
            {`Left out for you: ${autoLeftOut.map(([r, n]) => `${n.toLocaleString()} ${autoText[r](n === 1)}`).join(', ')}. Check “Include” on any you still want.`}
          </p>
        )}
        {toCheck > 0 && (
          <div className={`notice notice-warn ${styles.toCheck}`} role="status">
            <strong>{toCheck} {toCheck === 1 ? 'entry needs' : 'entries need'} a look.</strong> Their dates were missing, a season, or only part of a date.
            Pick a day, a range of days, a month or a year for each, then choose “Looks right”.
            <div className="row">
              {flaggedNotMonths > 0 && (
                <button type="button" className="btn btn-small" onClick={() => bulk(flaggedToMonths)}>Make {flaggedNotMonths === 1 ? 'it a month entry' : `all ${flaggedNotMonths} month entries`}</button>
              )}
              <button type="button" className="btn btn-small" onClick={() => { bulk(markAllChecked); if (show === 'check') setShow('all'); }}>Mark all as checked</button>
            </div>
          </div>
        )}
        {templates.length > 0 && <p className="hint">This file also has {plural(templates.length, 'writing template', 'writing templates')}: {templates.length === 1 ? 'it comes' : 'they come'} along (any with a name you already use is left out).</p>}
        {warnings.length > 0 && <ul className={`notice notice-warn ${styles.warnings}`}>{warnings.slice(0, 10).map((w, i) => <li key={i}>{w}</li>)}</ul>}
      </section>

      <section className={`card ${styles.card}`} aria-labelledby="imp-options">
        <h2 id="imp-options">When your journal already has an entry for the same date</h2>
        <p className={styles.lead}>Entries whose text is already in your journal are never added twice. For the others:</p>
        <div className={styles.choices} role="radiogroup" aria-labelledby="imp-options">
          {CONFLICTS.map(c => (
            <label key={c.value} className={styles.method}>
              <input type="radio" name="conflict" checked={conflict === c.value} onChange={() => setConflict(c.value)} />
              <span><strong>{c.label}{c.value === 'separate' ? ' (recommended)' : ''}</strong><small>{c.help}</small></span>
            </label>
          ))}
        </div>
      </section>

      <div className={styles.toolbar}>
        <div className={styles.show} role="group" aria-label="Show">
          {showButton('all', 'All', days.length)}
          {showButton('in', 'To import', included.length)}
          {showButton('out', 'Left out', leftOut)}
          {toCheck > 0 && showButton('check', 'Needs a look', toCheck)}
        </div>
        <div className="row">
          <button type="button" className="btn btn-small" onClick={() => setDays(ds => ds.map(d => ({ ...d, include: true })))}>Include all</button>
          <button type="button" className="btn btn-small" onClick={() => setDays(ds => ds.map(d => ({ ...d, include: false })))}>Leave all out</button>
          {emptyIncluded > 0 && <button type="button" className="btn btn-small" onClick={() => bulk(leaveOutEmpty)}>Leave out {emptyIncluded} empty</button>}
          <button type="button" className="btn btn-small" onClick={() => void tagAll()}><Icon name="tag" size={16} /> Tag everything</button>
        </div>
      </div>

      {shown.length === 0 && <p className={`muted ${styles.none}`}>Nothing to show here.</p>}
      <ol className={styles.days}>
        {shown.map(d => {
          const problem = problems.get(d.key);
          const action = d.include ? actions.get(d.key) : undefined;
          const reason = reasons.get(d.key);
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
                {!d.include && reason && <span className={`${styles.action} ${styles.reason}`}>{reasonText[reason]}</span>}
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
                  <div className={styles.preview}>{d.content.trim() ? <MarkdownView markdown={d.content} blurred={d.blurred} /> : <p className="muted">No text.</p>}</div>
                  {!!d.photos?.length && (
                    <ul className={styles.photos} aria-label="Photos">
                      {d.photos.map((p, i) => (
                        <li key={i}>
                          <img src={p.thumb ?? p.image} alt={`Photo ${i + 1}`} />
                          <button type="button" className={styles.photoRemove} aria-label={`Leave out photo ${i + 1}`}
                            onClick={() => change(d.key, { photos: d.photos!.filter((_, j) => j !== i) })}>
                            <Icon name="close" size={12} />
                          </button>
                        </li>
                      ))}
                    </ul>
                  )}
                  <button type="button" className="btn btn-small btn-ghost" onClick={() => setEditing(d.key)}>Edit text</button>
                </>
              )}
              {problem && <p className="error-text" role="alert">{problem}</p>}
            </li>
          );
        })}
      </ol>

      <section className={`card ${styles.card} ${styles.footer}`}>
        {current && included.length > 0 && (
          <p aria-live="polite">
            Importing adds <b>{plural(current.created, 'new entry', 'new entries')}</b>
            {current.appended > 0 && <>, adds to <b>{current.appended}</b></>}
            {current.replaced > 0 && <>, replaces <b>{current.replaced}</b></>}
            {current.skipped + current.unchanged > 0 && <> and leaves <b>{current.skipped + current.unchanged}</b> as {current.skipped + current.unchanged === 1 ? 'it is' : 'they are'}</>}.
          </p>
        )}
        {problems.size > 0 && <p className="error-text">Fix or leave out the {plural(problems.size, 'entry', 'entries')} marked below to import.</p>}
        {error && <p className="error-text" role="alert">{error}</p>}
        <div className="row">
          <button type="button" className="btn btn-primary" disabled={busy || included.length === 0 || problems.size > 0} onClick={() => void doImport()}>
            {busy ? 'Working…' : `Import ${included.length.toLocaleString()} ${noun(included.length)}`}
          </button>
          <button type="button" className="btn btn-ghost" disabled={busy} onClick={() => void startOver()}>Start again</button>
        </div>
      </section>
    </div>
  );
}
