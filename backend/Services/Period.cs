using System.Globalization;
using Journal.Models;

namespace Journal.Services;

/// <summary>
/// When an entry is: a day ("2026-06-01"), a month ("2026-06"), a year
/// ("2026") or a range of days ("2026-06-01/2026-06-05", ISO 8601 interval
/// style). Month, year and range entries are stored on their first day, with
/// <see cref="End"/> marking their last.
/// </summary>
public readonly record struct Period(DateOnly Start, DatePrecision Precision, DateOnly? RangeEnd = null)
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    public static Period Day(DateOnly d) => new(d, DatePrecision.Day);
    public static Period Month(int year, int month) => new(new DateOnly(year, month, 1), DatePrecision.Month);
    public static Period Year(int year) => new(new DateOnly(year, 1, 1), DatePrecision.Year);
    /// <summary>A range of days; the end must be after the start.</summary>
    public static Period Range(DateOnly start, DateOnly end) =>
        end > start ? new(start, DatePrecision.Range, end) : throw new ArgumentException("A range ends after it starts.");

    public bool IsDay => Precision == DatePrecision.Day;

    public DateOnly End => Precision switch
    {
        DatePrecision.Year => new DateOnly(Start.Year, 12, 31),
        DatePrecision.Month => Start.AddMonths(1).AddDays(-1),
        DatePrecision.Range => RangeEnd ?? Start,
        _ => Start,
    };

    /// <summary>"2026-06-01", "2026-06", "2026" or "2026-06-01/2026-06-05".</summary>
    public string Key => Precision switch
    {
        DatePrecision.Year => Start.ToString("yyyy", CultureInfo.InvariantCulture),
        DatePrecision.Month => Start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        DatePrecision.Range => $"{Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}/{End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}",
        _ => Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    /// <summary>"Monday, June 1, 2026", "June 2026", "2026", or a range: "June 1–5, 2026", "June 28 – July 3, 2026", "December 28, 2025 – January 3, 2026".</summary>
    public string Label => Precision switch
    {
        DatePrecision.Year => Start.ToString("yyyy", En),
        DatePrecision.Month => Start.ToString("MMMM yyyy", En),
        DatePrecision.Range => RangeLabel(Start, End),
        _ => Start.ToString("dddd, MMMM d, yyyy", En),
    };

    private static string RangeLabel(DateOnly a, DateOnly b)
    {
        if (a.Year != b.Year) return $"{a.ToString("MMMM d, yyyy", En)} – {b.ToString("MMMM d, yyyy", En)}";
        if (a.Month != b.Month) return $"{a.ToString("MMMM d", En)} – {b.ToString("MMMM d", En)}, {b.Year}";
        return $"{a.ToString("MMMM d", En)}–{b.Day}, {b.Year}";
    }

    public override string ToString() => Key;

    public static Period Of(JournalEntry e) =>
        e.Precision == DatePrecision.Range ? new(e.EntryDate, DatePrecision.Range, e.PeriodEnd) : new(e.EntryDate, e.Precision);

    private static bool TryDay(string s, out DateOnly d) =>
        DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d);

    /// <summary>Reads "2026-06-01", "2026-06", "2026" or "2026-06-01/2026-06-05" (within the journal's date limits).</summary>
    public static bool TryParse(string? s, out Period period)
    {
        period = default;
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return false;
        Period p;
        if (s.Length == 21 && s[10] == '/' && TryDay(s[..10], out var a) && TryDay(s[11..], out var b))
        {
            if (b <= a) return false;
            p = new(a, DatePrecision.Range, b);
        }
        else if (s.Length == 10 && TryDay(s, out var d)) p = Day(d);
        else if (s.Length == 7 && TryDay(s + "-01", out var m)) p = new(m, DatePrecision.Month);
        else if (s.Length == 4 && int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y >= 1) p = Year(y);
        else return false;
        if (p.Start < EntryService.MinDate || p.End > EntryService.MaxDate) return false;
        period = p;
        return true;
    }

    /// <summary>Applies the period to an entry (date, precision and end).</summary>
    public void ApplyTo(JournalEntry e)
    {
        e.EntryDate = Start;
        e.Precision = Precision;
        e.PeriodEnd = End;
    }

    /// <summary>
    /// Where entries starting on the same day sit, newest-first: the day's own entries, then ranges,
    /// then the month and the year that begin there. Matches <see cref="RankOf"/>.
    /// </summary>
    public static int Rank(DatePrecision p) => p switch { DatePrecision.Day => 0, DatePrecision.Range => 1, DatePrecision.Month => 2, _ => 3 };

    /// <summary><see cref="Rank"/> as a query expression (translated to SQL).</summary>
    public static readonly System.Linq.Expressions.Expression<Func<JournalEntry, int>> RankOf =
        e => e.Precision == DatePrecision.Day ? 0 : e.Precision == DatePrecision.Range ? 1 : e.Precision == DatePrecision.Month ? 2 : 3;
}
