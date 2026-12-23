namespace Journal.Services;

/// <summary>Progress toward the person's writing goals (days a week, words a day). Counts only; nothing is decrypted.</summary>
public static class WritingGoals
{
    /// <summary>
    /// <c>DaysThisWeek</c>: days written this week (the person's week); <c>WordsToday</c>: words in today's entries;
    /// <c>WeeksInARow</c>: weeks, back from this one (if already met) or the last, that reached the days goal;
    /// <c>DaysMetInARow</c>: days, back from today (if met) or yesterday, that reached the words goal.
    /// </summary>
    public record GoalProgress(int DaysPerWeek, int WordsPerDay, int DaysThisWeek, int WordsToday, int WeeksInARow, int DaysMetInARow);

    public static GoalProgress? Progress(IEnumerable<(DateOnly Date, int Words)> days, DateOnly today, int weekStartsOn, int daysPerWeek, int wordsPerDay)
    {
        if (daysPerWeek <= 0 && wordsPerDay <= 0) return null;
        var words = days.GroupBy(d => d.Date).ToDictionary(g => g.Key, g => g.Sum(x => x.Words));
        var weekStart = today.AddDays(-(((int)today.DayOfWeek - weekStartsOn + 7) % 7));
        int DaysIn(DateOnly start) => Enumerable.Range(0, 7).Count(i => words.ContainsKey(start.AddDays(i)));
        var thisWeek = DaysIn(weekStart);

        var weeks = 0;
        if (daysPerWeek > 0)
        {
            var w = thisWeek >= daysPerWeek ? weekStart : weekStart.AddDays(-7);   // this week isn't over: it counts once it's met
            while (DaysIn(w) >= daysPerWeek && weeks < 520) { weeks++; w = w.AddDays(-7); }
        }
        var met = 0;
        if (wordsPerDay > 0)
        {
            var d = words.GetValueOrDefault(today) >= wordsPerDay ? today : today.AddDays(-1);
            while (words.GetValueOrDefault(d) >= wordsPerDay && met < 3660) { met++; d = d.AddDays(-1); }
        }
        return new GoalProgress(daysPerWeek, wordsPerDay, thisWeek, words.GetValueOrDefault(today), weeks, met);
    }
}
