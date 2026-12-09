/**
 * What the service worker keeps for offline start-up: the app's own static build files only.
 * Never anything under /api, and never user data (none of that is a build file anyway).
 * Shared by the build plugin and the tests, so it has no Node imports.
 */
export const SERVICE_WORKER = 'sw.js';

/** Build output files (paths relative to the output folder, with "/") that the service worker precaches. */
export function precacheList(files: string[]): string[] {
  return files
    .map(f => f.replace(/\\/g, '/').replace(/^\/+/, ''))
    .filter(f => f !== SERVICE_WORKER && !f.endsWith('.map') && !f.startsWith('api/') && !f.startsWith('.'))
    .map(f => `/${f}`)
    .sort();
}

/** The service worker script: the version and file list, then the worker itself (pwa/sw.js). */
export function serviceWorkerSource(version: string, precache: string[], worker: string): string {
  return `// Made by the build (pwa/plugin.ts) from pwa/sw.js. Do not edit.\n`
    + `const VERSION = ${JSON.stringify(version)};\n`
    + `const PRECACHE = ${JSON.stringify(precache)};\n\n`
    + worker;
}
