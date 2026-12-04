import { useState, type FormEvent } from 'react';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry } from '../api/types';
import { monthNames, validYear } from '../utils/period';
import Modal from './Modal';

/**
 * Picks a month or a year (and a title) for an entry without an exact day:
 * creates a new one, or moves and retitles an existing one.
 */
export default function PeriodDialog({ entry, defaultYear, onClose, onSaved }: {
  /** The entry to change; a new one is made when absent. */
  entry?: Entry;
  defaultYear: number;
  onClose: () => void;
  onSaved: (e: Entry) => void;
}) {
  const [kind, setKind] = useState<'month' | 'year'>(entry?.precision === 'year' ? 'year' : entry ? 'month' : 'year');
  const [year, setYear] = useState(entry ? entry.date.slice(0, 4) : String(defaultYear));
  const [month, setMonth] = useState(entry ? Number(entry.date.slice(5, 7)) : 1);
  const [title, setTitle] = useState(entry?.title ?? '');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const months = monthNames();

  const submit = async (ev: FormEvent) => {
    ev.preventDefault();
    if (!validYear(year)) { setError('Enter a year between 1800 and 2299.'); return; }
    const period = kind === 'year' ? year : `${year}-${String(month).padStart(2, '0')}`;
    setBusy(true); setError(undefined);
    try {
      onSaved(entry ? await entriesApi.setPeriod(entry.id, period, title) : await entriesApi.create(period, title));
    } catch (err) {
      setError(errorMessage(err, entry ? "The entry couldn't be changed." : "The entry couldn't be made."));
      setBusy(false);
    }
  };

  return (
    <Modal title={entry ? 'Date and title' : 'New entry without an exact day'} onClose={onClose}
      footer={<>
        <button type="button" className="btn" onClick={onClose}>Cancel</button>
        <button type="submit" form="period-form" className="btn btn-primary" disabled={busy}>{entry ? 'Save' : 'Create'}</button>
      </>}>
      <form id="period-form" onSubmit={e => void submit(e)}>
        {!entry && <p className="hint" style={{ marginTop: 0 }}>For memories and notes you can only place in a month or a year. You can have as many as you like.</p>}
        <fieldset className="field" style={{ border: 0, padding: 0, margin: '0 0 12px' }}>
          <legend className="label">When</legend>
          <div className="row">
            <label className="check" style={{ margin: 0 }}><input type="radio" name="kind" checked={kind === 'month'} onChange={() => setKind('month')} /><span>A month</span></label>
            <label className="check" style={{ margin: 0 }}><input type="radio" name="kind" checked={kind === 'year'} onChange={() => setKind('year')} /><span>A year</span></label>
          </div>
        </fieldset>
        <div className="row" style={{ alignItems: 'flex-end' }}>
          {kind === 'month' && (
            <div className="field">
              <label className="label" htmlFor="pd-month">Month</label>
              <select id="pd-month" className="select" value={month} onChange={e => setMonth(Number(e.target.value))}>
                {months.map((m, i) => <option key={m} value={i + 1}>{m}</option>)}
              </select>
            </div>
          )}
          <div className="field">
            <label className="label" htmlFor="pd-year">Year</label>
            <input id="pd-year" className="input" inputMode="numeric" maxLength={4} style={{ maxWidth: 120 }} value={year}
              onChange={e => setYear(e.target.value.replace(/\D/g, ''))} />
          </div>
        </div>
        <div className="field">
          <label className="label" htmlFor="pd-title">Title (optional)</label>
          <input id="pd-title" className="input" maxLength={200} value={title} onChange={e => setTitle(e.target.value)} placeholder="Moving house" autoFocus={!entry} />
        </div>
        {error && <p className="error-text" role="alert">{error}</p>}
      </form>
    </Modal>
  );
}
