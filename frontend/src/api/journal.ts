import api from './client';
import type {
  ActivityItem, AiImportStatus, AiStatus, AskResponse, AskTurn, Entry, FeedPage, ImportResult, ParsedImport, ReminderStatus, Revision, SearchResponse, Settings, TagSummary, TrashedEntry,
} from './types';

export type SaveResponse = { status: 'saved' | 'unchanged'; entry: Entry | null };

export const entriesApi = {
  /**
   * A page of the feed, newest first. `before` pages towards older entries (a date or the last page's `nextBefore`);
   * `after` towards newer ones, for a feed opened at a date (a date or the last newer page's `nextAfter`).
   */
  feed: ({ before, after, limit = 15, tagId }: { before?: string | null; after?: string | null; limit?: number; tagId?: number } = {}) =>
    api.get<FeedPage>('/entries', { params: { before: before ?? undefined, after: after ?? undefined, limit, tagId } }).then(r => r.data),
  // `key` is a day's date (yyyy-MM-dd) or any entry's id (see utils/period.ts entryKey).
  get: (key: string) => api.get<Entry>(`/entries/${key}`).then(r => r.data),
  save: (key: string, content: string, baseVersion: number) =>
    api.put<SaveResponse>(`/entries/${key}`, { content, baseVersion }).then(r => r.data),
  remove: (key: string) => api.delete(`/entries/${key}`),
  setTags: (key: string, names: string[]) => api.put<Entry>(`/entries/${key}/tags`, { names }).then(r => r.data),
  revisions: (key: string) => api.get<Revision[]>(`/entries/${key}/revisions`).then(r => r.data),
  revision: (key: string, id: number) => api.get<{ id: number; savedAt: string; content: string }>(`/entries/${key}/revisions/${id}`).then(r => r.data),
  restore: (key: string, id: number) => api.post<Entry>(`/entries/${key}/revisions/${id}/restore`).then(r => r.data),
  /** A new month or year entry: `period` is "2019-06" or "2019". */
  create: (period: string, title: string, content?: string) => api.post<Entry>('/entries', { period, title, content }).then(r => r.data),
  /** Every month and year entry, newest first. */
  periods: () => api.get<Entry[]>('/entries/periods').then(r => r.data),
  /** Moves a month or year entry to another month or year, and sets its title. */
  setPeriod: (id: string, period: string, title: string) => api.put<Entry>(`/entries/${id}/period`, { period, title }).then(r => r.data),
  /** How many month and year entries each month and year has ("2019-06" / "2019"), for the calendar. */
  periodDates: () => api.get<{ period: string; precision: 'month' | 'year'; count: number }[]>('/entries/period-dates').then(r => r.data),
  dates: () => api.get<{ date: string; words: number }[]>('/entries/dates').then(r => r.data),
  onThisDay: (date: string) => api.get<Entry[]>('/entries/on-this-day', { params: { date } }).then(r => r.data),
  stats: (today: string) => api.get<{ entries: number; words: number; streak: number; first: string | null }>('/entries/stats', { params: { today } }).then(r => r.data),
};

/** Deleted entries, kept for 30 days. */
export const trashApi = {
  list: () => api.get<TrashedEntry[]>('/trash').then(r => r.data),
  /** Puts an entry back; `merged` when its day had been written in again, so the text was added to it. */
  restore: (id: string) => api.post<{ entry: Entry; merged: boolean }>(`/trash/${id}/restore`).then(r => r.data),
  deleteForever: (id: string) => api.delete(`/trash/${id}`),
  empty: () => api.delete<{ deleted: number }>('/trash').then(r => r.data),
};

export const tagsApi = {
  list: () => api.get<TagSummary[]>('/tags').then(r => r.data),
  rename: (id: number, name: string) => api.put<{ id: number; name: string }>(`/tags/${id}`, { name }).then(r => r.data),
  merge: (id: number, intoId: number) => api.post(`/tags/${id}/merge`, { intoId }),
  remove: (id: number) => api.delete(`/tags/${id}`),
};

export interface SearchParams { q?: string; from?: string; to?: string; tags?: number[]; sort?: 'date' | 'relevance' }
export const searchApi = {
  search: (p: SearchParams, signal?: AbortSignal) =>
    api.get<SearchResponse>('/search', {
      params: { q: p.q || undefined, from: p.from || undefined, to: p.to || undefined, tags: p.tags?.length ? p.tags.join(',') : undefined, sort: p.sort },
      signal,
    }).then(r => r.data),
};

