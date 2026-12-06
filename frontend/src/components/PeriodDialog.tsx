import { useState, type FormEvent } from 'react';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, Precision, TagSummary } from '../api/types';
import { isValidDate } from '../utils/dates';
import { MAX_YEAR, MIN_YEAR, monthNames, rangeEnd, validPeriod, validYear } from '../utils/period';
import Modal from './Modal';

const KINDS: { kind: Precision; label: string }[] = [
  { kind: 'day', label: 'A day' }, { kind: 'range', label: 'A range of days' }, { kind: 'month', label: 'A month' }, { kind: 'year', label: 'A year' },
];
const MIN_DATE = `${MIN_YEAR}-01-01`, MAX_DATE = `${MAX_YEAR}-12-31`;

/**
 * When an entry is for, and its title: a day, a range of days, a month or a year.
 * Creates a new entry, or moves and retitles an existing one. Days have no title.
 */
export default function PeriodDialog({ entry, defaultDate, kinds = ['day', 'range', 'month', 'year'], initialKind, journal, onClose, onSaved }: {
  /** The entry to change; a new one is made when absent. */
  entry?: Entry;
  /** yyyy-MM-dd: where a new entry starts (usually today). */
  defaultDate: string;
  /** What a new entry can be (an existing one can become any of them). */
  kinds?: Precision[];
  initialKind?: Precision;
  /** The journal being viewed: a new entry goes in it unless that's unticked. */
  journal?: TagSummary;
  onClose: () => void;
  onSaved: (e: Entry) => void;
}) {
  const start = entry?.date ?? defaultDate;
  const [kind, setKind] = useState<Precision>(entry?.precision ?? initialKind ?? kinds[0]);
  const [day, setDay] = useState(start);
  const [from, setFrom] = useState(start);
  const [to, setTo] = useState((entry && rangeEnd(entry)) ?? '');
  const [year, setYear] = useState(start.slice(0, 4));
  const [month, setMonth] = useState(Number(start.slice(5, 7)) || 1);
  const [title, setTitle] = useState(entry?.title ?? '');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [inJournal, setInJournal] = useState(true);
  const months = monthNames();
  const shown = entry ? KINDS : KINDS.filter(k => kinds.includes(k.kind));

  const submit = async (ev: FormEvent) => {
    ev.preventDefault();
    let period: string;
    if (kind === 'day') {
      if (!isValidDate(day) || !validYear(day.slice(0, 4))) { setError('Enter a date.'); return; }
      period = day;
    } else if (kind === 'range') {
      if (!isValidDate(from) || !isValidDate(to) || !validYear(from.slice(0, 4)) || !validYear(to.slice(0, 4))) { setError('Enter the first and the last day.'); return; }
      if (!validPeriod('range', from, to)) { setError('The last day must come after the first.'); return; }
      period = `${from}/${to}`;
    } else {
      if (!validYear(year)) { setError(`Enter a year between ${MIN_YEAR} and ${MAX_YEAR}.`); return; }
      period = kind === 'year' ? year : `${year}-${String(month).padStart(2, '0')}`;
    }
    const t = kind === 'day' ? '' : title;
    setBusy(true); setError(undefined);
    try {
      if (entry) { onSaved(await entriesApi.setPeriod(entry.id, period, t)); return; }
      const made = await entriesApi.create(period, t);
      // Put in the journal being viewed; the entry is kept even if that fails.
      onSaved(journal && inJournal ? await entriesApi.setTags(made.id, [journal.name]).catch(() => made) : made);
    } catch (err) {
      setError(errorMessage(err, entry ? "The entry couldn't be changed." : "The entry couldn't be made."));
      setBusy(false);
    }
  };

  return (
    <Modal title={entry ? 'Date and title' : 'New entry'} onClose={onClose}
      footer={<>
        <button type="button" className="btn" onClick={onClose}>Cancel</button>
        <button type="submit" form="period-form" className="btn btn-primary" disabled={busy}>{entry ? 'Save' : 'Create'}</button>
      </>}>
      <form id="period-form" onSubmit={e => void submit(e)}>
        {!entry && <p className="hint" style={{ marginTop: 0 }}>A day can have as many entries as you like, and so can a range, a month or a year. Each stays separate.</p>}
        {shown.length > 1 && (
          <fieldset className="field" style={{ border: 0, padding: 0, margin: '0 0 12px' }}>
            <legend className="label">For</legend>
            <div className="row">
              {shown.map(k => (
                <label key={k.kind} className="check" style={{ margin: 0 }}>
                  <input type="radio" name="kind" checked={kind === k.kind} onChange={() => { setKind(k.kind); setError(undefined); }} /><span>{k.label}</span>
                </label>
              ))}
            </div>
          </fieldset>
        )}
        <div className="row" style={{ alignItems: 'flex-end' }}>
          {kind === 'day' && (
            <div className="field">
              <label className="label" htmlFor="pd-day">Date</label>
              <input id="pd-day" type="date" className="input" min={MIN_DATE} max={MAX_DATE} value={day} onChange={e => setDay(e.target.value)} required />
            </div>
          )}
          {kind === 'range' && <>
            <div className="field">
              <label className="label" htmlFor="pd-from">First day</label>
              <input id="pd-from" type="date" className="input" min={MIN_DATE} max={MAX_DATE} value={from} onChange={e => setFrom(e.target.value)} required />
            </div>
            <div className="field">
              <label className="label" htmlFor="pd-to">Last day</label>
              <input id="pd-to" type="date" className="input" min={MIN_DATE} max={MAX_DATE} value={to} onChange={e => setTo(e.target.value)} required />
            </div>
          </>}
          {kind === 'month' && (
            <div className="field">
              <label className="label" htmlFor="pd-month">Month</label>
              <select id="pd-month" className="select" value={month} onChange={e => setMonth(Number(e.target.value))}>
                {months.map((m, i) => <option key={m} value={i + 1}>{m}</option>)}
              </select>
            </div>
          )}
          {(kind === 'month' || kind === 'year') && (
            <div className="field">
              <label className="label" htmlFor="pd-year">Year</label>
              <input id="pd-year" className="input" inputMode="numeric" maxLength={4} style={{ maxWidth: 120 }} value={year}
                onChange={e => setYear(e.target.value.replace(/\D/g, ''))} />
            </div>
          )}
        </div>
        {kind !== 'day' && (
          <div className="field">
            <label className="label" htmlFor="pd-title">Title (optional)</label>
            <input id="pd-title" className="input" maxLength={200} value={title} onChange={e => setTitle(e.target.value)}
              placeholder={kind === 'range' ? 'A week by the sea' : 'Moving house'} />
          </div>
        )}
        {!entry && journal && (
          <label className="check">
            <input type="checkbox" checked={inJournal} onChange={e => setInJournal(e.target.checked)} />
            <span>Put it in the <strong>{journal.name}</strong> journal</span>
          </label>
        )}
        {entry && entry.precision !== 'day' && kind === 'day' && entry.title && <p className="hint">Days have no title, so “{entry.title}” is dropped.</p>}
        {error && <p className="error-text" role="alert">{error}</p>}
      </form>
    </Modal>
  );
}
