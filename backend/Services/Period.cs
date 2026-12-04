using System.Globalization;
using Journal.Models;

namespace Journal.Services;

/// <summary>
/// When an entry is: a day ("2026-06-01"), a month ("2026-06") or a year
/// ("2026"). Month and year entries are stored on the first day of their
/// period, with <see cref="End"/> marking its last day.
/// </summary>
public readonly record struct Period(DateOnly Start, DatePrecision Precision)
{
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

    public static Period Day(DateOnly d) => new(d, DatePrecision.Day);
    public static Period Month(int year, int month) => new(new DateOnly(year, month, 1), DatePrecision.Month);
    public static Period Year(int year) => new(new DateOnly(year, 1, 1), DatePrecision.Year);

    public bool IsDay => Precision == DatePrecision.Day;

    public DateOnly End => Precision switch
    {
        DatePrecision.Year => new DateOnly(Start.Year, 12, 31),
        DatePrecision.Month => Start.AddMonths(1).AddDays(-1),
        _ => Start,
    };

    /// <summary>"2026-06-01", "2026-06" or "2026".</summary>
    public string Key => Precision switch
    {
        DatePrecision.Year => Start.ToString("yyyy", CultureInfo.InvariantCulture),
        DatePrecision.Month => Start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    /// <summary>"Monday, June 1, 2026", "June 2026" or "2026".</summary>
    public string Label => Precision switch
    {
        DatePrecision.Year => Start.ToString("yyyy", En),
        DatePrecision.Month => Start.ToString("MMMM yyyy", En),
        _ => Start.ToString("dddd, MMMM d, yyyy", En),
    };

    public override string ToString() => Key;

    public static Period Of(JournalEntry e) => new(e.EntryDate, e.Precision);

    /// <summary>Reads "2026-06-01", "2026-06" or "2026" (within the journal's date limits).</summary>
    public static bool TryParse(string? s, out Period period)
    {
        period = default;
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return false;
        Period p;
        if (s.Length == 10 && DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) p = Day(d);
        else if (s.Length == 7 && DateOnly.TryParseExact(s + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m)) p = new(m, DatePrecision.Month);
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
}