export const aiApi = {
  status: () => api.get<AiStatus>('/ai/status').then(r => r.data),
  process: (key: string) => api.post(`/ai/entries/${key}/process`),
  ask: (question: string, history: AskTurn[], from?: string, to?: string, signal?: AbortSignal) =>
    api.post<AskResponse>('/ai/ask', { question, history, from: from || null, to: to || null }, { signal }).then(r => r.data),
  deleteData: () => api.delete<{ entries: number }>('/ai/data').then(r => r.data),
};

export const settingsApi = {
  get: () => api.get<Settings>('/settings').then(r => r.data),
  update: (s: Partial<Pick<Settings, 'theme' | 'fontSize' | 'pageWidth' | 'weekStartsOn' | 'timeZoneId' | 'aiEnabled' | 'aiAutoSummary' | 'aiAutoTags' | 'aiSearch'>>) =>
    api.put<Settings>('/settings', s).then(r => r.data),
  activity: () => api.get<ActivityItem[]>('/activity').then(r => r.data),
  deleteAccount: (reauthToken: string, confirmUserName: string) => api.post('/account/delete', { reauthToken, confirmUserName }),
};

export type ExportFormat = 'md' | 'txt' | 'docx' | 'zip' | 'json';
export interface ExportParams { format: ExportFormat; from?: string; to?: string; tags: boolean; summaries: boolean }

export const transferApi = {
  export: async (p: ExportParams) => {
    const r = await api.get<Blob>('/export', {
      params: { format: p.format, from: p.from || undefined, to: p.to || undefined, tags: p.tags, summaries: p.summaries },
      responseType: 'blob',
    });
    const disposition = String(r.headers['content-disposition'] ?? '');
    const name = /filename\*=UTF-8''([^;]+)/i.exec(disposition)?.[1] ?? /filename="?([^";]+)"?/i.exec(disposition)?.[1] ?? `journal.${p.format}`;
    return { blob: r.data, fileName: decodeURIComponent(name) };
  },
  import: (file: File, conflict: 'append' | 'replace' | 'skip', preview: boolean, defaultDate?: string) => {
    const form = new FormData();
    form.append('file', file);
    form.append('conflict', conflict);
    form.append('preview', String(preview));
    if (defaultDate) form.append('defaultDate', defaultDate);
    return api.post<ImportResult>('/import', form).then(r => r.data);
  },
  /** An example file in the structure imports read. */
  template: async (format: 'md' | 'docx' | 'json') => {
    const r = await api.get<Blob>('/import/template', { params: { format }, responseType: 'blob' });
    return { blob: r.data, fileName: `journal-import-template.${format}` };
  },
  /** Reads a file into days for review. Changes nothing. */
  parse: (file: File, defaultDate?: string) => {
    const form = new FormData();
    form.append('file', file);
    if (defaultDate) form.append('defaultDate', defaultDate);
    return api.post<ParsedImport>('/import/parse', form).then(r => r.data);
  },
  /** Starts the AI finding the days in a loosely structured document. */
  aiStart: (file: File, year?: number) => {
    const form = new FormData();
    form.append('file', file);
    if (year) form.append('year', String(year));
    return api.post<{ id: string }>('/import/ai', form).then(r => r.data);
  },
  aiStatus: (id: string) => api.get<AiImportStatus>(`/import/ai/${id}`).then(r => r.data),
  aiCancel: (id: string) => api.delete(`/import/ai/${id}`).then(() => undefined),
};

export const remindersApi = {
  get: () => api.get<ReminderStatus>('/reminders').then(r => r.data),
  update: (patch: { enabled?: boolean; hour?: number }) => api.put<ReminderStatus>('/reminders', patch).then(r => r.data),
  setEmail: (email: string) => api.post<ReminderStatus>('/reminders/email', { email }).then(r => r.data),
  verify: (code: string) => api.post<ReminderStatus>('/reminders/email/verify', { code }).then(r => r.data),
  removeEmail: () => api.delete<ReminderStatus>('/reminders/email').then(r => r.data),
  test: () => api.post<{ sentTo: string }>('/reminders/test').then(r => r.data),
  /** From the link in a reminder email; works signed out. */
  unsubscribe: (u: string, t: string) => api.post<{ message: string }>('/reminders/unsubscribe', null, { params: { u, t } }).then(r => r.data),
};
