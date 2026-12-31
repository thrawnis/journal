import { describe, expect, it } from 'vitest';
import { screen } from '@testing-library/react';
import AskAnswer from '../components/AskAnswer';
import ReviewHeatmap from '../components/ReviewHeatmap';
import { answerBlocks } from '../utils/answerBlocks';
import { reviewPeriod } from '../utils/review';
import { renderApp } from '../test/render';

describe('AI answers', () => {
  it('reads paragraphs, headings and lists', () => {
    expect(answerBlocks('## Trips\nTwo of them\nthis year:\n\n- one\n  still one\n* two\n\nThen:\n2. second\n\n3. third\n\nThe end.')).toEqual([
      { kind: 'heading', text: 'Trips' },
      { kind: 'text', text: 'Two of them\nthis year:' },
      { kind: 'bullets', items: ['one still one', 'two'] },
      { kind: 'text', text: 'Then:' },
      { kind: 'numbers', items: ['second', 'third'], start: 2 },
      { kind: 'text', text: 'The end.' },
    ]);
    // A year or a negative number that starts a line isn't a list, nor is bold.
    expect(answerBlocks('2019. A good year\n\n-5 degrees\n\n**Sam** came')).toHaveLength(3);
    expect(answerBlocks('2019. A good year\n\n-5 degrees\n\n**Sam** came').every(b => b.kind === 'text')).toBe(true);
  });

  it('shows bold words and links days inside lists, and never HTML', () => {
    const { container } = renderApp(<AskAnswer sources={[]} answer={'- With **Sam [2026-08-10]**\n- <b>alone</b> 2 ** 3'} />);
    expect(container.querySelectorAll('ul > li')).toHaveLength(2);
    expect(container.querySelector('strong')?.textContent).toMatch(/^With|^Sam/);
    expect(screen.getByRole('link')).toHaveAttribute('href', '/day/2026-08-10');
    expect(container.querySelector('b')).toBeNull();
    expect(container.textContent).toContain('<b>alone</b> 2 ** 3');
  });
});

it('opens a month from the year review', () => {
  renderApp(<ReviewHeatmap period={reviewPeriod('year', '2026-06-01')} words={new Map()} today="2026-12-31" />);
  expect(screen.getByRole('link', { name: 'February' })).toHaveAttribute('href', '/review?p=2026-02');
});
