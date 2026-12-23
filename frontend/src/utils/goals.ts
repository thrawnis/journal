/** Progress toward the person's writing goals, as the stats give it. */
export interface GoalProgress { daysPerWeek: number; wordsPerDay: number; daysThisWeek: number; wordsToday: number; weeksInARow: number; daysMetInARow: number }

/** The choices offered in Settings (0 = no goal). */
export const DAYS_PER_WEEK = [0, 1, 2, 3, 4, 5, 6, 7];
export const WORDS_PER_DAY = [0, 50, 100, 250, 500, 750, 1000];

export interface GoalLine { text: string; met: boolean; streak: string | null; done: number; of: number }

/** What to show for each goal that's set: "2 of 4 days this week", "120 of 250 words today", and any run. */
export function goalLines(g: GoalProgress | null | undefined): GoalLine[] {
  if (!g) return [];
  const lines: GoalLine[] = [];
  if (g.daysPerWeek > 0) lines.push({
    text: `${Math.min(g.daysThisWeek, 7)} of ${g.daysPerWeek} ${g.daysPerWeek === 1 ? 'day' : 'days'} this week`,
    met: g.daysThisWeek >= g.daysPerWeek, done: g.daysThisWeek, of: g.daysPerWeek,
    streak: g.weeksInARow > 1 ? `${g.weeksInARow} weeks in a row` : null,
  });
  if (g.wordsPerDay > 0) lines.push({
    text: `${g.wordsToday.toLocaleString()} of ${g.wordsPerDay.toLocaleString()} words today`,
    met: g.wordsToday >= g.wordsPerDay, done: g.wordsToday, of: g.wordsPerDay,
    streak: g.daysMetInARow > 1 ? `${g.daysMetInARow} days in a row` : null,
  });
  return lines;
}
