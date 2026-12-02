using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// A tag. The name is encrypted; NameIndex is a keyed hash (HMAC with the
/// user's key) of the lower-cased name, so uniqueness is enforced by the
/// database without storing the name in the clear.
/// </summary>
public class Tag
{
    public int Id { get; set; }
    [Required] public string UserId { get; set; } = null!;
    public string NameEncrypted { get; set; } = string.Empty;
    [Required, MaxLength(64)] public string NameIndex { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<EntryTag> Entries { get; set; } = [];
}

public enum TagSource { User = 0, Ai = 1, Import = 2 }

public class EntryTag
{
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;
    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;
    public TagSource Source { get; set; }
}
