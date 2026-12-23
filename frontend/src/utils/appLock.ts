import { useEffect } from 'react';
import { authApi } from '../api/auth';

/** How often, at most, the app tells the server it's being used. */
export const ACTIVE_PING_MS = 60_000;
const INPUT_EVENTS = ['pointerdown', 'keydown', 'wheel', 'touchstart', 'scroll'] as const;

/**
 * The app lock while the app is open: tells the server it's in use (at most once a minute, only while the person
 * is doing something), and locks it after `minutes` away: in the background, or with no taps, keys or scrolling.
 * Does nothing while `minutes` is 0 (the lock is off) or `enabled` is false.
 */
export function useAppLock(enabled: boolean, minutes: number, lock: () => void) {
  useEffect(() => {
    if (!enabled || minutes <= 0) return;
    const limit = minutes * 60_000;
    let lastInput = Date.now();
    let lastPing = 0;
    let hiddenAt = document.visibilityState === 'hidden' ? Date.now() : 0;

    const onInput = () => {
      lastInput = Date.now();
      if (lastInput - lastPing < ACTIVE_PING_MS) return;
      lastPing = lastInput;
      authApi.active().catch(() => undefined);
    };
    const onVisibility = () => {
      if (document.visibilityState === 'hidden') { hiddenAt = Date.now(); return; }
      const away = hiddenAt ? Date.now() - hiddenAt : 0;
      hiddenAt = 0;
      if (away >= limit) lock();
      else onInput();
    };
    // Also catches a phone that slept with the app open (timers pause, then the check runs on waking).
    const idle = setInterval(() => {
      if (document.visibilityState === 'visible' && Date.now() - lastInput >= limit) lock();
    }, 15_000);

    INPUT_EVENTS.forEach(e => window.addEventListener(e, onInput, { passive: true, capture: true }));
    document.addEventListener('visibilitychange', onVisibility);
    onInput();
    return () => {
      clearInterval(idle);
      INPUT_EVENTS.forEach(e => window.removeEventListener(e, onInput, { capture: true }));
      document.removeEventListener('visibilitychange', onVisibility);
    };
  }, [enabled, minutes, lock]);
}
