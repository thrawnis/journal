# Requirements

The principles, in priority order: **security, privacy, reliability,
flexibility, ease of use.**

## Hosting
- Self-hosted with Docker Compose.
- `rebuild.sh` resets the folder to the latest `origin/main`, discarding local changes but keeping `.env` and `data/`.
  - It rebuilds only when the running images aren't from that commit; `--force` rebuilds anyway.
  - It waits for busy work (imports, AI) before restarting.
  - It prints exactly one `##DEPLOY_STATUS:UPDATED##` / `##DEPLOY_STATUS:NO_CHANGE##` line.
- Server-level backups: automatic, daily at 2:00 am (configurable time zone), keeping 7 rolling.
  - Encrypted, and verified before they count.
  - Missed runs are caught up.
  - Restoring is documented.
  - Alerts: with `BACKUP_ALERT_EMAIL` and SMTP set, the server owner is emailed once when a backup fails or none has finished for over a day (30 h), and once more when they work again. No journal text.

## Voice notes and dictation
- Voice notes: "Voice note" beside "Add photos" records from the microphone (up to 10 minutes, then it stops and keeps it; "Cancel" throws it away) and keeps it with the entry, encrypted with the account's key like photos (up to 20 per entry, 12 MB each; WebM, Ogg, MP4, MP3 or WAV, checked by their first bytes). They're listed under the entry: play (fetched when played, kept in memory only until sign-out), remove (confirmed), and, with speech to text, "Turn into text", which shows the words to "Add to the entry" (a normal, versioned save at the end of the text) or dismiss. The words aren't stored otherwise. A blurred entry's voice notes stay hidden until blurred text is shown. They go to the Trash and back with their entry, and away with it and the account.
- Exports: Markdown (`[Voice note 1:05](data:audio/webm;base64,…)` lines), the zip (`yyyy/voice/<name>-N.webm` linked the same way) and JSON (`voiceNotes: [{audio, seconds}]`) hold them and import back (an entry's existing ones, by a keyed fingerprint, aren't added twice); plain text and Word say "Voice notes: N (not in plain-text or Word exports; …)", a line their import drops.
- Dictation: a microphone in the editor's toolbar (both modes) puts spoken words where the cursor is. With the server's speech to text (`AI_TRANSCRIBE_MODEL`, an OpenAI-compatible `/audio/transcriptions` model, on `AI_TRANSCRIBE_BASE_URL` if not the main AI server), it records until stopped (at most 5 minutes) and sends it; the recording isn't kept. Otherwise it uses the browser's speech recognition where there is one, after a one-time notice (per device) that the browser may send what's said to its maker.
- Speech to text is AI: used only for people who turned AI on, and nothing is sent for anyone else.
- The site allows the microphone for itself only (`Permissions-Policy: microphone=(self)`) and plays audio from `blob:` URLs (`media-src 'self' blob:`).

