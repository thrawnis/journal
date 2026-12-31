import { Link } from 'react-router-dom';
import type { ReactNode } from 'react';
import type { AskSource } from '../api/types';
import { citationPieces } from '../utils/highlight';
import { answerBlocks } from '../utils/answerBlocks';
import { shortDate } from '../utils/dates';
import { sourceLink, sourceName } from '../utils/askText';
import styles from './AskAnswer.module.css';

/** An AI answer: its paragraphs, lists and bold words, with its [YYYY-MM-DD] citations as links to what was read. */
export default function AskAnswer({ answer, sources, className }: { answer: string; sources: AskSource[]; className?: string }) {
  const cited = (text: string) => citationPieces(text).map((p, j) => 'date' in p
    ? <Citation key={j} cited={p.date} sources={sources} />
    : <span key={j}>{p.text}</span>);
  // Odd pieces are what stood between ** and **.
  const words = (text: string): ReactNode => text.split(/\*\*(?=\S)(.+?)\*\*/).map((s, i) => i % 2 ? <strong key={i}>{cited(s)}</strong> : <span key={i}>{cited(s)}</span>);

  return (
    <div className={className}>
      {answerBlocks(answer).map((b, i) => {
        if (!('items' in b)) return b.kind === 'heading' ? <p key={i}><strong>{words(b.text)}</strong></p> : <p key={i}>{words(b.text)}</p>;
        const items = b.items.map((t, j) => <li key={j}>{words(t)}</li>);
        return b.kind === 'numbers' ? <ol key={i} className={styles.list} start={b.start}>{items}</ol> : <ul key={i} className={styles.list}>{items}</ul>;
      })}
    </div>
  );
}

/** A citation in an answer: a link to the day, or to the range, month or year entry it names (plain text if none was read). */
function Citation({ cited, sources }: { cited: string; sources: AskSource[] }) {
  if (cited.length === 10) return <Link to={`/day/${cited}`} className={styles.cite}>{shortDate(cited)}</Link>;
  const s = sources.find(x => x.precision !== 'day' && x.date === cited);
  return s ? <Link to={sourceLink(s)} className={styles.cite}>{sourceName(s)}</Link> : <span>[{cited}]</span>;
}
