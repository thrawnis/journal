import { useEffect, useId, useState, useSyncExternalStore, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { journalsApi, remindersApi, tagsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { JournalColor, ReminderStatus, TagSummary } from '../../api/types';
import { privateJournals } from '../../utils/privateJournals';
import { tagStore } from '../../utils/tagStore';
import { alertDialog, confirmDialog, promptDialog } from '../../utils/dialogs';
import { fold } from '../../utils/wildcard';
import { normalizeTag } from '../../utils/tags';
import { JOURNAL_COLORS, isJournal, journalColor, nextColor, validColor } from '../../utils/journals';
import { useUnsavedChanges } from '../../hooks/useUnsavedChanges';
import Icon from '../../components/Icon';
import styles from './Settings.module.css';

/** How often a journal can remind; null is off. */
const REMINDER_CHOICES = [null, 3, 7, 14, 30] as const;

/**
 * Settings → Journals: make journals, choose their colors, rename, turn back into tags or delete;
 * and each journal's settings: the default journal, private journals, and reminders.
 */
export default function JournalsSection() {
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const journals = tags.filter(isJournal);
  const [name, setName] = useState('');
  const [color, setColor] = useState<JournalColor | null>(null);
  const [busy, setBusy] = useState(false);
  const id = useId();
  const [reminders, setReminders] = useState<ReminderStatus | null>(null);
  useEffect(() => {
    void tagStore.refresh().catch(() => undefined);
    remindersApi.get().then(setReminders).catch(() => undefined);
  }, []);
  const remindersOn = !!reminders?.emailVerified && reminders.enabled;
  useUnsavedChanges(!busy && name.trim() !== '');

  const chosen = color ?? nextColor(journals);

  const create = async (e: FormEvent) => {
    e.preventDefault();
    const n = normalizeTag(name);
    if (!n) return;
    const tag = tags.find(t => fold(t.name) === fold(n));
    if (tag && !isJournal(tag) && tag.count > 0
      && !(await confirmDialog(`You already have a tag called "${tag.name}". Make it a journal? Its ${tag.count} ${tag.count === 1 ? 'entry goes' : 'entries go'} into the journal.`, { confirmLabel: 'Make it a journal' }))) return;
    setBusy(true);
    try {
      await tagsApi.newJournal(n, chosen);
      setName(''); setColor(null);
      await tagStore.refresh();
    } catch (err) {
      await alertDialog(errorMessage(err, "The journal couldn't be made."));
    } finally { setBusy(false); }
  };

  const recolor = async (j: TagSummary, c: JournalColor) => {
    try { await tagsApi.setColor(j.id, c); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The color couldn't be changed.")); }
  };

  const rename = async (j: TagSummary) => {
    const next = await promptDialog('New name for this journal:', { defaultValue: j.name, title: 'Rename journal', confirmLabel: 'Rename' });
    const n = normalizeTag(next ?? '');
    if (!n || n === j.name) return;
    if (tags.some(t => t.id !== j.id && fold(t.name) === fold(n))) {
      await alertDialog(`There's already a tag or journal called "${n}". Choose another name.`);
      return;
    }
    try { await tagsApi.rename(j.id, n); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The journal couldn't be renamed.")); }
  };

  const toTag = async (j: TagSummary) => {
    if (!(await confirmDialog(`Turn "${j.name}" into a normal tag? Its entries keep it, as a tag, and its hashtags become plain text.`, { confirmLabel: 'Make it a tag' }))) return;
    try { await tagsApi.setKind(j.id, 'topic'); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The journal couldn't be changed.")); }
  };

  /** Runs a change to a journal's settings, then reloads the list. */
  const change = async (work: () => Promise<unknown>, failed: string) => {
    try { await work(); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, failed)); }
  };

  const setDefault = (j: TagSummary, on: boolean) =>
    change(() => journalsApi.setDefault(on ? j.id : null), "The default journal couldn't be changed.");

  const setPrivate = async (j: TagSummary, on: boolean) => {
    if (on && !(await confirmDialog(
      `Make "${j.name}" private?\n\nIts hashtags are taken out of the text (a private journal holds whole entries), and its entries are hidden from your journal, search, On this day and Ask until you choose "Show private" and confirm it's you. They're still in your exports while shown, and imports still find them.`,
      { confirmLabel: 'Make it private' }))) return;
    // Its entries would appear without a check: show private journals first.
    if (!on && privateJournals.hidden() && !(await privateJournals.show().catch(() => false))) return;
    await change(() => journalsApi.setPrivate(j.id, on), "That couldn't be changed.");
    void privateJournals.refresh().catch(() => undefined);
  };

  const setReminder = (j: TagSummary, days: number | null) =>
    change(() => journalsApi.setReminder(j.id, days), "The reminder couldn't be changed.");

  const remove = async (j: TagSummary) => {
    const entries = j.count === 1 ? 'Its 1 entry stays' : `Its ${j.count} entries stay`;
    if (!(await confirmDialog(`Delete the journal "${j.name}"?\n\n${j.count ? `${entries} in your journal, just not in this one. Its hashtags become plain text.` : 'It has no entries.'} The writing isn't touched.`))) return;
    try { await tagsApi.remove(j.id); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The journal couldn't be deleted.")); }
  };

  return (
    <section id="journals" className={`card ${styles.section}`}>
      <h2>Journals</h2>
      <p className={styles.lead}>
        Keep separate journals, like Travel or Work, side by side. The journal picker at the top of your journal shows one at a time.
      </p>
      {journals.length > 0 && (
        <p>
          Writing goes in a journal by its hashtag: put <strong>#{journals.find(j => !j.private)?.name ?? 'Work'}</strong> on a line of its own, and
          what's below it is in that journal, up to the next hashtag. Choosing a journal under an entry writes the hashtag for you. Do you have days with separate entries from before?{' '}
          <Link to="/combine">Combine them into one entry a day</Link>
        </p>
      )}
      {journals.length > 0 && (
        <p className="hint">
          New entries can start in a journal of your choice. A private journal has no hashtag: it's chosen under the entry, hides the whole entry, and stays hidden until you choose "Show private" and confirm it's you.
          {reminders && !remindersOn && <> To be reminded about a journal, turn on <Link to="/settings/reminders">email reminders</Link> first.</>}
        </p>
      )}
      {journals.length === 0 ? <p className="muted">No journals yet.</p> : (
        <ul className={styles.list}>
          {journals.map(j => (
            <li key={j.id}>
              <span className={styles.journalChip} style={{ background: journalColor(j.color) }}>{j.name}</span>
              <div className={styles.itemMain}>
                <Link to={`/?journal=${j.id}`}>{j.count} {j.count === 1 ? 'entry' : 'entries'}</Link>
              </div>
              <div className={styles.itemActions}>
              <button type="button" className="btn btn-small btn-ghost" onClick={() => void rename(j)}>Rename</button>
              <button type="button" className="btn btn-small btn-ghost" onClick={() => void toTag(j)}>Make a tag</button>
              <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} onClick={() => void remove(j)}>Delete</button>
              </div>
              <ColorPicker label={`Color of ${j.name}`} value={validColor(j.color)} onChange={c => void recolor(j, c)} />
              <div className={styles.journalOptions} role="group" aria-label={`Settings for ${j.name}`}>
                <label className={styles.journalOption} title={j.private ? "A private journal can't be the default" : undefined}>
                  <input type="checkbox" checked={!!j.isDefault} disabled={!!j.private} onChange={e => void setDefault(j, e.target.checked)} />
                  New entries go here
                </label>
                <label className={styles.journalOption}>
                  <input type="checkbox" checked={!!j.private} disabled={!!j.isDefault} onChange={e => void setPrivate(j, e.target.checked)} />
                  <Icon name="lock" size={14} /> Private
                </label>
                <label className={styles.journalOption}>
                  Remind me
                  <select className="select" value={j.reminderDays ?? ''} disabled={!remindersOn && !j.reminderDays}
                    onChange={e => void setReminder(j, e.target.value ? Number(e.target.value) : null)}>
                    {REMINDER_CHOICES.map(d => <option key={d ?? 'off'} value={d ?? ''}>{d ? `after ${d} days without writing` : 'never'}</option>)}
                    {j.reminderDays && !REMINDER_CHOICES.includes(j.reminderDays as 3) && <option value={j.reminderDays}>after {j.reminderDays} days without writing</option>}
                  </select>
                </label>
              </div>
            </li>
          ))}
        </ul>
      )}

      <h3>New journal</h3>
      <form className={styles.newJournal} onSubmit={e => void create(e)}>
        <div className="field">
          <label className="label" htmlFor={`${id}-name`}>Name</label>
          <input id={`${id}-name`} className="input" value={name} maxLength={100} placeholder="e.g. Travel"
            onChange={e => setName(e.target.value)} />
        </div>
        <ColorPicker label="Color" value={chosen} onChange={setColor} showLabel />
        <div><button type="submit" className="btn btn-primary" disabled={busy || !normalizeTag(name)}>Create journal</button></div>
      </form>
    </section>
  );
}

function ColorPicker({ label, value, onChange, showLabel }: { label: string; value: JournalColor; onChange: (c: JournalColor) => void; showLabel?: boolean }) {
  return (
    <fieldset className={styles.colors}>
      <legend className={showLabel ? 'label' : 'sr-only'}>{label}</legend>
      <div className={styles.swatches}>
        {JOURNAL_COLORS.map(c => (
          <label key={c.id} className={styles.swatch} style={{ background: journalColor(c.id) }} title={c.label}>
            <input type="radio" name={label} value={c.id} checked={value === c.id} onChange={() => onChange(c.id)} aria-label={c.label} />
          </label>
        ))}
      </div>
    </fieldset>
  );
}
