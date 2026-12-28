# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

---

## Working Style

- **Work directly on `main`** and push all changes there (rebuild.sh deploys `main`).
- **Quality over speed.** Thoroughly review code, especially frontend, before committing. Read the relevant files, understand the context, and check the change end to end.
- **Accuracy over assumptions.** If the intent of a request is unclear, or a change has non-obvious side effects, ask before proceeding.
- **Consult REQUIREMENTS.md** before implementing features or making structural changes. Keep it updated when requirements change.
- **Tests come with changes.** Backend: xUnit unit tests in `backend.Tests/Unit` and Testcontainers integration tests in `backend.Tests/Integration`. Frontend: Vitest and Testing Library in `frontend/src/__tests__`. Add or adjust tests for every behavior change.
- **Update the What's New changelog** (`frontend/src/whatsNew.ts`) with every change users would notice, in plain, non-technical language, under that day's date. Newest first; add to an existing entry for the same day. Skip purely visual tweaks and behind-the-scenes changes.

---

## Commands

**Backend** (`/backend`, tests in `/backend.Tests`):
```bash
dotnet build
dotnet run                           # needs Postgres (appsettings.Development.json)
cd ../backend.Tests && dotnet test   # unit + integration (Testcontainers, needs Docker)
dotnet test --filter "FullyQualifiedName!~Integration"   # unit only
dotnet ef migrations add <Name>      # migrations auto-apply on startup
```

**Frontend** (`/frontend`):
```bash
npm ci
npm run dev      # http://localhost:3000, /api → localhost:5000
npm test         # Vitest
npm run lint
npm run build    # tsc -b + vite build
```

**Full stack**:
```bash
./rebuild.sh     # reset to origin/main (keeps .env, data/); rebuild only if running images aren't from that commit (--force);
                 # waits up to 15 min while /api/system/busy says busy (--ignore-busy); prints exactly one
                 # ##DEPLOY_STATUS:UPDATED## / ##DEPLOY_STATUS:NO_CHANGE## line, before building
```

---

## Architecture

### Stack
- **Backend**: ASP.NET Core 8, EF Core 8, PostgreSQL 16, Identity (`ProtectedUserStore`)
- **Frontend**: React 19, React Router 7 (`createBrowserRouter`), TypeScript, Vite, Axios, TipTap 3 (Markdown in and out)
- **Deployment**: Docker Compose, with these services:
  - `db`: Postgres, no published port.
  - `db-backup`: encrypted backups.
  - `api`: port 8080, published on 127.0.0.1:5014 only.
  - `frontend`: nginx on port 3014, which serves the app and proxies `/api`.
  - `ollama`: optional, profile `local-ollama`.

### Encryption (the core invariant)
Envelope AES-256-GCM (`Auth/EncryptionService.cs`):
- `ENCRYPTION_KEY` (master key) wraps one data key per user (`ApplicationUser.EncryptedDataKey`).
- **Every piece of user content is encrypted with the user's key** (`UserKey`), bound to a `Purpose`:
  - entry content and revisions;
  - tag names;
  - photos and their previews (`EntryPhotoData`, `Purpose.Photo`/`PhotoThumb`);
  - AI summaries, embeddings and rejected tags (in `EntryAiData`, not on the entry row).
- Uniqueness and lookup use keyed HMAC blind indexes (`UserKey.Hash`). There are no plaintext columns of content, so DB unique constraints on names are impossible: compare by blind index, or decrypt in memory.
- Search decrypts in memory after the date/tag filters run in SQL.
- Server secrets use `ProtectServerSecret`: TOTP secrets, and the data-protection keys (`MasterKeyXmlEncryption`).
- Master-key rotation: `ENCRYPTION_KEY_PREVIOUS` plus `KeyRotation` at startup.
- **When adding a new kind of user content, encrypt it with the user's key and add it to export/import and to account deletion.**

### Auth
- JWT access tokens last 15 minutes, carry an `sst` security-stamp claim, and are held in memory by the frontend.
- Refresh tokens are rotating and hashed, sent in the httpOnly cookie `journal_refresh` (Path=/api/auth). They belong to per-sign-in families with a 60 s grace window: replaying a spent token revokes only its family.
- Sign-in steps live in the `journal_signin` session cookie.
- A second factor is required:
  - passkeys (Fido2), the default; they also allow passwordless sign-in. `PasskeyRelyingParty` picks the relying party per request from the browser's `Origin` (or the forwarded scheme + Host), only for addresses in `APP_ORIGINS`: rp id = that host, or `PASSKEY_RP_ID` when the host is under it. Other addresses get a 400 naming the address to add (`PasskeyOriginFilter`); `GET /auth/config?origin=` tells the sign-in pages up front;
  - or TOTP (each code is accepted once: used codes are remembered for 3 min);
  - plus 10 recovery codes.
