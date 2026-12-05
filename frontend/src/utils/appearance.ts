/**
 * Applies theme, text size and page width to <html>. The last choice is remembered on this
 * device (not secret) so the right theme shows before the settings load.
 */
const KEY = 'journal.appearance';

export function applyAppearance(theme?: string | null, fontSize?: string | null, pageWidth?: string | null) {
  const root = document.documentElement;
  if (theme === undefined && fontSize === undefined && pageWidth === undefined) {
    try {
      const saved = JSON.parse(localStorage.getItem(KEY) ?? 'null') as { theme?: string; fontSize?: string; pageWidth?: string } | null;
      theme = saved?.theme; fontSize = saved?.fontSize; pageWidth = saved?.pageWidth;
    } catch { /* nothing saved */ }
  } else {
    try { localStorage.setItem(KEY, JSON.stringify({ theme, fontSize, pageWidth })); } catch { /* private mode */ }
  }
  if (theme === 'light' || theme === 'dark') root.dataset.theme = theme; else delete root.dataset.theme;
  if (fontSize && fontSize !== 'medium') root.dataset.fontSize = fontSize; else delete root.dataset.fontSize;
  if (pageWidth === 'wide' || pageWidth === 'wider' || pageWidth === 'full') root.dataset.pageWidth = pageWidth; else delete root.dataset.pageWidth;
  const dark = theme === 'dark' || (theme !== 'light' && window.matchMedia?.('(prefers-color-scheme: dark)').matches);
  document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]').forEach(m => { m.content = dark ? '#17161a' : '#f7f4ee'; });
}
