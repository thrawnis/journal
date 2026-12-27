import { useEffect, useRef, useState, type FormEvent } from 'react';
import type { TagSummary } from '../api/types';
import { fold } from '../utils/wildcard';
import { journalColor } from '../utils/journals';
import { MAX_TAG_LENGTH, normalizeTag } from '../utils/tags';
import Icon from './Icon';
import styles from './JournalPicker.module.css';

/**
 * Under an entry: a button that opens the list of journals, each ticked when the
 * entry is in it. One click puts the entry in a journal or takes it out; a new
 * journal can be named right there.
 */
export default function JournalPicker({ journals, inJournals, byHashtag = [], busy, canAdd, onToggle, onCreate }: {
  journals: TagSummary[];
  /** The names of the journals the entry is in. */
  inJournals: string[];
  /** The names of journals only a part of the entry is in, by its hashtag. */
  byHashtag?: string[];
  busy: boolean;
  /** False when the entry has as many tags as it can hold. */
  canAdd: boolean;
  onToggle: (journal: TagSummary, on: boolean) => Promise<void> | void;
  onCreate: (name: string) => Promise<boolean>;
}) {
  const [open, setOpen] = useState(false);
  const [name, setName] = useState('');
  const wrap = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const isIn = new Set(inJournals.map(fold));
  const partly = new Set(byHashtag.map(fold));

  useEffect(() => {
    if (!open) return;
    wrap.current?.querySelector<HTMLElement>('[role=menuitemcheckbox], input')?.focus();
    const outside = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setOpen(false); };
    const keys = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { setOpen(false); button.current?.focus(); return; }
      if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      const items = [...(wrap.current?.querySelectorAll<HTMLElement>('[role=menuitemcheckbox], input') ?? [])];
      const at = items.indexOf(document.activeElement as HTMLElement);
      items[(at + (e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length]?.focus();
      e.preventDefault();
    };
    document.addEventListener('mousedown', outside);
    document.addEventListener('keydown', keys);
    return () => { document.removeEventListener('mousedown', outside); document.removeEventListener('keydown', keys); };
  }, [open]);

  const create = async (e: FormEvent) => {
    e.preventDefault();
    const n = normalizeTag(name);
    if (!n) return;
    if (await onCreate(n)) setName('');
  };

  const label = inJournals.length ? 'Journals' : 'Add to a journal';
  return (
    <div className={styles.wrap} ref={wrap}>
      <button ref={button} type="button" className={styles.button} aria-haspopup="menu" aria-expanded={open}
        title="Choose the journals this entry is in" onClick={() => setOpen(o => !o)}>
        <Icon name="journal" size={14} /> {label}
      </button>
      {open && (
        <div className={styles.menu} role="menu" aria-label="Journals">
          {journals.length > 0
            ? <p className={styles.hint}>Tick each journal this entry belongs in.</p>
            : <p className={styles.hint}>Journals keep entries apart, like Travel or Work. Name your first one:</p>}
          {journals.map(j => {
            const on = isIn.has(fold(j.name));
            return (
              <button key={j.id} type="button" role="menuitemcheckbox" aria-checked={on} className={styles.item}
                disabled={busy || (!on && !canAdd)} onClick={() => void onToggle(j, !on)}>
                <span className={styles.box} style={on ? { background: journalColor(j.color), borderColor: 'transparent' } : { borderColor: journalColor(j.color) }}>
                  {on && <Icon name="check" size={12} />}
                </span>
                <span className={styles.name}>{j.name}</span>
                {partly.has(fold(j.name)) && <span className={styles.part}>part, by #</span>}
              </button>
            );
          })}
          {canAdd && (
            <form className={styles.new} onSubmit={e => void create(e)}>
              <input className={styles.input} value={name} maxLength={MAX_TAG_LENGTH} placeholder="New journal"
                aria-label="New journal name" disabled={busy} onChange={e => setName(e.target.value)} />
              <button type="submit" className="btn btn-small" disabled={busy || !normalizeTag(name)}>Add</button>
            </form>
          )}
        </div>
      )}
    </div>
  );
}