## Printable book
- `/book` (Settings → Import & export → Make a book…): choose dates (empty for all) and optionally one journal, then see the journal laid out like a book: a title page (title, defaulting to the journal's name, and a subtitle, defaulting to the dates), contents (years and their months), a page per year, a heading per month, and each entry with its date, title and photos.
- Options, applied as you change them: new page for each year, month or entry; text size; photos; tags and journals; AI summaries; day ratings; blurred writing (left out by default: passages become "…", wholly blurred entries are skipped; including it needs blurred text to be shown, i.e. a fresh identity check).
- "Print or save as PDF" opens the browser's print window, which prints only the book (no app chrome).
- Read from the JSON export (with `journal=` for one journal: its entries, and ratings only for its days) into memory; nothing is stored or sent elsewhere. Private journals only while shown, like every export.

## Admin page
- `/admin`, in the account menu for admins only (the first account; the Admin role).
- Server: backup status (last good backup, its size, the last error, whether alerts are on), whether email, AI and single sign-on are set up (with "Send a test email" and "Test the AI", which sends no one's writing), and who can make accounts (first-only, open, closed; overrides `REGISTRATION_MODE`).
- AI requests (when AI is set up): the last 200 requests to the AI server, newest first, to see whether it works: when, the type (text, meaning search, speech to text), the model, worked / failed / running / sent again / stopped, how long it took, tokens in and out, and for a failure a reason in the app's own words (never the server's, which can quote the writing). Counts since the app started, "Only show failed ones", Refresh. Never whose a request was, which feature it was for, or any text. Kept in memory only; a restart clears it.
- Accounts: name, admin or not, and whether locked, in name order. Nothing about how others use their journal or sign in (no dates, last use, entry counts, sign-in methods, or who uses AI), and the server doesn't send it either; the `users` command lists the same. Commands: unlock, reset two-step sign-in, reset password (a temporary password shown once). Never on your own account (except unlock).
- Every change needs a fresh identity check and is logged in both accounts' activity; resets sign the person out everywhere.
- Never shows anyone's journal content.

## Writing goals
- Optional (Settings → Appearance & writing): days a week (1–7) and words a day (50–1,000).
- The top of the journal shows progress ("2 of 4 days this week", "120 of 250 words today", a check once met) and runs ("3 weeks in a row", "5 days in a row"); it updates a moment after each save. This week and today never break a run before they're over.

## Templates and prompts
- A blank entry offers "Use a template" (the person's own, then the app's: daily review, gratitude, three good things, morning pages, weekly review, travel day) and "Need an idea?" (a writing prompt; "Write about this" puts it in as a quote). Picking one is an ordinary edit, saved like typing; the help goes once writing starts.
- Settings → Templates: make, edit and delete templates (name + Markdown, encrypted with the account's key; names unique per account), start from one of the app's, and choose one to offer first on a blank day ("Start with …").
- For people who opted into AI, prompts come from the AI, which sees only the summaries of the last two weeks (never whole entries or blurred entries). Nothing is stored.
- Templates are kept in the JSON export and come back with its import (names already used are skipped); they're deleted with the account.

## Reviews
- `/review` (account menu, or the counts at the top of the journal): a look back at a week, month or year, stepping back and forward.
  - Days written (of the days so far), entries, words and the longest streak, each compared with the period before.
  - A heatmap of words per day (a row for a week, a calendar for a month, twelve small months for a year; each day opens), and words by weekday.
  - Journals, the most-used tags, people and places (each opens the journal filtered to it), starred entries, and ratings when they're on.
  - For people who opted into AI (with Ask on): "Write a recap" has the AI read the period and write a short recap citing the days, through Ask. Nothing is stored.
  - Counts and names only: the review never sends entry text.

## Security & privacy
- Everything is encrypted at the account level and at the server level:
  - each account's content is under its own key;
  - account keys are under the server master key;
  - backups are encrypted again.
- Passkeys are supported, both as the second factor and for passwordless sign-in.
- Fallback: username and password plus TOTP (each code works only once). Recovery codes are provided.
- A second factor is required for every account.
- Optional single sign-on through an OpenID Connect provider (Authelia, configured in `.env`):
  - an account is used only once its owner connects it in Settings → Security, after confirming identity; or says yes when asked; never matched by email or username, and never created or connected by itself;
  - an SSO login with no connected journal account asks what to do: log in to an existing journal account, or create a new one (only if the server allows new accounts; it gets its own username, password and second step as usual). Once in, the person is asked whether to connect the two ("Connect" / "Not now"). This works for 20 minutes, and only on a journal login (password or passkey) made after the SSO one;
  - the provider's own second step counts, and by default a sign-in is refused unless the provider reports one (`amr`);
  - passwords, passkeys and the authenticator app keep working; connections can be removed (after confirming identity).
- The login page shows one button per way to log in, as available: "SSO", "Passkey", "Password" (in that order, the first highlighted). The username and password boxes appear only after choosing the password, or right away when it's the only way.
- Sensitive changes require confirming identity again:
  - password and second-factor changes;
  - recovery codes;
  - connecting or disconnecting single sign-on;
  - deleting the account.
- Optional app lock (Settings → Security; off by default): after 1, 5, 15, 30 or 60 minutes away (the app in the background, or no taps, typing or scrolling), the app asks for a passkey, authenticator code or password before showing anything. It doesn't sign out: what was being written is saved and kept, and the lock screen can sign out instead. The server enforces it too, so a reload or a new tab is locked as well. Turning it on, off or changing it needs a fresh identity check.
- Accounts can see and end their sessions, sign out everywhere, and view recent security activity.
- Registration defaults to first account only.
- No journal text is kept in browser storage, page titles or URLs (search queries excepted). No third-party requests.

## Writing
- An infinite-scrolling feed where each card is one day, newest first. Today is always shown.
- The user chooses the day (calendar or date) and writes free-form text with basic formatting:
  - bold, italic, underline, strike;
  - headings, bulleted, numbered and check lists;
  - quotes and links.
- A plain Markdown mode is available.
- Content is stored as Markdown.
- Everything saves automatically. Nothing is lost on tab close, going offline or editing on two devices: conflicts are shown, never overwritten. Writing that can't be saved yet is kept on the device, sealed, until it can (see Devices: offline writing).
- Earlier versions can be viewed and restored.
- Photos: any entry (a blank day too, which then gets an entry) can have a gallery of up to 50 photos, shown below its text as previews; opening one shows it large, with previous/next, "Move earlier/later" and "Remove" (confirmed). Pictures are made small in the browser before they're sent: at most 1600 px on the longest side, a JPEG of about 300 KB (the quality is lowered until it fits), plus a 480 px preview. Drawing them again turns them upright and drops their hidden details (location, camera, time); the original isn't kept. The server takes only JPEG or PNG (checked by content), at most 3 MB per picture and 400 KB per preview, and stores each encrypted with the account's key, apart from the entry row so lists stay light. Pictures are fetched with the sign-in token and never cached by the browser; previews are kept in memory while signed in and dropped on sign-out. Photos go to the Trash with their entry, come back with it and are deleted with it (and with the account). Adding, moving or removing photos isn't an edit of the text (no new version, no new AI summary); the AI never sees photos.
- Links between entries: `[[2019-06-10]]` (a day), `[[2019-06]]` / `[[2019]]` (the journal at that month or year), `[[Title]]` (the newest month or year entry with that title, ignoring case and extra spaces), with optional shown text `[[target|text]]`. They are stored as written in the Markdown (the rich editor keeps them as link chips), open in the app in the same tab, and work in every view that shows the text. Each day and month/year entry page lists "Mentioned in": the entries that link to it (by date, month/year or title; not itself), newest first, with the line containing the link. It's worked out on request by decrypting in memory (nothing extra is stored), so it's always up to date; trashed entries don't count.
- Focus mode while writing (a button by Done, or Ctrl/⌘+Shift+F): only the entry being written stays on screen; Esc, the button again, or Done leaves it.
- Deleting an entry (after a confirmation) moves it to the Trash, still encrypted, with its earlier versions, tags and AI data. It's hidden everywhere else (feed, calendar, search, Ask, exports, reminders, tag counts). From the Trash page it can be restored or deleted for good, and the Trash can be emptied (each confirmed). Entries are deleted for good automatically 30 days after they were trashed. A restored entry comes back as it was, or, if its day has another entry by then, as part of that one.
- Tags: added by the user (to any day, even before writing in it) or the AI; can be renamed, merged and deleted.
- People & places (with AI on; linked from the journal toolbar): when the AI tags an entry it also names the people and places in it; those tags are marked as a person or a place (a plain kind on the tag, not content). The page lists them, most used first, with how many entries have each and the first and last of them (trashed entries don't count), filterable by name; each opens the journal filtered to that tag. The person can mark a tag as a person, a place or neither, and the AI never changes that choice afterwards. "Look through my tags" asks the AI about existing tags, sending only the tag names. Deleting AI data unmarks what the AI marked (the person's own choices stay). Kinds aren't part of exports (tags are, by name).
- Each journal's settings (Settings → Journals):
  - Default journal ("New entries go here"): new writing starts under its hashtag: the editor opens a blank entry with it (saved only with the first words; it can be deleted like any text), and offline writing without a hashtag gets it. Imported entries don't. A blank day that's only tagged, starred or given photos isn't in it until something is written. A journal viewed in the feed still wins for New entry. A private journal can't be the default.
  - Private journal: its entries are hidden everywhere (feed, a day's page, entry pages, search, On this day, Ask, links and backlinks, calendars and counts, the Trash, exports) until the person chooses "Show private" (in the journal and search toolbars) and confirms it's them. Then they're shown on that sign-in only, until "Hide private", sign-out, or 30 minutes without using the app. Even then each entry is shown closed, with a band in the journal's color, its date and the journal's name (no text, title, tags, photos or summary) until "Show" on it; "Close this entry" closes it again. It opens at once on its own page, when a link goes to it, while being written, and when that journal is the one being viewed. On this day shows only the journal's name for them. While hidden, a private journal can't be deleted, made a tag, merged away or made not private; writing in a day whose entry is hidden makes a new entry (the hidden one is never shown, changed or offered as a conflict). Imports still match against hidden entries, so nothing is imported twice. The name of a private journal still shows in the journal list and picker (marked private).
  - Reminders: see Reminders.
- Journals: separate journals (Travel, Work…) kept side by side. A journal is a tag of its own kind (`Tag.Kind = Journal`) with a color from a fixed palette, so its name is encrypted like any tag. Made, recolored, renamed, turned back into a tag or deleted (confirmed) in Settings → Journals; making one with the name of an existing tag turns that tag into the journal (after a confirmation when it's in use). An entry can be in none, one or several journals, always by hashtags in its text (see Journal hashtags); only a private journal is ticked instead. The menu under an entry ("Add to a journal" / "Journals") lists every journal with a tick for each one it's in. Choosing one writes its hashtag: over the whole entry when it has no hashtags yet, otherwise as a new part at the end, opened for writing. Unticking takes the hashtag out, unless its part would then run on into another journal's (the menu says to change it in the text). A new journal can be named there (the first one too); a journal's name typed as a tag means the journal. A new entry made while the feed shows one journal starts under its hashtag unless "Put it in the … journal" is unticked. Its journals show first, as their hashtags (`#Work`) on solid chips in their colors, before its other tags (outlined). The feed has a journal picker ("All journals" or one, kept in the address as `?journal=`). Journals stay when they have no entries; the AI never adds or removes them, and their names aren't sent to it. Every export format keeps each entry's journals ("Journals: Travel, Work" lines, front matter `journals:`, JSON `journals` with colors) and import brings them back, making missing journals; the import review shows and edits them.
- Blurring (for things the person doesn't want seen at a glance on their screen):
  - A passage can be blurred: select it and choose Blur in the editor (stored in the Markdown as `||like this||`, within one paragraph, encrypted with the text). A whole entry can be blurred from its menu ("Blur this entry"; a plain flag like the star, not an edit).
  - Blurred text is hidden everywhere it would show: in the feed, day and entry pages, earlier versions, conflicts and the import review it's replaced with stand-in letters (the real words, links and pictures aren't on the page at all) and blurred; a blurred entry's photos are blurred and don't open. An entry with anything blurred also has its AI summary, search snippets, Ask sources, "On this day" lines, "Mentioned in" lines and Trash preview blurred.
  - Selecting blurred text asks the person to confirm it's them (passkey, password or authenticator, like other sensitive actions). Then everything blurred is shown on that device until 30 minutes after they last used the app, "Blur again" (in the top bar), or sign-out. Kept in memory only.
  - Editing: in the formatted editor, blurred parts stay blurred until selected (which asks to show them); the Markdown editor, which would show them as plain text, asks first. A blurred entry opens for editing only once shown, and closes again (saved) when hidden. Taking blurring off needs it shown.
  - With AI on and "Suggest parts to blur" (Settings → AI, on by default, with topics to choose: health and medical; sex and intimacy; mental health; money, legal matters, drinking or drugs and other people's secrets), the AI pass that summarizes an entry also suggests passages to blur, quoted exactly from the text, or the whole entry. The entry then offers "Blur it / these parts", "Blur the whole entry" or "No thanks" (with the passages listed under "Which parts?"). Nothing is blurred unless the person says yes; blurring parts is a normal save (versioned, conflict-checked). Suggestions are encrypted like summaries, only shown while they were made from the text as it is, never include text already blurred, and those turned down aren't suggested again. "Delete AI data" removes them.
  - Every export format keeps blurring: marks are part of the text, and a blurred entry has a "Blurred: yes" line (front matter `blurred: true`, JSON `blurred`). Importing blurs (never unblurs) an entry.
  - Blurring guards against people looking at the screen; it isn't extra encryption (the text is encrypted like any other).
- Favorites: any entry can be starred (and unstarred) from its card; starring isn't an edit (no new version, no conflict). The star is a plain flag (it's metadata, not writing) so the feed and search filter by it in the database.
- Day rating (optional, off until turned on in Settings → Appearance & writing): each day can be rated 1–5 (again to clear), before or without writing. A rating belongs to the day, not to one of its entries: it's shown once, on the day's first entry, and stays if that entry is deleted. Ratings are encrypted with the user's key, color the calendars, and can be searched by range (with dates, words, tags), which finds the rated days' entries. Range, month and year entries aren't rated.
- Stars and ratings go through every export format and import back (labeled lines "Starred: yes" / "Mood: 4/5", front matter `starred:` / `mood:`, JSON `starred` / `mood`; a day's rating goes with its first entry, or with an empty entry when the day has none). Importing adds a star and fills in a missing rating; it never removes a star or replaces a rating. The import review screen shows and edits both.
- Feed filters (the Filter button; kept in the address): starred only; days only or range, month and year entries only; several tags at once (entries with all of them); and, with AI on, written entries without a current summary.
- Search filters add starred only, rating range, kind of entry and no summary. Searches (words and filters) can be saved under a name and run again; saved searches are stored encrypted on the account (at most 30).
- Journal hashtags: the only way an entry gets into a journal (private ones aside), so the labels under it and the hashtags in it always agree. An entry can be divided between journals. A line with only a journal's hashtag (`#Work`, or several: `#Work #Family`) starts that journal's part, up to the next such line; text above the first is in no journal. A journal's name can't have " #" in it. Only journals the person already has count (an unknown hashtag is plain text), and private journals don't, because they hide whole entries: making a journal private takes its hashtags out and ticks its entries instead (refused while an entry is only partly in it), and making it not private writes them back. Entries filed by a tick before this (and imported ones from older files) get the hashtag at the top, over the text no hashtag covered; at the first start after the update, once, with no other text changed, the text before kept in the earlier versions, and summaries kept. Hashtags show as solid labels in the journal's color, reading and writing, with a line in that color where each part starts and down its side. Typing `#` on a line of its own (or the toolbar's # button) offers the journals. Viewing one journal (feed, book) shows only its part, with "Show the whole entry"; editing always opens all of it. Renaming or merging a journal renames its hashtags; deleting it or making it a tag leaves them as plain text. They're part of the text, so they go through every export and import. They're left out of what the AI is sent, and out of search snippets and previews.
- One entry a day (Settings → Journals → "Combine them into one entry a day", `/combine`): days with several entries are listed with a preview of the one entry each would become (writing in no journal first, then each journal's under its hashtag). The person chooses the days and confirms. No words are changed; photos, voice notes, stars, blurring and tags come along; the separate entries go to the Trash, and it can be undone. Entries in private journals and range, month and year entries are left out.
- A day has one entry, divided between journals by hashtags. Whatever would make a second one is added to it instead, never dropped and never over it: each journal's writing goes under its hashtag (after what that journal already has there), writing the entry already holds isn't repeated, photos, voice notes, tags, star, blurring and earlier versions come along, and the text from before stays in its earlier versions. That goes for restoring from the Trash, writing done offline, imports, and moving an entry to a day that has one (asked first). "New entry" for a day already written opens it; when one journal is being viewed, with a new part started under its hashtag (saved only once something is written).
  - Entries in private journals are apart, since they hide whole: a day can have one in each private journal besides its own entry. A hidden one is never hinted at.
  - Days that had separate entries before this rule keep them until the person combines them; they say so, with a link. (Taking an entry out of a private journal, or making the journal not private, can also leave a day with two.) They're listed oldest first on the day's page, newest first in the feed.
  - Range, month and year entries aren't limited. A day's date in the API and in `[[2019-06-10]]` links names the day. Day counts, streaks, the calendar and reminders count days.
- Entries for a range of days, a month or a year, for trips, busy weeks and memories that can't be placed on one day.
  - A range has a first and a last day (the last after the first). Any number per range, month or year, each with an optional title (encrypted like the text).
  - Made from "New entry" (a day, a range of days, a month or a year, with dates and an optional title), in the journal or on their own page.
  - They sit in the feed at their first day (below that day's own entries: days, then ranges, then months, then years), and have their own page listing them all by year.
  - Any entry, days included, can be moved to another day, range, month or year ("Change the date" / "Date and title"); a day has no title, so moving an entry to a day drops it. They are edited, tagged, versioned, searched, asked about, exported and imported like days.
  - They don't count towards streaks, the calendar's written days or "On this day", and don't affect reminders. Date-range filters (search, Ask, export) include those that overlap the range. The feed calendar shades a range across its days and links to it.
- The feed can open at any day, range, month or year (from "Go to a day" or the calendar): it shows the entries around it, loads newer ones as you scroll up (keeping your place) and older ones as you scroll down, and has a way back to today.
- On large screens, a calendar floats beside the feed and follows the scroll: it shows the month (or, for a year entry, the year) at the top of the screen and highlights the days on screen. Written days are marked, as are months and years that have their own entries; a year view shows which months have writing. Choosing a day scrolls to it (or opens it if it isn't loaded).
- Extras: "On this day", streaks and word counts. "On this day" (the feed) and "This date in other years" (a day's page) show each past entry's current AI summary, or the start of its text when there is none; choosing one opens it in a dialog to read (text and photos, blurring kept), whose "Go to this day" button opens the journal at that entry (`/?date=…&entry=<id>`), scrolled to and briefly picked out.

## Search
- Keywords, exact phrases, exclusions, wildcards, tags and date ranges.
- Ask AI: questions about the journal's history, answered from the journal with cited days.
  - In steps: the AI is first told what the journal holds (entry counts per year, first and last dates, starred and rated counts, tag names with counts; never text or journal names) and plans what to read: the best matches ("lookup") or every entry in one or more periods ("all", for overviews, counts, lists and trends), with keywords, tags, starred entries, whether day ratings help, and whether summaries are enough. Dates the person picks take precedence.
  - The app gathers exactly that (private journals not shown stay hidden). If it doesn't fit one request, the AI reads it in parts sized to the model's context and takes dated notes, notes are combined if needed, and the answer comes from the notes plus exact counts the app computes (entries and days per month, average ratings). Long entries are read by their relevant passages; very long periods from entry summaries; if a request is still too long, parts are halved and it starts over.
  - Answers are worked out in the background with progress shown ("Reading your journal (part 3 of 12)"); the question keeps going while the person looks at other pages, and can be stopped. A line under each answer says how much was read ("Read all 212 entries…" / "Read the 40 best matches of 1,400 entries"). "Read every entry" makes it read everything in the chosen dates.
  - The question and answer are kept only in the browser tab; the server keeps an answer in memory until the page collects it (at most 30 minutes) and drops it when AI or Ask is turned off.

## AI (optional)
- Works with any OpenAI-compatible server, configured by the server owner.
- Each user opts in or out at any time, with separate switches for summaries, theme tags and Ask. They can delete all AI data.
- Theme tags: the AI gives an entry at most two topics, chosen from a short fixed list of broad themes (family, work, health, outdoors…) and the topic tags the person uses themselves; anything else it suggests is dropped by the app. A theme with the name of one of the person's journals isn't used. People and places it notes are for the People & places page and show folded ("2 people, 1 place") under an entry. "Redo AI tags" (confirmed) starts over: every tag the AI added is cleared at once, and each entry is tagged again in the background, newest first, with the number to go shown in Settings → AI; if the AI fails, it's retried like other AI work. The person's own tags, journals, summaries and removed-tag choices stay. Tags from imports stay too, unless the person ticks clearing them (an export's AI tags come back as imported ones). Turning theme tags off offers to remove the AI's tags, leaving summaries.
- For people who turned them on, summaries and tags are added automatically shortly after writing.
- A summary is never out of date: when an entry's text (or a month or year entry's date or title) changes, its summary is dropped at once, and the entry is summarized again once it has been left alone for a couple of minutes. Out-of-date summaries are never shown, exported, searched or given to Ask.
- AI output is stored separately from the journal entry itself: summaries and search data in their own table, AI tags marked as AI tags. AI work never changes what the person wrote. Removed AI tags aren't re-added.
- Failures (e.g. the AI server is down) are recorded with a short reason, shown in Settings → AI, and retried automatically every 30 minutes; "Retry failed entries now" queues them all for the next pass (within a minute).

## Reminders (optional)
- When the server owner configures an email (SMTP) server, each person can choose to get an email reminder whenever no entry has been recorded for the previous day, or, if they choose same-day reminders, for the current day by the time they picked.
- The address must be confirmed with an emailed code first. It is stored encrypted.
- Each person chooses the time, to the minute, in their own time zone (reminders go out within 5 minutes of it). At most one reminder is sent per day, and there are none for days before the account existed.
- "Email me reminders" turns every reminder email on or off; the daily reminder can be turned off on its own, and set to be about the same day or the day before (the default).
- Journal reminders: each journal can remind after 3, 7, 14 or 30 days without writing in it (an entry in it made or changed), counted from the day the reminder was set. One email, at the chosen time, lists every journal that's due, each with a link to it; a journal is reminded about again only after its days have passed again. A private journal is never named ("a private journal").
- Reminder emails never include journal text. Every email has a link to turn reminders off without signing in (and supports one-click unsubscribe).
- A test email can be sent from Settings, and sending problems are shown there.

## Portability
- Each user can export their own journal as Word, Markdown, plain text, a zip of Markdown files, or JSON, with an optional date range. Tags and AI summaries are included by default; either can be left out.
- They can import those formats. Each imported entry is matched to an existing entry (one whose text already holds it, else one with the same dates and title); an entry whose text is already there is never added again. When the journal already has an entry for the same dates (and title), the choice is: keep both (the default: a day's text is added to its entry, under its journals' hashtags; range, month and year entries stay separate), keep only the existing one, or replace its text (confirmed; the old text stays in its earlier versions). The rest are added as new entries; two entries for the same day in a file become that day's one entry.
- Downloadable templates (Word, Markdown, JSON) show the structure imports read.
- Photos go through every format that can hold them: Markdown (embedded as `![Photo](data:image/jpeg;base64,…)` lines after the text), the zip (files in a `photos` folder beside each year's entries, linked from them), Word (pictures after the text) and JSON (`photos: [{image}]` data URLs). Plain text can't hold them and says "Photos: N (not in plain-text exports; …)", a line its import skips. Importing adds only photos the entry doesn't already have (matched by a keyed fingerprint of the picture), so importing the same file twice doesn't repeat them; an entry whose text is already there gets just its new photos. Only whole-line pictures that are inline data or files inside the zip are read; web addresses are never fetched. The review screen shows each entry's photos (any can be left out), gives each a preview, and makes too large ones, or ones with hidden details, small like a photo added by hand.
- Import has a review screen: every entry found is shown before anything is saved, and its date, text and tags can be edited, or the entry left out. Text before the first date is shown too, left out until it's given a day. Left out automatically, each with its reason shown, and each can be put back: empty entries, entries that repeat an earlier entry in the file (same dates and title, same text ignoring spacing), and entries whose text is already in the journal (found by a dry run as soon as the file is read). A count shows how many will be imported and how many are left out; the list can show all, only those being imported, only those left out, or only those needing a look. What importing will do with each entry (new entry, added to, replaced, skipped, already in the journal) is shown beside it, worked out again by a dry run a moment after each change. Bulk actions: include all / none, mark all as checked, make every entry marked for a look a month entry, leave out empty entries, and add a tag to everything being imported.
- Imports read a range of dates ("June 1–5, 2019", "June 28 – July 3, 2019", optionally followed by " — Title") as a range entry, and headings with only a month or a year ("June 2019", "2019 — Moving house") or a season ("Summer 2019") as month or year entries; the review screen points out partial dates and seasons, with the reason, to be checked. Any row can be given a day, a range of days, a month or a year there. Month and year headings with nothing under them only group the days below and aren't entries.
- For loosely structured documents, a person who turned AI on can let the AI find the days. The AI is only asked where each day starts and its date (they confirm before the text is sent); the text itself is cut from the original document, so the AI can't change it. The result is kept in server memory only, for that person, until collected or 30 minutes pass.

## Devices
- Excellent on phones, tablets and computers:
  - bottom tabs on phones;
  - safe areas;
  - installable (PWA manifest);
  - a home-screen app on iPhone and iPad (Safari → Share → Add to Home Screen), with no App Store or native app:
    - full home-screen icons (180 px apple-touch-icon, a maskable 512 px icon), status bar matching light/dark, text boxes at least 16px on iOS so tapping one doesn't zoom;
    - a service worker that keeps only the app's own build files (HTML shell, scripts, styles, icons) so the app opens without a connection. It never handles `/api`, so no journal text, photos or other signed-in data is ever stored by it;
    - when the server can't be reached at start-up (no connection, or 502/503/504 from a proxy in front of it), a "Can't reach the server" screen with Try again (and again by itself when the device is back online), instead of the sign-in page. A lost connection never signs the person out; only the server saying the session is over does;
    - offline writing: writing that hasn't reached the server (no connection, a closed tab, a conflict waiting for a choice, an editor closed before its save went through) is also kept on the device as a draft, sealed so the device can't read it back: each account has a drafts key pair; the server keeps the private key (encrypted with the account's key) and gives devices only the public key, and each draft is AES-256-GCM with a fresh key wrapped with RSA-OAEP-SHA256, bound to where it goes and the version it started from, in IndexedDB. A draft is removed once its writing is saved. While signed in, drafts waiting on the device are sent at start, when the connection comes back and every couple of minutes (not ones still being written in a tab), and saved like any edit: never over a newer version. A draft written on an older version goes into that entry's history (restorable) instead; one for a blank day written in elsewhere is added to that entry; one for an entry deleted since becomes a new entry (or part of its day's, if there is one by then); one for an entry in a private journal that isn't shown waits until it is. The person is told when drafts were saved, put in history, or couldn't be opened. Without the app lock, the public key is also kept on the device, so the "Can't reach the server" screen offers "Write while offline": what's written there is sealed the same way and goes in that day's entry once back online. With the app lock on, the key isn't kept on the device. Signing out forgets the key; sealed drafts stay until that account signs in again;
    - after a deploy, the app moves to the new version quietly, with no notice: the next time it's opened or reloaded, or when it comes back after 5 minutes in the background with nothing unsaved and no Ask conversation open, or (after saving open edits) when the old version can't find one of its files. It never reloads over unsaved work;
    - while signed in, the page is covered with a plain screen when it goes to the background (best effort: iOS may take its app-switcher snapshot first);
    - in Safari on an iPhone/iPad (not from the home screen), a dismissible hint on how to add it to the home screen (only the dismissal is remembered on the device);
  - dark mode, font sizes, keyboard shortcuts;
  - a page width setting (normal, wide, extra wide, full width) for large screens, saved to the account.
- The signed-in name in the top bar (an initial on phones) opens an account menu: Profile, Settings, Sign out.
- Settings is a list of separate screens (`/settings/<screen>`): Profile (account, time zone, week start, sign out, delete account), Appearance & writing, Reminders, AI, Import & export (export and import as separate panels), Journals, Tags, Security; plus Trash and What's new. There's no separate menu page: `/settings` opens Appearance & writing, with the screens listed beside the one open on wide windows, and in a picker above it on narrow ones. Old `/settings#section` links still lead to the right screen.

## Quality
- Thorough automated tests:
  - backend: unit tests, plus integration tests against real Postgres;
  - frontend: component and logic tests.

## Future features
Planned but not built yet. When one is built, move it into the sections above.
They follow the same principles as everything else: optional, off until each
person turns it on, encrypted with the account's key, included in export and
import, and never sent anywhere without the person choosing it.

- **Location journal:** record where you were on each day (places visited,
  trips) alongside the entry, and browse or search the journal by place.
- **Steps/activity journal:** keep daily steps and activity (walks, runs,
  workouts) with each day, so the journal shows how active you were alongside
  what you wrote.
- **Attachments:** add small files (PDFs, tickets) to an entry, encrypted with
  the account's key like photos, and included in exports and imports.
- **Trusted contact:** a person someone chooses who can receive an export of
  their journal after a long period of inactivity.
  - The owner sets the waiting period and can cancel any time.
  - The owner is warned by email (several times) before anything is released.
  - Off by default, with strict safeguards: the contact gets nothing early,
    and the release is logged.
