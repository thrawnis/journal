import { tagsApi } from '../api/journal';
import type { TagSummary } from '../api/types';

/** The user's tags, shared by the tag editor's suggestions and the search filters. */
let tags: TagSummary[] = [];
let loading: Promise<TagSummary[]> | null = null;
const listeners = new Set<() => void>();

export const tagStore = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => tags,
  refresh(): Promise<TagSummary[]> {
    loading ??= tagsApi.list()
      .then(t => { tags = t; listeners.forEach(l => l()); return t; })
      .finally(() => { loading = null; });
    return loading;
  },
  ensure() { if (tags.length === 0) void tagStore.refresh().catch(() => undefined); },
  clear() { tags = []; listeners.forEach(l => l()); },
};
