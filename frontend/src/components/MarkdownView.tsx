import { memo, useMemo } from 'react';
import { renderMarkdown } from '../utils/markdown';

/** Read-only journal text. Sanitized HTML from utils/markdown. */
function MarkdownView({ markdown, className }: { markdown: string; className?: string }) {
  const html = useMemo(() => renderMarkdown(markdown), [markdown]);
  return <div className={`prose ${className ?? ''}`} dangerouslySetInnerHTML={{ __html: html }} />;
}
export default memo(MarkdownView);
