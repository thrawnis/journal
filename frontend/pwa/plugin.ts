import { createHash } from 'node:crypto';
import { readdirSync, readFileSync, statSync, writeFileSync } from 'node:fs';
import { join, relative } from 'node:path';
import type { Plugin, ResolvedConfig } from 'vite';
import { precacheList, SERVICE_WORKER, serviceWorkerSource } from './precache';

function filesIn(dir: string): string[] {
  return readdirSync(dir).flatMap(name => {
    const full = join(dir, name);
    return statSync(full).isDirectory() ? filesIn(full) : [full];
  });
}

/**
 * Writes dist/sw.js after a production build: it precaches every build file (the app shell),
 * and its version is a hash of their contents, so each deploy that changes the app installs a new worker.
 */
export function serviceWorker(): Plugin {
  let config: ResolvedConfig;
  return {
    name: 'app-service-worker',
    apply: 'build',
    configResolved(c) { config = c; },
    closeBundle() {
      const outDir = config.build.outDir;
      const files = precacheList(filesIn(outDir).map(f => relative(outDir, f)));
      const hash = createHash('sha256');
      for (const f of files) hash.update(f).update(readFileSync(join(outDir, f)));
      const worker = readFileSync(new URL('./sw.js', import.meta.url), 'utf8');
      writeFileSync(join(outDir, SERVICE_WORKER), serviceWorkerSource(hash.digest('hex').slice(0, 16), files, worker));
    },
  };
}
