using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// How a day went, 1–5: it belongs to the day itself, not to any one of its
/// entries (a day can have several, or none). Encrypted with the user's key
/// (<see cref="Auth.Purpose.EntryMood"/>); the date is plain so the calendars
/// can be drawn without decrypting anything else.
/// </summary>
public class DayRating
{
    [Required]
    public string UserId { get; set; } = null!;
    public DateOnly Date { get; set; }
    [Required]
    public string MoodEncrypted { get; set; } = null!;
}
