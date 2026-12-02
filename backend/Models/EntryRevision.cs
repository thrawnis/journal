namespace Journal.Models;

/// <summary>
/// An earlier version of an entry, kept so an accidental deletion or overwrite
/// can be undone. Taken at most every few minutes while editing (see EntryService).
/// </summary>
public class EntryRevision
{
    public long Id { get; set; }
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;
    public string UserId { get; set; } = null!;
    public string ContentEncrypted { get; set; } = string.Empty;
    public int WordCount { get; set; }
    /// <summary>When this text was last current (the moment it was replaced).</summary>
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
    /// <summary>edit | import | restore | ai</summary>
    public string Reason { get; set; } = "edit";
}
