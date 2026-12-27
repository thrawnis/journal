import { memo, useEffect, useMemo, useSyncExternalStore } from 'react';
import type { KeyboardEvent, MouseEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { renderMarkdown } from '../utils/markdown';
import { revealBlurred, useBlurShown } from '../utils/blur';
import { tagStore } from '../utils/tagStore';
import { hashJournals, mayHaveSections } from '../utils/sections';
import Icon from './Icon';

/**
 * Read-only journal text. Sanitized HTML from utils/markdown; `[[links]]` to other entries open in the app.
 * Journal hashtags on a line of their own (`#Work`) head their section in the journal's color.
 * Blurred passages (and a `blurred` entry as a whole) stay hidden until the person selects them and confirms it's them.
 */
function MarkdownView({ markdown, className, blurred }: { markdown: string; className?: string; blurred?: boolean }) {
  const shown = useBlurShown();
  const whole = !!blurred && !shown;
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const hashtags = mayHaveSections(markdown);
  useEffect(() => { if (hashtags) tagStore.ensure(); }, [hashtags]);
  const html = useMemo(() => renderMarkdown(markdown, { hideMarks: !shown, whole, journals: hashtags ? hashJournals(tags) : [] }),
    [markdown, shown, whole, hashtags, tags]);
  const navigate = useNavigate();
  const isHidden = (t: EventTarget) => whole || !!(t as HTMLElement).closest?.('.blurred');
  const onClick = (e: MouseEvent<HTMLDivElement>) => {
    if (e.defaultPrevented || e.button !== 0) return;
    if (isHidden(e.target)) {
      e.preventDefault();
      e.stopPropagation();
      void revealBlurred();
      return;
    }
    if (e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    const a = (e.target as HTMLElement).closest?.('a[data-internal]');
    if (!a || !e.currentTarget.contains(a)) return;
    e.preventDefault();
    e.stopPropagation(); // e.g. a preview that is itself a link
    navigate(a.getAttribute('href') ?? '/');
  };
  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if ((e.key === 'Enter' || e.key === ' ') && (e.target as HTMLElement).classList?.contains('blurred')) {
      e.preventDefault();
      void revealBlurred();
    }
  };
  if (whole) {
    return (
      <div className={`blurred-entry ${className ?? ''}`} onClick={onClick}>
        <div className="prose blurred" aria-hidden="true" dangerouslySetInnerHTML={{ __html: html }} />
        <button type="button" className="btn btn-small blurred-entry-show" onClick={e => { e.stopPropagation(); void revealBlurred(); }}>
          <Icon name="eye" size={16} /> Show blurred entry
        </button>
      </div>
    );
  }
  return <div className={`prose ${className ?? ''}`} onClick={onClick} onKeyDown={onKeyDown} dangerouslySetInnerHTML={{ __html: html }} />;
}
export default memo(MarkdownView);
