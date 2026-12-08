import { useSyncExternalStore } from 'react';
import { entriesApi } from '../api/journal';
import { errorMessage } from '../api/client';
import { alertDialog } from './dialogs';
import { requestReauth } from './reauth';

/**
 * Showing blurred text. Blurred passages and entries stay blurred (and their real text off the page) until the person
 * confirms it's them; then everything blurred is shown on this device for a while, longer while they keep using the app
 * (30 minutes after they last did anything), until "Blur again", or until they sign out. Kept in memory only.
 */
let shownNow = false;   // what's shown: changed only by set(), so React sees one value between updates
let minutes = 30;
let timer: ReturnType<typeof setTimeout> | undefined;
let pending: Promise<boolean> | null = null;
let lastTouch = 0;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

const onActivity = () => {
  const now = Date.now();
  if (now - lastTouch < 15_000) return;
  lastTouch = now;
  if (shownNow) set(now + minutes * 60_000, false);
};

function set(t: number, notify = true) {
  const was = shownNow;
  if (timer) clearTimeout(timer);
  const left = t - Date.now();
  const shown = left > 0;
  shownNow = shown;
  if (shown) timer = setTimeout(() => set(0), left);
  if (shown && !was) { document.addEventListener('pointerdown', onActivity, true); document.addEventListener('keydown', onActivity, true); }
  if (!shown) { document.removeEventListener('pointerdown', onActivity, true); document.removeEventListener('keydown', onActivity, true); }
  if (notify || shown !== was) emit();
}

export const blurReveal = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  shown: () => shownNow,
  /** Asks the person to confirm it's them (unless blurred text is shown already). Resolves true once it's shown. */
  show(): Promise<boolean> {
    if (blurReveal.shown()) return Promise.resolve(true);
    pending ??= (async () => {
      const token = await requestReauth('Confirm it\'s you to show blurred text.');
      if (!token) return false;
      const r = await entriesApi.showBlurred(token);
      minutes = r.minutes || 30;
      set(Date.now() + minutes * 60_000);
      return true;
    })().finally(() => { pending = null; });
    return pending;
  },
  /** "Blur again" (and signing out). */
  hide: () => set(0),
};

/** Shows blurred text after confirming it's the person, saying so if that fails. Resolves whether it's shown. */
export async function revealBlurred(): Promise<boolean> {
  try { return await blurReveal.show(); }
  catch (err) { await alertDialog(errorMessage(err, "Blurred text couldn't be shown.")); return false; }
}

export const useBlurShown = () => useSyncExternalStore(blurReveal.subscribe, blurReveal.shown);
