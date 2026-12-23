/**
 * Recording from the microphone in the browser (voice notes, dictation). Nothing is kept on the device: the recording
 * lives in memory until it's sent.
 */
export const MAX_RECORDING_SECONDS = 600;

export const canRecord = () =>
  typeof navigator !== 'undefined' && !!navigator.mediaDevices?.getUserMedia && typeof MediaRecorder !== 'undefined';

/** The best kind of recording this browser makes (Opus in WebM, else MP4 on Safari, else Ogg). */
export function recordingType(): string | undefined {
  if (typeof MediaRecorder === 'undefined' || typeof MediaRecorder.isTypeSupported !== 'function') return undefined;
  return ['audio/webm;codecs=opus', 'audio/webm', 'audio/mp4', 'audio/ogg;codecs=opus'].find(t => MediaRecorder.isTypeSupported(t));
}

export interface Recording {
  /** Stops and gives the recording and its length. */
  stop(): Promise<{ blob: Blob; seconds: number }>;
  /** Stops and throws it away. */
  cancel(): void;
  readonly startedAt: number;
}

/** Starts recording (asking for the microphone the first time). Stops on its own after `maxSeconds`, calling `onLimit`. */
export async function startRecording(opts: { maxSeconds?: number; onLimit?: () => void } = {}): Promise<Recording> {
  let stream: MediaStream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  } catch (err) {
    const name = (err as { name?: string })?.name;
    throw new Error(name === 'NotAllowedError' || name === 'SecurityError'
      ? 'The microphone is blocked for this site. Allow it in your browser\'s site settings, then try again.'
      : name === 'NotFoundError' ? 'No microphone was found.' : 'The microphone couldn\'t be started.', { cause: err });
  }
  const type = recordingType();
  const rec = new MediaRecorder(stream, type ? { mimeType: type } : undefined);
  const chunks: Blob[] = [];
  rec.ondataavailable = e => { if (e.data.size > 0) chunks.push(e.data); };
  const startedAt = Date.now();
  let done: Promise<{ blob: Blob; seconds: number }> | null = null;
  const finish = () => {
    done ??= new Promise(resolve => {
      rec.onstop = () => {
        stream.getTracks().forEach(t => t.stop());
        resolve({ blob: new Blob(chunks, { type: (rec.mimeType || type || 'audio/webm').split(';')[0] }), seconds: Math.round((Date.now() - startedAt) / 1000) });
      };
      if (rec.state !== 'inactive') rec.stop(); else rec.onstop?.(new Event('stop'));
    });
    return done;
  };
  const limit = setTimeout(() => { opts.onLimit?.(); }, (opts.maxSeconds ?? MAX_RECORDING_SECONDS) * 1000);
  rec.start(1000);
  return {
    startedAt,
    stop: () => { clearTimeout(limit); return finish(); },
    cancel: () => { clearTimeout(limit); void finish(); chunks.length = 0; },
  };
}

/** "1:05". */
export const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(Math.floor(seconds % 60)).padStart(2, '0')}`;
