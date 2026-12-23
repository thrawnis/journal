import { useState } from 'react';
import { Link } from 'react-router-dom';
import { transferApi, type ExportFormat } from '../../api/journal';
import { errorMessage } from '../../api/client';
import { downloadBlob } from '../../utils/download';
import { alertDialog } from '../../utils/dialogs';
import styles from './Settings.module.css';

const formats: { id: ExportFormat; label: string; help: string }[] = [
  { id: 'docx', label: 'Word (.docx)', help: 'One document, a heading per day. Opens in Word, Pages, Google Docs.' },
  { id: 'md', label: 'Markdown (.md)', help: 'One text file with formatting kept. Opens in any notes app.' },
  { id: 'zip', label: 'Markdown, a file per day (.zip)', help: 'Works with Obsidian and other notes apps.' },
  { id: 'txt', label: 'Plain text (.txt)', help: 'No formatting. Opens anywhere.' },
  { id: 'json', label: 'Complete backup (.json)', help: 'Everything, including tags and dates written. Best for moving to another server.' },
];

export default function TransferSection() {
  const [format, setFormat] = useState<ExportFormat>('docx');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [tags, setTags] = useState(true);
  const [summaries, setSummaries] = useState(true);
  const [exporting, setExporting] = useState(false);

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

  return (
    <>
      <section className={`card ${styles.section}`} aria-labelledby="export-h">
        <h2 id="export-h">Export</h2>
        <p className={styles.lead}>Your journal is yours. Download it any time, all of it or just some dates.</p>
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
        <p className="hint">Exported files are not encrypted. Keep them somewhere safe. Entries in private journals are included only while you've chosen "Show private".</p>
        <button type="button" className="btn btn-primary" style={{ marginTop: 10 }} disabled={exporting} onClick={() => void doExport()}>{exporting ? 'Preparing…' : 'Download'}</button>
      </section>

      <section className={`card ${styles.section}`} aria-labelledby="book-h">
        <h2 id="book-h">Printable book</h2>
        <p className={styles.lead}>Lay out a year, a trip or all of it like a book, with a title page, contents and photos, then print it or save it as a PDF.</p>
        <Link className="btn" to="/book">Make a book…</Link>
      </section>

      <section className={`card ${styles.section}`} aria-labelledby="import-h">
        <h2 id="import-h">Import</h2>
        <p className={styles.lead}>Bring in writing from Word, Markdown, text, a .zip of Markdown files or a Journal backup. Days are found from their date headings, or by the AI for a loosely structured document. You review every day before anything is saved, and templates show the structure imports read.</p>
        <Link className="btn" to="/import">Import a file…</Link>
      </section>
    </>
  );
}
