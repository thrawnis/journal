import { useEffect, useState, useSyncExternalStore, type FormEvent } from 'react';
import { settingsApi, templatesApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import { useAuth } from '../../contexts/auth';
import { useUnsavedChanges } from '../../hooks/useUnsavedChanges';
import { alertDialog, confirmDialog } from '../../utils/dialogs';
import { BUILT_IN_TEMPLATES, templateChoices, templateStore } from '../../utils/templates';
import styles from './Settings.module.css';

type Draft = { id: string | null; name: string; content: string };
const EMPTY: Draft = { id: null, name: '', content: '' };

/** Settings → Templates: the person's own templates, and the one offered first on a blank day. */
export default function TemplatesSection() {
  const { settings, setSettings } = useAuth();
  const own = useSyncExternalStore(templateStore.subscribe, templateStore.get);
  const [draft, setDraft] = useState<Draft>(EMPTY);
  const [saved, setSaved] = useState<Draft>(EMPTY);
  const [busy, setBusy] = useState(false);
  useEffect(() => { void templateStore.ensure().catch(() => undefined); }, []);
  const dirty = draft.name !== saved.name || draft.content !== saved.content;
  useUnsavedChanges(!busy && dirty);
  const list = own ?? [];

  const setDefault = async (id: string) => {
    try { setSettings(await settingsApi.update({ defaultTemplate: id })); }
    catch (err) { await alertDialog(errorMessage(err, "That couldn't be changed.")); }
  };

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (!draft.name.trim()) return;
    setBusy(true);
    try {
      const t = draft.id ? await templatesApi.update(draft.id, draft.name, draft.content) : await templatesApi.create(draft.name, draft.content);
      templateStore.set([...list.filter(x => x.id !== t.id), t].sort((a, b) => a.name.localeCompare(b.name)));
      setDraft(EMPTY); setSaved(EMPTY);
    } catch (err) {
      await alertDialog(errorMessage(err, "The template couldn't be saved."));
    } finally { setBusy(false); }
  };

  const edit = async (next: Draft) => {
    if (dirty && !(await confirmDialog('Discard the changes to this template?', { confirmLabel: 'Discard' }))) return;
    setDraft(next); setSaved(next.id ? next : EMPTY);
  };

  const remove = async (id: string, name: string) => {
    if (!(await confirmDialog(`Delete the template "${name}"? Entries written from it stay as they are.`, { confirmLabel: 'Delete', danger: true }))) return;
    try {
      await templatesApi.remove(id);
      templateStore.set(list.filter(t => t.id !== id));
      if (settings?.defaultTemplate === id) setSettings({ ...settings, defaultTemplate: null });
      if (draft.id === id) { setDraft(EMPTY); setSaved(EMPTY); }
    } catch (err) { await alertDialog(errorMessage(err, "The template couldn't be deleted.")); }
  };

  return (
    <section id="templates" className={`card ${styles.section}`}>
      <h2>Templates</h2>
      <p className={styles.lead}>
        Starting points for writing, like a gratitude list or a daily review. A blank day offers them; picking one puts its text in the entry, ready to fill in.
      </p>

      <div className="field" style={{ maxWidth: 360 }}>
        <label className="label" htmlFor="default-template">Offer first on a blank day</label>
        <select id="default-template" className="input" value={settings?.defaultTemplate ?? ''} onChange={e => void setDefault(e.target.value)}>
          <option value="">None</option>
          {templateChoices(list).map(c => <option key={c.id} value={c.id}>{c.name}</option>)}
        </select>
      </div>

      <h3>Your templates</h3>
      {list.length === 0
        ? <p className="muted">None yet. Make one below, or start from one of the app's.</p>
        : (
          <ul className={styles.list}>
            {list.map(t => (
              <li key={t.id}>
                <div className={styles.itemMain}>{t.name}{settings?.defaultTemplate === t.id && <> <span className={styles.current}>Default</span></>}</div>
                <button type="button" className="btn btn-small" onClick={() => void edit({ id: t.id, name: t.name, content: t.content })}>Edit</button>
                <button type="button" className="btn btn-small btn-ghost" onClick={() => void remove(t.id, t.name)}>Delete</button>
              </li>
            ))}
          </ul>
        )}

      <h3>{draft.id ? `Edit "${saved.name}"` : 'New template'}</h3>
      <form onSubmit={e => void save(e)}>
        <div className="field">
          <label className="label" htmlFor="template-name">Name</label>
          <input id="template-name" className="input" maxLength={80} value={draft.name} onChange={e => setDraft(d => ({ ...d, name: e.target.value }))} />
        </div>
        <div className="field">
          <label className="label" htmlFor="template-text">Text (Markdown: ## for a heading, - for a list)</label>
          <textarea id="template-text" className="input" rows={8} value={draft.content} onChange={e => setDraft(d => ({ ...d, content: e.target.value }))} />
        </div>
        <div className="row">
          <button type="submit" className="btn btn-primary" disabled={busy || !draft.name.trim() || !dirty}>{busy ? 'Saving…' : draft.id ? 'Save changes' : 'Add template'}</button>
          {(draft.id || dirty) && <button type="button" className="btn btn-ghost" onClick={() => void edit(EMPTY)}>Cancel</button>}
        </div>
      </form>

      <h3>Start from one of the app's</h3>
      <div className="row">
        {BUILT_IN_TEMPLATES.map(t => (
          <button key={t.id} type="button" className="btn btn-small" onClick={() => void edit({ id: null, name: list.some(x => x.name.toLowerCase() === t.name.toLowerCase()) ? `${t.name} (mine)` : t.name, content: t.content })}>{t.name}</button>
        ))}
      </div>
    </section>
  );
}
