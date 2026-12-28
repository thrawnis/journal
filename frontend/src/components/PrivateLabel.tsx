import type { Tag } from '../api/types';
import { journalColor } from '../utils/journals';
import Icon from './Icon';
import styles from './PrivateLabel.module.css';

/** A lock and the private journal's name, in its color: stands in for the writing of an entry that isn't open. */
export default function PrivateLabel({ journal }: { journal: Tag }) {
  return (
    <span className={styles.label} style={{ background: journalColor(journal.color) }}>
      <Icon name="lock" size={13} label="Private" /> {journal.name}
    </span>
  );
}
