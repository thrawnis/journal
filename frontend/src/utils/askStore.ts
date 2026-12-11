import type { AskCoverage, AskProgress, AskSource } from '../api/types';

/**
 * The Ask conversation lives only in this tab's memory: it survives moving
 * between pages (so you can open a source and come back) but is never stored
 * on the server or in the browser, and is wiped on sign-out.
 */
export interface AskMessage {
  id: number;
  question: string;
  answer?: string;
  sources?: AskSource[];
  range?: { from: string | null; to: string | null };
  method?: string;
  coverage?: AskCoverage | null;
  /** Where it has got to, while it's being answered. */
  progress?: AskProgress;
  error?: string;
  pending?: boolean;
}

let messages: AskMessage[] = [];
let nextId = 1;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

export const askStore = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => messages,
  add(question: string): AskMessage {
    const m: AskMessage = { id: nextId++, question, pending: true };
    messages = [...messages, m];
    emit();
    return m;
  },
  update(id: number, patch: Partial<AskMessage>) {
    messages = messages.map(m => (m.id === id ? { ...m, ...patch } : m));
    emit();
  },
  remove(id: number) { messages = messages.filter(m => m.id !== id); emit(); },
};

/**
 * The question being answered. It lives here, not in the page, so it carries on while the person looks at other
 * pages (answering can take minutes); it's stopped by Stop, a new conversation, or signing out.
 */
let inFlight: AbortController | null = null;
export function startAsking(): AbortController { inFlight?.abort(); inFlight = new AbortController(); return inFlight; }
export function stopAsking() { inFlight?.abort(); inFlight = null; }

export function clearAskHistory() { stopAsking(); messages = []; emit(); }

/** The last few finished turns, sent so follow-up questions make sense. */
export function historyFor(list: AskMessage[], max = 6) {
  return list.filter(m => m.answer && !m.error).slice(-max).map(m => ({ question: m.question, answer: m.answer! }));
}
