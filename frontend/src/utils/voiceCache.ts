import { voiceApi } from '../api/journal';

/** Recordings fetched to play, as object URLs, in memory only (cleared on sign-out). */
const urls = new Map<string, Promise<string>>();

export const voiceCache = {
  url(id: string): Promise<string> {
    let u = urls.get(id);
    if (!u) {
      u = voiceApi.get(id).then(b => URL.createObjectURL(b));
      u.catch(() => urls.delete(id));
      urls.set(id, u);
    }
    return u;
  },
  forget(id: string) {
    const u = urls.get(id);
    urls.delete(id);
    void u?.then(x => URL.revokeObjectURL(x)).catch(() => undefined);
  },
  clear() { [...urls.keys()].forEach(id => voiceCache.forget(id)); },
};
