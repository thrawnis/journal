import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Link } from 'react-router-dom';
import { aiApi, entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import { saveEntry } from '../utils/saveEntry';
import type { Entry } from '../api/types';
import { useAuth } from '../contexts/auth';
import { EntrySaver, type SaveState } from '../utils/entrySaver';
import { unsaved } from '../utils/unsaved';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { daysBetween, longDate, relativeDay, timeAgo } from '../utils/dates';
import { getEditorMode, setEditorMode } from '../utils/preferences';
import type { EditorMode } from './Editor';
import MarkdownView from './MarkdownView';
import TagEditor from './TagEditor';
import PhotoGallery, { AddPhotos } from './PhotoGallery';
import RevisionsDialog from './RevisionsDialog';
import PeriodDialog from './PeriodDialog';
import { entryName, entryPath, isPeriodEntry, labelOf, rangeEnd } from '../utils/period';
import { MOODS, moodColor, moodLabel } from '../utils/mood';
import { moodStore } from '../utils/moodStore';
import { focusMode, isFocusKey } from '../utils/focusMode';
import Icon from './Icon';
import styles from './DayCard.module.css';

interface Props {
  /** The day; for a range, month or year entry, its first day. */
  date: string;
  /** The entry, or null for a day nothing has been written on yet (its first entry is made on the first save). */
  entry: Entry | null;
  today: string;
  /** Called with the key the card knew the entry by: its id, or the day's date before it was first saved. */
  onEntryChange: (key: string, entry: Entry | null) => void;
  /** Show the day's rating here (on one card per day: a rating belongs to the day, not to an entry). */
  showRating?: boolean;
  /** Open in the editor straight away. */
  startEditing?: boolean;
  /** Link the date to the day page (in the feed). */
  linkDate?: boolean;
  highlightToday?: boolean;
}

/** The server summarizes an entry 2 minutes after its last change, on a pass that runs every minute. */
const SUMMARY_DELAY_MS = 3.5 * 60_000;
const SUMMARY_CHECKS = 5;

// The editor (and its libraries) loads the first time someone writes.
const Editor = lazy(() => import('./Editor'));

const stateText: Record<SaveState, string> = {
  idle: '', pending: 'Editing…', saving: 'Saving…', saved: 'Saved', offline: 'Offline — will retry', error: 'Not saved', conflict: 'Changed elsewhere',
};

export default function DayCard({ date, entry, today, onEntryChange, startEditing, linkDate, highlightToday, showRating = true }: Props) {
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
  const [showPeriod, setShowPeriod] = useState(false);
  const [aiBusy, setAiBusy] = useState(false);
  const saverRef = useRef<EntrySaver | null>(null);
  const entryRef = useRef(entry);
  const changeRef = useRef(onEntryChange);
  useLayoutEffect(() => { entryRef.current = entry; changeRef.current = onEntryChange; });
  const menuRef = useRef<HTMLDivElement>(null);
  const articleRef = useRef<HTMLElement>(null);
  const focused = useSyncExternalStore(focusMode.subscribe, () => !!articleRef.current && focusMode.get() === articleRef.current);
  // Leaving the editor, or the card going away, ends focus mode.
  useEffect(() => {
    const el = articleRef.current;
    if (!editing) focusMode.exit(el);
    return () => focusMode.exit(el);
  }, [editing]);
  const toggleFocus = () => {
    const el = articleRef.current;
    if (!el) return;
    if (focused) focusMode.exit(el); else focusMode.enter(el);
  };

  const content = entry?.content ?? '';
  const empty = !content.trim();
  // An entry is addressed by its id; a day not written in yet by its date (which makes its first entry).
  const isPeriod = isPeriodEntry(entry);
  const key = entry ? entry.id : date;
  const keyRef = useRef(key);
  useLayoutEffect(() => { keyRef.current = key; }, [key]);
  const label = entry ? labelOf(entry) : longDate(date);
  const name = isPeriod ? entryName(entry!) : label;
  const end = entry && rangeEnd(entry);
  const rel = !isPeriod ? relativeDay(date, today)
    : end ? (entry!.title?.trim() ? `${label} · ${daysBetween(date, end) + 1} days` : `${daysBetween(date, end) + 1} days`)
    : entry!.title?.trim() ? `${label} · no exact day` : 'No exact day';
  const isToday = !isPeriod && date === today;
  const aiOn = !!settings?.aiEnabled && !!settings?.aiServerConfigured;
  // The text changed since the last summary: the server dropped it, and makes a new one once the entry is left alone.
  const summaryComing = aiOn && !!settings?.aiAutoSummary && !!entry?.aiStale && !empty && !entry.aiError;

  // One saver per editing session.
  useEffect(() => {
    if (!editing) return;
    const current = entryRef.current;
    // Saved by the card's current key: a new day's first save makes its entry, and later saves name that entry by its id.
    const saver = new EntrySaver({
      save: (text, base) => saveEntry(keyRef.current, text, base),
      onState: (s, d) => { setSaveState(s); setSaveDetail(d); },
      onSaved: e => { if (e) changeRef.current(keyRef.current, e); },
      onConflict: cur => setConflict({ current: cur }),
    }, { version: current?.version ?? 0, content: current?.content ?? '' });
    saverRef.current = saver;
    const off = unsaved.add(saver);
    return () => {
      void saver.flush().finally(() => { saver.dispose(); off(); });
      if (saverRef.current === saver) saverRef.current = null;
    };
  }, [editing, editorKey]);

  // Pick up the new summary once the server has had time to make it (not while editing: the saver owns the entry then).
  const waitFrom = summaryComing && !editing ? entry!.updatedAt : null;
  useEffect(() => {
    if (!waitFrom) return;
    let canceled = false, tries = 0, timer: ReturnType<typeof setTimeout>;
    const check = () => {
      entriesApi.get(key).then(e => {
        if (canceled) return;
        if (!e.aiStale || e.aiError || ++tries >= SUMMARY_CHECKS) changeRef.current(key, e);
        else timer = setTimeout(check, 60_000);
      }).catch(() => { if (!canceled && ++tries < SUMMARY_CHECKS) timer = setTimeout(check, 60_000); });
    };
    timer = setTimeout(check, Math.max(5_000, Date.parse(waitFrom) + SUMMARY_DELAY_MS - Date.now()));
    return () => { canceled = true; clearTimeout(timer); };
  }, [waitFrom, key]);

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
      onEntryChange(key, cur);
      setEditorKey(k => k + 1);
    }
  };

  const remove = async () => {
    setMenuOpen(false);
    const question = isPeriod ? `Delete “${name}”?` : `Delete this entry for ${label}?`;
    if (!(await confirmDialog(`${question}\n\nIt goes to the Trash, where you can restore it for 30 days.`))) return;
    saverRef.current?.dispose();
    try {
      await entriesApi.remove(key);
    } catch (err) {
      if (statusOf(err) !== 404) { await alertDialog(errorMessage(err, "The entry couldn't be deleted.")); return; }
    }
    setEditing(false);
    onEntryChange(key, null);
  };

  const summarize = async () => {
    setMenuOpen(false);
    await saverRef.current?.flush();
    setAiBusy(true);
    try {
      await aiApi.process(key);
      onEntryChange(key, await entriesApi.get(key));
      setShowSummary(true);
    } catch (err) {
      await alertDialog(errorMessage(err, "The AI couldn't summarize this entry."));
    } finally { setAiBusy(false); }
  };

  const onTags = useCallback((e: Entry) => { saverRef.current?.adopt(e); onEntryChange(key, e); }, [key, onEntryChange]);

  // Starring and rating aren't edits of the text: shown at once, put back if the server says no.
  const starred = !!entry?.starred;
  const toggleStar = async () => {
    const before = entryRef.current;
    if (before) onEntryChange(key, { ...before, starred: !starred });
    try {
      onTags(await entriesApi.star(key, !starred));
    } catch (err) {
      if (before) onEntryChange(key, before);
      await alertDialog(errorMessage(err, "That couldn't be changed."));
    }
  };
  const showMood = showRating && !isPeriod && !!settings?.moodEnabled;
  const moods = useSyncExternalStore(moodStore.subscribe, moodStore.get);
  useEffect(() => { if (showMood) moodStore.ensure(); }, [showMood]);
  const mood = moods.get(date) ?? null;
  const rate = async (m: number) => {
    const next = mood === m ? null : m;
    moodStore.set(date, next);
    try {
      moodStore.set(date, (await entriesApi.mood(date, next)).mood);
    } catch (err) {
      moodStore.set(date, mood);
      await alertDialog(errorMessage(err, "The rating couldn't be saved."));
    }
  };

  const restored = useCallback((e: Entry) => {
    setShowHistory(false);
    onEntryChange(key, e);
    setEditorKey(k => k + 1);
  }, [key, onEntryChange]);

  const heading = useMemo(() => (
    <h2 className={styles.date}>
      {linkDate ? <Link to={entry ? entryPath(entry) : `/day/${date}`}>{name}</Link> : name}
    </h2>
  ), [date, entry, name, linkDate]);

  const status = editing ? stateText[saveState] : '';
  return (
    <article ref={articleRef} className={`card ${styles.card} ${highlightToday && isToday ? styles.today : ''}`} aria-label={name} data-date={date} data-precision={entry?.precision ?? 'day'} data-key={key}
      onKeyDown={e => {
        if (editing && isFocusKey(e)) { e.preventDefault(); toggleFocus(); }
        else if (focused && e.key === 'Escape') { e.preventDefault(); focusMode.exit(articleRef.current); }
      }}>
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
          <button type="button" className={`btn btn-small btn-ghost ${styles.iconBtn} ${starred ? styles.starred : ''}`}
            aria-pressed={starred} aria-label={starred ? `Unstar ${name}` : `Star ${name}`} title={starred ? 'Starred' : 'Star'}
            onClick={() => void toggleStar()}>
            <Icon name="star" size={18} filled={starred} />
          </button>
          {editing && (
            <button type="button" className={`btn btn-small btn-ghost ${styles.iconBtn}`} aria-pressed={focused}
              aria-label={focused ? 'Leave focus mode' : 'Focus mode'} title={focused ? 'Leave focus mode (Esc)' : 'Focus mode (Ctrl+Shift+F)'}
              onClick={toggleFocus}>
              <Icon name="focus" size={18} />
            </button>
          )}
          {editing
            ? <button type="button" className="btn btn-small btn-primary" onClick={() => void finish()}>Done</button>
            : <button type="button" className="btn btn-small btn-ghost" onClick={() => setEditing(true)} aria-label={`Write for ${name}`}>
                <Icon name="edit" size={16} /> {empty ? 'Write' : 'Edit'}
              </button>}
          {entry && (
            <div className={styles.menuWrap} ref={menuRef}>
              <button type="button" className={`btn btn-small btn-ghost ${styles.iconBtn}`} aria-haspopup="menu" aria-expanded={menuOpen}
                aria-label="More for this entry" onClick={() => setMenuOpen(o => !o)}>
                <Icon name="more" size={20} />
              </button>
              {menuOpen && (
                <div className={styles.menu} role="menu">
                  <button role="menuitem" type="button" onClick={() => { setMenuOpen(false); setShowPeriod(true); }}><Icon name="calendar" size={18} /> {isPeriod ? 'Date and title' : 'Change the date'}</button>
                  <button role="menuitem" type="button" onClick={() => { setMenuOpen(false); setShowHistory(true); }}><Icon name="history" size={18} /> Earlier versions</button>
                  {aiOn && settings?.aiAutoSummary !== false && (
                    <button role="menuitem" type="button" onClick={() => void summarize()} disabled={empty}>
                      <Icon name="sparkle" size={18} /> {entry.summary ? 'Summarize again' : 'Summarize now'}
                    </button>
                  )}
                  <button role="menuitem" type="button" className={styles.danger} onClick={() => void remove()}><Icon name="trash" size={18} /> Delete this entry</button>
                </div>
              )}
            </div>
          )}
        </div>
      </header>

      {conflict && (
        <div className={`notice notice-warn ${styles.conflict}`} role="alert">
          <strong>This entry was changed on another device.</strong>
          <p>Choose which text to keep. The other one stays in this entry's earlier versions.</p>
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
              label={`Journal entry for ${name}`}
              placeholder={isToday ? 'How was today?' : isPeriod ? 'What do you remember?' : 'What happened this day?'}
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
        <PhotoGallery entry={entry} onChange={onTags} />
        {showMood && (
          <div className={styles.mood} role="group" aria-label={`How was ${isToday ? 'today' : 'this day'}?`}>
            <span className={styles.moodLabel}>{isToday ? 'How was today?' : 'How was it?'}</span>
            {MOODS.map(m => (
              <button key={m} type="button" className={`${styles.moodBtn} ${mood === m ? styles.moodOn : ''}`}
                style={mood === m ? { background: moodColor(m) } : undefined}
                aria-pressed={mood === m} aria-label={moodLabel(m)} title={moodLabel(m)} onClick={() => void rate(m)}>
                {m}
              </button>
            ))}
          </div>
        )}
        <TagEditor date={key} tags={entry?.tags ?? []} onChange={onTags}>
          <AddPhotos entryKey={key} count={entry?.photos?.length ?? 0} onChange={onTags} />
        </TagEditor>
        {entry?.summary && (
          <div className={styles.summary}>
            <button type="button" className={styles.summaryToggle} aria-expanded={showSummary} onClick={() => setShowSummary(s => !s)}>
              <Icon name="sparkle" size={15} /> AI summary
            </button>
            {showSummary && <p className={styles.summaryText}>{entry.summary}</p>}
          </div>
        )}
        {!entry?.summary && summaryComing && !aiBusy && (
          <p className={styles.summaryPending}><Icon name="sparkle" size={15} /> A new AI summary is made a couple of minutes after you stop writing.</p>
        )}
        {aiBusy && <p className="muted" role="status"><span className="spinner" /> Summarizing…</p>}
        {entry && !empty && (
          <p className={styles.meta}>
            {entry.wordCount.toLocaleString()} {entry.wordCount === 1 ? 'word' : 'words'} · edited {timeAgo(entry.updatedAt)}
          </p>
        )}
      </footer>

      {showPeriod && entry && (
        <PeriodDialog entry={entry} defaultDate={entry.date} onClose={() => setShowPeriod(false)}
          onSaved={async e => { setShowPeriod(false); await saverRef.current?.flush(); saverRef.current?.adopt(e); onEntryChange(key, e); }} />
      )}
      {showHistory && <RevisionsDialog date={key} label={name} onClose={() => setShowHistory(false)} onRestored={restored}
        beforeRestore={async () => { await saverRef.current?.flush(); }} />}
    </article>
  );
}
