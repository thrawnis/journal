import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import swWorker from '../../pwa/sw.js?raw';
import { precacheList, serviceWorkerSource } from '../../pwa/precache';
import { isUnreachable, refreshTokens } from '../api/client';
import { settingsApi } from '../api/journal';
import { AuthProvider } from '../contexts/AuthContext';
import { useAuth } from '../contexts/auth';
import Offline from '../components/Offline';
import InstallHint from '../components/InstallHint';
import { AWAY_BEFORE_RELOAD_MS, appUpdate, installPrivacyCover, isIos, recoverFromMissingFile } from '../utils/pwa';
import { askStore, clearAskHistory } from '../utils/askStore';
import { unsaved } from '../utils/unsaved';

vi.mock('../api/client', async orig => ({ ...(await orig<typeof import('../api/client')>()), refreshTokens: vi.fn() }));
vi.mock('../api/journal', async orig => ({ ...(await orig<typeof import('../api/journal')>()), settingsApi: { get: vi.fn(async () => null) } }));

const networkError = Object.assign(new Error('Network Error'), { code: 'ERR_NETWORK' });
const tokens = { accessToken: 't', expiresAt: '2030-01-01T00:00:00Z', role: 'User', userName: 'alice' };

describe('what the service worker keeps', () => {
  it('lists only build files: never itself, source maps or anything under /api', () => {
    expect(precacheList(['index.html', 'assets/index-abc.js', 'assets/index-abc.js.map', 'sw.js', 'api/entries', 'icon.svg', '.DS_Store']))
      .toEqual(['/assets/index-abc.js', '/icon.svg', '/index.html']);
  });
});

/** Runs pwa/sw.js (as the build makes it) against fake caches and network. */
function loadWorker(precache = ['/index.html', '/assets/app-1.js', '/icon.svg']) {
  const handlers: Record<string, (e: unknown) => void> = {};
  const stored = new Map<string, Response>([['/index.html', new Response('kept shell')], ['/assets/app-1.js', new Response('kept js')]]);
  const added: string[] = [];
  const cache = {
    addAll: vi.fn(async (reqs: Request[]) => { added.push(...reqs.map(r => new URL(r.url).pathname)); }),
    match: vi.fn(async (req: Request | string) => stored.get(typeof req === 'string' ? req : new URL(req.url).pathname)?.clone()),
  };
  const caches = { open: vi.fn(async () => cache), keys: vi.fn(async () => ['app-old', 'app-x']), delete: vi.fn(async () => true) };
  const fetchMock = vi.fn(async (): Promise<Response> => new Response('from network'));
  const self = {
    location: { origin: 'https://journal.example' },
    addEventListener: (type: string, h: (e: unknown) => void) => { handlers[type] = h; },
    skipWaiting: vi.fn(), clients: { claim: vi.fn(async () => {}) },
  };
  // Relative URLs resolve against the worker's own address, as in a browser.
  class FakeRequest { url: string; constructor(path: string) { this.url = new URL(path, self.location.origin).href; } }
  new Function('self', 'caches', 'fetch', 'Request', serviceWorkerSource('x', precache, swWorker))(self, caches, fetchMock, FakeRequest);

  async function request(path: string, init: { method?: string; mode?: string } = {}) {
    let responded: Promise<Response> | undefined;
    const request = { url: new URL(path, 'https://journal.example').href, method: init.method ?? 'GET', mode: init.mode ?? 'cors' };
    handlers.fetch({ request, respondWith: (p: Promise<Response>) => { responded = p; } });
    return responded ? (await responded).text() : 'left alone';
  }
  return { handlers, added, caches, fetchMock, self, request };
}

