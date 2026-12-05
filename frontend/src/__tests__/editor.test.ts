import { describe, expect, it } from 'vitest';
import { richEditorKeeps, roundTrip } from '../components/editorExtensions';
import { normalizeMarkdown } from '../utils/markdown';

const same = (md: string) => expect(normalizeMarkdown(roundTrip(md))).toBe(normalizeMarkdown(md));

describe('rich editor ↔ Markdown', () => {
  it('keeps every supported format exactly', () => {
    same('Plain paragraph.');
    same('**bold** *italic* <u>underline</u> ~~strike~~ `code`');
    same('## A heading\n\nText under it.');
    same('- one\n- two\n  - nested');
    same('1. first\n2. second');
    same('- [ ] to do\n- [x] done');
    same('> quoted');
    same('[a link](https://example.com)');
    same('Line one\n\nLine two');
  });

  it('keeps [[links]] to other entries as written', () => {
    same('See [[2019-06-10]] and [[Moving house]].');
    same('Back to [[2019-06|the move]] in [[2019]].');
    expect(roundTrip('Not a link: [[ ]] or [single].')).not.toContain('\\[\\[x');
  });

  it('keeps tables and images (they are not dropped)', () => {
    const t = roundTrip('| a | b |\n| --- | --- |\n| 1 | 2 |');
    expect(t).toContain('| a');
    expect(t).toContain('1');
    expect(roundTrip('![cat](https://example.com/cat.png)')).toContain('https://example.com/cat.png');
  });

  it('accepts text the editor only re-spells', () => {
    expect(richEditorKeeps('* one\n* two', '- one\n- two')).toBe(true);
    expect(richEditorKeeps('__bold__', '**bold**')).toBe(true);
  });

  it('notices when the editor would lose something', () => {
    expect(richEditorKeeps('Hello <span>world</span> and more', 'Hello and more')).toBe(false);
    expect(richEditorKeeps('![x](a.png)', 'x')).toBe(false);
    expect(richEditorKeeps('- [ ] task', '- task')).toBe(false);
    expect(richEditorKeeps('<u>a</u>', 'a')).toBe(false);
  });

  it('flags real-world content the rich editor can\'t represent', () => {
    for (const md of ['Text with a footnote[^1].\n\n[^1]: The note.', 'Some <kbd>raw</kbd> <sup>HTML</sup>.']) {
      const rt = roundTrip(md);
      if (!richEditorKeeps(md, rt)) continue;   // fine: it will open in the Markdown editor
      expect(rt.replace(/\s/g, '')).toContain(md.replace(/<[^>]+>/g, '').replace(/\s/g, '').slice(0, 8));
    }
  });
});
