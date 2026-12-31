import { useEffect, useState, useSyncExternalStore } from 'react';
import { Link } from 'react-router-dom';
import { tagsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import { tagStore } from '../../utils/tagStore';
import { alertDialog, confirmDialog, promptDialog } from '../../utils/dialogs';
import { wildcardMatcher, fold } from '../../utils/wildcard';
import { normalizeTag } from '../../utils/tags';
import { isJournal } from '../../utils/journals';
import Modal from '../../components/Modal';
import styles from './Settings.module.css';

export default function TagsSection() {
  const all = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const tags = all.filter(t => !isJournal(t)); // journals have their own screen
  const [filter, setFilter] = useState('');
  const [merging, setMerging] = useState<number | null>(null);
  useEffect(() => { void tagStore.refresh().catch(() => undefined); }, []);

  const rename = async (id: number, current: string) => {
    const name = await promptDialog('New name for this tag:', { defaultValue: current, title: 'Rename tag', confirmLabel: 'Rename' });
    if (name === null || normalizeTag(name) === current) return;
    const n = normalizeTag(name);
    if (!n) return;
    const clash = all.find(t => t.id !== id && fold(t.name) === fold(n));
    if (clash) {
      if (await confirmDialog(`A ${isJournal(clash) ? "journal" : "tag"} named "${clash.name}" already exists. Merge "${current}" into it?`, { confirmLabel: 'Merge' })) await merge(id, clash.id);
      return;
    }
    try { await tagsApi.rename(id, n); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The tag couldn't be renamed.")); }
  };

  const merge = async (id: number, intoId: number) => {
    setMerging(null);
    try { await tagsApi.merge(id, intoId); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The tags couldn't be merged.")); }
  };

  const remove = async (id: number, name: string, count: number) => {
    if (!(await confirmDialog(`Delete the tag "${name}"?\n\nIt's removed from ${count} ${count === 1 ? 'day' : 'days'}. The writing isn't touched.`))) return;
    try { await tagsApi.remove(id); await tagStore.refresh(); }
    catch (err) { await alertDialog(errorMessage(err, "The tag couldn't be deleted.")); }
  };

  const match = wildcardMatcher(filter);
  const shown = tags.filter(t => match(t.name));
  const mergeFrom = tags.find(t => t.id === merging);

  return (
    <section id="tags" className={`card ${styles.section}`}>
      <h2>Tags</h2>
      <p className={styles.lead}>Rename, merge or delete tags. Names are unique, ignoring capitals. Journals are under <Link to="/settings/journals">Journals</Link>.</p>
      {tags.length === 0 ? <p className="muted">No tags yet. Add them under any day.</p> : (
        <>
          {tags.length > 8 && <input className="input" placeholder="Filter tags (use * as a wildcard)" aria-label="Filter tags" value={filter} onChange={e => setFilter(e.target.value)} style={{ marginBottom: 8 }} />}
          <ul className={styles.list}>
            {shown.map(t => (
              <li key={t.id}>
                <div className={styles.itemMain}>
                  <Link to={`/?tag=${t.id}`}><strong>{t.name}</strong></Link>
                  <small>{t.count} {t.count === 1 ? 'day' : 'days'}{t.aiCount ? ` · ${t.aiCount} added by AI` : ''}</small>
                </div>
                <div className={styles.itemActions}>
                <button type="button" className="btn btn-small btn-ghost" onClick={() => void rename(t.id, t.name)}>Rename</button>
                {tags.length > 1 && <button type="button" className="btn btn-small btn-ghost" onClick={() => setMerging(t.id)}>Merge…</button>}
                <button type="button" className="btn btn-small btn-ghost" style={{ color: 'var(--danger)' }} onClick={() => void remove(t.id, t.name, t.count)}>Delete</button>
                </div>
              </li>
            ))}
          </ul>
        </>
      )}
      {mergeFrom && <MergeDialog from={mergeFrom} options={tags.filter(t => t.id !== mergeFrom.id)} onClose={() => setMerging(null)} onMerge={into => void merge(mergeFrom.id, into)} />}
    </section>
  );
}

function MergeDialog({ from, options, onClose, onMerge }: { from: { name: string }; options: { id: number; name: string }[]; onClose: () => void; onMerge: (id: number) => void }) {
  const [into, setInto] = useState(options[0]?.id ?? 0);
  return (
    <Modal title={`Merge "${from.name}"`} onClose={onClose}
      footer={<><button type="button" className="btn" onClick={onClose}>Cancel</button><button type="button" className="btn btn-primary" onClick={() => onMerge(into)}>Merge</button></>}>
      <label className="label" htmlFor="merge-into">Move every day tagged "{from.name}" to</label>
      <select id="merge-into" className="select" value={into} onChange={e => setInto(Number(e.target.value))}>
        {options.map(o => <option key={o.id} value={o.id}>{o.name}</option>)}
      </select>
      <p className="hint">"{from.name}" is then deleted.</p>
    </Modal>
  );
}
