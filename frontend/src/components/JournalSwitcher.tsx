import { useEffect, useSyncExternalStore } from 'react';
import { tagStore } from '../utils/tagStore';
import { isJournal, journalColor } from '../utils/journals';
import styles from './JournalSwitcher.module.css';

/** The journal picker at the top of the feed: "All journals" or one of them. Hidden until there's a journal. */
export default function JournalSwitcher({ value, onChange }: { value: number | null; onChange: (journal: number | null) => void }) {
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  useEffect(() => { tagStore.ensure(); }, []);
  const journals = tags.filter(isJournal);
  if (journals.length === 0 && value === null) return null;
  const current = journals.find(j => j.id === value);

  return (
    <span className={styles.wrap}>
      {current && <span className={styles.dot} aria-hidden="true" style={{ background: journalColor(current.color) }} />}
      <select className={`select ${styles.select} ${current ? styles.withDot : ''}`} aria-label="Journal" value={value ?? ''}
        onChange={e => onChange(e.target.value ? Number(e.target.value) : null)}>
        <option value="">All journals</option>
        {journals.map(j => <option key={j.id} value={j.id}>{j.name}{j.private ? ' (private)' : ''}</option>)}
        {value !== null && !current && <option value={value}>…</option>}
      </select>
    </span>
  );
}
