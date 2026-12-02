import { useRef, useState } from 'react';
import { transferApi, type ExportFormat } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { ImportResult } from '../../api/types';
import { downloadBlob } from '../../utils/download';
import { alertDialog, confirmDialog } from '../../utils/dialogs';
import { isValidDate, shortDate } from '../../utils/dates';
import { tagStore } from '../../utils/tagStore';
import styles from './Settings.module.css';

const formats: { id: ExportFormat; label: string; help: string }[] = [
  { id: 'docx', label: 'Word (.docx)', help: 'One document, a heading per day. Opens in Word, Pages, Google Docs.' },
  { id: 'md', label: 'Markdown (.md)', help: 'One text file with formatting kept. Opens in any notes app.' },
  { id: 'zip', label: 'Markdown, a file per day (.zip)', help: 'Works with Obsidian and other notes apps.' },
  { id: 'txt', label: 'Plain text (.txt)', help: 'No formatting. Opens anywhere.' },
  { id: 'json', label: 'Complete backup (.json)', help: 'Everything, including tags and dates written. Best for moving to another server.' },
];

const actionText: Record<string, string> = {
  create: 'New day', append: 'Added to the end', replace: 'Replaced', skip: 'Skipped (already written)', unchanged: 'Already the same',
};

export default function TransferSection() {
  const [format, setFormat] = useState<ExportFormat>('docx');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [tags, setTags] = useState(true);
  const [summaries, setSummaries] = useState(false);
  const [exporting, setExporting] = useState(false);

  const [file, setFile] = useState<File | null>(null);
  const [conflict, setConflict] = useState<'append' | 'replace' | 'skip'>('append');
  const [defaultDate, setDefaultDate] = useState('');
  const [preview, setPreview] = useState<ImportResult | null>(null);
  const [importing, setImporting] = useState(false);
  const [importError, setImportError] = useState<string>();
  const fileRef = useRef<HTMLInputElement>(null);

  const doExport = async () => {
    setExporting(true);
    try {
      const { blob, fileName } = await transferApi.export({ format, from, to, tags, summaries });
      downloadBlob(blob, fileName);
    } catch (err) {
      let msg = errorMessage(err, "The export couldn't be made.");
      const data = (err as { response?: { data?: unknown } })?.response?.data;
      if (data instanceof Blob) { try { msg = JSON.parse(await data.text()).message ?? msg; } catch { /* not JSON */ } }
      await alertDialog(msg);
    } finally { setExporting(false); }
  };

  const run = async (dryRun: boolean) => {
    if (!file) return;
    if (!dryRun && conflict === 'replace' && preview && preview.replaced > 0
      && !(await confirmDialog(`Replace what's written on ${preview.replaced} ${preview.replaced === 1 ? 'day' : 'days'}?\n\nThe current text is kept in each day's earlier versions.`, { confirmLabel: 'Replace', danger: true }))) return;
    setImporting(true); setImportError(undefined);
    try {
      const r = await transferApi.import(file, conflict, dryRun, isValidDate(defaultDate) ? defaultDate : undefined);
      if (dryRun) setPreview(r);
      else {
        setPreview(null); setFile(null);
        if (fileRef.current) fileRef.current.value = '';
        void tagStore.refresh().catch(() => undefined);
        await alertDialog(`Imported: ${r.created} new ${r.created === 1 ? 'day' : 'days'}, ${r.appended} added to, ${r.replaced} replaced, ${r.skipped + r.unchanged} left as they were.`, { title: 'Import finished' });
      }
    } catch (err) {
      setPreview(null);
      setImportError(errorMessage(err, "That file couldn't be imported."));
    } finally { setImporting(false); }
  };

  return (
    <section id="transfer" className={`card ${styles.section}`}>
      <h2>Import & export</h2>
      <p className={styles.lead}>Your journal is yours. Download it any time, or bring in writing from elsewhere.</p>

      <h3>Export</h3>
      <div className="field">
        <label className="label" htmlFor="fmt">Format</label>
        <select id="fmt" className="select" value={format} onChange={e => setFormat(e.target.value as ExportFormat)}>
          {formats.map(f => <option key={f.id} value={f.id}>{f.label}</option>)}
        </select>
        <p className="hint">{formats.find(f => f.id === format)?.help}</p>
      </div>
      <div className={styles.grid}>
        <div><label className="label" htmlFor="ex-from">From (optional)</label><input id="ex-from" type="date" className="input" value={from} max={to || undefined} onChange={e => setFrom(e.target.value)} /></div>
        <div><label className="label" htmlFor="ex-to">To (optional)</label><input id="ex-to" type="date" className="input" value={to} min={from || undefined} onChange={e => setTo(e.target.value)} /></div>
      </div>
      <label className="check"><input type="checkbox" checked={tags} onChange={e => setTags(e.target.checked)} /><span>Include tags</span></label>
      <label className="check"><input type="checkbox" checked={summaries} onChange={e => setSummaries(e.target.checked)} /><span>Include AI summaries</span></label>
      <p className="hint">Exported files are not encrypted. Keep them somewhere safe.</p>
      <button type="button" className="btn btn-primary" style={{ marginTop: 10 }} disabled={exporting} onClick={() => void doExport()}>{exporting ? 'Preparing…' : 'Download'}</button>

      <h3>Import</h3>
      <p className="hint" style={{ marginTop: 0 }}>Word (.docx), Markdown (.md), text (.txt), a .zip of Markdown files, or a Journal backup (.json). Days are found from date headings like “Monday, June 1, 2026” or “2026-06-01”, from YAML front matter, or from file names.</p>
      <div className="field" style={{ marginTop: 10 }}>
        <label className="label" htmlFor="imp-file">File</label>
        <input id="imp-file" ref={fileRef} type="file" className="input" accept=".docx,.md,.markdown,.txt,.zip,.json,text/markdown,text/plain"
          onChange={e => { setFile(e.target.files?.[0] ?? null); setPreview(null); setImportError(undefined); }} />
      </div>
      <div className={styles.grid}>
        <div>
          <label className="label" htmlFor="imp-mode">When a day already has writing</label>
          <select id="imp-mode" className="select" value={conflict} onChange={e => { setConflict(e.target.value as typeof conflict); setPreview(null); }}>
            <option value="append">Add the imported text to the end</option>
            <option value="skip">Keep what's there, skip it</option>
            <option value="replace">Replace with the imported text</option>
          </select>
        </div>
        <div>
          <label className="label" htmlFor="imp-date">Day for text without a date</label>
          <input id="imp-date" type="date" className="input" value={defaultDate} onChange={e => { setDefaultDate(e.target.value); setPreview(null); }} />
        </div>
      </div>
      {importError && <p className="error-text" role="alert">{importError}</p>}
      <div className="row" style={{ marginTop: 12 }}>
        <button type="button" className="btn" disabled={!file || importing} onClick={() => void run(true)}>{importing && !preview ? 'Reading…' : 'Preview'}</button>
        {preview && <button type="button" className="btn btn-primary" disabled={importing} onClick={() => void run(false)}>{importing ? 'Importing…' : `Import ${preview.days.length} ${preview.days.length === 1 ? 'day' : 'days'}`}</button>}
      </div>
      {preview && (
        <div aria-live="polite">
          <p style={{ marginBottom: 0 }}>
            Nothing has changed yet. Importing would make <b>{preview.created}</b> new, add to <b>{preview.appended}</b>, replace <b>{preview.replaced}</b> and leave <b>{preview.skipped + preview.unchanged}</b> as they are.
          </p>
          {preview.warnings.length > 0 && <ul className="hint">{preview.warnings.slice(0, 8).map((w, i) => <li key={i}>{w}</li>)}</ul>}
          <div className={styles.tableWrap}>
            <table className={styles.table}>
              <thead><tr><th>Day</th><th>What happens</th><th>Words</th><th>Starts with</th></tr></thead>
              <tbody>
                {preview.days.map(d => (
                  <tr key={d.date}><td style={{ whiteSpace: 'nowrap' }}>{shortDate(d.date)}</td><td>{actionText[d.action] ?? d.action}</td><td>{d.words}</td><td className="muted">{d.preview}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </section>
  );
}
