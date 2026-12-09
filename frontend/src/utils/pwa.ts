import { useSyncExternalStore } from 'react';
import { unsaved } from './unsaved';

/**
 * Home-screen app support (iPhone/iPad "Add to Home Screen", and installed web apps elsewhere):
 * the service worker that lets the app open without a connection, the "update available" prompt,
 * the cover that hides the screen when the app goes to the background, and the add-to-home-screen hint.
 */

// ---- Service worker and updates ----

let waiting: ServiceWorker | null = null;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

function offer(worker: ServiceWorker | null) {
  // Only an update: the first install has no page to replace.
  if (!worker || !navigator.serviceWorker.controller) return;
  waiting = worker;
  emit();
}

export function watchRegistration(reg: ServiceWorkerRegistration) {
  offer(reg.waiting);
  reg.addEventListener('updatefound', () => {
    const worker = reg.installing;
    worker?.addEventListener('statechange', () => { if (worker.state === 'installed') offer(worker); });
  });
}

export const appUpdate = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  available: () => waiting !== null,
  /** Saves open edits, then switches to the new version and reloads. Resolves false if edits couldn't be saved. */
  async apply(): Promise<boolean> {
    await unsaved.flushAll();
    if (unsaved.any()) return false;
    const worker = waiting;
    if (!worker) return true;
    let reloading = false;
    navigator.serviceWorker.addEventListener('controllerchange', () => {
      if (reloading) return;
      reloading = true;
      window.location.reload();
    });
    worker.postMessage('activate-update');
    return true;
  },
  /** For tests. */
  reset() { waiting = null; emit(); },
};

export const useUpdateAvailable = () => useSyncExternalStore(appUpdate.subscribe, appUpdate.available);

/** Registers the service worker in production builds, and checks for a new version when the app comes back. */
export function registerServiceWorker() {
  if (!import.meta.env.PROD || !('serviceWorker' in navigator)) return;
  window.addEventListener('load', () => {
    navigator.serviceWorker.register('/sw.js', { scope: '/' }).then(reg => {
      watchRegistration(reg);
      let lastCheck = Date.now();
      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState !== 'visible' || Date.now() - lastCheck < 30 * 60_000) return;
        lastCheck = Date.now();
        reg.update().catch(() => undefined);
      });
    }).catch(() => undefined);
  });
}

// ---- Where the app is running ----

/** iPhone, iPod or iPad (iPads ask for desktop sites, so they look like a Mac with a touch screen). */
export function isIos(nav: Navigator = navigator): boolean {
  return /iPhone|iPad|iPod/.test(nav.userAgent) || (/Macintosh/.test(nav.userAgent) && nav.maxTouchPoints > 1);
}

/** Opened from the home screen (or as an installed app), not in a browser tab. */
export function isStandalone(): boolean {
  const nav = navigator as Navigator & { standalone?: boolean };
  return nav.standalone === true || window.matchMedia?.('(display-mode: standalone)').matches === true;
}

// ---- Add-to-home-screen hint ----

const HINT_KEY = 'installHintDismissed';   // a flag only, never anything the person wrote

export function shouldShowInstallHint(): boolean {
  if (!isIos() || isStandalone()) return false;
  try { return localStorage.getItem(HINT_KEY) !== '1'; } catch { return true; }
}

export function dismissInstallHint() {
  try { localStorage.setItem(HINT_KEY, '1'); } catch { /* shown again next time */ }
}

// ---- Cover while in the background ----

/**
 * While signed in, covers the page when it's hidden (switching apps or tabs, locking the phone), so a glance at the
 * app switcher shows a plain screen. iOS may take its snapshot before the page hears it's hidden, so this helps but
 * can't be guaranteed. Returns the uninstaller.
 */
export function installPrivacyCover(): () => void {
  const root = document.documentElement;
  const update = () => {
    if (document.visibilityState === 'hidden') root.setAttribute('data-covered', '');
    else root.removeAttribute('data-covered');
  };
  const cover = () => root.setAttribute('data-covered', '');
  const uncover = () => root.removeAttribute('data-covered');
  document.addEventListener('visibilitychange', update);
  window.addEventListener('pagehide', cover);
  window.addEventListener('pageshow', uncover);
  return () => {
    document.removeEventListener('visibilitychange', update);
    window.removeEventListener('pagehide', cover);
    window.removeEventListener('pageshow', uncover);
    uncover();
  };
}
