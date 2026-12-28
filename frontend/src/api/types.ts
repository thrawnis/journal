export interface Tokens { accessToken: string; expiresAt: string; role: string; userName: string }

export interface Tag {
  id: number; name: string; 
  /** 'section': a journal named by a hashtag in the text, so only that part of the entry is in it. */
  source: 'user' | 'ai' | 'import' | 'section';
  /** A journal: a tag of its own kind, shown first in its color. */
  journal?: boolean; color?: JournalColor | null;
  /** A private journal: its entries are hidden until the person confirms it's them, then shown closed. */
  private?: boolean;
  kind?: 'topic' | 'person' | 'place' | 'journal';
}

/** The colors a journal can have (the same list as the server's). */
export type JournalColor = 'blue' | 'green' | 'teal' | 'purple' | 'pink' | 'red' | 'orange' | 'amber' | 'slate';

/** How an entry is dated: a day, a range of days, or only a month or a year. */
export type Precision = 'day' | 'range' | 'month' | 'year';

export interface Entry {
  id: string;
  /** yyyy-MM-dd: the day, or the first day of a range, month or year. */
  date: string;
  precision: Precision;
  /** "2026-06-01", "2026-06-01/2026-06-05", "2026-06" or "2026". */
  period: string;
  /** Ranges, months and years can have a title; days have none. */
  title: string | null;
  content: string;       // Markdown
  version: number;
  wordCount: number;
  createdAt: string;
  updatedAt: string;
  tags: Tag[];
  summary: string | null;
  aiStale: boolean;
  aiProcessedAt: string | null;
  aiError: string | null;
  /** A favorite. */
  starred: boolean;
  /** The entry's photo gallery, in order (the pictures themselves are fetched one by one). */
  photos?: Photo[];
  /** The whole entry is shown blurred until the person confirms it's them (parts can be blurred with ||…|| in the text). */
  blurred?: boolean;
  /** What the AI suggests blurring, made from the text as it is now; null when there's nothing (or it was turned down). */
  blurSuggestion?: BlurSuggestion | null;
  /** Voice notes kept with the entry, oldest first (each recording is fetched when it's played). */
  voiceNotes?: VoiceNote[];
}

/** A voice note: its recording is at /api/voice/{id}; `seconds` is 0 when its length isn't known. */
export interface VoiceNote { id: string; seconds: number; contentType: string }

export type BlurTopic = 'health' | 'sexual' | 'mental' | 'other';
export interface BlurSuggestion { whole: boolean; parts: { quote: string; topic: BlurTopic }[] }

/** A photo in an entry's gallery: its picture is at /api/photos/{id} (?thumb=true for a small preview). */
export interface Photo { id: string; width: number; height: number }

/** An entry in the Trash. `removedAt` is when it goes for good. */
export interface TrashedEntry {
  id: string; date: string; precision: Precision; period: string; title: string | null;
  preview: string; wordCount: number; deletedAt: string; removedAt: string; blurred?: boolean;
}

/** An entry that links to another with `[[…]]` ("Mentioned in"); `snippet` is the line with the link, as written. */
export interface Backlink {
  id: string; date: string; precision: Precision; period: string; title: string | null; snippet: string; blurred?: boolean;
}

/** Which entries the feed shows. Empty means everything. */
export interface FeedFilter {
  /** Entries with every one of these tags. */
  tags: number[];
  starred: boolean;
  kind: 'all' | 'days' | 'periods';
  /** Written entries without a current AI summary. */
  noSummary: boolean;
  /** Only the entries in this journal (the switcher at the top of the feed). */
  journal: number | null;
}

/** A day with several entries, and the one entry it would become (`content`). `problem`: why it can't. */
export interface CombineDay {
  date: string; entries: { id: string; version: number; words: number; journals: Tag[] }[];
  content: string; blurred: boolean; photos: number; voiceNotes: number; problem: string | null;
}
/** A combined day: the new entry, and the ones it was made from (now in the Trash). */
export interface CombinedDay { date: string; id: string; from: string[] }

export interface SavedSearch { name: string; query: string }

export interface FeedPage { entries: Entry[]; hasMore: boolean; nextBefore?: string | null; nextAfter?: string | null }

