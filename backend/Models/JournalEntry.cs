using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// How an entry is dated: a day, a month, a year, or a range of days (from <see cref="JournalEntry.EntryDate"/>
/// to <see cref="JournalEntry.PeriodEnd"/>). Any number of entries can share a date; all but days can have a title.
/// </summary>
public enum DatePrecision { Day = 0, Month = 1, Year = 2, Range = 3 }

/// <summary>
/// One entry of the journal: dated to a day (a day can have several, all equal),
/// a range of days, or only a month or a year. Holds only what the person wrote.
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

    /// <summary>The day; for a month, year or range entry, its first day.</summary>
    public DateOnly EntryDate { get; set; }

    public DatePrecision Precision { get; set; } = DatePrecision.Day;

    /// <summary>The last day the entry covers (the day itself, the end of its month or year, or a range's last day), for date-range filters.</summary>
    public DateOnly PeriodEnd { get; set; }

    /// <summary>Optional title of a month, year or range entry, AES-256-GCM with the user's key ("" when none).</summary>
    public string TitleEncrypted { get; set; } = string.Empty;

    /// <summary>Markdown, AES-256-GCM with the user's key.</summary>
    public string ContentEncrypted { get; set; } = string.Empty;

    /// <summary>Keyed hash (HMAC with the user's key) of the content: detects unchanged saves and stale AI data without revealing anything.</summary>
    [MaxLength(64)]
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>
    /// When it was moved to the Trash, or null. Trashed entries are hidden from every
    /// query (a global filter in AppDbContext); the Trash reads them with IgnoreQueryFilters.
    /// They're removed for good <see cref="Services.Trash.KeepDays"/> days later.
    /// </summary>
    public DateTime? DeletedAt { get; set; }

    /// <summary>Starred by the user (a favorite). A plain flag, so the feed and search can filter by it in the database.</summary>
    public bool Starred { get; set; }

    /// <summary>
    /// The whole entry is shown blurred until the person confirms it's them (parts of it can be blurred
    /// with <c>||…||</c> in the text instead, see <see cref="Services.Blur"/>). A plain flag, like Starred: it hides
    /// nothing from the server, only from someone glancing at the screen.
    /// </summary>
    public bool Blurred { get; set; }

    /// <summary>Incremented on every save; a save must name the version it edited (optimistic concurrency between devices).</summary>
    public int Version { get; set; } = 1;

    public int WordCount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The AI's summary, search fingerprint and bookkeeping for this day, in their own table (null until there's any).</summary>
    public EntryAiData? Ai { get; set; }

    public ICollection<EntryTag> Tags { get; set; } = [];
    /// <summary>The entry's photos (their listing only; the pictures are loaded one at a time).</summary>
    public ICollection<EntryPhoto> Photos { get; set; } = [];
    public ICollection<EntryVoiceNote> VoiceNotes { get; set; } = [];
    public ICollection<EntryRevision> Revisions { get; set; } = [];
}
