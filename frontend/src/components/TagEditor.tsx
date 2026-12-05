import { useId, useRef, useState, useSyncExternalStore, type KeyboardEvent } from 'react';
import { Link } from 'react-router-dom';
import { entriesApi, tagsApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, Tag } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { fold } from '../utils/wildcard';
import { alertDialog, promptDialog } from '../utils/dialogs';
import { isJournal, journalColor, journalsFirst, nextColor } from '../utils/journals';
import Icon from './Icon';
import { MAX_TAG_LENGTH, MAX_TAGS, mergeTagNames, normalizeTag } from '../utils/tags';
import styles from './TagEditor.module.css';

/** `date` is the entry's key: a day's date (the day is made if needed), or an entry id. */
export default function TagEditor({ date, tags, onChange }: { date: string; tags: Tag[]; onChange: (e: Entry) => void }) {
  const [adding, setAdding] = useState(false);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const all = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const listId = useId();
  const inputRef = useRef<HTMLInputElement>(null);

  const save = async (names: string[]) => {
    setBusy(true);
    try {
      onChange(await entriesApi.setTags(date, names));
      void tagStore.refresh().catch(() => undefined);
    } catch (err) {
      await alertDialog(errorMessage(err, "Tags couldn't be saved."));
    } finally { setBusy(false); }
  };

  const add = async () => {
    const parts = text.split(/[,\n]/).map(normalizeTag).filter(Boolean);
    setText('');
    if (!parts.length) return;
    const names = mergeTagNames(tags.map(t => t.name), parts);
    if (names.length !== tags.length) await save(names);
    inputRef.current?.focus();
  };

  const onKey = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); void add(); }
    else if (e.key === 'Escape') { setText(''); setAdding(false); }
    else if (e.key === 'Backspace' && !text && tags.length) { void save(tags.slice(0, -1).map(t => t.name)); }
  };

  const present = new Set(tags.map(t => fold(t.name)));
  const suggestions = all.filter(t => !isJournal(t) && !present.has(fold(t.name)));
  const journals = all.filter(isJournal);
  const otherJournals = journals.filter(j => !present.has(fold(j.name)));
  const sorted = journalsFirst(tags);

  /** Puts the entry in a journal: one chosen from the list, or a new one (named here). */
  const addJournal = async (choice: string) => {
    if (choice === 'new') {
      const name = normalizeTag((await promptDialog('Name the new journal', { placeholder: 'Journal name', confirmLabel: 'Create' })) ?? '');
      if (!name) return;
      setBusy(true);
      try {
        await tagsApi.newJournal(name, nextColor(journals));
      } catch (err) {
        setBusy(false);
        await alertDialog(errorMessage(err, "The journal couldn't be made."));
        return;
      }
      await save(mergeTagNames(tags.map(t => t.name), [name]));
      return;
    }
    const j = journals.find(x => String(x.id) === choice);
    if (j) await save(mergeTagNames(tags.map(t => t.name), [j.name]));
  };

  return (
    <div className={styles.tags} aria-label="Tags">
      {sorted.map(t => t.journal ? (
        <span key={t.id} className={`${styles.chip} ${styles.journal}`} style={{ background: journalColor(t.color) }}>
          <Link to={`/?journal=${t.id}`} className={styles.chipLink} title={`Journal: ${t.name}`}>{t.name}</Link>
          <button type="button" className={styles.remove} aria-label={`Take out of the ${t.name} journal`} disabled={busy}
            onClick={() => void save(tags.filter(x => x.id !== t.id).map(x => x.name))}>
            <Icon name="close" size={12} />
          </button>
        </span>
      ) : (
        <span key={t.id} className={`${styles.chip} ${t.source === 'ai' ? styles.ai : ''}`}>
          {t.source === 'ai' && <Icon name="sparkle" size={12} label="Added by AI" />}
          <Link to={`/?tag=${t.id}`} className={styles.chipLink}>{t.name}</Link>
          <button type="button" className={styles.remove} aria-label={`Remove tag ${t.name}`} disabled={busy}
            onClick={() => void save(tags.filter(x => x.id !== t.id).map(x => x.name))}>
            <Icon name="close" size={12} />
          </button>
        </span>
      ))}
      {adding ? (
        <span className={styles.addWrap}>
          <input ref={inputRef} className={styles.input} value={text} autoFocus list={listId} maxLength={MAX_TAG_LENGTH * 3}
            placeholder="Add a tag" aria-label="New tag" disabled={busy}
            onFocus={() => tagStore.ensure()} onChange={e => setText(e.target.value)} onKeyDown={onKey}
            onBlur={() => { if (text.trim()) void add(); else setAdding(false); }} />
          <datalist id={listId}>{suggestions.slice(0, 200).map(t => <option key={t.id} value={t.name} />)}</datalist>
        </span>
      ) : (
        tags.length < MAX_TAGS && (
          <button type="button" className={styles.addBtn} onClick={() => { setAdding(true); tagStore.ensure(); }}>
            <Icon name="tag" size={14} /> {tags.length ? 'Add' : 'Add tags'}
          </button>
        )
      )}
      {journals.length > 0 && tags.length < MAX_TAGS && (
        <select className={styles.journalPick} aria-label="Add to a journal" value="" disabled={busy}
          onFocus={() => tagStore.ensure()} onChange={e => void addJournal(e.target.value)}>
          <option value="">+ Journal</option>
          {otherJournals.map(j => <option key={j.id} value={j.id}>{j.name}</option>)}
          <option value="new">New journal…</option>
        </select>
      )}
    </div>
  );
}
