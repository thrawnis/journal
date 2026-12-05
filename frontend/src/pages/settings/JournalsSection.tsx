import { useEffect, useId, useState, useSyncExternalStore, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { tagsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { JournalColor, TagSummary } from '../../api/types';
import { tagStore } from '../../utils/tagStore';
import { alertDialog, confirmDialog, promptDialog } from '../../utils/dialogs';
import { fold } from '../../utils/wildcard';
import { normalizeTag } from '../../utils/tags';
import { JOURNAL_COLORS, isJournal, journalColor, nextColor, validColor } from '../../utils/journals';
import { useUnsavedChanges } from '../../hooks/useUnsavedChanges';
import styles from './Settings.module.css';

/** Settings → Journals: make journals, choose their colours, rename, turn back into tags or delete. */
export default function JournalsSection() {
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const journals = tags.filter(isJournal);
  const [name, setName] = useState('');
  const [color, setColor] = useState<JournalColor | null>(null);
  const [busy, setBusy] = useState(false);
  const id = useId();
  useEffect(() => { void tagStore.refresh().catch(() => undefined); }, []);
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
    catch (err) { await alertDialog(errorMessage(err, "The colour couldn't be changed.")); }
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
    if (!(await confirmDialog(`Turn "${j.name}" into a normal tag? Its entries keep it, as a tag.`, { confirmLabel: 'Make it a tag' }))) return;
    try { await tagsApi.setKind(j.id, 'topic'); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The journal couldn't be changed.")); }
  };

  const remove = async (j: TagSummary) => {
    const entries = j.count === 1 ? 'Its 1 entry stays' : `Its ${j.count} entries stay`;
    if (!(await confirmDialog(`Delete the journal "${j.name}"?\n\n${j.count ? `${entries} in your journal, just not in this one.` : 'It has no entries.'} The writing isn't touched.`))) return;
    try { await tagsApi.remove(j.id); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The journal couldn't be deleted.")); }
  };

  return (
    <section id="journals" className={`card ${styles.section}`}>
      <h2>Journals</h2>
      <p className={styles.lead}>
        Keep separate journals, like Travel or Work, side by side. An entry can be in none, one or several of them:
        choose them under the entry, next to its tags. The journal picker at the top of your journal shows one at a time.
      </p>
      {journals.length === 0 ? <p className="muted">No journals yet.</p> : (
        <ul className={styles.list}>
          {journals.map(j => (
            <li key={j.id}>
              <span className={styles.journalChip} style={{ background: journalColor(j.color) }}>{j.name}</span>
              <div className={styles.itemMain}>
                <Link to={`/?journal=${j.id}`}>{j.count} {j.count === 1 ? 'entry' : 'entries'}</Link>
              </div>
              <ColorPicker label={`Colour of ${j.name}`} value={validColor(j.color)} onChange={c => void recolor(j, c)} />
              <button type="button" className="btn btn-small btn-ghost" onClick={() => void rename(j)}>Rename</button>
              <button type="button" className="btn btn-small btn-ghost" onClick={() => void toTag(j)}>Make a tag</button>
              <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} onClick={() => void remove(j)}>Delete</button>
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
        <ColorPicker label="Colour" value={chosen} onChange={setColor} showLabel />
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
