import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { aiApi, entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import { saveEntry } from '../utils/saveEntry';
import type { Entry } from '../api/types';
import { useAuth } from '../contexts/auth';
import { EntrySaver, type SaveState } from '../utils/entrySaver';
import { unsaved } from '../utils/unsaved';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { longDate, relativeDay, timeAgo } from '../utils/dates';
import { getEditorMode, setEditorMode } from '../utils/preferences';
import type { EditorMode } from './Editor';
import MarkdownView from './MarkdownView';
import TagEditor from './TagEditor';
import RevisionsDialog from './RevisionsDialog';
import Icon from './Icon';
import styles from './DayCard.module.css';

interface Props {
  date: string;
  entry: Entry | null;
  today: string;
  onEntryChange: (date: string, entry: Entry | null) => void;
  /** Open in the editor straight away. */
  startEditing?: boolean;
  /** Link the date to the day page (in the feed). */
  linkDate?: boolean;
  highlightToday?: boolean;
}

// The editor (and its libraries) loads the first time someone writes.
const Editor = lazy(() => import('./Editor'));

const stateText: Record<SaveState, string> = {
  idle: '', pending: 'Editing…', saving: 'Saving…', saved: 'Saved', offline: 'Offline — will retry', error: 'Not saved', conflict: 'Changed elsewhere',
};

export default function DayCard({ date, entry, today, onEntryChange, startEditing, linkDate, highlightToday }: Props) {
  const { settings } = useAuth();
  const [editing, setEditing] = useState(!!startEditing);
  const [saveState, setSaveState] = useState<SaveState>('idle');
  const [saveDetail, setSaveDetail] = useState<string>();
  const [conflict, setConflict] = useState<{ current: Entry | null } | null>(null);
  const [editorKey, setEditorKey] = useState(0);
  const [mode, setMode] = useState<EditorMode>(getEditorMode);
  const [menuOpen, setMenuOpen] = useState(false);
  const [showHistory, setShowHistory] = useState(false);
  const [showSummary, setShowSummary] = useState(false);
  const [aiBusy, setAiBusy] = useState(false);
  const saverRef = useRef<EntrySaver | null>(null);
  const entryRef = useRef(entry);
  const changeRef = useRef(onEntryChange);
  useLayoutEffect(() => { entryRef.current = entry; changeRef.current = onEntryChange; });
  const menuRef = useRef<HTMLDivElement>(null);

  const content = entry?.content ?? '';
  const empty = !content.trim();
  const rel = relativeDay(date, today);
  const isToday = date === today;
  const aiOn = !!settings?.aiEnabled && !!settings?.aiServerConfigured;

  // One saver per editing session.
  useEffect(() => {
    if (!editing) return;
    const current = entryRef.current;
    const saver = new EntrySaver({
      save: (text, base) => saveEntry(date, text, base),
      onState: (s, d) => { setSaveState(s); setSaveDetail(d); },
      onSaved: e => { if (e) changeRef.current(date, e); },
      onConflict: cur => setConflict({ current: cur }),
    }, { version: current?.version ?? 0, content: current?.content ?? '' });
    saverRef.current = saver;
    const off = unsaved.add(saver);
    return () => {
      void saver.flush().finally(() => { saver.dispose(); off(); });
      if (saverRef.current === saver) saverRef.current = null;
    };
  }, [editing, editorKey, date]);

  useEffect(() => {
    if (!menuOpen) return;
    const close = (e: MouseEvent) => { if (!menuRef.current?.contains(e.target as Node)) setMenuOpen(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') setMenuOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [menuOpen]);

  const finish = useCallback(async () => {
    const s = saverRef.current;
    if (s) {
      await s.flush();
      if (s.state === 'offline' || s.state === 'error' || s.state === 'conflict') return;   // stay open so nothing is lost
    }
    setEditing(false);
    setSaveState('idle');
  }, []);

  const changeMode = (m: EditorMode) => {
    void saverRef.current?.flush();
    setMode(m);
    setEditorMode(m);
  };

  const resolveConflict = (keepMine: boolean) => {
    const s = saverRef.current;
    const cur = conflict?.current ?? null;
    setConflict(null);
    if (!s) return;
    if (keepMine) s.keepMine(cur);
    else {
      s.useTheirs(cur);
      onEntryChange(date, cur);
      setEditorKey(k => k + 1);
    }
  };

  const remove = async () => {
    setMenuOpen(false);
    if (!(await confirmDialog(`Delete everything written on ${longDate(date)}?\n\nIts earlier versions are deleted too. This can't be undone.`))) return;
    saverRef.current?.dispose();
    try {
      await entriesApi.remove(date);
    } catch (err) {
      if (statusOf(err) !== 404) { await alertDialog(errorMessage(err, "The day couldn't be deleted.")); return; }
    }
    setEditing(false);
    onEntryChange(date, null);
  };

  const summarize = async () => {
    setMenuOpen(false);
    await saverRef.current?.flush();
    setAiBusy(true);
    try {
      await aiApi.process(date);
      onEntryChange(date, await entriesApi.get(date));
      setShowSummary(true);
    } catch (err) {
      await alertDialog(errorMessage(err, "The AI couldn't summarize this day."));
    } finally { setAiBusy(false); }
  };

  const onTags = useCallback((e: Entry) => { saverRef.current?.adopt(e); onEntryChange(date, e); }, [date, onEntryChange]);

  const restored = useCallback((e: Entry) => {
    setShowHistory(false);
    onEntryChange(date, e);
    setEditorKey(k => k + 1);
  }, [date, onEntryChange]);

  const heading = useMemo(() => (
    <h2 className={styles.date}>
      {linkDate ? <Link to={`/day/${date}`}>{longDate(date)}</Link> : longDate(date)}
    </h2>
  ), [date, linkDate]);

  const status = editing ? stateText[saveState] : '';
  return (
    <article className={`card ${styles.card} ${highlightToday && isToday ? styles.today : ''}`} aria-label={longDate(date)} data-date={date}>
      <header className={styles.head}>
        <div className={styles.titles}>
          {rel && <span className={styles.rel}>{rel}</span>}
          {heading}
        </div>
        <div className={styles.headRight}>
          {status && (
            <span className={`${styles.status} ${styles[saveState] ?? ''}`} role="status" aria-live="polite">
              {saveState === 'saved' && <Icon name="check" size={14} />}
              {saveState === 'offline' && <Icon name="cloudOff" size={14} />}
              {status}
            </span>
          )}
          {editing
            ? <button type="button" className="btn btn-small btn-primary" onClick={() => void finish()}>Done</button>
            : <button type="button" className="btn btn-small btn-ghost" onClick={() => setEditing(true)} aria-label={`Write for ${longDate(date)}`}>
                <Icon name="edit" size={16} /> {empty ? 'Write' : 'Edit'}
              </button>}
          {entry && (
            <div className={styles.menuWrap} ref={menuRef}>
              <button type="button" className={`btn btn-small btn-ghost ${styles.iconBtn}`} aria-haspopup="menu" aria-expanded={menuOpen}
                aria-label="More for this day" onClick={() => setMenuOpen(o => !o)}>
                <Icon name="more" size={20} />
              </button>
              {menuOpen && (
                <div className={styles.menu} role="menu">
                  <button role="menuitem" type="button" onClick={() => { setMenuOpen(false); setShowHistory(true); }}><Icon name="history" size={18} /> Earlier versions</button>
                  {aiOn && settings?.aiAutoSummary !== false && (
                    <button role="menuitem" type="button" onClick={() => void summarize()} disabled={empty}>
                      <Icon name="sparkle" size={18} /> {entry.summary ? 'Summarize again' : 'Summarize now'}
                    </button>
                  )}
                  <button role="menuitem" type="button" className={styles.danger} onClick={() => void remove()}><Icon name="trash" size={18} /> Delete this day</button>
                </div>
              )}
            </div>
          )}
        </div>
      </header>

      {conflict && (
        <div className={`notice notice-warn ${styles.conflict}`} role="alert">
          <strong>This day was changed on another device.</strong>
          <p>Choose which text to keep. The other one stays in this day's earlier versions.</p>
          {conflict.current && <details><summary>See the other version</summary><MarkdownView markdown={conflict.current.content} /></details>}
          <div className="row">
            <button type="button" className="btn btn-small btn-primary" onClick={() => resolveConflict(true)}>Keep what I wrote</button>
            <button type="button" className="btn btn-small" onClick={() => resolveConflict(false)}>Use the other version</button>
          </div>
        </div>
      )}
      {saveState === 'error' && editing && (
        <div className="notice notice-danger" role="alert">
          {saveDetail ?? "This couldn't be saved."} <button type="button" className="btn btn-small" onClick={() => saverRef.current?.retry()}>Try again</button>
        </div>
      )}

      <div className={styles.body}>
        {editing
          ? <Suspense fallback={<p className="muted"><span className="spinner" /> Opening the editor…</p>}><Editor key={editorKey} initial={content} mode={mode} onModeChange={changeMode} autoFocus
              label={`Journal entry for ${longDate(date)}`}
              placeholder={isToday ? 'How was today?' : 'What happened this day?'}
              onChange={md => saverRef.current?.update(md)}
              onBlur={() => void saverRef.current?.flush()} /></Suspense>
          : empty
            ? <button type="button" className={styles.empty} onClick={() => setEditing(true)}>
                {isToday ? 'How was today? Tap to write…' : 'Nothing written yet. Tap to write…'}
              </button>
            : <div className={styles.read} onDoubleClick={() => setEditing(true)}><MarkdownView markdown={content} /></div>}
      </div>

      {/* Always shown, so a day can be tagged before (or without) writing in it. */}
      <footer className={styles.foot}>
        <TagEditor date={date} tags={entry?.tags ?? []} onChange={onTags} />
        {entry?.summary && (
          <div className={styles.summary}>
            <button type="button" className={styles.summaryToggle} aria-expanded={showSummary} onClick={() => setShowSummary(s => !s)}>
              <Icon name="sparkle" size={15} /> AI summary{entry.aiStale ? ' (from an earlier version)' : ''}
            </button>
            {showSummary && <p className={styles.summaryText}>{entry.summary}</p>}
          </div>
        )}
        {aiBusy && <p className="muted" role="status"><span className="spinner" /> Summarizing…</p>}
        {entry && !empty && (
          <p className={styles.meta}>
            {entry.wordCount.toLocaleString()} {entry.wordCount === 1 ? 'word' : 'words'} · edited {timeAgo(entry.updatedAt)}
          </p>
        )}
      </footer>

      {showHistory && <RevisionsDialog date={date} onClose={() => setShowHistory(false)} onRestored={restored}
        beforeRestore={async () => { await saverRef.current?.flush(); }} />}
    </article>
  );
}
