using Journal.Services;

namespace Journal.Tests.Unit;

public class WritingGoalTests
{
    private static readonly DateOnly Wed = new(2026, 12, 23);   // a Wednesday; the week (from Sunday) began Dec 20

    private static (DateOnly, int) D(int month, int day, int words = 100) => (new DateOnly(2026, month, day), words);

    [Fact]
    public void NoGoalsNoProgress() => Assert.Null(WritingGoals.Progress([D(12, 23)], Wed, 0, 0, 0));

    [Fact]
    public void CountsThisWeekAndWeeksInARow()
    {
        // Last two weeks had 3+ days; this week has 2 so far.
        var days = new[] { D(12, 6), D(12, 8), D(12, 10), D(12, 13), D(12, 14), D(12, 15), D(12, 20), D(12, 21) };
        var p = WritingGoals.Progress(days, Wed, 0, 3, 0)!;
        Assert.Equal(2, p.DaysThisWeek);
        Assert.Equal(2, p.WeeksInARow);   // this week isn't over, so it doesn't break the run
        // Reaching the goal this week adds it to the run.
        Assert.Equal(3, WritingGoals.Progress([.. days, D(12, 23)], Wed, 0, 3, 0)!.WeeksInARow);
        // Weeks starting on Monday: Dec 21–23 is this week.
        Assert.Equal(1, WritingGoals.Progress(days, Wed, 1, 3, 0)!.DaysThisWeek);
    }

    [Fact]
    public void CountsWordsTodayAndDaysInARow()
    {
        var days = new[] { D(12, 20, 300), D(12, 21, 260), D(12, 22, 120), D(12, 22, 140), D(12, 23, 50) };
        var p = WritingGoals.Progress(days, Wed, 0, 0, 250)!;
        Assert.Equal(50, p.WordsToday);
        Assert.Equal(3, p.DaysMetInARow);   // two entries on the 22nd add up; today isn't met yet but doesn't break it
        Assert.Equal(4, WritingGoals.Progress([.. days, D(12, 23, 200)], Wed, 0, 0, 250)!.DaysMetInARow);
    }
}
