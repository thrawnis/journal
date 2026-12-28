import api from './client';

/** What to do with an imported entry that matches one already in the journal but doesn't repeat its text. */
export type ImportConflict = 'separate' | 'append' | 'replace' | 'skip';
import type { CombineDay, CombinedDay,
  ActivityItem, AiImportStatus, PrivateStatus, AiStatus, AskProgress, AskResponse, AskTurn, Entry, FeedPage, ImportResult, ParsedImport, ReminderStatus, Revision, SavedSearch, SearchResponse, Settings, TagSummary, TrashedEntry, FeedFilter, Backlink, PersonOrPlace, TagKind, JournalColor, Review, Template, AdminOverview, RegistrationMode,
} from './types';
import type { GoalProgress } from '../utils/goals';

/** The feed's tags filter: its tags, plus the journal chosen in the switcher (a journal is a tag). */
const feedTags = (filter?: Partial<FeedFilter>) => {
  const ids = [...new Set([...(filter?.tags ?? []), ...(filter?.journal ? [filter.journal] : [])])];
  return ids.length ? ids.join(',') : undefined;
};

export type SaveResponse = { status: 'saved' | 'unchanged'; entry: Entry | null };

export const entriesApi = {
  /**
   * A page of the feed, newest first. `before` pages towards older entries (a date or the last page's `nextBefore`);
   * `after` towards newer ones, for a feed opened at a date (a date or the last newer page's `nextAfter`).
   */
  feed: ({ before, after, limit = 15, filter }: { before?: string | null; after?: string | null; limit?: number; filter?: Partial<FeedFilter> } = {}) =>
    api.get<FeedPage>('/entries', {
      params: {
        before: before ?? undefined, after: after ?? undefined, limit,
        tags: feedTags(filter),
        starred: filter?.starred || undefined,
        kind: filter?.kind && filter.kind !== 'all' ? filter.kind : undefined,
        noSummary: filter?.noSummary || undefined,
      },
    }).then(r => r.data),
  // `key` is any entry's id, or a day's date (yyyy-MM-dd), which names that day's first entry.
  get: (key: string) => api.get<Entry>(`/entries/${key}`).then(r => r.data),
  save: (key: string, content: string, baseVersion: number) =>
    api.put<SaveResponse>(`/entries/${key}`, { content, baseVersion }).then(r => r.data),
  remove: (key: string) => api.delete(`/entries/${key}`),
  setTags: (key: string, names: string[]) => api.put<Entry>(`/entries/${key}/tags`, { names }).then(r => r.data),
  /** Stars or unstars an entry (not an edit: its version doesn't change). */
  star: (key: string, starred: boolean) => api.put<Entry>(`/entries/${key}/star`, { starred }).then(r => r.data),
  /** Blurs a whole entry (or stops): not an edit, its version doesn't change. */
  blur: (key: string, blurred: boolean) => api.put<Entry>(`/entries/${key}/blur`, { blurred }).then(r => r.data),
  /** "No thanks" to the AI's suggestion of what to blur: it isn't suggested again. */
  dismissBlurSuggestion: (id: string) => api.post(`/entries/${id}/blur-suggestion/dismiss`),
  /** Checks the "confirm it's you" token before blurred text is shown (for `minutes`). */
  showBlurred: (reauthToken: string) => api.post<{ minutes: number }>('/entries/blurred/show', { reauthToken }).then(r => r.data),
  /** Rates a day 1–5, or clears its rating (a rating belongs to the day, not to one of its entries). */
  mood: (date: string, mood: number | null) => api.put<{ date: string; mood: number | null }>(`/entries/${date}/mood`, { mood }).then(r => r.data),
  /** Every rated day, for the calendars. */
  moods: () => api.get<{ date: string; mood: number }[]>('/entries/moods').then(r => r.data),
  revisions: (key: string) => api.get<Revision[]>(`/entries/${key}/revisions`).then(r => r.data),
  revision: (key: string, id: number) => api.get<{ id: number; savedAt: string; content: string }>(`/entries/${key}/revisions/${id}`).then(r => r.data),
  restore: (key: string, id: number) => api.post<Entry>(`/entries/${key}/revisions/${id}/restore`).then(r => r.data),
  /** A new entry, in a journal if given: `period` is a day ("2019-06-10"; 409 when it has its entry, see `takenBy`), a range ("2019-06-01/2019-06-05"), "2019-06" or "2019". */
  create: (period: string, title: string, journal?: number) => api.post<Entry>('/entries', { period, title, journal }).then(r => r.data),
  /** Every entry of one day, oldest first. */
  day: (date: string) => api.get<Entry[]>(`/entries/day/${date}`).then(r => r.data),
  /** The newest range, month or year entry with this title (what `[[Title]]` links to). */
  byTitle: (title: string) => api.get<Entry>('/entries/by-title', { params: { title } }).then(r => r.data),
  /** The entries that link to this one with `[[…]]`, newest first. */
  backlinks: (key: string) => api.get<Backlink[]>(`/entries/${key}/backlinks`).then(r => r.data),
  /** Every range, month and year entry, newest first. */
  periods: () => api.get<Entry[]>('/entries/periods').then(r => r.data),
  /** Moves an entry to another day, range, month or year, and sets its title (days have none). */
  /** Moves an entry. To a day that has one: 409 (see `takenBy`), or with `combine` it becomes part of that one, which comes back. */
  setPeriod: (id: string, period: string, title: string, combine = false) => api.put<Entry>(`/entries/${id}/period`, { period, title, combine }).then(r => r.data),
  /** How many range, month and year entries each range, month and year has ("2019-06-01/2019-06-05", "2019-06", "2019"), for the calendar. */
  periodDates: () => api.get<{ period: string; precision: 'range' | 'month' | 'year'; count: number }[]>('/entries/period-dates').then(r => r.data),
  dates: () => api.get<{ date: string; words: number }[]>('/entries/dates').then(r => r.data),
  onThisDay: (date: string) => api.get<Entry[]>('/entries/on-this-day', { params: { date } }).then(r => r.data),
  stats: (today: string) => api.get<{ entries: number; words: number; streak: number; first: string | null; goal?: GoalProgress | null }>('/entries/stats', { params: { today } }).then(r => r.data),
};

