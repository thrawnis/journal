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
    /// <summary>Whether the tag names a person or a place (People &amp; places). Set by the AI, or by the person (then the AI leaves it alone).</summary>
    public TagKind Kind { get; set; }
    public bool KindByUser { get; set; }
    public ICollection<EntryTag> Entries { get; set; } = [];
}

public enum TagKind { Topic = 0, Person = 1, Place = 2 }

public enum TagSource { User = 0, Ai = 1, Import = 2 }

public class EntryTag
{
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;
    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;
    public TagSource Source { get; set; }
}
