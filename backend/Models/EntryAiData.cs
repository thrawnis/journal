using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// What the AI made for one day, kept apart from the day itself: the entry row
/// holds only what the person wrote, and this row (one per entry, created the
/// first time there's something to keep) holds the summary, the search
/// fingerprint and the AI's bookkeeping. AI work therefore never changes the
/// entry row (its text, version or "updated" time), and "delete AI data"
/// removes these rows without touching anyone's writing. AI-added tags live in
/// EntryTags, marked with TagSource.Ai.
/// </summary>
public class EntryAiData
{
    [Key]
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;

    /// <summary>Owner, for per-user queries and clean-up (always the entry's UserId).</summary>
    [Required]
    public string UserId { get; set; } = null!;

    /// <summary>1–3 sentence summary (AI-written, or imported), encrypted with the user's key.</summary>
    public string? SummaryEncrypted { get; set; }
    /// <summary>The embedding vector (float32 bytes, encrypted), for semantic search.</summary>
    public string? EmbeddingEncrypted { get; set; }
    [MaxLength(200)] public string? EmbeddingModel { get; set; }
    /// <summary>The entry's ContentHash this was made from; differs from the entry's ContentHash when it's out of date.</summary>
    [MaxLength(64)] public string? ProcessedHash { get; set; }
    /// <summary>The entry's AI tags are to be made again (the person asked to redo them); its summary and the rest stay.</summary>
    public bool Retag { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public DateTime? AttemptAt { get; set; }
    [MaxLength(300)] public string? Error { get; set; }
    /// <summary>JSON list of tag names the person removed after the AI added them (encrypted), so they don't come back.</summary>
    public string? RejectedTagsEncrypted { get; set; }
    /// <summary>The AI's suggestion of what to blur (JSON <see cref="Services.BlurSuggestion"/>, encrypted), made from ProcessedHash's text.</summary>
    public string? BlurSuggestionEncrypted { get; set; }
    /// <summary>JSON list of passages (and "whole") the person said no to blurring (encrypted), so they aren't suggested again.</summary>
    public string? BlurRejectedEncrypted { get; set; }
}