/** Deleted entries, kept for 30 days. */
/** Photos in entries' galleries. Pictures come back as blobs (the sign-in token is only in memory, so an <img> can't fetch them itself). */
export const photosApi = {
  /** Adds a photo (already made small, with its preview) to the end of an entry's gallery; `key` is an entry id or a day's date. */
  add: (key: string, photo: { image: Blob; thumb: Blob; width: number; height: number }) => {
    const form = new FormData();
    form.append('image', photo.image, 'photo.jpg');
    form.append('thumb', photo.thumb, 'thumb.jpg');
    form.append('width', String(photo.width));
    form.append('height', String(photo.height));
    return api.post<Entry>(`/entries/${key}/photos`, form).then(r => r.data);
  },
  picture: (id: string, thumb = false) =>
    api.get<Blob>(`/photos/${id}`, { params: { thumb: thumb || undefined }, responseType: 'blob' }).then(r => r.data),
  remove: (id: string) => api.delete<Entry>(`/photos/${id}`).then(r => r.data),
  /** Puts an entry's photos in this order (every one of them, once). */
  order: (entryId: string, ids: string[]) => api.put<Entry>(`/entries/${entryId}/photos/order`, { ids }).then(r => r.data),
};

export const voiceApi = {
  /** Keeps a recording with an entry (by id, or a day's date: its first entry, made if there's none). Returns the entry. */
  add: (key: string, audio: Blob, seconds: number) => {
    const form = new FormData();
    form.append('audio', audio, `voice${audioExtension(audio.type)}`);
    form.append('seconds', String(Math.round(seconds)));
    return api.post<Entry>(`/entries/${key}/voice`, form).then(r => r.data);
  },
  /** The recording (the token is in memory, so it's fetched rather than linked). */
  get: (id: string) => api.get<Blob>(`/voice/${id}`, { responseType: 'blob' }).then(r => r.data),
  remove: (id: string) => api.delete<Entry>(`/voice/${id}`).then(r => r.data),
  /** A kept voice note's words (not stored). */
  transcribe: (id: string) => api.post<{ text: string }>(`/voice/${id}/transcribe`).then(r => r.data.text),
  /** Dictation: a recording's words (the recording isn't kept). */
  dictate: (audio: Blob) => {
    const form = new FormData();
    form.append('audio', audio, `dictation${audioExtension(audio.type)}`);
    return api.post<{ text: string }>('/ai/transcribe', form).then(r => r.data.text);
  },
};

