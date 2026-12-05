import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { entriesApi } from '../api/journal';
import type { Backlink } from '../api/types';
import { entryName, periodLabel } from '../utils/period';
import MarkdownView from './MarkdownView';
import styles from './Backlinks.module.css';

/**
 * "Mentioned in": the entries that link to this one with `[[…]]` (its date, month, year or title).
 * `entryKey` is a day's date or an entry's id. Shows nothing until something links here.
 */
export default function Backlinks({ entryKey }: { entryKey: string }) {
  const [loaded, setLoaded] = useState<{ key: string; links: Backlink[] }>({ key: '', links: [] });

  useEffect(() => {
    let cancelled = false;
    entriesApi.backlinks(entryKey)
      .then(links => { if (!cancelled) setLoaded({ key: entryKey, links }); })
      .catch(() => { if (!cancelled) setLoaded({ key: entryKey, links: [] }); });
    return () => { cancelled = true; };
  }, [entryKey]);

  const links = loaded.key === entryKey ? loaded.links : [];
  if (links.length === 0) return null;
  return (
    <section className={styles.section} aria-label="Mentioned in">
      <h2 className={styles.title}>Mentioned in</h2>
      <ul className={styles.list}>
        {links.map(l => (
          <li key={l.id} className={`card ${styles.item}`}>
            <Link to={l.precision === 'day' ? `/day/${l.date}` : `/entry/${l.id}`} className={styles.name}>
              {entryName(l)}
              {l.precision !== 'day' && l.title && <span className={styles.period}> · {periodLabel(l.precision, l.date)}</span>}
            </Link>
            <MarkdownView markdown={l.snippet} className={styles.snippet} />
          </li>
        ))}
      </ul>
    </section>
  );
}
