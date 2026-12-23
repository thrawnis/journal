/** The screens of Settings, in menu order. `hash` is the old one-page anchor, so old links still land in the right place. */
export interface SettingsScreenInfo { id: string; title: string; icon: string; blurb: string; hash: string }

export const SETTINGS_SCREENS: SettingsScreenInfo[] = [
  { id: 'profile', title: 'Profile', icon: 'user', blurb: 'Your account, time zone and week; sign out', hash: 'account' },
  { id: 'appearance', title: 'Appearance & writing', icon: 'palette', blurb: 'Theme, text size, page width, editor, writing goals, day ratings', hash: 'appearance' },
  { id: 'reminders', title: 'Reminders', icon: 'bell', blurb: 'An email when you missed a day', hash: 'reminders' },
  { id: 'ai', title: 'AI', icon: 'sparkle', blurb: 'Summaries, suggested tags and Ask AI', hash: 'ai' },
  { id: 'transfer', title: 'Import & export', icon: 'download', blurb: 'Download your journal, print it as a book, or bring writing in', hash: 'transfer' },
  { id: 'templates', title: 'Templates', icon: 'list', blurb: 'Starting points for writing, like a daily review', hash: 'templates' },
  { id: 'journals', title: 'Journals', icon: 'journal', blurb: 'Separate journals, each in its own color', hash: 'journals' },
  { id: 'tags', title: 'Tags', icon: 'tag', blurb: 'Rename, merge and delete tags', hash: 'tags' },
  { id: 'security', title: 'Security', icon: 'shield', blurb: 'Password, passkeys, authenticator, devices', hash: 'security' },
];

/** Other pages listed with Settings. */
export const SETTINGS_LINKS = [
  { to: '/trash', title: 'Trash', icon: 'trash', blurb: 'Deleted entries, kept for 30 days' },
  { to: '/whats-new', title: "What's new", icon: 'news', blurb: 'Recent changes to the app' },
] as const;
