import '@testing-library/jest-dom/vitest';
import { afterEach } from 'vitest';
import { cleanup } from '@testing-library/react';
import { dialogStore } from '../utils/dialogs';
import { reauthStore } from '../utils/reauth';

// jsdom doesn't lay pages out.
Element.prototype.scrollIntoView ??= function scrollIntoView() {};
window.scrollTo = (() => {}) as typeof window.scrollTo;

afterEach(() => {
  cleanup();
  dialogStore.clearAll();
  reauthStore.finish(null);
  try { localStorage.clear(); } catch { /* no storage */ }
});
