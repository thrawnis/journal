import { entriesApi } from '../api/journal';

/**
 * Each day's rating (1–5), by date, shared by the cards and calendars. A rating belongs to the day,
 * whichever of its entries it was given on. Kept in memory only, and cleared on sign-out.
 */
let moods = new Map<string, number>();
let loaded = false;
let loading: Promise<void> | null = null;
const listeners = new Set<() => void>();
const changed = () => listeners.forEach(l => l());

export const moodStore = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => moods,
  /** Loads the ratings once (call when ratings are turned on). */
  ensure() {
    if (loaded || loading) return;
    loading = entriesApi.moods()
      .then(list => { moods = new Map(list.map(x => [x.date, x.mood])); loaded = true; changed(); })
      .catch(() => undefined)
      .finally(() => { loading = null; });
  },
  set(date: string, mood: number | null) {
    if ((mood ?? undefined) === moods.get(date)) return;
    moods = new Map(moods);
    if (mood) moods.set(date, mood); else moods.delete(date);
    changed();
  },
  clear() { moods = new Map(); loaded = false; changed(); },
};
