namespace Journal.Services;

public static class UserClock
{
    public static DateOnly Today(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return DateOnly.FromDateTime(DateTime.UtcNow);
        try { return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(timeZoneId))); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return DateOnly.FromDateTime(DateTime.UtcNow); }
    }

    public static bool IsValidTimeZone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        try { TimeZoneInfo.FindSystemTimeZoneById(id); return true; }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return false; }
    }
}