describe('service worker', () => {
  it('keeps exactly the precache list when installed', async () => {
    const w = loadWorker();
    let done: Promise<unknown> = Promise.resolve();
    w.handlers.install({ waitUntil: (p: Promise<unknown>) => { done = p; } });
    await done;
    expect(w.added).toEqual(['/index.html', '/assets/app-1.js', '/icon.svg']);
  });

  it('never answers API calls, writes or other sites itself', async () => {
    const w = loadWorker();
    expect(await w.request('/api/entries/feed')).toBe('left alone');
    expect(await w.request('/api/auth/refresh', { method: 'POST' })).toBe('left alone');
    expect(await w.request('/api/photos/1', { mode: 'navigate' })).toBe('left alone');
    expect(await w.request('https://elsewhere.example/x.js')).toBe('left alone');
    expect(await w.request('/not-a-build-file.png')).toBe('left alone');
    expect(w.fetchMock).not.toHaveBeenCalled();
  });

  it('loads pages from the network, and the kept shell when the server is unreachable or down', async () => {
    const w = loadWorker();
    expect(await w.request('/day/2026-01-02', { mode: 'navigate' })).toBe('from network');
    w.fetchMock.mockRejectedValueOnce(new TypeError('offline'));
    expect(await w.request('/day/2026-01-02', { mode: 'navigate' })).toBe('kept shell');
    w.fetchMock.mockResolvedValueOnce(new Response('bad gateway', { status: 502 }));
    expect(await w.request('/', { mode: 'navigate' })).toBe('kept shell');
  });

  it('serves build files from what it kept', async () => {
    const w = loadWorker();
    expect(await w.request('/assets/app-1.js')).toBe('kept js');
    expect(w.fetchMock).not.toHaveBeenCalled();
  });

  it('takes over as soon as its files are kept, with no notice to wait for, and drops older versions', async () => {
    const w = loadWorker();
    let installed: Promise<unknown> = Promise.resolve();
    w.handlers.install({ waitUntil: (p: Promise<unknown>) => { installed = p; } });
    await installed;
    expect(w.self.skipWaiting).toHaveBeenCalled();
    expect(w.handlers.message).toBeUndefined();
    let done: Promise<unknown> = Promise.resolve();
    w.handlers.activate({ waitUntil: (p: Promise<unknown>) => { done = p; } });
    await done;
    expect(w.caches.delete).toHaveBeenCalledWith('app-old');
    expect(w.caches.delete).not.toHaveBeenCalledWith('app-x');
  });
});

