import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { voiceApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, VoiceNote } from '../api/types';
import { useAuth } from '../contexts/auth';
import { revealBlurred } from '../utils/blur';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { canRecord, clock, MAX_RECORDING_SECONDS, startRecording, type Recording } from '../utils/recorder';
import { voiceCache } from '../utils/voiceCache';
import Icon from './Icon';
import styles from './VoiceNotes.module.css';

export const MAX_VOICE_NOTES = 20;

/**
 * "Voice note": record, then keep it with the entry (encrypted, like photos). `entryKey` is the entry's id, or a day's
 * date (its first entry, made if there's none yet).
 */
export function RecordVoice({ entryKey, count, onChange }: { entryKey: string; count: number; onChange: (e: Entry) => void }) {
  const latest = useRef({ entryKey, onChange });
  useLayoutEffect(() => { latest.current = { entryKey, onChange }; });
  const [state, setState] = useState<'idle' | 'recording' | 'saving'>('idle');
  const [seconds, setSeconds] = useState(0);
  const rec = useRef<Recording | null>(null);

  useEffect(() => () => rec.current?.cancel(), []);
  useEffect(() => {
    if (state !== 'recording') return;
    const t = setInterval(() => setSeconds(Math.round((Date.now() - (rec.current?.startedAt ?? Date.now())) / 1000)), 500);
    return () => clearInterval(t);
  }, [state]);

  const keep = async () => {
    const r = rec.current;
    rec.current = null;
    if (!r) return;
    setState('saving');
    try {
      const { blob, seconds: s } = await r.stop();
      latest.current.onChange(await voiceApi.add(latest.current.entryKey, blob, s));
    } catch (err) {
      await alertDialog(errorMessage(err, "The voice note couldn't be kept."), { title: 'Voice note' });
    } finally { setState('idle'); }
  };
  const start = async () => {
    try {
      rec.current = await startRecording({ maxSeconds: MAX_RECORDING_SECONDS, onLimit: () => void keep() });
      setSeconds(0);
      setState('recording');
    } catch (err) { await alertDialog(err instanceof Error ? err.message : "The microphone couldn't be started.", { title: 'Voice note' }); }
  };
  const cancel = () => { rec.current?.cancel(); rec.current = null; setState('idle'); };

  if (!canRecord() || (count >= MAX_VOICE_NOTES && state === 'idle')) return null;
  if (state === 'recording') {
    return (
      <span className={styles.recording} role="group" aria-label="Recording a voice note">
        <span className={styles.dot} aria-hidden="true" /> <span aria-live="off">{clock(seconds)}</span>
        <button type="button" className="btn btn-small btn-primary" onClick={() => void keep()}><Icon name="stop" size={14} /> Stop and keep</button>
        <button type="button" className="btn btn-small btn-ghost" onClick={cancel}>Cancel</button>
      </span>
    );
  }
  return (
    <button type="button" className={styles.addBtn} disabled={state === 'saving'} onClick={() => void start()}>
      {state === 'saving' ? <><span className="spinner" /> Keeping…</> : <><Icon name="mic" size={14} /> Voice note</>}
    </button>
  );
}

/** An entry's voice notes: play, turn into text (added to the entry if the person wants), remove. */
export default function VoiceNotes({ entry, onChange, onAddText, blurred }: {
  entry: Entry | null; onChange: (e: Entry) => void; onAddText: (text: string) => void; blurred?: boolean;
}) {
  const notes = entry?.voiceNotes ?? [];
  if (notes.length === 0) return null;
  if (blurred) {
    return (
      <button type="button" className={styles.addBtn} onClick={() => void revealBlurred()}>
        <Icon name="eye" size={14} /> {notes.length === 1 ? '1 voice note' : `${notes.length} voice notes`} (blurred)
      </button>
    );
  }
  return (
    <ul className={styles.list} aria-label="Voice notes">
      {notes.map((n, i) => <VoiceNoteRow key={n.id} note={n} n={i + 1} onChange={onChange} onAddText={onAddText} />)}
    </ul>
  );
}

function VoiceNoteRow({ note, n, onChange, onAddText }: { note: VoiceNote; n: number; onChange: (e: Entry) => void; onAddText: (text: string) => void }) {
  const { settings } = useAuth();
  const canTranscribe = !!settings?.aiEnabled && !!settings.transcribeConfigured;
  const [src, setSrc] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [text, setText] = useState<string | null>(null);
  const [transcribing, setTranscribing] = useState(false);
  const audio = useRef<HTMLAudioElement>(null);

  const play = async () => {
    setLoading(true);
    try {
      setSrc(await voiceCache.url(note.id));
      requestAnimationFrame(() => { void audio.current?.play?.()?.catch(() => undefined); });
    } catch (err) { await alertDialog(errorMessage(err, "The voice note couldn't be loaded.")); }
    finally { setLoading(false); }
  };
  const transcribe = async () => {
    setTranscribing(true);
    try {
      const t = await voiceApi.transcribe(note.id);
      if (t.trim()) setText(t.trim());
      else await alertDialog('No words were heard in this voice note.');
    } catch (err) { await alertDialog(errorMessage(err, "This voice note couldn't be turned into text.")); }
    finally { setTranscribing(false); }
  };
  const remove = async () => {
    if (!(await confirmDialog('Remove this voice note for good?', { confirmLabel: 'Remove', danger: true }))) return;
    try {
      const e = await voiceApi.remove(note.id);
      voiceCache.forget(note.id);
      onChange(e);
    } catch (err) { await alertDialog(errorMessage(err, "The voice note couldn't be removed.")); }
  };

  const name = `Voice note ${n}${note.seconds ? `, ${clock(note.seconds)}` : ''}`;
  return (
    <li className={styles.note}>
      <div className={styles.row}>
        <Icon name="mic" size={15} />
        {src
          ? <audio ref={audio} className={styles.player} src={src} controls preload="metadata" aria-label={name} />
          : (
            <button type="button" className="btn btn-small" disabled={loading} onClick={() => void play()} aria-label={`Play ${name}`}>
              {loading ? <span className="spinner" /> : <Icon name="play" size={14} />} Play{note.seconds ? ` · ${clock(note.seconds)}` : ''}
            </button>
          )}
        {canTranscribe && text === null && (
          <button type="button" className="btn btn-small btn-ghost" disabled={transcribing} onClick={() => void transcribe()}>
            {transcribing ? <><span className="spinner" /> Listening…</> : 'Turn into text'}
          </button>
        )}
        <button type="button" className={styles.remove} aria-label={`Remove ${name}`} title="Remove" onClick={() => void remove()}><Icon name="trash" size={15} /></button>
      </div>
      {text !== null && (
        <div className={styles.transcript}>
          <p>{text}</p>
          <div className={styles.transcriptActions}>
            <button type="button" className="btn btn-small btn-primary" onClick={() => { onAddText(text); setText(null); }}>Add to the entry</button>
            <button type="button" className="btn btn-small btn-ghost" onClick={() => setText(null)}>Dismiss</button>
          </div>
        </div>
      )}
    </li>
  );
}