- Sensitive changes need a fresh identity check (reauth token).
- App lock (`ApplicationUser.AppLockMinutes`, 0 = off; `PUT /auth/app-lock` needs a reauth token; choices `AuthSessions.AppLockChoices`): each sign-in's `RefreshToken.ActiveAt` (carried on rotation) is bumped by `POST /auth/active` (the frontend's `utils/appLock.ts` `useAppLock`, at most once a minute on taps/keys/scroll) and never once locked; `RefreshAsync` refuses a sign-in idle longer than that with 423 `code: locked` (nothing rotates or is revoked; private-journal unlocks are dropped). The lock screen (`components/LockScreen.tsx`) uses the refresh cookie, not a token: `POST /auth/unlock/methods`, `/auth/unlock/passkey`, `/auth/unlock` (passkey, TOTP or password via `CheckIdentityAsync`, then fresh tokens), `/auth/unlock/sign-out`. Frontend: auth status `locked` at start-up (lock screen instead of the app); while open, `useAuth().lock()` flushes `unsaved`, drops the token, blur reveal and private journals, and covers the app (`Root` makes the page `inert`, keeping it as it was); a 423 from any refresh locks too.
- `Registration:Mode` is `first-only` (default), `open` or `closed`.
- Single sign-on (OpenID Connect, e.g. Authelia; `Oidc:*` from `OIDC_*`, off unless issuer, client id and secret are set): `Auth/OidcClient.cs` (hand-rolled authorization code + PKCE S256, client_secret_basic; discovery cached 1 h and its issuer checked; ID token validated with `JsonWebTokenHandler`: issuer, audience, lifetime, signature, nonce; `HadSecondFactor` reads `amr`) and `Controllers/SsoController.cs` (`/api/auth/sso`). `begin`/`link` (link needs a reauth token) put the flow in `IMemoryCache` under the `journal_sso` cookie (SameSite=Lax, Path=/api/auth/sso, 10 min, since `journal_signin`/`journal_refresh` are Strict and aren't sent on the provider's cross-site redirect) and return the provider URL; redirect URI = request origin (must be in `APP_ORIGINS`) + `/api/auth/sso/callback`. The callback only records the outcome and redirects to `/sso` (`pages/auth/SsoReturn.tsx`), whose same-site `POST finish` issues tokens (one-time). `SsoLogin` (Issuer + Subject unique, plain: opaque provider ids; `NameEncrypted` with `Purpose.SsoName`; cascade with the user). Never match or create accounts from SSO claims: an unlinked provider account makes `finish` answer `mode: unlinked` and is remembered 20 min (`Pending` in `IMemoryCache`, cookie `journal_sso_pending`); `/sso` offers logging in or registering (location state `connect`, `utils/afterSignIn.ts`), then `/sso/connect` (`SsoConnect.tsx`) asks, and `POST pending/link` links only on a local sign-in made since (`AuthSessions.SignedInLocallySince`), `pending/forget` drops it; `Oidc:RequireMfa` (default true) refuses sign-ins whose `amr` shows no second factor. Tests use `FakeOidc` in `TestApp`.
- Rate-limited. Forwarded headers are trusted only from private networks.

