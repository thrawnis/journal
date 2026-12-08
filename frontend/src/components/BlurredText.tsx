import type { KeyboardEvent, MouseEvent } from 'react';
import { revealBlurred, useBlurShown } from '../utils/blur';
import { scramble } from '../utils/blurText';

/**
 * A summary, snippet or preview of an entry with something blurred in it: blurred too (stand-in text, never the real
 * words) until the person selects it and confirms it's them.
 */
export default function BlurredText({ text, blurred }: { text: string; blurred: boolean | undefined }) {
  const shown = useBlurShown();
  if (!blurred || shown) return <>{text}</>;
  const reveal = (e: MouseEvent | KeyboardEvent) => { e.preventDefault(); e.stopPropagation(); void revealBlurred(); };
  return (
    <span className="blurred" role="button" tabIndex={0} aria-label="Blurred text. Select to show it." title="Blurred: select to show"
      onClick={reveal} onKeyDown={e => { if (e.key === 'Enter' || e.key === ' ') reveal(e); }}>
      {scramble(text)}
    </span>
  );
}
