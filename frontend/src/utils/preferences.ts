import type { EditorMode } from '../components/Editor';

/** Per-device conveniences only (never journal text): safe to lose. */
const KEY = 'journal.editorMode';
export function getEditorMode(): EditorMode {
  try { return localStorage.getItem(KEY) === 'markdown' ? 'markdown' : 'rich'; } catch { return 'rich'; }
}
export function setEditorMode(m: EditorMode) {
  try { localStorage.setItem(KEY, m); } catch { /* private mode */ }
}
