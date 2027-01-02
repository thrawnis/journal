/**
 * "What's New" changelog, shown on the What's New page (/whats-new).
 *
 * Add an entry for every change users would notice in what the app does — new
 * features and changed behavior — written in plain, non-technical language.
 * Skip purely visual tweaks and behind-the-scenes changes. Newest date first,
 * one entry per date.
 */
export interface WhatsNewEntry {
  /** YYYY-MM-DD, the day the change shipped. */
  date: string;
  items: string[];
}

export const WHATS_NEW: WhatsNewEntry[] = [
  {
    date: '2027-01-02',
    items: [
      'Choosing an entry under "On this day" or "This date in other years" now opens it right there to read, photos included, with a button to go to that day in your journal.',
    ],
  },
  {
    date: '2026-12-31',
    items: [
      'Buttons, checkboxes, tags and menus are bigger and easier to tap on phones and tablets, and every screen has been tidied up for phones, tablets and computers.',
      'In the year review, choose a month\'s name to open the review of that month.',
      'Answers from Ask AI now show lists and bold words properly, instead of as stars and dashes.',
      'Search results no longer show stray ">" marks from quotes.',
    ],
  },
  {
    date: '2026-12-28',
    items: [
      'A day now has one entry, divided between your journals by hashtags like #Work. The + button opens a day you\'ve already written so you can add to it, and when you\'re viewing one journal it starts a part for that journal.',
      'Anything that would have made a second entry for a day is added to the one that\'s there: an entry restored from the Trash, writing done offline, or an import. Moving an entry to a day that has one asks first.',
      'Days that still have separate entries stay as they are until you combine them (Settings → Journals). A private journal\'s entries stay apart, so they can stay hidden.',
      'A line now marks where each hashtag\'s part starts, in the journal\'s color, both reading and writing.',
      'AI tags are calmer: each entry gets one or two broad themes, like family, work or outdoors, or tags you already use. The people and places it notices are folded into one small button. Settings → AI → "Redo AI tags" clears every tag AI added before and makes them again this way. Your own tags stay.',
      'Turning AI tags off now offers to remove the ones already added.',
      'When private journals are shown, their entries appear closed, in the journal\'s color, with only the date and the journal\'s name. Choose Show to open one.',
      'Settings opens straight on a screen, with the others listed beside it (on a phone, in a picker at the top), instead of on a separate menu first.',
      'The Admin page lists accounts by name only. It no longer shows when anyone last used their journal, how many entries they have, when they joined, or how they sign in.',
      'Journal labels and journal hashtags are now the same thing. The labels under an entry show the hashtags in it, and choosing a journal there writes its hashtag into the entry. Text above the first hashtag is in no journal.',
      'Entries you had put in a journal before now have its hashtag at the top. None of your words changed, and the text from before is in each entry\'s earlier versions. Private journals stay as they were: they hide the whole entry, so they have no hashtag.',
      'If you have a default journal, new writing starts under its hashtag.',
      'The Admin page shows how the last requests to the AI server went: whether each worked, how long it took and what went wrong. It never shows whose they were or anything that was sent or answered.',
    ],
  },
  {
    date: '2026-12-27',
    items: [
      'Journal hashtags: one entry can now cover several journals. Put a journal\'s hashtag, like #Work, on a line of its own, and what\'s below it goes in that journal, up to the next hashtag. Type # on a new line (or use the # button) to pick a journal. Hashtags stand out in their journal\'s color, and viewing one journal shows just its part of each entry.',
      'One entry a day: if you have days with separate entries, Settings → Journals → "Combine them into one entry a day" puts them together, with each journal\'s writing under its hashtag. You see every day first, and can undo it.',
    ],
  },
  {
    date: '2026-12-26',
    items: [
      'Fixed: on phones, the "+" button\'s New entry window opened off to the side, and on computers it could be cut off at the top. It now opens where it should.',
    ],
  },
  {
    date: '2026-12-24',
    items: [
      'A simpler login screen: one button for each way to log in (SSO, passkey or password, whichever are available). The username and password boxes appear when you choose "Password".',
      'Logging in with SSO for the first time now helps you along: if that account isn\'t connected to a journal account yet, you choose to log in to yours or create a new one (if the server allows it), and are then asked whether to connect the two. Nothing is created or connected without your say.',
    ],
  },
  {
    date: '2026-12-23',
    items: [
      'App lock: in Settings → Security, choose "Lock the app" after a few minutes away. When you come back, the app asks for your passkey, authenticator code or password before showing anything. You stay signed in, and anything you were writing is kept.',
      'Review: look back at a week, month or year. See how many days you wrote, your longest streak, a calendar of the days you wrote, and the tags, people and places that came up most. With AI on, it can also write a short recap. Find it in the account menu, or tap the counts at the top of your journal.',
      'Templates and prompts: a blank day now offers templates (like a daily review or a gratitude list) and ideas for what to write about. Make your own templates in Settings → Templates, and choose one to offer first. With AI on, the ideas follow up on what you\'ve been writing about.',
      'Writing goals: set how many days a week, or how many words a day, you want to write (Settings → Appearance & writing). Your progress shows at the top of your journal, with how many weeks or days in a row you\'ve kept it up.',
      'Offline writing: if your connection drops while you write, what you\'ve written is kept on your device, locked so only your journal can read it, and saved as soon as you\'re back. Nothing ever overwrites a newer version: if the entry changed meanwhile, your offline writing goes into its history to restore. If the app opens without a connection, you can still write a new entry for today.',
      'Voice notes: record a voice note on any entry (it\'s kept encrypted, like photos). If your server has speech to text and you\'ve turned on AI, "Turn into text" writes out what you said, ready to add to the entry.',
      'Dictation: the microphone in the editor\'s toolbar lets you talk instead of type. Your words go where the cursor is.',
      'Printable book: lay out a year, a trip or your whole journal like a book, with a title page, contents and photos, then print it or save it as a PDF (Settings → Import & export → Make a book…).',
      'For whoever runs the server: an Admin page (in the account menu) shows accounts, backups, and whether email and AI work, and can unlock an account, reset its second step or password, or change who can make accounts. It never shows anyone\'s writing.',
      'For whoever runs the server: set BACKUP_ALERT_EMAIL to get an email if a backup fails or stops, and another when backups work again.',
    ],
  },
  {
    date: '2026-12-21',
    items: [
      'No more "A new version is ready" messages. Updates now happen quietly: the next time you open the app, or when you come back to it after a few minutes away. It never reloads while you have unsaved writing or an Ask AI conversation open.',
    ],
  },
  {
    date: '2026-12-20',
    items: [
      'Single sign-on: if the server owner sets it up (for example with Authelia), you can sign in with that account instead. Connect it once under Settings → Security, and then use the new "Sign in with …" button on the sign-in page. Your password, passkeys and authenticator app keep working as before.',
      'A simpler top bar: the "+" at the top right starts a new entry from any page, and Ask AI and Search are now icons beside it. Settings is in the menu under your name (on phones, the menu at the top left). Click "Journal" at the top left to go back to your journal.',
    ],
  },
  {
    date: '2026-12-16',
    items: [
      'Reminder emails can now come the same day: in Settings → Reminders, choose "Remind me about: the same day", and you\'ll get an email at your chosen time if you haven\'t written anything that day yet. Pick an evening time for this. Reminders the next day, about the day before, still work as before.',
    ],
  },
  {
    date: '2026-12-11',
    items: [
      'Ask AI now reads much more of your journal. It first works out what it needs to answer, such as the best matching entries, or every entry in a period for questions like "Summarize my year" or "How often did I go running?", and then reads all of it, in parts if needed. Counts come from the journal itself, not the AI\'s guess.',
      'While it works, Ask shows what it\'s doing ("Reading your journal, part 3 of 12"). It keeps going if you look at other pages, and you can stop it. Bigger questions take longer.',
      'Under each answer, a line says how much of your journal it read, for example "Read all 212 entries from Jan 1 to Dec 31".',
      'New option next to the dates in Ask: "Read every entry", when you want nothing missed.',
    ],
  },
  {
    date: '2026-12-09',
    items: [
      'You can now add Journal to your iPhone or iPad home screen: in Safari, tap Share, then Add to Home Screen. It opens full screen like an app. Nothing you write is stored on the device for this.',
      'If your server can\'t be reached when you open the journal, it now says so, with a Try again button, instead of asking you to sign in. It also tries again by itself when you\'re back online, and a lost connection no longer signs you out.',
      'After an update, a small "A new version is ready" message lets you reload when it suits you. Anything you were writing is saved first.',
      'When you switch away from the app, the journal hides its screen, so the app switcher is less likely to show what you wrote.',
    ],
  },
  {
    date: '2026-12-08',
    items: [
      'Blur private things: select words in the editor and choose Blur, or blur a whole entry from its ⋯ menu. Blurred text stays hidden (so does its summary in lists and search) until you tap it and confirm it\'s you; then it shows for 30 minutes, or until you choose "Blur again".',
      'With AI on, the AI can point out parts of an entry about health, sex and intimacy, mental health, or money, legal and other private matters, and ask whether to blur them. Nothing is blurred unless you say yes. Choose the topics, or turn this off, under Settings → AI.',
      'Exports and imports keep what you blurred.',
    ],
  },
  {
    date: '2026-12-06',
    items: [
      'Reminder emails can be sent at the exact time you choose, to the minute (for example 9:30 pm), under Settings → Reminders.',
      'Each journal has settings of its own, under Settings → Journals. "New entries go here" puts everything new you write into that journal.',
      'A journal can be private: its entries are hidden from your journal, search, On this day and Ask until you choose "Show private" and confirm it\'s you. They hide again when you choose "Hide private", sign out, or stop using the app for half an hour.',
      'A journal can remind you by email when you haven\'t written in it for 3, 7, 14 or 30 days. The reminder about yesterday can now be turned off on its own, under Settings → Reminders. Private journals are never named in an email.',
      'You can add photos to your entries. Choose "Add photos" under an entry; they show below what you wrote, and tapping one shows it large, where you can move it or remove it. Photos are made smaller before they\'re uploaded (about 300 KB each) and the place they were taken is removed from them. They are kept private like everything else in your journal.',
      'Exports and imports keep your photos: Markdown files hold them, zip files keep them in a photos folder, Word documents show them, and JSON includes them. Plain text notes how many photos an entry had. The import review shows each entry\'s photos, and importing the same file again doesn\'t add them twice.',
      'Putting an entry in a journal is easier. Under each entry, "Add to a journal" (or "Journals") opens a list of all your journals: tick the ones it belongs in, untick to take it out, or type a name to make a new journal on the spot.',
      'While you are looking at one journal, "New entry" puts the new entry in that journal for you. Untick "Put it in the … journal" if you don\'t want that.',
    ],
  },
  {
    date: '2026-12-05',
    items: [
      'Importing is simpler. Empty entries, entries repeated in the file, and entries already in your journal are now found and left out for you, each marked with the reason. Show all entries, only those being imported, only those left out, or only those that need a look. When your journal already has an entry for the same date, the choices are now clearer, and the new default keeps both as separate entries. Each entry shows what importing will do with it, kept up to date as you make changes.',
      '"On this day" and "This date in other years" now show each past entry\'s AI summary (or its first lines when there is none). Click one to jump to the whole entry in your journal.',
      'A day can now have as many entries as you like, each kept separate. Use "Add another entry for this day" on a day\'s page, or "New entry" in your journal. A day\'s rating now belongs to the day itself, shown once on its first entry.',
      'Entries can now cover a range of days, like a trip or a busy week: choose "New entry", then "A range of days", pick the first and last day, and give it a title if you like. It appears in your journal at its first day, is found by searches and date filters that overlap it, and shows as a bar across its days in the calendar. Any entry can be moved to another day, range, month or year from its ••• menu.',
      'Imports now keep entries for the same day separate instead of joining them, and read headings like "June 1–5, 2019" as range entries. Exports keep ranges and several entries per day, and bring them back the same way.',
      'Journals: keep separate journals, like Travel or Work, side by side. Make them in Settings → Journals, each in its own color. Put an entry in one or several with "+ Journal" under it; its journals show first, in their colors, before its tags. The picker at the top of your journal shows all journals or just one. Exports keep which journals each entry is in, and bring them back when imported.',
      'After your AI server has been down, "Retry failed entries now" in Settings → AI tries every entry that failed again straight away, instead of waiting up to half an hour.',
      'Click your name in the top corner (the circle with your initial on a phone) for your profile, settings, or to sign out.',
      'Settings is now split into separate screens — Profile, Appearance & writing, Reminders, AI, Import & export, Tags and Security — instead of one long page. Your time zone and the day your week starts are now under Profile.',
      'When the AI can\'t do something, you now see why — for example, that the AI server can\'t reach its model — instead of just an error number. Settings → AI also shows the latest problem when some entries couldn\'t be processed.',
      'People & places (with AI on): a new page, from the button in your journal, lists the people and places your journal mentions, with how often and when they first and last came up. Choose one to read every entry with them. If the AI gets one wrong, say what it is, and it\'ll remember. "Look through my tags" finds people and places among tags you already have.',
      'Link entries to each other: type [[2019-06-10]] for a day, [[2019-06]] or [[2019]] for a month or year, or [[Moving house]] for a month or year entry\'s title (add |other words to show different text, like [[2019-06-10|that day]]). Links open the entry, and each day or entry lists the ones that mention it under "Mentioned in".',
      'Reviewing an import is quicker: mark every entry as checked at once, turn all the ones marked for a look into month entries, leave out empty entries, or add a tag to everything you\'re importing. You can also star and rate days right on the review screen.',
      'Focus mode: while writing, press the corners button next to Done (or Ctrl+Shift+F, ⌘+Shift+F on a Mac) to hide everything except what you\'re writing. Press Esc or the button again to come back.',
      'Star your favorite entries with the star at the top of each one. Starred entries can be shown on their own from the new Filter button in your journal, or found with "Starred only" in Search.',
      'You can now rate each day from 1 (awful) to 5 (great). Turn on "Rate each day" under Settings → Appearance & writing. Ratings are kept private like your writing, color the calendars, and can be searched — for example, every day rated 1 or 2 in 2025.',
      'The new Filter button in your journal can show only starred entries, only days or only month and year entries, entries with several tags at once, or (with AI on) entries still without a summary.',
      'Searches can be saved: choose "Save this search" and it appears above your results, ready to run again with one tap.',
      'Deleted entries now go to the Trash instead of disappearing straight away. You can restore them from Settings → Trash for 30 days, after which they\'re deleted for good. If you restore a day you\'ve since written in again, the restored text is added below what\'s there now, so nothing is lost.',
      'Going to a day now takes you to it right in your journal, with the days before and after it around it: scroll down for older entries or up for newer ones. This works from "Go to a day", the calendar beside your journal, and for a month or a year too. "Back to today" returns to the top.',
      'On a large screen you can make your journal wider: choose Normal, Wide, Extra wide or Full width under Settings → Appearance & writing. It\'s saved to your account, so every computer you use matches.',
      'AI summaries always match what you wrote. When you change an entry, its old summary is removed straight away, and a new one is made a couple of minutes after you stop writing. Out-of-date summaries already in your journal have been cleared and will be redone.',
    ],
  },
  {
    date: '2026-12-04',
    items: [
      'On a large screen, a calendar now sits beside your journal and follows along as you scroll, highlighting the days you\'re looking at. A dot marks each day you wrote, and a small diamond marks months and years that have their own entries. Click a day to jump to it, or the month\'s name to see the whole year.',
      'Importing now has a review screen: you see every day found in your file and can fix its date, text or tags, or leave it out, before anything is added to your journal.',
      'Download a Word, Markdown or JSON template that shows how to lay out a file for importing.',
      'If you\'ve turned on AI, it can find the days in a loosely structured document, like a Word diary where dates are written in different ways. It only marks where each day starts; your words are kept exactly as written.',
      'Exports now include AI summaries unless you untick them.',
      'You can now write entries for just a month or a year, for memories you can\'t pin to a day. Give each one a title if you like, and add as many as you want. They appear in your journal at the start of their month or year, and all together on the new “Month & year” page.',
      'When a file you import has a date range or only part of a date (like “June 2019”, “Summer 2019” or “1–5 June 2019”), the review screen marks those entries so you can check them and choose a day, a month or a year.',
      'Passkeys now work when the journal is reached through Nginx Proxy Manager, a Cloudflare Tunnel or both, at every address the server\'s owner lists. If passkeys can\'t work at the address you\'re using, the sign-in page and Settings now say why instead of failing.',
    ],
  },
  {
    date: '2026-12-03',
    items: [
      'You can now tag a day before writing anything in it: "Add tags" appears under every day, including empty ones.',
      'An authenticator app code can now be used only once. If you sign in on two devices within the same half-minute, wait for the next code.',
      'If the AI couldn\'t summarize a day, editing that day now tries again a couple of minutes later instead of half an hour later.',
      'Summaries brought in with an import are no longer labeled "from an earlier version".',
    ],
  },
  {
    date: '2026-12-02',
    items: [
      'Email reminders (optional): add and confirm your email address in Settings → Reminders, and you\'ll get an email at the time you choose whenever you haven\'t written anything for the day before. Emails never include what you\'ve written, and every one has a link to turn reminders off.',
      'Welcome to Journal: a private, self-hosted journal. Your days appear as a scrolling feed, newest first. Tap any day to write, with bold, italic, underline, headings, lists, checklists, quotes and links. Everything saves automatically as you type.',
      'Write for any day: pick it from the calendar, or step to the previous or next day. "On this day" shows what you wrote on the same date in earlier years.',
      'Everything you write is encrypted on the server with a key that\'s unique to your account. Signing in needs a second step: a passkey (recommended) or an authenticator app, with one-time recovery codes as a backup.',
      'If you edit the same day on two devices, nothing is overwritten: you choose which version to keep. Earlier versions of every day are kept automatically, and you can restore any of them.',
      'Search by words, phrases, dates and tags. Add your own tags to any day, then rename, merge or delete them in Settings.',
      'Optional AI (off until you turn it on, and off again any time): a summary and suggested tags for each day, and an Ask AI page where you can ask questions about your journal and see which days the answer came from.',
      'Export your journal as Word, Markdown (one file, or one per day), plain text or a complete backup, and import from the same formats, with a preview before anything changes.',
    ],
  },
];
