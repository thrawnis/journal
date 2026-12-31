import { lazy, Suspense, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore, type CSSProperties } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { aiApi, entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import { saveEntry } from '../utils/saveEntry';
import type { Entry, TagSummary } from '../api/types';
import { useAuth } from '../contexts/auth';
import { ConflictError, EntrySaver, type SaveState } from '../utils/entrySaver';
import { revealBlurred, useBlurShown } from '../utils/blur';
import { blurQuotes, isBlurred, TOPIC_LABELS } from '../utils/blurText';
import BlurredText from './BlurredText';
import { unsaved } from '../utils/unsaved';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { cardDate, daysBetween, longDate, relativeDay, timeAgo } from '../utils/dates';
import { getEditorMode, setEditorMode } from '../utils/preferences';
import type { EditorMode } from './Editor';
import MarkdownView from './MarkdownView';
import TagEditor from './TagEditor';
import StartHelp from './StartHelp';
import PhotoGallery, { AddPhotos } from './PhotoGallery';
import VoiceNotes, { RecordVoice } from './VoiceNotes';
import { dictationMode } from '../utils/dictation';
import { newDraftId, offlineDrafts } from '../utils/offlineDrafts';
import RevisionsDialog from './RevisionsDialog';
import PeriodDialog from './PeriodDialog';
import { entryName, entryPath, isPeriodEntry, labelOf, rangeEnd, feedPath } from '../utils/period';
import { MOODS, moodColor, moodLabel } from '../utils/mood';
import { moodStore } from '../utils/moodStore';
import { focusMode, isFocusKey } from '../utils/focusMode';
import { addJournal, hashJournals, journalPart, removeJournal, startIn, startPart } from '../utils/sections';
import { tagStore } from '../utils/tagStore';
import { journalColor } from '../utils/journals';
import { privateJournalOf } from '../utils/privateEntry';
import PrivateLabel from './PrivateLabel';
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
  /** The card above is another entry for the same day: the date is shown small, as it's already been given. */
  continued?: boolean;
  /** The day still has separate entries (from before a day had one): says so, with a way to combine them. */
  separate?: boolean;
  /** The journal being viewed: only its part of the entry is shown, when hashtags divide it (editing opens all of it). */
  journal?: TagSummary;
  /** With `startEditing`: opens with a new part for this journal started at the end. */
  addPart?: TagSummary;
  /** An entry in a private journal starts closed (its date and journal only); with this it starts open. */
  open?: boolean;
}

/** The server summarizes an entry 2 minutes after its last change, on a pass that runs every minute. */
const SUMMARY_DELAY_MS = 3.5 * 60_000;
const SUMMARY_CHECKS = 5;

// The editor (and its libraries) loads the first time someone writes.
const Editor = lazy(() => import('./Editor'));

const stateText: Record<SaveState, string> = {
  idle: '', pending: 'Editing…', saving: 'Saving…', saved: 'Saved', offline: 'Offline — will retry', error: 'Not saved', conflict: 'Changed elsewhere',
};