const audioExtension = (type: string) =>
  type.includes('mp4') ? '.m4a' : type.includes('ogg') ? '.ogg' : type.includes('mpeg') ? '.mp3' : type.includes('wav') ? '.wav' : '.webm';

export const trashApi = {
  list: () => api.get<TrashedEntry[]>('/trash').then(r => r.data),
  /** Puts an entry back; `merged` when its day has another entry by now, so it was added to that one. */
  restore: (id: string) => api.post<{ entry: Entry; merged: boolean }>(`/trash/${id}/restore`).then(r => r.data),
  deleteForever: (id: string) => api.delete(`/trash/${id}`),
  empty: () => api.delete<{ deleted: number }>('/trash').then(r => r.data),
};

export const tagsApi = {
  list: () => api.get<TagSummary[]>('/tags').then(r => r.data),
  rename: (id: number, name: string) => api.put<{ id: number; name: string }>(`/tags/${id}`, { name }).then(r => r.data),
  merge: (id: number, intoId: number) => api.post(`/tags/${id}/merge`, { intoId }),
  remove: (id: number) => api.delete(`/tags/${id}`),
  /** Tags marked as people or places, most used first. */
  people: () => api.get<PersonOrPlace[]>('/tags/people').then(r => r.data),
  /** Marks a tag as a person, a place or neither; the AI leaves it alone after that. */
  setKind: (id: number, kind: TagKind) => api.put<{ id: number; kind: TagKind }>(`/tags/${id}/kind`, { kind }).then(r => r.data),
  /** A new journal. A tag that already has the name becomes it (with its entries). */
  newJournal: (name: string, color: JournalColor) =>
    api.post<{ id: number; name: string; kind: 'journal'; color: JournalColor }>('/tags/journals', { name, color }).then(r => r.data),
  /** A journal's color. */
  setColor: (id: number, color: JournalColor) => api.put<{ id: number; color: JournalColor }>(`/tags/${id}/color`, { color }).then(r => r.data),
};

/** Each journal's settings: the default journal, private journals and reminders. */
export const journalsApi = {
  /** Days with several entries, and what each would become as one. Changes nothing. */
  combinePreview: () => api.get<{ days: CombineDay[] }>('/journals/combine').then(r => r.data.days),
  /** Combines days as they were shown (at most 50 at a time); ones that changed since come back as skipped. */
  combine: (days: CombineDay[]) =>
    api.post<{ combined: CombinedDay[]; skipped: { date: string; reason: string }[] }>('/journals/combine',
      { days: days.map(d => ({ date: d.date, entries: d.entries.map(e => ({ id: e.id, version: e.version })) })) }).then(r => r.data),
  undoCombine: (days: CombinedDay[]) => api.post<{ undone: number; failed: string[] }>('/journals/combine/undo', { days }).then(r => r.data),
  privateStatus: () => api.get<PrivateStatus>('/journals/private').then(r => r.data),
  /** Shows private journals on this device, with a token from "confirm it's you". */
  showPrivate: (reauthToken: string) => api.post<{ shownUntil: string }>('/journals/private/show', { reauthToken }).then(r => r.data),
  hidePrivate: () => api.post('/journals/private/hide'),
  setPrivate: (id: number, isPrivate: boolean) => api.put<{ id: number; private: boolean }>(`/journals/${id}/private`, { private: isPrivate }).then(r => r.data),
  /** Remind after this many days without writing in the journal (null: off). */
  setReminder: (id: number, days: number | null) => api.put<{ id: number; reminderDays: number | null }>(`/journals/${id}/reminder`, { days }).then(r => r.data),
  setDefault: (id: number | null) => api.put<{ id: number | null }>('/journals/default', { id }).then(r => r.data),
};

