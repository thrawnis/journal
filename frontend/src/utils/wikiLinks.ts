/** `[[2019-06-10]]`, `[[2019-06]]`, `[[2019]]`, `[[Moving house]]`, optionally `[[target|shown text]]` (same as the server's EntryLinks). */
export const WIKI_LINK = /\[\[\s*([^[\]\n|\s](?:[^[\]\n|]{0,198}[^[\]\n|\s])?)\s*(?:\|\s*([^[\]\n]{1,200}?)\s*)?\]\]/;

/** Where a `[[target]]` leads in the app: a day's page, the journal at a month or year, or a titled entry. */
export function wikiHref(target: string): string {
  const t = target.trim();
  if (/^\d{4}-\d{2}-\d{2}$/.test(t)) return `/day/${t}`;
  if (/^\d{4}(-\d{2})?$/.test(t)) return `/?date=${t}`;
  return `/entry/${encodeURIComponent(t)}`;
}

/** A link inside journal text that stays in the app (opened with the router, not a new tab). */
export function isInternalHref(href: string): boolean {
  return /^\/(day|entry)\/|^\/\?date=/.test(href);
}
