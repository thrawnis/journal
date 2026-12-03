using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// One day of the journal (one per user per date): only what the person wrote.
/// The text is Markdown, encrypted with the user's key. The date, word count
/// and timestamps are plain so the feed can be ordered and paged without
/// decrypting everything. Anything the AI makes for the day is kept separately
/// in <see cref="EntryAiData"/> (and AI-added tags in EntryTags).
/// </summary>
public class JournalEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;

    public DateOnly EntryDate { get; set; }

    /// <summary>Markdown, AES-256-GCM with the user's key.</summary>
    public string ContentEncrypted { get; set; } = string.Empty;

    /// <summary>Keyed hash (HMAC with the user's key) of the content: detects unchanged saves and stale AI data without revealing anything.</summary>
    [MaxLength(64)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>Incremented on every save; a save must name the version it edited (optimistic concurrency between devices).</summary>
    public int Version { get; set; } = 1;

    public int WordCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The AI's summary, search fingerprint and bookkeeping for this day, in their own table (null until there's any).</summary>
    public EntryAiData? Ai { get; set; }

    public ICollection<EntryTag> Tags { get; set; } = [];
    public ICollection<EntryRevision> Revisions { get; set; } = [];
}