export interface Settings {
  userName: string;
  role: string;
  theme: 'system' | 'light' | 'dark';
  fontSize: 'small' | 'medium' | 'large' | 'xlarge';
  pageWidth: 'normal' | 'wide' | 'wider' | 'full';
  weekStartsOn: number;
  timeZoneId: string | null;
  aiEnabled: boolean;
  aiAutoSummary: boolean;
  aiAutoTags: boolean;
  aiSearch: boolean;
  aiServerConfigured: boolean;
  aiSemanticSearch: boolean;
  createdAt: string;
  /** Show the 1–5 rating on each day. */
  moodEnabled: boolean;
  /** Let the AI suggest passages to blur, on these topics. */
  aiBlurSuggest: boolean;
  aiBlurTopics: BlurTopic[];
  /** App lock: minutes away before the app asks for a passkey, code or password again (0 = off). */
  appLockMinutes: number;
  /** The template offered first on a blank day: a built-in's id or one of the person's own; null = none. */
  defaultTemplate?: string | null;
  /** Writing goals (0 = none): days a week, words a day. */
  goalDaysPerWeek?: number;
  goalWordsPerDay?: number;
  /** The server can turn speech into text (voice notes, dictation), for people who turned AI on. */
  transcribeConfigured?: boolean;
}

/** One of the person's writing templates (Markdown). */
export interface Template { id: string; name: string; content: string }

export type TagKind = 'topic' | 'person' | 'place' | 'journal';
export interface TagSummary {
  id: number; name: string; count: number; aiCount: number; kind?: TagKind; color?: JournalColor | null;
  /** Journals only: hidden until the person confirms it's them. */
  private?: boolean | null;
  /** Journals only: email a reminder after this many days without writing in it. */
  reminderDays?: number | null;
  /** The journal new entries go in. */
  isDefault?: boolean | null;
}
/** Whether the person has private journals, and until when they're shown on this device (null: hidden). */
export interface PrivateStatus { count: number; shownUntil: string | null }
/** A tag marked as a person or a place, with how many entries have it and the first and last ("2019-06-10" / "2019-06" / "2019"). */
export interface PersonOrPlace { id: number; name: string; kind: 'person' | 'place'; byUser: boolean; count: number; first: string; last: string }

export interface SearchHit {
  date: string; snippet: string; highlights: [number, number][]; score: number;
  wordCount: number; tags: Tag[]; summary: string | null;
  id: string; precision: Precision; period: string; title: string | null;
  starred: boolean; mood: number | null;
  /** The entry has blurred parts (or is blurred): its snippet and summary are shown blurred. */
  blurred?: boolean;
}
export interface SearchResponse { results: SearchHit[]; total: number; truncated: boolean }

export interface Revision { id: number; savedAt: string; wordCount: number; reason: string; preview: string; blurred?: boolean }

export interface AskTurn { question: string; answer: string }
/** <c>date</c> is how the entry is cited: "2024-03-05", or "2024-03-01/2024-03-05", "2024-03" or "2024" for range, month and year entries. */
export interface AskSource { date: string; snippet: string; summary: string | null; score: number; id: string; precision: Precision; title: string | null; blurred?: boolean }
/**
 * How much of the journal an answer rests on: <c>approach</c> "lookup" (the best matches) or "all" (every entry in
 * the period); <c>read</c> of <c>matched</c> entries, in <c>parts</c> requests; <c>summaries</c>: read from entry summaries.
 */
export interface AskCoverage { approach: 'lookup' | 'all'; read: number; matched: number; parts: number; summaries: boolean; ratings: boolean }
export interface AskResponse { answer: string; sources: AskSource[]; from: string | null; to: string | null; method: string; coverage?: AskCoverage | null }
/** Where a question has got to while it's being answered. */
export interface AskProgress { stage: string; done: number; total: number }
export interface AiStatus { serverConfigured: boolean; semanticSearch: boolean; enabled: boolean; entries: number; processed: number; failed: number; lastError?: string | null;
  /** Entries still to be tagged again after a redo; tags that came with imports. */
  retagging?: number; importedTags?: number }

