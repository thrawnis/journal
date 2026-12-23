import { Link } from 'react-router-dom';
import type { AskSource } from '../api/types';
import { citationPieces } from '../utils/highlight';
import { shortDate } from '../utils/dates';
import { sourceLink, sourceName } from '../utils/askText';
import styles from './AskAnswer.module.css';


/** An AI answer, paragraph by paragraph, with its [YYYY-MM-DD] citations as links to what was read. */
export default function AskAnswer({ answer, sources, className }: { answer: string; sources: AskSource[]; className?: string }) {
  return (
    <div className={className}>
      {answer.split(/\n{2,}/).map((para, i) => (
        <p key={i}>
          {citationPieces(para).map((p, j) => 'date' in p ? <Citation key={j} cited={p.date} sources={sources} /> : <span key={j}>{p.text}</span>)}
        </p>
      ))}
    </div>
  );
}

/** A citation in an answer: a link to the day, or to the range, month or year entry it names (plain text if none was read). */
function Citation({ cited, sources }: { cited: string; sources: AskSource[] }) {
  if (cited.length === 10) return <Link to={`/day/${cited}`} className={styles.cite}>{shortDate(cited)}</Link>;
  const s = sources.find(x => x.precision !== 'day' && x.date === cited);
  return s ? <Link to={sourceLink(s)} className={styles.cite}>{sourceName(s)}</Link> : <span>[{cited}]</span>;
}
