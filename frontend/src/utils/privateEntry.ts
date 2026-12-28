import type { Tag } from '../api/types';

/** The private journal an entry is in, if any: such entries are shown closed, in its color, until opened. */
export const privateJournalOf = (entry: { tags: Tag[] } | null | undefined): Tag | undefined => entry?.tags.find(t => t.private);
