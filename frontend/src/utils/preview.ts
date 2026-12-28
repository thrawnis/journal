import { hashJournals, withoutHashtags } from './sections';
import { tagStore } from './tagStore';

/** A short plain-text line from an entry's Markdown, for lists where its AI summary isn't there. */
export function previewOf(md: string, max = 110): string {
  const t = withoutHashtags(md, hashJournals(tagStore.get())).replace(/[#*_>`~[\]()|-]/g, ' ').replace(/<\/?u>/g, '').replace(/\s+/g, ' ').trim();
  return t.length > max ? `${t.slice(0, max - 3)}…` : t;
}
