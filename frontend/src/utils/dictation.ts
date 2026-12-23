import type { Settings } from '../api/types';
import { canRecord } from './recorder';

/**
 * Dictation: talk instead of type. "server" records and sends it to the server's speech-to-text model (for people who
 * turned AI on); "browser" uses the browser's own speech recognition, which may send what's said to the browser's
 * maker, so it's offered only after saying so once.
 */
export type DictationMode = 'server' | 'browser' | null;

interface SpeechResultEvent { resultIndex: number; results: ArrayLike<{ isFinal: boolean; 0: { transcript: string } }> }
export interface Speech {
  continuous: boolean; interimResults: boolean; lang: string;
  onresult: ((e: SpeechResultEvent) => void) | null; onend: (() => void) | null; onerror: ((e: { error: string }) => void) | null;
  start(): void; stop(): void;
}
type SpeechCtor = new () => Speech;

export function browserSpeech(): SpeechCtor | null {
  if (typeof window === 'undefined') return null;
  const w = window as unknown as { SpeechRecognition?: SpeechCtor; webkitSpeechRecognition?: SpeechCtor };
  return w.SpeechRecognition ?? w.webkitSpeechRecognition ?? null;
}

export function dictationMode(s: Settings | null | undefined): DictationMode {
  if (s?.aiEnabled && s.transcribeConfigured && canRecord()) return 'server';
  return browserSpeech() ? 'browser' : null;
}

/** Whether the person has been told (on this device) that browser dictation may go to the browser's maker. A flag only. */
const TOLD = 'journal.browserDictationOk';
export const browserDictationOk = {
  get: () => { try { return localStorage.getItem(TOLD) === '1'; } catch { return false; } },
  set: () => { try { localStorage.setItem(TOLD, '1'); } catch { /* private mode */ } },
};

/** Joins dictated words onto text: a space between, unless at the start of a line. */
export const joinDictated = (before: string, words: string) => {
  const w = words.trim();
  if (!w) return '';
  return !before || /\s$/.test(before) ? w : ` ${w}`;
};
