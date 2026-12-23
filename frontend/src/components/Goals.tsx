import { Link } from 'react-router-dom';
import { goalLines, type GoalProgress } from '../utils/goals';
import Icon from './Icon';
import styles from './Goals.module.css';

/** The writing goals' progress, small, at the top of the journal (links to where they're set). */
export default function Goals({ goal }: { goal: GoalProgress | null | undefined }) {
  const lines = goalLines(goal);
  if (lines.length === 0) return null;
  return (
    <Link to="/settings/appearance" className={styles.goals} title="Your writing goals (change them in Settings)">
      {lines.map(l => (
        <span key={l.text} className={styles.goal} data-met={l.met || undefined}>
          {l.met
            ? <Icon name="check" size={14} />
            : <span className={styles.ring} style={{ ['--p' as string]: `${Math.min(100, Math.round((l.done / l.of) * 100))}%` }} aria-hidden="true" />}
          {l.text}{l.streak && <span className={styles.streak}> · {l.streak}</span>}
        </span>
      ))}
    </Link>
  );
}
