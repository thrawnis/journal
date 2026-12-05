/**
 * Focus mode: one entry fills the screen while it's being written; the top bar,
 * calendar and every other card are hidden. The card being written is marked
 * `data-focused`, each element above it `data-focus-path`, and index.css hides
 * everything else beside that path (dialogs excepted). Nothing is stored.
 */
let current: HTMLElement | null = null;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

function clear() {
  document.documentElement.removeAttribute('data-focus');
  document.querySelectorAll('[data-focus-path]').forEach(el => el.removeAttribute('data-focus-path'));
  current?.removeAttribute('data-focused');
  current = null;
}

export const focusMode = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => current,
  enter(el: HTMLElement) {
    clear();
    current = el;
    el.setAttribute('data-focused', '');
    for (let p = el.parentElement; p; p = p.parentElement) p.setAttribute('data-focus-path', '');
    document.documentElement.setAttribute('data-focus', '');
    emit();
    el.scrollIntoView?.({ block: 'start' });
  },
  /** Leaves focus mode (only if `el`, when given, is the focused one). */
  exit(el?: HTMLElement | null) {
    if (!current || (el && el !== current)) return;
    const was = current;
    clear();
    emit();
    was.scrollIntoView?.({ block: 'start' });
  },
};

/** Ctrl+Shift+F (⌘+Shift+F on a Mac) turns focus mode on and off while writing. */
export const isFocusKey = (e: { key: string; shiftKey: boolean; ctrlKey: boolean; metaKey: boolean; altKey: boolean }) =>
  e.shiftKey && (e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 'f';
