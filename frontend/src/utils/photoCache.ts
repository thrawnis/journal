import { photosApi } from '../api/journal';

/**
 * Photo previews, kept in memory only (as object URLs) so the feed doesn't fetch them again as it scrolls.
 * Cleared on sign-out. Full pictures aren't kept: they're fetched when opened and let go when closed.
 */
const MAX = 300;
const previews = new Map<string, Promise<string>>();
const urls = new Map<string, string>();

function drop(id: string) {
  const url = urls.get(id);
  if (url) URL.revokeObjectURL(url);
  urls.delete(id);
  previews.delete(id);
}

export const photoCache = {
  /** The object URL of a photo's preview. */
  preview(id: string): Promise<string> {
    const had = previews.get(id);
    if (had) {
      // Most recently used last, so the oldest go first.
      previews.delete(id);
      previews.set(id, had);
      return had;
    }
    const p = photosApi.picture(id, true).then(blob => {
      const url = URL.createObjectURL(blob);
      if (previews.get(id) === p) urls.set(id, url); else URL.revokeObjectURL(url);
      return url;
    });
    previews.set(id, p);
    p.catch(() => { if (previews.get(id) === p) previews.delete(id); });
    while (previews.size > MAX) drop(previews.keys().next().value!);
    return p;
  },
  /** A photo was removed. */
  forget: drop,
  clear() {
    for (const url of urls.values()) URL.revokeObjectURL(url);
    urls.clear();
    previews.clear();
  },
};