export interface SearchParams {
  q?: string; from?: string; to?: string; tags?: number[]; sort?: 'date' | 'relevance';
  starred?: boolean; moodMin?: number | null; moodMax?: number | null; kind?: 'all' | 'days' | 'periods'; noSummary?: boolean;
}
export const searchApi = {
  search: (p: SearchParams, signal?: AbortSignal) =>
    api.get<SearchResponse>('/search', {
      params: {
        q: p.q || undefined, from: p.from || undefined, to: p.to || undefined, tags: p.tags?.length ? p.tags.join(',') : undefined, sort: p.sort,
        starred: p.starred || undefined, moodMin: p.moodMin ?? undefined, moodMax: p.moodMax ?? undefined,
        kind: p.kind && p.kind !== 'all' ? p.kind : undefined, noSummary: p.noSummary || undefined,
      },
      signal,
    }).then(r => r.data),
  /** Saved searches: a name and the search page's query string. Stored encrypted on the server. */
  saved: () => api.get<SavedSearch[]>('/search/saved').then(r => r.data),
  setSaved: (list: SavedSearch[]) => api.put<SavedSearch[]>('/search/saved', list).then(r => r.data),
};

export interface AskOptions {
  from?: string; to?: string;
  /** Read every entry (in the dates given, if any) rather than the best matches. */
  readAll?: boolean;
  signal?: AbortSignal;
  onProgress?: (p: AskProgress) => void;
}
type AskPoll = ({ state: 'working' } & AskProgress) | { state: 'done'; result: AskResponse } | { state: 'error'; message: string };

const sleep = (ms: number, signal?: AbortSignal) => new Promise<void>((resolve, reject) => {
  if (signal?.aborted) { reject(new DOMException('Aborted', 'AbortError')); return; }
  const t = setTimeout(() => { signal?.removeEventListener('abort', onAbort); resolve(); }, ms);
  const onAbort = () => { clearTimeout(t); reject(new DOMException('Aborted', 'AbortError')); };
  signal?.addEventListener('abort', onAbort, { once: true });
});

export const templatesApi = {
  list: () => api.get<Template[]>('/templates').then(r => r.data),
  create: (name: string, content: string) => api.post<Template>('/templates', { name, content }).then(r => r.data),
  update: (id: string, name: string, content: string) => api.put<Template>(`/templates/${id}`, { name, content }).then(r => r.data),
  remove: (id: string) => api.delete(`/templates/${id}`),
};

export const adminApi = {
  overview: () => api.get<AdminOverview>('/admin').then(r => r.data),
  resetMfa: (id: string, reauthToken: string) => api.post(`/admin/users/${id}/reset-mfa`, { reauthToken }),
  resetPassword: (id: string, reauthToken: string) => api.post<{ temporaryPassword: string }>(`/admin/users/${id}/reset-password`, { reauthToken }).then(r => r.data.temporaryPassword),
  unlock: (id: string, reauthToken: string) => api.post(`/admin/users/${id}/unlock`, { reauthToken }),
  setRegistration: (mode: RegistrationMode, reauthToken: string) => api.put<{ registration: RegistrationMode }>('/admin/registration', { mode, reauthToken }).then(r => r.data.registration),
  testEmail: () => api.post<{ sentTo: string }>('/admin/test-email').then(r => r.data.sentTo),
  testAi: () => api.post<{ reply: string }>('/admin/test-ai').then(r => r.data.reply),
};

export const reviewApi = {
  get: (from: string, to: string, compare?: { from: string; to: string }) =>
    api.get<Review>('/review', { params: { from, to, compareFrom: compare?.from, compareTo: compare?.to } }).then(r => r.data),
};

