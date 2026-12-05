import { describe, expect, it } from 'vitest';
import { markdownToText, normalizeMarkdown, renderMarkdown, wordCount } from '../utils/markdown';

describe('renderMarkdown', () => {
  it('renders the journal dialect', () => {
    const html = renderMarkdown('**bold** *it* <u>under</u> ~~gone~~\n\n- a\n- b\n\n1. one\n\n- [x] done\n- [ ] todo\n\n> quote\n\n| a | b |\n|---|---|\n| 1 | 2 |\n');
    expect(html).toContain('<strong>bold</strong>');
    expect(html).toContain('<em>it</em>');
    expect(html).toContain('<u>under</u>');
    expect(html).toContain('<del>gone</del>');
    expect(html).toContain('<ol>');
    expect(html).toMatch(/<input[^>]*checked[^>]*disabled|<input[^>]*disabled[^>]*checked/);
    expect(html).toContain('<blockquote>');
    expect(html).toContain('<table>');
  });

  it('removes scripts, event handlers and dangerous links', () => {
    const html = renderMarkdown('<script>alert(1)</script>\n\n<img src=x onerror="alert(2)">\n\n[click](javascript:alert(3))\n\n<a href="data:text/html,hi">x</a>\n\n<iframe src="https://evil"></iframe><div style="x" onclick="y">d</div>');
    expect(html).not.toMatch(/<script|onerror|onclick|javascript:|data:text|<iframe|style=/i);
  });

  it('opens links in a new tab without sending a referrer', () => {
    const html = renderMarkdown('[site](https://example.com)');
    expect(html).toContain('href="https://example.com"');
    expect(html).toContain('target="_blank"');
    expect(html).toMatch(/rel="[^"]*noreferrer/);
  });

  it('makes [[links]] to other entries in-app links (same tab)', () => {
    const html = renderMarkdown('See [[2019-06-10]], [[2019-06|the move]], [[2019]] and [[Moving & house]]. `[[2020-01-01]]`');
    expect(html).toContain('<a href="/day/2019-06-10" data-internal="" class="wiki-link">2019-06-10</a>');
    expect(html).toContain('<a href="/?date=2019-06" data-internal="" class="wiki-link">the move</a>');
    expect(html).toContain('href="/?date=2019"');
    expect(html).toContain('href="/entry/Moving%20%26%20house"');
    expect(html).toContain('>Moving &amp; house</a>');
    expect(html).toContain('<code>[[2020-01-01]]</code>');
    expect(html).not.toMatch(/wiki-link[^>]*target|target[^>]*wiki-link/);
    // Only our own links are internal: a written data-internal on an outside link is ignored.
    const outside = renderMarkdown('<a href="https://example.com" data-internal>x</a> [[ ]]');
    expect(outside).toContain('target="_blank"');
    expect(outside).not.toContain('data-internal');
    expect(outside).toContain('[[ ]]');
  });

  it('does not load remote images (privacy) but keeps them visible as text', () => {
    const html = renderMarkdown('![cat](https://tracker.example/cat.png)');
    expect(html).not.toMatch(/\ssrc="https:\/\/tracker/);
    expect(html).toContain('data-blocked-src="https://tracker.example/cat.png"');
    expect(html).toContain('[image: cat]');
    expect(renderMarkdown('![x](data:image/png;base64,AAAA)')).toContain('src="data:image/png;base64,AAAA"');
  });
});

describe('normalizeMarkdown (must match EntryService.Normalize)', () => {
  it.each([
    ['', ''],
    ['   \n\t\n', ''],
    ['hello', 'hello\n'],
    ['hello\n\n\n', 'hello\n'],
    ['\n\nhello', 'hello\n'],
    ['a\r\nb\rc', 'a\nb\nc\n'],
    ['a  \nb', 'a  \nb\n'],          // trailing double space is a Markdown line break: kept
    ['a\n   \nb', 'a\n\nb\n'],       // whitespace-only lines become blank
  ])('%j → %j', (input, expected) => {
    expect(normalizeMarkdown(input)).toBe(expected);
  });
});

describe('text and word counts', () => {
  it('reads past formatting', () => {
    expect(markdownToText('# Title\n\n**Bold** and [a link](https://x.y)')).toBe('Title Bold and a link');
    expect(markdownToText('- [x] done')).toBe('[x] done');
  });
  it('counts words like the server', () => {
    expect(wordCount('')).toBe(0);
    expect(wordCount("It's a **good** day — isn't it?")).toBe(6);
    expect(wordCount('Café über naïve 2026')).toBe(4);
    expect(wordCount('A well-known — rock’n’roll band')).toBe(4);
  });
});
