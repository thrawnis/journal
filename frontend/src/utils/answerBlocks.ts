export type AnswerBlock =
  | { kind: 'text' | 'heading'; text: string }
  | { kind: 'bullets'; items: string[] }
  | { kind: 'numbers'; items: string[]; start: number };

/** An AI answer as paragraphs, headings and lists: the little Markdown models use, whatever they were asked for. */
export function answerBlocks(answer: string): AnswerBlock[] {
  const blocks: AnswerBlock[] = [];
  let gap = true;   // after a blank line, plain text starts a new paragraph
  for (const raw of answer.split('\n')) {
    const line = raw.trim();
    if (!line) { gap = true; continue; }
    const last = blocks.at(-1);
    const heading = /^#{1,6}\s+(.+)$/.exec(line);
    const bullet = /^[-*•]\s+(.+)$/.exec(line);
    const number = /^(\d{1,3})[.)]\s+(.+)$/.exec(line);
    if (heading) blocks.push({ kind: 'heading', text: heading[1] });
    else if (bullet) {
      if (last?.kind === 'bullets') last.items.push(bullet[1]);
      else blocks.push({ kind: 'bullets', items: [bullet[1]] });
    } else if (number) {
      if (last?.kind === 'numbers') last.items.push(number[2]);
      else blocks.push({ kind: 'numbers', items: [number[2]], start: Number(number[1]) });
    } else if (!gap && last?.kind === 'text') last.text += `\n${line}`;
    // A list item's own next line.
    else if (!gap && last && 'items' in last) last.items[last.items.length - 1] += ` ${line}`;
    else blocks.push({ kind: 'text', text: line });
    gap = false;
  }
  return blocks;
}
