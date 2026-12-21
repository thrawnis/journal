import { unsaved } from './unsaved';
import { askStore } from './askStore';
import { anyDirtyForm } from '../hooks/useUnsavedChanges';

/**
 * Home-screen app support (iPhone/iPad "Add to Home Screen", and installed web apps elsewhere):
 * the service worker that lets the app open without a connection and moves it to new versions,
 * the cover that hides the screen when the app goes to the background, and the add-to-home-screen hint.
 */

// ---- Service worker and updates ----
//
// A new version takes over by itself (pwa/sw.js), and pages load fresh from the network, so a reload is all a
// page needs to be up to date. There's no "new version" notice: an open page moves to the new version when
// the person comes back to it after a while and nothing would be lost, or when it can't find one of its files.

/** How long the app must have been in the background before coming back reloads it into a new version. */
export const AWAY_BEFORE_RELOAD_MS = 5 * 60_000;
const MISSING_FILE_KEY = 'reloadedForMissingFile';   // a time only, never anything the person wrote

let stale = false;   // a newer version took over while this page was open

/** Nothing would be lost by reloading: no unsaved writing or form, and no Ask conversation (it's kept only in memory). */
export function safeToReload(): boolean {
  return !unsaved.any() && !anyDirtyForm() && askStore.get().length === 0;
}

export const appUpdate = {
  /** A newer version took over while this page was open. */
  markStale() { stale = true; },
  isStale: () => stale,
  /** The page is back after `awayMs` in the background: reload into the new version if there is one and it's safe. */
  returned(awayMs: number, reload: () => void = () => window.location.reload()): boolean {
    if (!stale || awayMs < AWAY_BEFORE_RELOAD_MS || !safeToReload()) return false;
    reload();
    return true;
  },
  /** For tests. */
  reset() { stale = false; },
};

/**
 * A file of the version this page was built from is gone (a newer version was deployed): save open writing,
 * then reload into the new version. At most once a minute, so a file that's really missing can't loop.
 */
export function recoverFromMissingFile(reload: () => void = () => window.location.reload()): boolean {
  try {
    if (Date.now() - Number(sessionStorage.getItem(MISSING_FILE_KEY) ?? 0) < 60_000) return false;
    sessionStorage.setItem(MISSING_FILE_KEY, String(Date.now()));
  } catch { /* can't tell: try once */ }
  void unsaved.flushAll().then(() => { if (!unsaved.any()) reload(); });
  return true;
}

/** Registers the service worker in production builds, checks for a new version when the app comes back, and moves to it. */
export function registerServiceWorker() {
  if (!import.meta.env.PROD) return;
  window.addEventListener('vite:preloadError', e => { if (recoverFromMissingFile()) e.preventDefault(); });
  if (!('serviceWorker' in navigator)) return;
  // The first install has no page to replace; after that, a new controller means a new version.
  const hadController = !!navigator.serviceWorker.controller;
  navigator.serviceWorker.addEventListener('controllerchange', () => { if (hadController) appUpdate.markStale(); });
  window.addEventListener('load', () => {
    navigator.serviceWorker.register('/sw.js', { scope: '/' }).then(reg => {
      let lastCheck = Date.now();
      let hiddenAt = 0;
      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'hidden') { hiddenAt = Date.now(); return; }
        if (hiddenAt && appUpdate.returned(Date.now() - hiddenAt)) return;
        if (Date.now() - lastCheck < 30 * 60_000) return;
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
