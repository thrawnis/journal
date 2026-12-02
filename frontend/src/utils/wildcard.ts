/** Case- and accent-insensitive matching with * and ? wildcards (same rules as the server's search). */
export const fold = (s: string) => s.normalize('NFKD').replace(/\p{M}/gu, '').toLowerCase();

export function wildcardMatcher(pattern: string): (text: string) => boolean {
  const p = fold(pattern.trim());
  if (!p) return () => true;
  if (!/[*?]/.test(p)) return text => fold(text).includes(p);
  const re = new RegExp(p.split('').map(c => (c === '*' ? '.*' : c === '?' ? '.' : c.replace(/[.+^${}()|[\]\\]/g, '\\$&'))).join(''));
  return text => re.test(fold(text));
}
