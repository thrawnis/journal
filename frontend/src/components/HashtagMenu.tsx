import type { TagSummary } from '../api/types';
import { journalColor } from '../utils/journals';
import styles from './Editor.module.css';

/** The journals to choose from while a hashtag is being typed on a line of its own, just under it. */
export default function HashtagMenu({ items, active, at, onPick }: { items: TagSummary[]; active: number; at: { top: number; left: number }; onPick: (j: TagSummary) => void }) {
  return (
    <div className={styles.hashMenu} role="listbox" aria-label="Journals" style={{ top: at.top, left: at.left }}>
      {items.map((j, i) => (
        <button key={j.id} type="button" role="option" aria-selected={i === active} tabIndex={-1} className={i === active ? styles.hashOn : ''}
          onMouseDown={e => e.preventDefault()} onClick={() => onPick(j)}>
          <span className={styles.hashDot} style={{ background: journalColor(j.color) }} aria-hidden="true" />#{j.name}
        </button>
      ))}
    </div>
  );
}
