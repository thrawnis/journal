import { useEffect, useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import type { TagSummary } from '../api/types';
import { fold } from '../utils/wildcard';
import { journalColor } from '../utils/journals';
import { MAX_TAG_LENGTH, normalizeTag } from '../utils/tags';
import Icon from './Icon';
import styles from './JournalPicker.module.css';

/**
 * Under an entry: a button that opens the list of journals, each ticked when the
 * entry is in it. One click writes a journal's hashtag in the entry or takes it
 * out (private journals are only ticked); a new journal can be named right there.
 */
export default function JournalPicker({ journals, inJournals, fixed = [], busy, canAdd, onToggle, onCreate }: {
  journals: TagSummary[];
  /** The names of the journals the entry is in. */
  inJournals: string[];
  /** Those among them that can only be taken out in the text (their part would end up in another journal). */
  fixed?: string[];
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
  const menu = useRef<HTMLDivElement>(null);
  const isIn = new Set(inJournals.map(fold));
  const inText = new Set(fixed.map(fold));

  // Kept on the screen: moved left when the button is too near the right edge (phones), and opened upward
  // when there's no room below, above the bar at the bottom, but there is above, under the top bar.
  useLayoutEffect(() => {
    const m = menu.current;
    if (!open || !m) return;
    const box = m.getBoundingClientRect();
    const over = box.right - (document.documentElement.clientWidth - 16);
    if (over > 0) m.style.left = `${-over}px`;
    const bar = window.innerWidth <= 720 ? 70 : 8;
    if (box.bottom > window.innerHeight - bar && (button.current?.getBoundingClientRect().top ?? 0) - box.height > 64) {
      m.style.top = 'auto';
      m.style.bottom = 'calc(100% + 6px)';
    } else m.scrollIntoView?.({ block: 'nearest' });
  }, [open]);

  useEffect(() => {
    if (!open) return;
    wrap.current?.querySelector<HTMLElement>('[role=menuitemcheckbox]:not(:disabled), input')?.focus({ preventScroll: true });
    const outside = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setOpen(false); };
    const keys = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { setOpen(false); button.current?.focus(); return; }
      if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      const items = [...(wrap.current?.querySelectorAll<HTMLElement>('[role=menuitemcheckbox]:not(:disabled), input') ?? [])];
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
        <div ref={menu} className={styles.menu} role="menu" aria-label="Journals">
          {journals.length > 0
            ? <p className={styles.hint}>Choosing a journal writes its hashtag in the entry.</p>
            : <p className={styles.hint}>Journals keep entries apart, like Travel or Work. Name your first one:</p>}
          {journals.map(j => {
            const on = isIn.has(fold(j.name));
            return (
              <button key={j.id} type="button" role="menuitemcheckbox" aria-checked={on} className={styles.item}
                disabled={busy || (!on && !canAdd) || inText.has(fold(j.name))} onClick={() => void onToggle(j, !on)}>
                <span className={styles.box} style={on ? { background: journalColor(j.color), borderColor: 'transparent' } : { borderColor: journalColor(j.color) }}>
                  {on && <Icon name="check" size={12} />}
                </span>
                <span className={styles.name}>{j.private ? j.name : `#${j.name}`}</span>
                {j.private ? <Icon name="lock" size={14} label="Private: hides the whole entry" /> : inText.has(fold(j.name)) && <span className={styles.part}>change it in the text</span>}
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