### Entries
- One `JournalEntry` per user per day (`Precision = Day`; a rule in code, not a unique index, since a private journal's entries are apart, days from before the rule keep separate entries until combined, and trashed rows remain), plus any number of range, month and year entries (`Precision = Range | Month | Year`, `EntryDate` = first day, `PeriodEnd` = last day: kept in step for months/years by `AppDbContext.SaveChanges`, stored as given for ranges; optional `TitleEncrypted`, `Purpose.EntryTitle`). `Period` is the value type ("2026-06-01" / "2026-06-01/2026-06-05" / "2026-06" / "2026", `Label`, `End`, `Rank`; `Period.RankOf` for queries). Order at the same start: day, range, month, year (`Rank` 0–3).
- The API names an entry by its id, or by a day's date (`EntryRef`), which means that day's entry (its oldest, if it still has several) — so a blank day can be written in by date. `GET /api/entries/day/{date}` lists a day's entries oldest first. Entries for a blank day, a range, a month or a year are created with `POST /api/entries`, moved/retitled with `PUT /api/entries/{id}/period` (any precision; days drop the title), listed (non-days) by `GET /api/entries/periods`. The feed orders by date, then rank, then newest made; its cursor is `date~precision~id`: `before` pages older, `after` pages newer (still returned newest first, with `nextAfter`). The frontend opens the feed at `/?date=YYYY-MM-DD|YYYY-MM-DD/YYYY-MM-DD|YYYY-MM|YYYY` (`parseAnchor`), loads both ways, and keeps the reader's place when newer entries are added above (`.feed { overflow-anchor: none }` plus its own adjustment). `&entry=<id>` (`feedPath`) scrolls to that entry and picks it out briefly (`data-jumped`); on-this-day lists (feed and day page) show the summary and link there. Days-only: the calendar (`/dates`, words summed per day), on-this-day, streaks and stats (days written) and reminders; `/period-dates` gives range/month/year entry counts per period (dates only, nothing decrypted) for the feed calendar, which shades ranges. Date-range filters (search, Ask, export) use overlap: `EntryDate <= to && PeriodEnd >= from`. Frontend: `utils/period.ts` (`entryKey` = id, `labelOf`, `entryName`, `entryPath`, `compareNewestFirst`); `DayCard` handles every kind (API key = `entry.id`, or the date for a blank day until its first save; its `<article>` carries `data-key`/`data-date`/`data-precision`); `buildFeed` keys a day's first entry by its date (like the blank day's card, so it doesn't remount on first save) and the others by id; `PeriodDialog` makes or moves any kind; `/day/:date` lists a day's entries, `/periods` and `/entry/:id` the others. On screens ≥ 1100px the feed shows `FeedCalendar` beside it: `Feed` measures which cards are on screen (`utils/feedCalendar.ts` `visibleCards`) and the calendar follows the top one until the user navigates it. Content is Markdown, normalized by `EntryService.Normalize`; the frontend mirrors it exactly in `utils/markdown.ts`.
- Saves are optimistic: each names the `Version` it edited. A mismatch returns 409 with `current`, and the frontend offers "keep mine" or "use theirs". Never let a save overwrite silently.
- Trash: deleting sets `DeletedAt`; a global query filter on `Entries` hides trashed entries everywhere, so only `Services/Trash.cs` (via `IgnoreQueryFilters`) and `TrashController` (`/api/trash`) see them. Restoring just clears `DeletedAt`, or, when the day has an entry by then, folds it into that one (`merged: true`). `MaintenanceService` purges after 30 days (`Trash.KeepDays`). Queries on `EntryTags`/`EntryRevisions`/`EntryAiData` that don't go through `Entries` must exclude trashed entries themselves where it matters (e.g. tag counts).
- Journal settings (`JournalsController`, `/api/journals`; Settings → Journals): `ApplicationUser.DefaultJournalId` (`EntryService.PutInDefaultJournalAsync` on entries the person makes, never imports; never a private journal); `Tag.Private`; `Tag.ReminderDays`/`ReminderSince`/`ReminderSentOn` (see Email reminders).
- **Private journals**: `AppDbContext.HiddenJournalIds` is part of the `Entries` query filter, so hidden entries vanish from every query like trashed ones (`Trash.Of` applies it by hand). `PrivateJournalsFilter` (global action filter) sets it per request unless the action has `[SeesPrivateJournals]` (only `POST /import`) and the sign-in has a live `PrivateUnlock` (UserId + `FamilyId` from the access token's `sfm` claim; 30 min sliding, `PrivateJournals.Idle`). `POST /journals/private/show` needs a reauth token; sign-out/ending a session deletes unlocks. Background work has no request, so it sees everything. Guard actions that would reveal a hidden journal (delete, merge, kind, un-private) with `db.HiddenJournalIds`. Frontend: `utils/privateJournals.ts` (status + `version`, which keys the feed and search so they reload), `components/PrivateToggle.tsx`.
- Journals: a tag with `Kind = Journal` and a `Color` (`Journals.Colors`, mirrored by `utils/journals.ts` and the `--journal-*` CSS tokens). `POST /api/tags/journals`, `PUT /api/tags/{id}/color`; entries join them through the normal `PUT /entries/{key}/tags` (`TagEditor` → `JournalPicker` menu of ticks; `PeriodDialog`'s `journal` prop puts a new entry in the journal the feed shows). `TagNames.Journals` gives `TagDto.Journal`/`Color`, and `EntryService.TagDtos` puts journals first. Journals are never deleted as unused, never touched or seen by the AI, and exported apart from tags (`ExportEntry.Journals`, "Journals:" line, front matter/JSON `journals`). Feed: `FeedFilter.journal` (`?journal=`, `JournalSwitcher`), sent as one more `tags` id.
- Journal hashtags: a line holding only `#Name` (or `#A #B`) of existing, non-private journals starts a section, same rules in `Services/JournalSections.cs` and `utils/sections.ts` (keep them in step; both have the same test cases). Text above the first belongs to the journals ticked under the entry. `EntryTag.Source = Section` files the entry in journals its hashtags name: `EntryService.SyncSectionsAsync` on every save; `SectionKeeper` (`ResyncAsync`, `RenameHashtagsAsync`) whenever journals are made, renamed (rewrites the hashtag lines, `Version`++), merged or un-privated. A journal with sections can't be made private (private hides whole entries). Frontend never sends section journals in `setTags`; `journalPart` picks what a journal's feed (and book) shows, editing always opens the whole entry; labels: `renderMarkdown({ journals })`, and decorations in the editor (`components/journalHashtags.ts`), `HashtagMenu` while typing `#`.
- **Never make a second day entry.** Check `DayCombiner.TakenByAsync(userId, date, journals)` (an entry in a private journal only meets others in that journal) before creating, moving or restoring a day's entry, then `AddAsync` (adds text under its journals' hashtags; does nothing for text it already `Holds`) or `FoldAsync` (the whole entry: text, photos, voice notes, tags, star, blur, revisions; the source row goes). `POST /entries` and `PUT /entries/{id}/period` answer 409 `day_taken` with `entry` (`takenBy` in `api/client.ts`); the latter takes `combine: true`. `PeriodDialog` handles both; `/day/:date?edit=<id>&part=<journal id>` opens the entry with a new part (`startPart`). `ImportService` tracks each day in a `DaySlot`; offline drafts report `added`. Feed and day pages point days with separate entries (`separateDays`) to `/combine`. Tests make such days with `TestApp.ExtraEntryAsync`.
- Combining old separate entries (`Services/DayCombiner.cs`, `GET/POST /api/journals/combine`, `/combine/undo`; `pages/Combine.tsx`): a day's entries → one new entry, writing grouped under hashtags (`Compose`), photos/voice notes copied, originals trashed. Entries in private journals are never included; days that changed since the preview are skipped.
- Stars and ratings: `JournalEntry.Starred` (plain bool, metadata) and the day's rating in `DayRating` (UserId + Date, `MoodEncrypted`, `Purpose.EntryMood`; a rating belongs to the day, not an entry; `EntryService.MoodsAsync`/`SetMoodAsync`). `PUT /entries/{key}/star`, `PUT /entries/{date}/mood` (returns `{date, mood}`), `GET /entries/moods` (calendar colors; frontend `utils/moodStore.ts`, shown on the day's first card). Neither changes `Version`. Exports put a day's rating on its first entry (`TransferController.WithRatings`). Rating UI only when `Settings.moodEnabled`. Feed filters: `tags` (all of), `starred`, `kind`, `noSummary` (`utils/feedFilter.ts`, `FeedFilters`); search: `SearchFilters`. Saved searches: `ApplicationUser.SavedSearchesEncrypted` (`Purpose.SavedSearches`), `GET/PUT /api/search/saved`.
- Blurring: `||passage||` marks in the Markdown (one paragraph; same regex in `Services/Blur.cs` `Blur.Mark` and `utils/blurText.ts` `BLUR_MARK`) and `JournalEntry.Blurred` (whole entry, plain flag, `PUT /entries/{key}/blur`, no `Version` change). Frontend: `utils/markdown.ts` renders marks as `<span data-blur>` and, while hidden (`renderMarkdown(md, { hideMarks, whole })`), replaces their text with stand-in letters (`scramble`) and drops links/images, so hidden words are never in the DOM; `MarkdownView` (`blurred` prop for whole entries), `BlurredText` (summaries, snippets, previews of any entry with blur: `isBlurred`; list DTOs carry `blurred` = `Blur.Shows`, snippets use `Blur.StripMarks`), `components/blurMark.ts` (TipTap mark), `Editor` (`blurHidden`: CSS-blurred marks in rich mode, cover in Markdown mode). Showing: `utils/blur.ts` `blurReveal` (reauth → `POST /entries/blurred/show` consumes it → shown in memory 30 min sliding with activity; `BlurAgain` in the top bar; cleared on sign-out). AI suggestions: `AiEntryProcessor.SystemPromptFor(topics)` asks for `blur: {whole, parts: [{quote, topic}]}` when `AiBlurSuggest` and `AiBlurTopics` (`BlurTopics` flags); `Blur.Clean` keeps only exact, unblurred, single-line quotes on chosen topics not in `BlurRejectedEncrypted`; stored as `EntryAiData.BlurSuggestionEncrypted` and served (`EntryDto.BlurSuggestion`) only via `Blur.Current` (hash must match; not for a blurred entry). `POST /entries/{id}/blur-suggestion/dismiss` adds them to the rejected list. Accepting parts is a normal versioned save (`blurQuotes`). Exports: "Blurred: yes", front matter/JSON `blurred`; import ORs it in.
- Links: `[[date|YYYY-MM|YYYY|Title]]` with optional `|text`, same regex in `Services/EntryLinks.cs` and `utils/wikiLinks.ts`. Editor: `components/wikiLink.ts` (TipTap atom node, Markdown in/out). Reader: a marked extension in `utils/markdown.ts` renders `<a data-internal>` (no new tab), and `MarkdownView` routes clicks. `GET /entries/by-title?title=` (EntryPage resolves non-GUID ids with it) and `GET /entries/{key}/backlinks` ("Mentioned in", `components/Backlinks.tsx`), computed by decrypting in memory.
- Photos: `EntryPhoto` (listing: position, size, type, keyed `Hash` for import dedupe) and `EntryPhotoData` (one-to-one, the encrypted picture and preview, so entry queries never load bytes); `Services/PhotoService.cs`, `PhotosController` (`POST /entries/{key}/photos` form image/thumb/width/height, `GET /photos/{id}?thumb=` no-store, `DELETE /photos/{id}`, `PUT /entries/{id}/photos/order`). The browser makes pictures small first (`utils/photoResize.ts`: 1600 px JPEG ≤ ~600 KB, 480 px preview; drops EXIF); the server checks JPEG/PNG magic bytes and sizes only. `EntryDto.Photos` lists them; entry queries `.Include(Photos)`, and `PhotoService.LoadAsync` fills them (through the change tracker for a tracked entry: never assign untracked copies to a tracked entry's `Photos`, or the next save deletes their data). Frontend: `components/PhotoGallery.tsx` (gallery + viewer, `AddPhotos` in the TagEditor row), fetched as blobs via `photosApi` (the token is in memory), previews cached in memory by `utils/photoCache.ts`, cleared on sign-out. Photos aren't edits: no `Version` change, no AI.
- Revisions: kept at most every 10 min, always before a big deletion, an import or a restore. Capped at 50 per entry.
- Frontend autosave is `utils/entrySaver.ts`: 900 ms debounce, 8 s max wait, one request in flight. Unsaved work is flushed on tab hide, sign-out and navigation (`utils/unsaved.ts`).

### AI
- `Services/Ai`. The OpenAI-compatible `/chat/completions` (and `/embeddings`) API is configured only in `.env` (`Ai__*`).
- **Per-user opt-in**: `AiEnabled`, plus `AiAutoSummary`, `AiAutoTags` and `AiSearch`. Nothing is sent for a user who is opted out. Opting out stops processing, and "delete AI data" removes summaries, AI tags and embeddings.
- `AiBackgroundService` processes changed entries, a couple of minutes after the last edit (`Settle`), for users who turned AI on.
- **No stale summaries.** A summary counts only while `EntryAiData.ProcessedHash == Entry.ContentHash`: always read it through `EntryService.CurrentSummary`. Changing an entry's text, or a month/year entry's period or title, drops the summary and clears `ProcessedHash` (`MarkAiOutOfDateAsync`), which queues it for the background pass; `AiEntryProcessor` never carries a summary over to new text. The `ClearStaleSummaries` migration cleaned up existing ones. The frontend shows "a new summary is coming" and fetches it once made.
- **AI output lives apart from the writing.** The `Entries` row holds only what the person wrote. Summaries, embeddings, the processed-content hash, errors and rejected tags go in `EntryAiData` (one row per entry, cascade-deleted with it); AI tags are `EntryTags` with `Source = Ai`. `Tag.Kind` (Topic/Person/Place) is set by the AI from the reply's `people`/`places` (`AiEntryProcessor.ParseNames`) or by `AiTagClassifier` (`POST /ai/people-places`, tag names only), never over `KindByUser`; `GET /tags/people` and `PUT /tags/{id}/kind` serve the `/people` page. `AiEntryProcessor` never writes the entry row, so AI work can't change its `Version` or `UpdatedAt`, or conflict with a save.
- Ask (`AiAskService`): plan → gather → read → answer. The plan prompt (contains "search plan") gets a catalog (counts per year, tag names with counts, no text, never Journal-kind tags) and returns `{approach: lookup|all, ranges, keywords, tags, starred, ratings, detail, focus}` (`ParsePlan`). Gathering filters by the person's dates or the plan's ranges; lookup takes the best `MaxLookup` matches (long entries by `Passages`), "all" (or `AskRequest.ReadAll`) takes everything, from summaries past `SummariesAfterParts`, best matches past `MaxParts`. Blocks are packed into parts of the budget (`AI_MAX_CONTEXT_CHARS`, or from `IAiClient.ContextTokensAsync`: Ollama /api/ps, /api/show num_ctx, else 4096; llama.cpp /props); several parts get notes (`NotesPrompt`), `CombinePrompt`, then the answer with app-computed counts. All reading calls use `ChatAsync(whole: true)`, which turns a silently truncated prompt into `AiUnavailableException.TooLong`; the reader then halves the budget and starts over. Answers cite `[YYYY-MM-DD]`; `AskResponse.Coverage` says what was read. It runs as a background job (`AiAskJobs`, like `AiImportJobs`: POST `/ai/ask` → 202 `{id}`, GET `/ai/ask/{id}` progress/result once, DELETE stops) in its own scope with the request's `HiddenJournalIds` copied in; jobs are dropped when AI or Ask is turned off or the account is deleted. Frontend: `aiApi.ask` polls; the in-flight question lives in `utils/askStore.ts` (`startAsking`/`stopAsking`) so it survives leaving the page; `utils/askText.ts` words progress and coverage. Nothing is stored.

### Voice notes and dictation
- `EntryVoiceNote` (listing: content type, seconds, size, keyed `Hash`) + `EntryVoiceNoteData` (`AudioEncrypted`, `Purpose.VoiceNote`), cascade with the entry and user; `Services/VoiceNoteService.cs` (`Sniff` by magic bytes, `MaxBytes`, `MaxPerEntry`), `VoiceNotesController` (`POST /entries/{key}/voice` form audio/seconds, `GET /voice/{id}` no-store, `DELETE /voice/{id}`, `POST /voice/{id}/transcribe`, `POST /ai/transcribe` for dictation; transcription needs `AiEnabled`). `EntryDto.VoiceNotes`; entry queries `.Include(VoiceNotes)` and `PhotoService.LoadAsync` loads both listings. `Services/Ai/Transcriber.cs` (`ITranscriber`, `/audio/transcriptions`, `Ai:Transcribe*`; tests use `FakeTranscriber`). Formats: `Formats/VoiceLines.cs` (md/zip lines, txt/docx note line stripped on import), JSON `voiceNotes`, import dedupes by `Hash` (action `photos` covers new voice notes too). Frontend: `utils/recorder.ts` (MediaRecorder), `utils/voiceCache.ts` (object URLs, cleared on sign-out), `components/VoiceNotes.tsx` (`RecordVoice`, list; "Add to the entry" → `DayCard.appendText`), `components/Dictate.tsx` + `utils/dictation.ts` (`dictationMode`: server for AI users with transcription, else browser speech after a one-time notice; `Editor` `dictation` prop).

### Printable book
- `pages/Book.tsx` (`/book`): fetches `GET /export?format=json` (optional `journal` = a journal's tag id) into memory, `utils/book.ts` (`readBookExport`, `bookEntries` leaves out blurred writing unless shown, `bookYears`, `bookDates`, `entryHeading`), renders with `renderMarkdown` and data-URL photos only. Printing: `utils/printBook.ts` `markForPrint` marks the book `data-print-book` and its ancestors `data-print-path`; `index.css` hides everything else under `@media print` (like focus mode).

### Admin page
- `AdminController` (`/api/admin`, `[Authorize(Roles = Admin)]` and the role checked again in the database): `GET` overview (accounts with counts and dates only, `BackupMonitor.Check`, email/AI/SSO set up, registration), `POST users/{id}/reset-mfa|reset-password|unlock` and `PUT registration` (all need a reauth token; resets revoke sessions; not on yourself), `POST test-email|test-ai`. Registration mode: `ServerSettings` (table `ServerSettings`, key `registration-mode`) over `Registration:Mode`. Frontend `pages/Admin.tsx` (account menu, `role === 'Admin'`). The command-line `AdminCommands` still work.

### Writing goals
- `ApplicationUser.GoalDaysPerWeek` (0–7) / `GoalWordsPerDay` (0–10,000), set through `PUT /settings`. `Services/WritingGoals.cs` `Progress` (days only, the person's `WeekStartsOn`) goes out as `goal` on `GET /entries/stats`. Frontend `utils/goals.ts` `goalLines`, `components/Goals.tsx` in the feed bar (the feed refreshes stats 1.5 s after a save).

### Templates and prompts
- `EntryTemplate` (`NameEncrypted`/`ContentEncrypted` with `Purpose.TemplateName`/`TemplateContent`, unique `NameIndex` per user, cascade) and `TemplatesController` (`/api/templates`, max 50). `ApplicationUser.DefaultTemplate`: a template id or a built-in's id (`TemplatesController.BuiltIns`, mirrored by `utils/templates.ts` `BUILT_IN_TEMPLATES`), set through `PUT /settings`. JSON export carries `templates`; `ImportParseResult.Templates` → parse response → the review screen sends them back (`toImportFile(..., templates)`) → `ImportService` adds new names.
- `AiPrompts` (`POST /api/ai/prompts?today=`): the last 14 days' current summaries (not blurred entries) → 3 prompts. Frontend `components/StartHelp.tsx` on blank `DayCard`s (template menu, default first for days, prompts; `templateStore` in memory, cleared on sign-out); `DayCard.insert` opens the editor with the text (`Editor` `newLineAtEnd` after a prompt) and the new saver sends it.

### Reviews
- `ReviewController` (`GET /api/review?from&to&compareFrom&compareTo`, at most `MaxDays` = 366): counts, per-day words, longest streak, words by weekday, top tags/people/places/journals, starred entries (period + title), ratings, and the previous period's counts. Overlap filter like search; goes through `Entries`, so trash and hidden private journals stay out. Never entry text.
- Frontend `pages/Review.tsx` (`/review?p=2026-12|2026|2026-12-20/2026-12-26`; `utils/review.ts` periods, `components/ReviewHeatmap.tsx`). The AI recap (`aiEnabled` + `aiSearch`) is an Ask job (`aiApi.ask` with `from`/`to`, `readAll`, `recapQuestion`), kept in component state only; answers render with `components/AskAnswer.tsx` (shared with Ask).

### Email reminders
- SMTP is configured only in `.env` (`Smtp__*`), and `IEmailSender`/`SmtpEmailSender` uses MailKit.
- Each person opts in (`Services/Email/Reminders.cs`, `RemindersController`):
  - the address (`ReminderEmailEncrypted`) is encrypted with the user's key;
  - it's confirmed by a 6-digit code (only the hash is stored, 30 min lifetime, 5 tries, 60 s between sends);
  - confirming turns reminders on.
- `ReminderService` runs `Reminders.RunOnceAsync(utcNow)` every 5 min. At or after the user's local `ReminderHour`:`ReminderMinute` (so within 5 min of it), if yesterday (today with `ReminderSameDay`) has no non-empty entry, it sends one email.
  - `ReminderCheckedFor` (the newest day handled) makes this once per day; switching from same-day to next-day leaves today handled, so it isn't asked about again.
  - Failures retry after 30 min.
  - Days before the account was created are skipped.
  - `ReminderDaily` turns the yesterday reminder off on its own (`ReminderEnabled` is the master switch the unsubscribe link flips).
  - Journal reminders (`DueJournalsAsync`): a journal with `ReminderDays` whose newest entry change (`UpdatedAt`, local day) or `ReminderSince` is that many days back, and no `ReminderSentOn` within that many days, goes in one `JournalReminderEmail`. Private journals are never named.
- **Emails never contain journal text.**
- Unsubscribe links are signed with `EncryptionService.ServerMac` for user + address, so they stop working when the address changes.
  - `POST /api/reminders/unsubscribe` is anonymous and is also the RFC 8058 one-click target.
  - The `/reminders/off` page needs a click, so link scanners can't unsubscribe anyone.

### Import / export
- `Services/Formats`:
  - export: Markdown, txt, docx, a zip of per-day .md files with front matter, and JSON;
  - import: all of these, finding days from date headings, front matter or file names.
- Each export format must import back losslessly (separate entries of one day come back as that day's one entry), range, month and year entries and their titles included; round-trip tests cover this. They are headed "June 1–5, 2019 — Title" / "June 2019 — Title" / "2019 — Title" (zip: front matter `date: 2019-06-01/2019-06-05` or `2019-06`, `title:`, files named by period with " (2)" for repeats; JSON: `date: "2019-06-01/2019-06-05"`, `title`).
- Photos in formats (`Formats/PhotoLines.cs`): md `![Photo](data:…)` lines after the text, zip `yyyy/photos/<name>-N.jpg` linked as `![Photo](photos/…)`, docx inline pictures (read back as photo lines), JSON `photos: [{image, thumb?}]` data URLs, txt a "Photos: N (…)" note the importer strips. Import pulls whole-line pictures out of the text (`PhotoLines.Extract`, never http), adds only photos whose `Hash` the entry lacks (action `photos` when only photos are new), and the review screen gets them as `ParsedDay.Photos` data URLs (`preparePhotos` adds previews and shrinks oversized/EXIF ones, keeping plain small JPEGs byte-for-byte so re-imports dedupe).
- `JournalImport.ParseHeading` reads whole dates (days), date ranges (range entries, optionally with " — Title") and month/year/season headings (month or year entries, seasons with an `ImportedEntry.Note` the review screen shows); month/year headings with nothing under them aren't entries. The same day twice gives two parsed entries (`Merge` only sorts), which `ImportService` puts in the day's one entry. It matches each imported range, month or year entry to an existing one in two passes (first an entry whose text already holds it, then the oldest unmatched one with the same precision, dates and title, which `ImportConflict` appends to, replaces or skips; `Separate`, the frontend's default, skips this pass); unmatched ones are created. Ratings are applied only where the day has none. `ImportTemplate` makes the downloadable templates with `JournalExport`, so they import back too.
- Exports include tags and AI summaries by default (`tags`/`summaries` query flags turn them off).
- The `/import` page reads a file into days (`POST /api/import/parse`, changes nothing), shows them for review and editing (`utils/importReview.ts`, memory only), then sends the reviewed days as a journal-export JSON file through the normal `POST /api/import` (dry run, then apply). Each row goes with `ref` (its review key, never exported), which the server hands back on its `ImportDay` so results map to rows (`actionsByRow`). On reading, `toReview` leaves out empty rows and in-file `repeats`, then a dry run of every importable row lets `markInJournal` leave out those already there (`unchanged`); a debounced dry run keeps each row's action current.
- AI import: `AiImportStructurer` sends the document as numbered lines (in parts) and asks only where each entry starts and its date (a day, "YYYY-MM", "YYYY", or a day with an `end` for ranges); the days' text is sliced from the original lines, so the AI can't alter it. `AiImportJobs` runs it in the background, in memory, per user, one at a time (result handed over once, dropped after 30 min, cleared when AI is turned off or the account deleted). Requires `AiEnabled`.

### Backups
- `backup/backup.sh`: a pg_dump encrypted with GnuPG AES-256 (`BACKUP_PASSPHRASE`), taken daily at 02:00 `BACKUP_TZ`.
- Each dump is verified by decrypting it and running `pg_restore --list` before it's renamed into place. The newest 7 are kept, and the job catches up if the last one is more than 26 h old.
- `restore.sh` restores in a single transaction.
- Alerts: `backup.sh` also writes `last-success.json`/`last-failure.json` to `/status` (`./data/backup-status`, mounted read-only in the api at `Backup:StatusPath` = /app/backup-status). `Services/BackupMonitor.cs` (`BackupMonitorService`, every 30 min) reads them (`Check`: ok / failing / stale after 30 h / unknown) and emails `Backup:AlertEmail` (`BACKUP_ALERT_EMAIL`) once per problem (`ProblemKey`, remembered in `backup-alert.txt` in the keys folder; repeated failures are one problem until a success) and once when fixed.
- **Never write a backup unencrypted.**

### Frontend patterns
- **API layer**: `src/api/`. Every call goes through `client.ts`, which handles the in-memory token, single-flight refresh, and a 401 retry.
- **Errors**: use `errorMessage(err, fallback)`.
- **CSS**: CSS Modules, plus the global tokens in `index.css`, which handle dark mode, font size and page width (`data-page-width` sets `--content-width` for text columns and `--shell-width` for the app; use those tokens, never fixed widths, for page containers). `applyAppearance` applies theme, font size and page width from the account settings.
- **Dialogs**: never use browser `confirm`/`prompt`/`alert`. Use `confirmDialog`/`promptDialog`/`alertDialog` from `utils/dialogs.ts`. Bigger ones use `components/Modal.tsx`, which portals into `#dialogs` (in `Root`, inside the element the app lock makes `inert`), so a transformed ancestor can't misplace them.
- **Destructive actions**: always confirm first.
- **Unsaved changes**: forms use `useUnsavedChanges(isDirty)`; the editor uses the `unsaved` registry.
- **Page titles**: always `usePageTitle()`, which gives "Journal". Never put a day or a search in the title; it shows in history and on lock screens.
- **Privacy**: no journal text in localStorage or sessionStorage (or unsealed in IndexedDB), and remote images are not loaded. The Ask history lives in memory and is cleared on sign-out.
- **Offline writing**: `utils/offlineDrafts.ts` keeps unsaved writing in IndexedDB (`journal-offline`), sealed with the account's drafts public key (`GET /api/drafts/key`; AES-256-GCM per draft, key wrapped RSA-OAEP-SHA256, AAD `keyId|key|baseVersion`): the device can't read drafts back. `EntrySaver`'s `draft` dep keeps one when a save fails, conflicts, or the saver is disposed dirty, and clears it once saved (DayCard wires it). `components/DraftSync.tsx` (in `Root`) starts the key (kept on the device only when the app lock is off) and sends waiting drafts (`POST /api/drafts/sync`, not live ones or ones under a minute old) at start, on `online` and every 2 min; `draftsSynced` keys the feed. `Offline` offers "Write while offline" with a device key (`new:<date>` drafts). Server: `Services/OfflineDrafts.cs` (`ApplicationUser.DraftPublicKey`/`DraftPrivateKeyEncrypted`, `Purpose.DraftKey`) saves each like an edit (`reason: offline`): older version → `EntryService.KeepAsRevisionAsync` (history, entry untouched), blank day taken → added to that entry, entry deleted → a new entry (or added to its day's), hidden private journal → `later` (kept).
- **Home-screen app (PWA)**: `pwa/sw.js` is the service worker; `pwa/plugin.ts` writes `dist/sw.js` after a build with the precache list (`pwa/precache.ts`: every build file except itself and maps) and a content-hash version. It keeps only build files and never handles `/api` (tests run it in `__tests__/pwa.test.tsx`); pages are network-first with the kept shell as fallback (also on 5xx); a new worker takes over as soon as it's installed (`skipWaiting`), with no notice. An open page from the old version is marked stale (`controllerchange`) and reloads only when it comes back after `AWAY_BEFORE_RELOAD_MS` in the background and `safeToReload()` (no `unsaved`, no dirty `useUnsavedChanges` form, no Ask conversation); a lazy file of the old version that's gone (`vite:preloadError`) flushes `unsaved` and reloads (`recoverFromMissingFile`, at most once a minute, a time flag in sessionStorage). Never reload over unsaved work. `utils/pwa.ts` also has `isIos`/`isStandalone`, `InstallHint` (dismissal flag in localStorage) and `installPrivacyCover` (`html[data-covered]`, from `Layout`). Auth status `offline` (`isUnreachable` in `api/client.ts`: no response or 502/503/504) shows `Offline` with `retry`; refreshes that fail as unreachable keep the session. nginx serves `/sw.js` uncached and the CSP allows `worker-src 'self'`. Icons: `scripts/make-icons.mjs` (Playwright) from `public/icon.svg`.
- **Wildcards**: filter boxes use `utils/wildcard.ts`.
- **Settings**: `/settings` lists screens and `/settings/:screen` shows one (`pages/settings/screens.ts` lists them, `Settings.tsx` maps ids to section components and redirects old `#hash` links). Link to a screen as `/settings/ai`, never `#ai`. The top bar's `UserMenu` opens Profile, Settings and Sign out.
- **Focus mode**: `utils/focusMode.ts` marks the card `data-focused` and its ancestors `data-focus-path`; `index.css` hides their other children (dialogs excepted), so new pages need nothing extra.

### Data ownership
Every controller action filters by `GetUserId()`. Never return or change another user's data; integration tests check isolation.

---

## Key Invariants to Preserve

- User content is never stored in plaintext; backups are never unencrypted.
- Every action enforces per-user isolation.
- Saves never silently overwrite a newer version.
- AI never receives a user's text unless that user opted in.
- No email goes to an address its owner hasn't confirmed, and emails never include journal text.
- Every export format imports back.
- Forms guard against accidental navigation; destructive actions confirm.