export const aiApi = {
  status: () => api.get<AiStatus>('/ai/status').then(r => r.data),
  process: (key: string) => api.post(`/ai/entries/${key}/process`),
  /** Asks the AI which existing tags are people or places (only the tag names are sent). */
  peoplePlaces: () => api.post<{ people: number; places: number }>('/ai/people-places').then(r => r.data),
  /**
   * Asks a question. The server answers in the background (reading a lot of the journal can take minutes with a
   * local model), so this starts it, then checks about every second, passing progress on, until the answer is ready.
   * Aborting the signal stops it on the server too.
   */
  ask: async (question: string, history: AskTurn[], opts: AskOptions = {}): Promise<AskResponse> => {
    const { signal, onProgress } = opts;
    const { id } = (await api.post<{ id: string }>('/ai/ask',
      { question, history, from: opts.from || null, to: opts.to || null, readAll: !!opts.readAll }, { signal })).data;
    const stop = () => { void api.delete(`/ai/ask/${id}`).catch(() => undefined); };
    signal?.addEventListener('abort', stop, { once: true });
    try {
      for (let wait = 400; ; wait = Math.min(1000, wait + 200)) {
        await sleep(wait, signal);
        const poll = (await api.get<AskPoll>(`/ai/ask/${id}`, { signal })).data;
        if (poll.state === 'done') return poll.result;
        if (poll.state === 'error') throw new Error(poll.message);
        onProgress?.({ stage: poll.stage, done: poll.done, total: poll.total });
      }
    } finally {
      signal?.removeEventListener('abort', stop);
    }
  },
  /**
   * Sorts the narrower tags the AI added earlier into broad themes (only the tag names are sent), a step at a time;
   * `onProgress` gets how many are still to go.
   */
  tidyTags: async (onProgress?: (remaining: number) => void): Promise<{ sorted: number; left: number }> => {
    let after: number | null = 0, sorted = 0, left = 0;
    while (after !== null) {
      const r: { sorted: number; left: number; next: number | null; remaining: number } =
        (await api.post('/ai/tags/tidy', null, { params: { after }, timeout: 300_000 })).data;
      sorted += r.sorted; left += r.left; after = r.next;
      if (after !== null) onProgress?.(r.remaining);
    }
    return { sorted, left };
  },
  /** Removes the tags the AI added, everywhere. The person's own stay. */
  deleteTags: () => api.delete('/ai/tags'),
  /** Writing prompts for today, following up on recent entries' summaries. */
  prompts: (today: string) => api.post<{ prompts: string[] }>('/ai/prompts', null, { params: { today } }).then(r => r.data.prompts),
  /** Queues every entry whose AI processing failed, for the next background pass. */
  retry: () => api.post<{ queued: number }>('/ai/retry').then(r => r.data),
  deleteData: () => api.delete<{ entries: number }>('/ai/data').then(r => r.data),
};

export const settingsApi = {
  get: () => api.get<Settings>('/settings').then(r => r.data),
  update: (s: Partial<Pick<Settings, 'theme' | 'fontSize' | 'pageWidth' | 'weekStartsOn' | 'timeZoneId' | 'aiEnabled' | 'aiAutoSummary' | 'aiAutoTags' | 'aiSearch' | 'moodEnabled' | 'aiBlurSuggest' | 'aiBlurTopics' | 'defaultTemplate' | 'goalDaysPerWeek' | 'goalWordsPerDay'>>) =>
    api.put<Settings>('/settings', s).then(r => r.data),
  activity: () => api.get<ActivityItem[]>('/activity').then(r => r.data),
  deleteAccount: (reauthToken: string, confirmUserName: string) => api.post('/account/delete', { reauthToken, confirmUserName }),
};

export type ExportFormat = 'md' | 'txt' | 'docx' | 'zip' | 'json';
export interface ExportParams { format: ExportFormat; from?: string; to?: string; tags: boolean; summaries: boolean; journal?: number }

export const transferApi = {
  export: async (p: ExportParams) => {
    const r = await api.get<Blob>('/export', {
      params: { format: p.format, from: p.from || undefined, to: p.to || undefined, tags: p.tags, summaries: p.summaries, journal: p.journal },
      responseType: 'blob',
    });
    const disposition = String(r.headers['content-disposition'] ?? '');
    const name = /filename\*=UTF-8''([^;]+)/i.exec(disposition)?.[1] ?? /filename="?([^";]+)"?/i.exec(disposition)?.[1] ?? `journal.${p.format}`;
    return { blob: r.data, fileName: decodeURIComponent(name) };
  },
  import: (file: File, conflict: ImportConflict, preview: boolean, defaultDate?: string) => {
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
  update: (patch: { enabled?: boolean; hour?: number; minute?: number; daily?: boolean; sameDay?: boolean }) => api.put<ReminderStatus>('/reminders', patch).then(r => r.data),
  setEmail: (email: string) => api.post<ReminderStatus>('/reminders/email', { email }).then(r => r.data),
  verify: (code: string) => api.post<ReminderStatus>('/reminders/email/verify', { code }).then(r => r.data),
  removeEmail: () => api.delete<ReminderStatus>('/reminders/email').then(r => r.data),
  test: () => api.post<{ sentTo: string }>('/reminders/test').then(r => r.data),
  /** From the link in a reminder email; works signed out. */
  unsubscribe: (u: string, t: string) => api.post<{ message: string }>('/reminders/unsubscribe', null, { params: { u, t } }).then(r => r.data),
};
