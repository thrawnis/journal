/** The screens of Settings, in menu order. `hash` is the old one-page anchor, so old links still land in the right place. */
export interface SettingsScreenInfo { id: string; title: string; icon: string; hash: string }

export const SETTINGS_SCREENS: SettingsScreenInfo[] = [
  { id: 'profile', title: 'Profile', icon: 'user', hash: 'account' },
  { id: 'appearance', title: 'Appearance & writing', icon: 'palette', hash: 'appearance' },
  { id: 'reminders', title: 'Reminders', icon: 'bell', hash: 'reminders' },
  { id: 'ai', title: 'AI', icon: 'sparkle', hash: 'ai' },
  { id: 'transfer', title: 'Import & export', icon: 'download', hash: 'transfer' },
  { id: 'templates', title: 'Templates', icon: 'list', hash: 'templates' },
  { id: 'journals', title: 'Journals', icon: 'journal', hash: 'journals' },
  { id: 'tags', title: 'Tags', icon: 'tag', hash: 'tags' },
  { id: 'security', title: 'Security', icon: 'shield', hash: 'security' },
];

/** Other pages listed with Settings. */
export const SETTINGS_LINKS = [
  { to: '/trash', title: 'Trash', icon: 'trash' },
  { to: '/whats-new', title: "What's new", icon: 'news' },
] as const;
