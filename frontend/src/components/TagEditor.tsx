import { useEffect, useId, useRef, useState, useSyncExternalStore, type KeyboardEvent, type ReactNode } from 'react';
import { Link } from 'react-router-dom';
import { entriesApi, tagsApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, Tag, TagSummary } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { fold } from '../utils/wildcard';
import { alertDialog } from '../utils/dialogs';
import { isJournal, journalColor, journalsFirst, nextColor } from '../utils/journals';
import Icon from './Icon';
import JournalPicker from './JournalPicker';
import { MAX_TAG_LENGTH, MAX_TAGS, mergeTagNames, normalizeTag } from '../utils/tags';
import styles from './TagEditor.module.css';

/** "2 people, 1 place" */
function namesLabel(names: Tag[]): string {
  const people = names.filter(t => t.kind === 'person').length, places = names.length - people;
  return [people && `${people} ${people === 1 ? 'person' : 'people'}`, places && `${places} ${places === 1 ? 'place' : 'places'}`].filter(Boolean).join(', ');
}

/**
 * `date` is the entry's key: a day's date (the day is made if needed), or an entry id. `children` go at the end of the row (e.g. "Add photos").
 * Journals are hashtags in the text, shown here: `onJournal` writes or takes out one's hashtag, and `canLeave` says whether
 * that can be done from here. Private journals are ticked instead (they hide the whole entry).
 */
export default function TagEditor({ date, tags, onChange, onJournal, canLeave = () => false, children }: {
  date: string; tags: Tag[]; onChange: (e: Entry) => void;
  onJournal: (name: string, on: boolean) => Promise<void> | void; canLeave?: (name: string) => boolean; children?: ReactNode;
}) {
  const [adding, setAdding] = useState(false);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const all = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const [showNames, setShowNames] = useState(false);
  const listId = useId();
  const inputRef = useRef<HTMLInputElement>(null);
  // The journal list is needed to show the journal menu.
  useEffect(() => { tagStore.ensure(); }, []);

  // Journals come and go with their hashtags, so they're never sent: only what the person chose here (private ones included).
  const chosen = tags.filter(t => t.source !== 'section');

  const save = async (names: string[]) => {
    setBusy(true);
    try {
      onChange(await entriesApi.setTags(date, names));
      void tagStore.refresh().catch(() => undefined);
      return true;
    } catch (err) {
      await alertDialog(errorMessage(err, "Tags couldn't be saved."));
      return false;
    } finally { setBusy(false); }
  };

  const add = async () => {
    const parts = text.split(/[,\n]/).map(normalizeTag).filter(Boolean);
    setText('');
    if (!parts.length) return;
    // A journal's name typed as a tag means the journal.
    const named = journals.filter(j => !j.private && parts.some(p => fold(p) === fold(j.name)));
    const names = mergeTagNames(chosen.map(t => t.name), parts.filter(p => !named.some(j => fold(p) === fold(j.name))));
    if (names.length !== chosen.length) await save(names);
    for (const j of named) if (!present.has(fold(j.name))) await onJournal(j.name, true);
    inputRef.current?.focus();
  };

  const onKey = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'Enter' || e.key === ',') { e.preventDefault(); void add(); }
    else if (e.key === 'Escape') { setText(''); setAdding(false); }
    else if (e.key === 'Backspace' && !text && chosen.length) { void save(chosen.slice(0, -1).map(t => t.name)); }
  };

  const present = new Set(tags.map(t => fold(t.name)));
  const suggestions = all.filter(t => !isJournal(t) && !present.has(fold(t.name)));
  const journals = all.filter(isJournal);
  const sorted = journalsFirst(tags);
  // People and places the AI noticed are for the People & places page; here they stay folded into one chip.
  const names = sorted.filter(t => t.source === 'ai' && (t.kind === 'person' || t.kind === 'place'));
  const visible = showNames ? sorted : sorted.filter(t => !names.includes(t));

  /** Puts the entry in a journal, or takes it out. */
  const toggleJournal = async (j: TagSummary, on: boolean) => {
    if (!j.private && !chosen.some(t => t.id === j.id)) {
      setBusy(true);
      try { await onJournal(j.name, on); } finally { setBusy(false); }
      return;
    }
    await save(on ? mergeTagNames(chosen.map(t => t.name), [j.name]) : chosen.filter(t => fold(t.name) !== fold(j.name)).map(t => t.name));
  };

  /** Makes a journal (or uses the one with that name) and puts the entry in it. */
  const newJournal = async (name: string) => {
    const existing = journals.find(j => fold(j.name) === fold(name));
    if (existing) {
      if (!present.has(fold(name))) await toggleJournal(existing, true);
      return true;
    }
    setBusy(true);
    try {
      await tagsApi.newJournal(name, nextColor(journals));
      await tagStore.refresh();   // so its hashtag is known
    } catch (err) {
      setBusy(false);
      await alertDialog(errorMessage(err, "The journal couldn't be made."));
      return false;
    }
    // (A tag that already had the name became the journal: an entry with it has the hashtag now.)
    try { if (!present.has(fold(name))) await onJournal(name, true); else onChange(await entriesApi.get(date)); } catch { /* shown when next loaded */ }
    setBusy(false);
    return true;
  };

  return (
    <div className={styles.tags} aria-label="Tags">
      {visible.map(t => t.journal ? (
        <span key={t.id} className={`${styles.chip} ${styles.journal} ${t.source === 'section' ? styles.hashtag : ''}`} style={{ background: journalColor(t.color) }}>
          <Link to={`/?journal=${t.id}`} className={styles.chipLink} title={`Journal: ${t.name}`}>{t.source === 'section' && '#'}{t.name}</Link>
          {t.source !== 'section' && (
            <button type="button" className={styles.remove} aria-label={`Take out of the ${t.name} journal`} disabled={busy}
              onClick={() => void save(chosen.filter(x => x.id !== t.id).map(x => x.name))}>
              <Icon name="close" size={12} />
            </button>
          )}
        </span>
      ) : (
        <span key={t.id} className={`${styles.chip} ${t.source === 'ai' ? styles.ai : ''}`}>
          {t.source === 'ai' && <Icon name="sparkle" size={12} label="Added by AI" />}
          <Link to={`/?tag=${t.id}`} className={styles.chipLink}>{t.name}</Link>
          <button type="button" className={styles.remove} aria-label={`Remove tag ${t.name}`} disabled={busy}
            onClick={() => void save(chosen.filter(x => x.id !== t.id).map(x => x.name))}>
            <Icon name="close" size={12} />
          </button>
        </span>
      ))}
      <div className={styles.tools}>
      {names.length > 0 && (
        <button type="button" className={styles.addBtn} aria-expanded={showNames} onClick={() => setShowNames(s => !s)}
          title="People and places the AI noticed in this entry">
          <Icon name="user" size={14} /> {showNames ? 'Hide names' : namesLabel(names)}
        </button>
      )}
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
            <Icon name="tag" size={14} /> {tags.length ? 'Add tag' : 'Add tags'}
          </button>
        )
      )}
      <JournalPicker journals={journals} inJournals={tags.filter(t => t.journal).map(t => t.name)} fixed={tags.filter(t => t.source === 'section' && !canLeave(t.name)).map(t => t.name)} busy={busy}
        canAdd={tags.length < MAX_TAGS} onToggle={toggleJournal} onCreate={newJournal} />
      {children}
      </div>
    </div>
  );
}
