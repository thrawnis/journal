import { useEffect, useMemo, useRef, useState } from 'react';
import { tagsApi, transferApi } from '../api/journal';
import { hashJournals, journalPart } from '../utils/sections';
import { errorMessage } from '../api/client';
import type { TagSummary } from '../api/types';
import { usePageTitle } from '../hooks/usePageTitle';
import { revealBlurred, useBlurShown } from '../utils/blur';
import { bookDates, bookEntries, bookYears, DEFAULT_BOOK, entryHeading, readBookExport, type BookEntry, type BookOptions } from '../utils/book';
import { isJournal, journalColor } from '../utils/journals';
import { renderMarkdown } from '../utils/markdown';
import { moodLabel } from '../utils/mood';
import { markForPrint } from '../utils/printBook';
import Icon from '../components/Icon';
import styles from './Book.module.css';

/**
 * A printable book of the journal: choose the dates (and a journal), see it laid out like a book, then print it or save it
 * as a PDF from the browser's print window. It's read from the JSON export into memory only; nothing is stored.
 */
export default function Book() {
  usePageTitle('Journal');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [journal, setJournal] = useState<number | ''>('');
  const [journals, setJournals] = useState<TagSummary[]>([]);
  const [opts, setOpts] = useState<BookOptions>(DEFAULT_BOOK);
  const [entries, setEntries] = useState<BookEntry[] | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string>();
  const shown = useBlurShown();
  const leaveOutBlurred = opts.leaveOutBlurred || !shown;   // blurred writing only while it's been shown
  const bookRef = useRef<HTMLDivElement>(null);

  useEffect(() => { tagsApi.list().then(t => setJournals(t.filter(isJournal))).catch(() => undefined); }, []);

  const set = <K extends keyof BookOptions>(k: K, v: BookOptions[K]) => setOpts(o => ({ ...o, [k]: v }));

  const make = async () => {
    setLoading(true); setError(undefined);
    try {
      const { blob } = await transferApi.export({ format: 'json', from, to, tags: true, summaries: true, journal: journal === '' ? undefined : journal });
      const list = readBookExport(JSON.parse(await blob.text()));
      const name = journals.find(j => j.id === journal)?.name;
      // One journal's book has only that journal's part of entries divided by hashtags.
      const known = hashJournals(journals);
      setEntries(name ? list.map(e => ({ ...e, content: journalPart(e.content, known, name, false) ?? journalPart(e.content, known, name, true) ?? e.content })) : list);
      setOpts(o => ({ ...o, title: o.title === DEFAULT_BOOK.title && name ? name : o.title }));
    } catch (err) {
      setError(errorMessage(err, "The book couldn't be made."));
    } finally { setLoading(false); }
  };

  const chosen = useMemo(() => (entries ? bookEntries(entries, { leaveOutBlurred, photos: opts.photos }) : []), [entries, leaveOutBlurred, opts.photos]);
  const years = useMemo(() => bookYears(chosen), [chosen]);
  const subtitle = opts.subtitle.trim() || bookDates(chosen);

  useEffect(() => (entries && bookRef.current ? markForPrint(bookRef.current) : undefined), [entries]);

  const showBlurred = async (include: boolean) => {
    if (include && !shown && !(await revealBlurred())) return;
    set('leaveOutBlurred', !include);
  };

  return (
    <div className={styles.page}>
      <div className={styles.controls}>
        <h1><Icon name="book" /> Printable book</h1>
        <p className="muted">Lay out your journal like a book, then print it or save it as a PDF. Nothing is kept: close this page and it's gone.</p>
        <section className={`card ${styles.card}`} aria-label="What's in the book">
          <div className={styles.grid}>
            <div><label className="label" htmlFor="bk-from">From</label><input id="bk-from" type="date" className="input" value={from} max={to || undefined} onChange={e => setFrom(e.target.value)} /></div>
            <div><label className="label" htmlFor="bk-to">To</label><input id="bk-to" type="date" className="input" value={to} min={from || undefined} onChange={e => setTo(e.target.value)} /></div>
            {journals.length > 0 && (
              <div>
                <label className="label" htmlFor="bk-journal">Journal</label>
                <select id="bk-journal" className="select" value={journal} onChange={e => setJournal(e.target.value === '' ? '' : Number(e.target.value))}>
                  <option value="">Everything</option>
                  {journals.map(j => <option key={j.id} value={j.id}>{j.name}</option>)}
                </select>
              </div>
            )}
          </div>
          <p className="hint">Leave the dates empty for all of it. Private journals are included only while you've chosen to show them.</p>
          <button type="button" className="btn btn-primary" disabled={loading} onClick={() => void make()}>
            {loading ? 'Making the book…' : entries ? 'Make it again' : 'Make the book'}
          </button>
          {error && <p className="error-text" role="alert">{error}</p>}
        </section>

        {entries && (
          <section className={`card ${styles.card}`} aria-label="How it looks">
            <div className={styles.grid}>
              <div><label className="label" htmlFor="bk-title">Title</label><input id="bk-title" className="input" maxLength={120} value={opts.title} onChange={e => set('title', e.target.value)} /></div>
              <div><label className="label" htmlFor="bk-sub">Subtitle</label><input id="bk-sub" className="input" maxLength={160} placeholder={bookDates(chosen)} value={opts.subtitle} onChange={e => set('subtitle', e.target.value)} /></div>
              <div>
                <label className="label" htmlFor="bk-page">New page for each</label>
                <select id="bk-page" className="select" value={opts.newPage} onChange={e => set('newPage', e.target.value as BookOptions['newPage'])}>
                  <option value="year">Year</option><option value="month">Month</option><option value="entry">Entry</option>
                </select>
              </div>
              <div>
                <label className="label" htmlFor="bk-size">Text size</label>
                <select id="bk-size" className="select" value={opts.size} onChange={e => set('size', e.target.value as BookOptions['size'])}>
                  <option value="small">Small</option><option value="medium">Medium</option><option value="large">Large</option>
                </select>
              </div>
            </div>
            <div className={styles.checks}>
              <label className="check"><input type="checkbox" checked={opts.photos} onChange={e => set('photos', e.target.checked)} /><span>Photos</span></label>
              <label className="check"><input type="checkbox" checked={opts.tags} onChange={e => set('tags', e.target.checked)} /><span>Tags and journals</span></label>
              <label className="check"><input type="checkbox" checked={opts.summaries} onChange={e => set('summaries', e.target.checked)} /><span>AI summaries</span></label>
              <label className="check"><input type="checkbox" checked={opts.ratings} onChange={e => set('ratings', e.target.checked)} /><span>Day ratings</span></label>
              <label className="check"><input type="checkbox" checked={!leaveOutBlurred} onChange={e => void showBlurred(e.target.checked)} /><span>Blurred writing</span></label>
            </div>
            <div className={styles.printRow}>
              <button type="button" className="btn btn-primary" disabled={chosen.length === 0} onClick={() => window.print()}><Icon name="print" /> Print or save as PDF</button>
              <span className="hint">{chosen.length.toLocaleString()} {chosen.length === 1 ? 'entry' : 'entries'}. In the print window, choose "Save as PDF" as the printer for a file.</span>
            </div>
          </section>
        )}
      </div>

      {entries && chosen.length === 0 && <p className="muted" role="status">Nothing to print in those dates.</p>}
      {entries && (
        <div ref={bookRef} className={styles.book} data-size={opts.size} data-new-page={opts.newPage} hidden={chosen.length === 0} aria-label="The book">
          <div className={styles.titlePage}>
            <h1 className={styles.bookTitle}>{opts.title.trim() || DEFAULT_BOOK.title}</h1>
            {subtitle && <p className={styles.subtitle}>{subtitle}</p>}
          </div>
          {years.length > 1 || (years[0]?.months.length ?? 0) > 1 ? (
            <nav className={styles.contents} aria-label="Contents">
              <h2>Contents</h2>
              <ol>
                {years.map(y => (
                  <li key={y.year}>
                    <span className={styles.contentsYear}>{y.year}</span>
                    <span className={styles.contentsMonths}>{y.months.map(m => m.label.replace(/\s*\d{4}$/, '')).join(' · ')}</span>
                  </li>
                ))}
              </ol>
            </nav>
          ) : null}
          {years.map(y => (
            <section key={y.year} className={styles.year}>
              <h2 className={styles.yearHead}>{y.year}</h2>
              {y.entries.map(e => <BookEntryView key={e.key} e={e} o={opts} />)}
              {y.months.map(m => (
                <section key={m.key} className={styles.month}>
                  <h3 className={styles.monthHead}>{m.label}</h3>
                  {m.entries.map(e => <BookEntryView key={e.key} e={e} o={opts} />)}
                </section>
              ))}
            </section>
          ))}
        </div>
      )}
    </div>
  );
}

