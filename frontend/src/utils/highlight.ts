export interface Piece { text: string; hit: boolean }

/** Splits a snippet into plain and highlighted pieces from [start, length] pairs (overlaps merged, out-of-range ignored). */
export function highlightPieces(text: string, ranges: [number, number][]): Piece[] {
  const spans = ranges
    .map(([s, l]) => [Math.max(0, s), Math.min(text.length, s + l)] as [number, number])
    .filter(([s, e]) => e > s)
    .sort((a, b) => a[0] - b[0]);
  const merged: [number, number][] = [];
  for (const sp of spans) {
    const last = merged[merged.length - 1];
    if (last && sp[0] <= last[1]) last[1] = Math.max(last[1], sp[1]);
    else merged.push([...sp]);
  }
  const out: Piece[] = [];
  let at = 0;
  for (const [s, e] of merged) {
    if (s > at) out.push({ text: text.slice(at, s), hit: false });
    out.push({ text: text.slice(s, e), hit: true });
    at = e;
  }
  if (at < text.length) out.push({ text: text.slice(at), hit: false });
  return out;
}

/** Splits an AI answer into text and [YYYY-MM-DD] citations (which become links to that day). */
export function citationPieces(answer: string): ({ text: string } | { date: string })[] {
  const out: ({ text: string } | { date: string })[] = [];
  const re = /\[(\d{4}(?:-\d{2}(?:-\d{2}(?:\/\d{4}-\d{2}-\d{2})?)?)?)\]/g;   // a day, a month or year entry, or a range
  let at = 0;
  for (let m = re.exec(answer); m; m = re.exec(answer)) {
    if (m.index > at) out.push({ text: answer.slice(at, m.index) });
    out.push({ date: m[1] });
    at = m.index + m[0].length;
  }
  if (at < answer.length) out.push({ text: answer.slice(at) });
  return out;
}
