import { useId, useRef, useState, useSyncExternalStore, type KeyboardEvent } from 'react';
import { Link } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, Tag } from '../api/types';
import { tagStore } from '../utils/tagStore';
import { fold } from '../utils/wildcard';
import { alertDialog } from '../utils/dialogs';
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
  const suggestions = all.filter(t => !present.has(fold(t.name)));

  return (
    <div className={styles.tags} aria-label="Tags">
      {tags.map(t => (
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
    </div>
  );
}
