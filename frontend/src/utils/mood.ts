/** Day ratings: 1 (worst) to 5 (best). */
export const MOODS = [1, 2, 3, 4, 5] as const;

const LABELS = ['', 'Awful', 'Bad', 'Okay', 'Good', 'Great'];

/** "4 · Good". */
export const moodLabel = (m: number) => `${m} · ${LABELS[m] ?? ''}`;
export const moodWord = (m: number) => LABELS[m] ?? '';

/** The CSS colour for a rating (see --mood-1…5 in index.css). */
export const moodColor = (m: number | null | undefined) => (m && m >= 1 && m <= 5 ? `var(--mood-${m})` : undefined);