export default function DayCard({ date, entry, today, onEntryChange, startEditing, linkDate, highlightToday, showRating = true, continued = false, separate = false, journal, addPart, open = false }: Props) {
  const { settings } = useAuth();
  const navigate = useNavigate();
  const [editing, setEditing] = useState(!!startEditing && !entry?.blurred);
  // Whether an entry in a private journal has been opened or closed by hand here.
  const [opened, setOpened] = useState<boolean | null>(startEditing ? true : null);
  const [saveState, setSaveState] = useState<SaveState>('idle');
  const [saveDetail, setSaveDetail] = useState<string>();
  const [conflict, setConflict] = useState<{ current: Entry | null } | null>(null);
  const [editorKey, setEditorKey] = useState(0);
  // Text put in from a template or prompt: what the editor opens with (until editing ends), and whether it's a prompt.
  const [inserted, setInserted] = useState<{ text: string; prompt: boolean } | null>(() => {
    const text = addPart && entry ? startPart(entry.content, hashJournals(tagStore.get()), addPart.name, entry.tags.some(t => t.id === addPart.id && t.source !== 'section')) : null;
    return text ? { text, prompt: true } : null;
  });
  const pendingInsert = useRef<string | null>(null);
  // Something has been written in the open editor (so the template and prompt help goes away).
  const [typed, setTyped] = useState(false);
  const [mode, setMode] = useState<EditorMode>(getEditorMode);
  const [menuOpen, setMenuOpen] = useState(false);
  const [showHistory, setShowHistory] = useState(false);
  const [showSummary, setShowSummary] = useState(false);
  const [showPeriod, setShowPeriod] = useState(false);
  const [aiBusy, setAiBusy] = useState(false);
  const [blurBusy, setBlurBusy] = useState(false);
  const blurShown = useBlurShown();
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
  const blurredWhole = !!entry?.blurred;
  const anyBlur = isBlurred(entry);
  // A blurred entry is shown (to edit it) only once the person confirms it's them.
  const startEdit = async () => {
    if (blurredWhole && !blurShown && !(await revealBlurred())) return;
    setOpened(true);
    setEditing(true);
  };
  const empty = !content.trim();
  // Entries in private journals are shown closed, in the journal's color, until opened: none of the writing is on the page.
  const secret = privateJournalOf(entry);
  const closed = !!secret && !(opened ?? open) && !editing && !conflict;
  const allTags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const [showWhole, setShowWhole] = useState(false);
  // New writing starts in a journal, by its hashtag: the one being viewed, or the default one.
  const newIn = secret ? undefined : [addPart, journal, allTags.find(t => t.isDefault)].find(t => t && !t.private && hashJournals(allTags).some(j => j.id === t.id));
  if (editing && empty && !typed && !inserted && newIn) {
    // (Only shown so far: it's saved with the first words.)
    setInserted({ text: startIn(newIn.name, hashJournals(allTags)), prompt: true });
    setEditorKey(k => k + 1);
  }
  const inNew = (text: string) => (newIn ? startIn(newIn.name, hashJournals(allTags), text) : text);
  const part = useMemo(() => (journal
    ? journalPart(content, hashJournals(allTags), journal.name, entry?.tags.some(t => t.id === journal.id && t.source !== 'section') ?? false)
    : null), [journal, content, allTags, entry?.tags]);
  // An entry is addressed by its id; a day not written in yet by its date (which makes its first entry).
  const isPeriod = isPeriodEntry(entry);
  const key = entry ? entry.id : date;
  const keyRef = useRef(key);
  useLayoutEffect(() => { keyRef.current = key; }, [key]);
  const dateRef = useRef(date);
  useLayoutEffect(() => { dateRef.current = date; }, [date]);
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
    // Unsaved writing is also kept on the device, sealed (offline writing), until the server has it.
    const draftId = newDraftId();
    const saver = new EntrySaver({
      save: (text, base) => saveEntry(keyRef.current, text, base),
      onState: (s, d) => { setSaveState(s); setSaveDetail(d); },
      onSaved: e => { if (e) changeRef.current(keyRef.current, e); },
      onConflict: cur => setConflict({ current: cur }),
      draft: {
        keep: (text, base) => {
          const e = entryRef.current;
          void offlineDrafts.keep({ id: draftId, key: keyRef.current, period: e?.period ?? dateRef.current, baseVersion: base, text, label: e ? labelOf(e) : longDate(dateRef.current) });
        },
        clear: () => void offlineDrafts.drop(draftId),
      },
    }, { version: current?.version ?? 0, content: current?.content ?? '' });
    saverRef.current = saver;
    // A template or prompt was just put in: an edit like any other.
    if (pendingInsert.current !== null) { saver.update(pendingInsert.current); pendingInsert.current = null; }
    const off = unsaved.add(saver);
    return () => {
      void saver.flush().finally(() => { saver.dispose(); offlineDrafts.release(draftId); off(); });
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
    setInserted(null);
    setTyped(false);
  }, []);

  // Start from a template or prompt: opens the editor with it (a blank entry only).
  const insert = (text: string, prompt: boolean) => {
    pendingInsert.current = text;
    setInserted({ text, prompt });
    setTyped(true);
    setEditorKey(k => k + 1);
    setEditing(true);
  };
  // A voice note's words, added at the end of the entry: the editor opens with them, saved like typing.
  const appendText = async (text: string) => {
    if (blurredWhole && !blurShown && !(await revealBlurred())) return;
    const s = saverRef.current;
    if (s) await s.flush();
    const base = (s ? s.text : entryRef.current?.content ?? '').trimEnd();
    insert(base ? `${base}\n\n${text}` : inNew(text), false);
  };
  // Puts the entry in a journal, or takes it out, by its hashtag in the text: an edit like any other.
  const setJournal = async (journalName: string, on: boolean) => {
    if (blurredWhole && !blurShown && !(await revealBlurred())) return;
    const s = saverRef.current;
    if (s) await s.flush();
    const before = s ? s.text : entryRef.current?.content ?? '';
    const known = hashJournals(tagStore.get());
    const added = on ? addJournal(before, known, journalName) : null;
    const next = on ? added?.text : removeJournal(before, known, journalName);
    if (next === undefined || next === null) return;
    // A new part opens in the editor, ready to write in.
    if (s || (added && !added.whole)) { insert(next, !!added && !added.whole); return; }
    try {
      const r = await saveEntry(keyRef.current, next, entryRef.current?.version ?? 0);
      if (r.entry) onEntryChange(key, r.entry);
    } catch (err) {
      if (err instanceof ConflictError) {
        if (err.current) onEntryChange(key, err.current);
        await alertDialog('This entry was just changed on another device, so its journal wasn\'t. Have a look and try again.');
      } else await alertDialog(errorMessage(err, "The journal couldn't be changed."));
    }
  };

  // Blurred text hidden again (timed out, "Blur again"): a blurred entry being edited closes, saved, so it's blurred again.
  useEffect(() => {
    if (editing && blurredWhole && !blurShown) void finish();
  }, [editing, blurredWhole, blurShown, finish]);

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

  // Blurring a whole entry isn't an edit of its text (like a star). Stopping shows it, so that needs the person first.
  const setBlurred = async (blurred: boolean) => {
    setMenuOpen(false);
    if (!blurred && !blurShown && !(await revealBlurred())) return;
    setBlurBusy(true);
    try {
      onTags(await entriesApi.blur(key, blurred));
    } catch (err) {
      await alertDialog(errorMessage(err, "That couldn't be changed."));
    } finally { setBlurBusy(false); }
  };

  // The AI's suggestion of what to blur: nothing changes unless the person says yes.
  const suggestion = !closed && !editing && entry?.blurSuggestion && !blurredWhole ? entry.blurSuggestion : null;
  const blurParts = async () => {
    if (!entry || !suggestion) return;
    const next = blurQuotes(content, suggestion.parts.map(p => p.quote));
    setBlurBusy(true);
    try {
      if (next === content) { await entriesApi.dismissBlurSuggestion(entry.id); onEntryChange(key, { ...entry, blurSuggestion: null }); return; }
      const r = await saveEntry(key, next, entry.version);
      if (r.entry) onEntryChange(key, r.entry);
    } catch (err) {
      if (err instanceof ConflictError) {
        if (err.current) onEntryChange(key, err.current);
        await alertDialog('This entry was just changed on another device, so nothing was blurred. Have a look and try again.');
      } else await alertDialog(errorMessage(err, "That couldn't be blurred."));
    } finally { setBlurBusy(false); }
  };
  const blurAll = async () => {
    if (!entry) return;
    setBlurBusy(true);
    try {
      const e = await entriesApi.blur(key, true);
      await entriesApi.dismissBlurSuggestion(entry.id).catch(() => undefined);
      onTags({ ...e, blurSuggestion: null });
    } catch (err) {
      await alertDialog(errorMessage(err, "That couldn't be blurred."));
    } finally { setBlurBusy(false); }
  };
  const noThanks = async () => {
    if (!entry) return;
    setBlurBusy(true);
    try {
      await entriesApi.dismissBlurSuggestion(entry.id);
      onEntryChange(key, { ...entry, blurSuggestion: null });
    } catch (err) {
      await alertDialog(errorMessage(err, "That couldn't be saved."));
    } finally { setBlurBusy(false); }
  };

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

  // Days are headed without this year's year ("Wednesday, December 16"); the full date stays in the card's label.
  const shown = isPeriod ? (closed && entry ? labelOf(entry) : name) : continued ? `Another entry · ${cardDate(date, today)}` : cardDate(date, today);
  const heading = useMemo(() => (
    <h2 className={`${styles.date} ${continued ? styles.dateSmall : ''}`}>
      {linkDate ? <Link to={entry ? entryPath(entry) : `/day/${date}`}>{shown}</Link> : shown}
    </h2>
  ), [date, entry, shown, linkDate, continued]);

  const moodRow = showMood && (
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
  );

  const status = editing ? stateText[saveState] : '';
  return (
    <article ref={articleRef} className={`card ${styles.card} ${highlightToday && isToday ? styles.today : ''} ${secret ? styles.secret : ''}`} style={secret ? { '--secret': journalColor(secret.color) } as CSSProperties : undefined} aria-label={closed && entry ? labelOf(entry) : name} data-date={date} data-precision={entry?.precision ?? 'day'} data-key={key}
      onKeyDown={e => {
        if (editing && isFocusKey(e)) { e.preventDefault(); toggleFocus(); }
        else if (focused && e.key === 'Escape') { e.preventDefault(); focusMode.exit(articleRef.current); }
      }}>
      <header className={styles.head}>
        <div className={styles.titles}>
          {rel && !continued && <span className={styles.rel}>{rel}</span>}
          {heading}
        </div>
        {closed && <button type="button" className="btn btn-small" onClick={() => setOpened(true)} aria-label={`Show the private entry for ${labelOf(entry!)}`}>Show</button>}
        {!closed && <>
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
            : <button type="button" className={`btn btn-small btn-ghost ${styles.editBtn}`} onClick={() => void startEdit()} aria-label={`Write for ${name}`}>
                <Icon name="edit" size={16} /> <span className={styles.btnText}>{empty ? 'Write' : 'Edit'}</span>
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
                  {secret && !editing && <button role="menuitem" type="button" onClick={() => { setMenuOpen(false); setOpened(false); }}><Icon name="lock" size={18} /> Close this entry</button>}
                  <button role="menuitem" type="button" disabled={blurBusy} onClick={() => void setBlurred(!blurredWhole)}>
                    <Icon name={blurredWhole ? 'eye' : 'blur'} size={18} /> {blurredWhole ? 'Stop blurring this entry' : 'Blur this entry'}
                  </button>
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
        </div></>}
      </header>

      {conflict && (
        <div className={`notice notice-warn ${styles.conflict}`} role="alert">
          <strong>This entry was changed on another device.</strong>
          <p>Choose which text to keep. The other one stays in this entry's earlier versions.</p>
          {conflict.current && <details><summary>See the other version</summary><MarkdownView markdown={conflict.current.content} blurred={blurredWhole} /></details>}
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

      {suggestion && (
        <div className={`notice ${styles.blurSuggest}`} role="region" aria-label="Blur suggestion">
          <p>
            <Icon name="blur" size={16} />{' '}
            {suggestion.parts.length === 0 ? 'This entry may be sensitive'
              : suggestion.parts.length === 1 ? 'Part of this entry may be sensitive' : `${suggestion.parts.length} parts of this entry may be sensitive`}
            {suggestion.parts.length > 0 && ` (${[...new Set(suggestion.parts.map(p => TOPIC_LABELS[p.topic] ?? p.topic))].join(', ')})`}.
            {' '}{suggestion.parts.length === 0 ? 'Blur it, so it stays' : suggestion.parts.length === 1 ? 'Blur it, so it stays' : 'Blur them, so they stay'} hidden until you confirm it's you?
          </p>
          {suggestion.parts.length > 0 && (
            <details>
              <summary>Which {suggestion.parts.length === 1 ? 'part' : 'parts'}?</summary>
              <ul>{suggestion.parts.map(p => <li key={p.quote}>“{p.quote}”</li>)}</ul>
            </details>
          )}
          <div className="row">
            {suggestion.parts.length > 0 && (
              <button type="button" className="btn btn-small btn-primary" disabled={blurBusy} onClick={() => void blurParts()}>
                {suggestion.parts.length === 1 ? 'Blur it' : 'Blur these parts'}
              </button>
            )}
            <button type="button" className={`btn btn-small ${suggestion.parts.length ? '' : 'btn-primary'}`} disabled={blurBusy} onClick={() => void blurAll()}>Blur the whole entry</button>
            <button type="button" className="btn btn-small btn-ghost" disabled={blurBusy} onClick={() => void noThanks()}>No thanks</button>
          </div>
        </div>
      )}

      {separate && continued && (
        <p className={styles.partNote}>This day has separate entries, from before a day had one. <Link to="/combine">Combine them</Link></p>
      )}

      {closed && <div className={styles.closed}><PrivateLabel journal={secret} />{moodRow}</div>}
      {!closed && <><div className={styles.body}>
        {editing
          ? <Suspense fallback={<p className="muted"><span className="spinner" /> Opening the editor…</p>}>
            {empty && !typed && <StartHelp onInsert={(t, prompt) => insert(inNew(t), prompt)} isDay={!isPeriod} />}
            <Editor key={editorKey} initial={inserted?.text ?? content} newLineAtEnd={inserted?.prompt} mode={mode} onModeChange={changeMode} autoFocus dictation={dictationMode(settings)}
              label={`Journal entry for ${name}`}
              placeholder={isToday ? 'How was today?' : isPeriod ? 'What do you remember?' : 'What happened this day?'}
              onChange={md => { saverRef.current?.update(md); setTyped(md.trim().length > 0); }}
              onBlur={() => void saverRef.current?.flush()}
              blurHidden={!blurShown} onReveal={() => void revealBlurred()} /></Suspense>
          : empty
            ? <>
                <StartHelp onInsert={(t, prompt) => insert(inNew(t), prompt)} isDay={!isPeriod} />
                <button type="button" className={styles.empty} onClick={() => void startEdit()}>
                  {isToday ? 'How was today? Tap to write…' : 'Nothing written yet. Tap to write…'}
                </button>
              </>
            : <>
                <div className={styles.read} onDoubleClick={() => void startEdit()}><MarkdownView markdown={showWhole ? content : part ?? content} blurred={blurredWhole} /></div>
                {part !== null && (
                  <p className={styles.partNote}>
                    {showWhole ? 'Showing the whole entry.' : `Only the ${journal!.name} part of this entry.`}{' '}
                    <button type="button" className="btn btn-small btn-ghost" onClick={() => setShowWhole(w => !w)}>
                      {showWhole ? `Show only ${journal!.name}` : 'Show the whole entry'}
                    </button>
                  </p>
                )}
              </>}
      </div>

      {/* Always shown, so a day can be tagged before (or without) writing in it. */}
      <footer className={styles.foot}>
        <PhotoGallery entry={entry} onChange={onTags} blurred={blurredWhole} />
        <VoiceNotes entry={entry} onChange={onTags} onAddText={t => void appendText(t)} blurred={blurredWhole && !blurShown} />
        <div className={styles.actions}>
        {moodRow}
        <TagEditor date={key} tags={entry?.tags ?? []} onChange={onTags} onJournal={setJournal}
          canLeave={n => removeJournal(content, hashJournals(allTags), n) !== null}>
          <AddPhotos entryKey={key} count={entry?.photos?.length ?? 0} onChange={onTags} />
          <RecordVoice entryKey={key} count={entry?.voiceNotes?.length ?? 0} onChange={onTags} />
        </TagEditor>
        </div>
        {entry?.summary && (
          <div className={styles.summary}>
            <button type="button" className={styles.summaryToggle} aria-expanded={showSummary} onClick={() => setShowSummary(s => !s)}>
              <Icon name="sparkle" size={15} /> AI summary
            </button>
            {showSummary && <p className={styles.summaryText}><BlurredText text={entry.summary} blurred={anyBlur} /></p>}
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
      </footer></>}

      {showPeriod && entry && (
        <PeriodDialog entry={entry} defaultDate={entry.date} onClose={() => setShowPeriod(false)} beforeSave={async () => { await saverRef.current?.flush(); return !['offline', 'error', 'conflict'].includes(saverRef.current?.state ?? ''); }}
          onSaved={async e => {
            setShowPeriod(false);
            // It became part of another day's entry: go there.
            if (e.id !== entry.id) { setEditing(false); onEntryChange(key, null); navigate(feedPath(e)); return; }
            await saverRef.current?.flush(); saverRef.current?.adopt(e); onEntryChange(key, e);
          }} />
      )}
      {showHistory && <RevisionsDialog date={key} label={name} blurred={blurredWhole} onClose={() => setShowHistory(false)} onRestored={restored}
        beforeRestore={async () => { await saverRef.current?.flush(); }} />}
    </article>
  );
}