function BookEntryView({ e, o }: { e: BookEntry; o: BookOptions }) {
  const html = useMemo(() => renderMarkdown(e.content, { journals: e.journals }), [e.content, e.journals]);
  const extras = [
    o.ratings && e.mood ? `Day: ${moodLabel(e.mood)}` : null,
    e.starred ? '★' : null,
  ].filter(Boolean);
  return (
    <article className={styles.entry}>
      <h4 className={styles.entryHead}>{entryHeading(e)}{extras.length > 0 && <span className={styles.extras}> {extras.join(' · ')}</span>}</h4>
      {o.summaries && e.summary && <p className={styles.summary}>{e.summary}</p>}
      {e.content.trim() && <div className={`prose ${styles.text}`} dangerouslySetInnerHTML={{ __html: html }} />}
      {e.photos.length > 0 && (
        <div className={styles.photos} data-count={Math.min(e.photos.length, 3)}>
          {e.photos.map((src, i) => <img key={i} src={src} alt="" />)}
        </div>
      )}
      {o.tags && (e.journals.length > 0 || e.tags.length > 0) && (
        <p className={styles.tags}>
          {e.journals.map(j => <span key={j.name} className={styles.journal} style={{ ['--jc' as string]: journalColor(j.color) }}>{j.name}</span>)}
          {e.tags.map(t => <span key={t}>#{t}</span>)}
        </p>
      )}
    </article>
  );
}
