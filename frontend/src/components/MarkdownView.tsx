import { memo, useMemo } from 'react';
import type { MouseEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { renderMarkdown } from '../utils/markdown';

/** Read-only journal text. Sanitized HTML from utils/markdown; `[[links]]` to other entries open in the app. */
function MarkdownView({ markdown, className }: { markdown: string; className?: string }) {
  const html = useMemo(() => renderMarkdown(markdown), [markdown]);
  const navigate = useNavigate();
  const onClick = (e: MouseEvent<HTMLDivElement>) => {
    if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    const a = (e.target as HTMLElement).closest?.('a[data-internal]');
    if (!a || !e.currentTarget.contains(a)) return;
    e.preventDefault();
    e.stopPropagation(); // e.g. a preview that is itself a link
    navigate(a.getAttribute('href') ?? '/');
  };
  return <div className={`prose ${className ?? ''}`} onClick={onClick} dangerouslySetInnerHTML={{ __html: html }} />;
}
export default memo(MarkdownView);