describe('telling "unreachable" from "signed out"', () => {
  it('counts lost connections and a down server as unreachable, not refusals', () => {
    expect(isUnreachable(networkError)).toBe(true);
    expect(isUnreachable({ response: { status: 502 } })).toBe(true);
    expect(isUnreachable({ response: { status: 401 } })).toBe(false);
    expect(isUnreachable(new Error('x'))).toBe(false);
  });

  function Probe() {
    const { status, retry } = useAuth();
    return status === 'offline' ? <Offline onRetry={retry} /> : <p>status: {status}</p>;
  }

  it('shows "Can\'t reach the server" at start-up instead of the sign-in page, and tries again', async () => {
    vi.mocked(refreshTokens).mockRejectedValueOnce(networkError).mockResolvedValueOnce(tokens);
    render(<AuthProvider><Probe /></AuthProvider>);
    expect(await screen.findByRole('heading', { name: "Can't reach the server" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('status: signedIn')).toBeInTheDocument();
    expect(settingsApi.get).toHaveBeenCalled();
  });

  it('still goes to sign-in when the server says the session is over', async () => {
    vi.mocked(refreshTokens).mockRejectedValueOnce({ response: { status: 401 } });
    render(<AuthProvider><Probe /></AuthProvider>);
    expect(await screen.findByText('status: signedOut')).toBeInTheDocument();
  });
});

describe('add to home screen hint', () => {
  const ua = navigator.userAgent;
  const setUa = (v: string) => Object.defineProperty(navigator, 'userAgent', { value: v, configurable: true });
  afterEach(() => { setUa(ua); Object.defineProperty(navigator, 'standalone', { value: undefined, configurable: true }); });

  it('shows in Safari on an iPhone until dismissed', async () => {
    setUa('Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Version/18.0 Mobile/15E148 Safari/604.1');
    const { unmount } = render(<InstallHint />);
    expect(screen.getByText(/Add to Home Screen/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: "Don't show this again" }));
    expect(screen.queryByText(/Add to Home Screen/)).not.toBeInTheDocument();
    expect(localStorage.getItem('installHintDismissed')).toBe('1');
    unmount();
    render(<InstallHint />);
    expect(screen.queryByText(/Add to Home Screen/)).not.toBeInTheDocument();
  });

  it("doesn't show once opened from the home screen, or off iOS", () => {
    setUa('Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)');
    Object.defineProperty(navigator, 'standalone', { value: true, configurable: true });
    const { unmount } = render(<InstallHint />);
    expect(screen.queryByText(/Add to Home Screen/)).not.toBeInTheDocument();
    unmount();
    Object.defineProperty(navigator, 'standalone', { value: undefined, configurable: true });
    setUa('Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/130');
    render(<InstallHint />);
    expect(screen.queryByText(/Add to Home Screen/)).not.toBeInTheDocument();
  });

  it('knows iPads that ask for the desktop site', () => {
    expect(isIos({ userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)', maxTouchPoints: 5 } as Navigator)).toBe(true);
    expect(isIos({ userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)', maxTouchPoints: 0 } as Navigator)).toBe(false);
  });
});

describe('moving to a new version', () => {
  const reload = vi.fn();
  beforeEach(() => { unsaved.clear(); clearAskHistory(); appUpdate.reset(); reload.mockReset(); sessionStorage.clear(); });

  it('never reloads when there is no new version, or after only a short time away', () => {
    expect(appUpdate.returned(AWAY_BEFORE_RELOAD_MS * 10, reload)).toBe(false);
    appUpdate.markStale();
    expect(appUpdate.returned(60_000, reload)).toBe(false);
    expect(reload).not.toHaveBeenCalled();
  });

  it('reloads into the new version on coming back after a while', () => {
    appUpdate.markStale();
    expect(appUpdate.returned(AWAY_BEFORE_RELOAD_MS, reload)).toBe(true);
    expect(reload).toHaveBeenCalledTimes(1);
  });

  it("doesn't reload over unsaved writing or an Ask conversation", () => {
    appUpdate.markStale();
    unsaved.add({ dirty: true, state: 'pending', flush: async () => {} });
    expect(appUpdate.returned(AWAY_BEFORE_RELOAD_MS, reload)).toBe(false);
    unsaved.clear();
    askStore.add('What did I do in June?');
    expect(appUpdate.returned(AWAY_BEFORE_RELOAD_MS, reload)).toBe(false);
    expect(reload).not.toHaveBeenCalled();
  });

  it('reloads when a file of the old version is gone, after saving, and only once a minute', async () => {
    const flush = vi.fn(async () => {});
    unsaved.add({ dirty: false, state: 'saved', flush });
    expect(recoverFromMissingFile(reload)).toBe(true);
    await waitFor(() => expect(reload).toHaveBeenCalledTimes(1));
    expect(flush).toHaveBeenCalled();
    expect(recoverFromMissingFile(reload)).toBe(false);
  });

  it("doesn't reload for a missing file while writing can't be saved", async () => {
    unsaved.add({ dirty: true, state: 'error', flush: async () => {} });
    expect(recoverFromMissingFile(reload)).toBe(true);
    await new Promise(r => setTimeout(r, 0));
    expect(reload).not.toHaveBeenCalled();
  });
});

describe('cover in the background', () => {
  it('covers the page while it is hidden', () => {
    const uninstall = installPrivacyCover();
    const setVisibility = (v: string) => { Object.defineProperty(document, 'visibilityState', { value: v, configurable: true }); document.dispatchEvent(new Event('visibilitychange')); };
    setVisibility('hidden');
    expect(document.documentElement.hasAttribute('data-covered')).toBe(true);
    setVisibility('visible');
    expect(document.documentElement.hasAttribute('data-covered')).toBe(false);
    window.dispatchEvent(new Event('pagehide'));
    expect(document.documentElement.hasAttribute('data-covered')).toBe(true);
    uninstall();
    expect(document.documentElement.hasAttribute('data-covered')).toBe(false);
  });
});