/** An entry read from an import file, as the review screen shows and edits it. <c>note</c> says why it should be checked. */
export interface ParsedDay {
  date: string; content: string; tags: string[]; summary?: string | null; words: number;
  precision?: Precision; title?: string | null; note?: string | null;
  starred?: boolean; mood?: number | null;
  /** A range's last day (yyyy-MM-dd). */
  end?: string | null;
  journals?: { name: string; color?: JournalColor | null }[] | null;
  /** The entry's photos, as data URLs ("data:image/jpeg;base64,…"). */
  photos?: string[] | null;
  blurred?: boolean;
  /** Its voice notes, as data URLs ("data:audio/webm;base64,…"). */
  voiceNotes?: { audio: string; seconds?: number | null }[] | null;
}
export interface ParsedImport { days: ParsedDay[]; warnings: string[]; undated: string | null; templates?: { name: string; content: string }[] | null }
export type AiImportStatus =
  | { status: 'running'; done: number; total: number }
  | { status: 'failed'; error: string }
  | ({ status: 'done' } & ParsedImport);

/** <c>date</c> is the day, or "2019-06-01/2019-06-05", "2019-06" or "2019" for a range, month or year entry (with its title). */
export interface ImportDay { date: string; words: number; action: string; tags: number; preview: string; photos?: number; voiceNotes?: number; precision?: Precision; title?: string | null; ref?: string | null }
export interface ImportResult {
  created: number; appended: number; replaced: number; skipped: number; unchanged: number;
  /** Photos added. */
  photos?: number;
  /** Writing templates added (from a JSON export). */
  templates?: number;
  /** Voice notes added. */
  voiceNotes?: number;
  days: ImportDay[]; warnings: string[]; dryRun: boolean;
}

export interface MfaStatus {
  mfaEnrolled: boolean; totpEnrolled: boolean; recoveryCodesLeft: number;
  passkeys: { id: number; name: string | null; createdAt: string; lastUsedAt: string | null }[];
}
export interface SessionInfo { id: string; device: string; signedInAt: string; lastActiveAt: string; current: boolean }
export interface ActivityItem { event: string; detail: string | null; ip: string | null; device: string | null; at: string }


export interface ReminderStatus {
  serverConfigured: boolean;
  email: string | null;
  emailVerified: boolean;
  /** A confirmation code was sent and hasn't expired. */
  codePending: boolean;
  enabled: boolean;
  /** Local time in timeZoneId: hour 0–23 and minute 0–59. */
  hour: number;
  minute: number;
  timeZoneId: string | null;
  lastSentAt: string | null;
  lastError: string | null;
  /** The daily reminder (journals can have their own). */
  daily: boolean;
  /** The daily reminder is about today (sent at the time if today has no entry yet) instead of yesterday. */
  sameDay?: boolean;
}

/** A look back at a week, month or year (counts and names only, never what was written). */
export interface ReviewTag { id: number; name: string; kind: TagKind; count: number; color: JournalColor | null }
export interface Review {
  from: string; to: string; days: number; daysWritten: number; entries: number; words: number; longestStreak: number;
  /** Words written on days, Sunday first. */
  wordsByWeekday: number[];
  perDay: { date: string; words: number; entries: number }[];
  tags: ReviewTag[]; people: ReviewTag[]; places: ReviewTag[]; journals: ReviewTag[];
  starred: { id: string; period: string; precision: Precision; title: string | null }[];
  /** Ratings given (1–5), counted. */
  moods: Record<string, number>;
  averageMood: number | null;
  previous: { daysWritten: number; words: number; entries: number } | null;
}

/** The admin page: accounts (names only) and how the server is set up. */
export interface AdminAccount {
  id: string; userName: string; role: string; locked: boolean; you: boolean;
}
export interface BackupHealth { state: 'unknown' | 'ok' | 'failing' | 'stale'; lastSuccess: string | null; lastFile: string | null; lastSize: string | null; lastFailure: string | null; lastError: string | null }
export type RegistrationMode = 'first-only' | 'open' | 'closed';
/** One request to the AI server: how it went, never whose it was or what was in it. */
export interface AiLogEntry {
  id: number; at: string; kind: 'text' | 'embedding' | 'speech'; model: string; state: 'running' | 'ok' | 'failed' | 'retried' | 'stopped';
  ms: number; status: number | null; tokensIn: number | null; tokensOut: number | null; problem: string | null;
}
/** `ok` and `failed` count since the app started; `entries` are the last ones, newest first. */
export interface AiLog { since: string; ok: number; failed: number; entries: AiLogEntry[] }
export interface AdminOverview {
  accounts: AdminAccount[]; backup: BackupHealth; backupAlerts: boolean; email: boolean;
  ai: { configured: boolean; embeddings: boolean; transcribe?: boolean }; sso: boolean; registration: RegistrationMode;
}
