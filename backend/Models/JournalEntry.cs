using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// One day of the journal (one per user per date). The text is Markdown,
/// encrypted with the user's key; so are the AI summary and embedding.
/// The date, word count and timestamps are plain so the feed can be ordered
/// and paged without decrypting everything.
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

    /// <summary>Keyed hash (HMAC with the user's key) of the content: detects when the AI data is stale without revealing anything.</summary>
    [MaxLength(64)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>Incremented on every save; a save must name the version it edited (optimistic concurrency between devices).</summary>
    public int Version { get; set; } = 1;

    public int WordCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // ── AI-generated data (encrypted) ──
    public string? SummaryEncrypted { get; set; }
    /// <summary>The embedding vector (float32 bytes, encrypted), for semantic search.</summary>
    public string? EmbeddingEncrypted { get; set; }
    [MaxLength(200)] public string? EmbeddingModel { get; set; }
    /// <summary>ContentHash the AI data was made from; differs from ContentHash when it's out of date.</summary>
    [MaxLength(64)] public string? AiProcessedHash { get; set; }
    public DateTime? AiProcessedAt { get; set; }
    public DateTime? AiAttemptAt { get; set; }
    [MaxLength(300)] public string? AiError { get; set; }
    /// <summary>JSON list of tag names the user removed after the AI added them (encrypted), so they don't come back.</summary>
    public string? AiRejectedTagsEncrypted { get; set; }

    public ICollection<EntryTag> Tags { get; set; } = [];
    public ICollection<EntryRevision> Revisions { get; set; } = [];
}
