import { useEffect, useRef, useState } from 'react';
import { voiceApi } from '../api/journal';
import { errorMessage } from '../api/client';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { browserDictationOk, browserSpeech, type DictationMode, type Speech } from '../utils/dictation';
import { clock, startRecording, type Recording } from '../utils/recorder';
import Icon from './Icon';
import styles from './Editor.module.css';

/**
 * The editor's microphone: talk, and the words are put in where the cursor is. With the server's speech to text
 * the recording is sent when you stop (and not kept); with the browser's own, words come as you speak.
 */
export default function Dictate({ mode, onText }: { mode: Exclude<DictationMode, null>; onText: (words: string) => void }) {
  const [state, setState] = useState<'idle' | 'listening' | 'writing'>('idle');
  const [seconds, setSeconds] = useState(0);
  const rec = useRef<Recording | null>(null);
  const speech = useRef<Speech | null>(null);
  const onTextRef = useRef(onText);
  useEffect(() => { onTextRef.current = onText; });

  // Leaving the editor stops listening (a recording in progress is thrown away).
  useEffect(() => () => { rec.current?.cancel(); speech.current?.stop(); }, []);
  useEffect(() => {
    if (state !== 'listening' || mode !== 'server') return;
    const t = setInterval(() => setSeconds(Math.round((Date.now() - (rec.current?.startedAt ?? Date.now())) / 1000)), 500);
    return () => clearInterval(t);
  }, [state, mode]);

  const stopServer = async () => {
    const r = rec.current;
    rec.current = null;
    if (!r) return;
    setState('writing');
    try {
      const { blob } = await r.stop();
      const text = await voiceApi.dictate(blob);
      if (text.trim()) onTextRef.current(text);
      else await alertDialog("No words were heard. Try again a little closer to the microphone.", { title: 'Dictation' });
    } catch (err) {
      await alertDialog(errorMessage(err, "What you said couldn't be turned into text."), { title: 'Dictation' });
    } finally { setState('idle'); }
  };

  const start = async () => {
    if (mode === 'server') {
      try {
        rec.current = await startRecording({ maxSeconds: 300, onLimit: () => void stopServer() });
        setSeconds(0);
        setState('listening');
      } catch (err) { await alertDialog(err instanceof Error ? err.message : 'The microphone couldn\'t be started.', { title: 'Dictation' }); }
      return;
    }
    if (!browserDictationOk.get()) {
      const ok = await confirmDialog(
        "Dictation here uses your browser's own speech recognition. Your browser may send what you say to its maker (Google for Chrome, Apple for Safari) to turn it into text. Your journal itself isn't sent. Use it?",
        { title: 'Dictation', confirmLabel: 'Use dictation' });
      if (!ok) return;
      browserDictationOk.set();
    }
    const Ctor = browserSpeech();
    if (!Ctor) return;
    const s = new Ctor();
    s.continuous = true;
    s.interimResults = false;
    s.lang = navigator.language || 'en-US';
    s.onresult = e => {
      for (let i = e.resultIndex; i < e.results.length; i++) if (e.results[i].isFinal) onTextRef.current(e.results[i][0].transcript);
    };
    s.onerror = e => {
      if (e.error === 'not-allowed' || e.error === 'service-not-allowed') void alertDialog('The microphone is blocked for this site. Allow it in your browser\'s site settings, then try again.', { title: 'Dictation' });
    };
    s.onend = () => { speech.current = null; setState('idle'); };
    speech.current = s;
    s.start();
    setState('listening');
  };

  const stop = () => {
    if (mode === 'server') void stopServer();
    else speech.current?.stop();
  };

  const label = state === 'listening' ? 'Stop dictating' : state === 'writing' ? 'Turning speech into text' : 'Dictate';
  return (
    <button type="button" className={`${styles.tool} ${state !== 'idle' ? styles.on : ''}`} aria-pressed={state === 'listening'} aria-label={label}
      title={state === 'idle' ? 'Dictate: talk, and the words go where the cursor is' : label} disabled={state === 'writing'}
      onClick={() => (state === 'listening' ? stop() : void start())} data-listening={state === 'listening' || undefined}>
      {state === 'writing' ? <span className="spinner" /> : <Icon name={state === 'listening' ? 'stop' : 'mic'} size={18} />}
      {state === 'listening' && mode === 'server' && <span className={styles.toolText}>{clock(seconds)}</span>}
    </button>
  );
}
