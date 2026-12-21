/* The app's service worker. The build puts VERSION and PRECACHE above this (pwa/plugin.ts).
 *
 * It only makes the app open without a connection: it keeps the app's own build files
 * (the HTML shell, scripts, styles, icons). It never touches /api, so no journal text,
 * photos or anything else behind sign-in is ever stored by it; those always go to the server.
 *
 * Pages: network first (so a deploy shows up on the next load), the kept shell when the server
 * can't be reached. Build files: kept copy first. A new version takes over as soon as it has its
 * files: pages already load fresh from the network, so there's nothing to wait for. An open page
 * built from the old version that can't find one of its files reloads (utils/pwa.ts).
 */
/* global VERSION, PRECACHE */
const CACHE = `app-${VERSION}`;
const SHELL = '/index.html';
const PAGE_TIMEOUT_MS = 4000;
const precached = new Set(PRECACHE);

self.addEventListener('install', event => {
  event.waitUntil(caches.open(CACHE)
    .then(cache => cache.addAll(PRECACHE.map(path => new Request(path, { cache: 'reload' }))))
    .then(() => self.skipWaiting()));
});

self.addEventListener('activate', event => {
  event.waitUntil((async () => {
    const names = await caches.keys();
    await Promise.all(names.filter(n => n.startsWith('app-') && n !== CACHE).map(n => caches.delete(n)));
    await self.clients.claim();
  })());
});

/** 'page' | 'file' | null (null: leave the request alone, straight to the network). */
function kindOf(request) {
  if (request.method !== 'GET') return null;
  const url = new URL(request.url);
  if (url.origin !== self.location.origin) return null;
  if (url.pathname === '/api' || url.pathname.startsWith('/api/')) return null;
  if (request.mode === 'navigate') return 'page';
  if (precached.has(url.pathname)) return 'file';
  return null;
}

// ignoreVary: the copy was fetched by install, so its Vary headers (Origin, Accept-Encoding) wouldn't match the page's request.
async function kept(request) {
  const cache = await caches.open(CACHE);
  return cache.match(request, { ignoreSearch: true, ignoreVary: true });
}

async function page(request) {
  let response;
  try {
    response = await Promise.race([
      fetch(request),
      new Promise((_, reject) => setTimeout(() => reject(new Error('timeout')), PAGE_TIMEOUT_MS)),
    ]);
  } catch {
    response = null;
  }
  // A proxy in front of the server answers 5xx when the server is down: the app's own offline screen is better.
  if (response && response.status < 500) return response;
  const shell = await kept(SHELL);
  if (shell) return shell;
  if (response) return response;
  return Response.error();
}

async function file(request) {
  return (await kept(request)) ?? fetch(request);
}

self.addEventListener('fetch', event => {
  const kind = kindOf(event.request);
  if (kind === 'page') event.respondWith(page(event.request));
  else if (kind === 'file') event.respondWith(file(event.request));
});
