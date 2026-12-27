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
    /// <summary>A journal's color (one of <see cref="Journals.Colors"/>); null for other tags.</summary>
    [MaxLength(16)] public string? Color { get; set; }
    /// <summary>A private journal (journals only): its entries are hidden everywhere until the person confirms it's them (<see cref="PrivateUnlock"/>).</summary>
    public bool Private { get; set; }
    /// <summary>Journals only: email a reminder after this many days without writing in it (null: off). Needs confirmed email reminders.</summary>
    public int? ReminderDays { get; set; }
    /// <summary>The person's local day the journal's reminder was turned on: days before it don't count.</summary>
    public DateOnly? ReminderSince { get; set; }
    /// <summary>The person's local day the journal's last reminder was sent (the next comes no sooner than <see cref="ReminderDays"/> later).</summary>
    public DateOnly? ReminderSentOn { get; set; }
    public ICollection<EntryTag> Entries { get; set; } = [];
}

/// <summary>Topic: an ordinary tag. Person/Place: People &amp; places. Journal: one of the person's journals (never set or changed by the AI).</summary>
public enum TagKind { Topic = 0, Person = 1, Place = 2, Journal = 3 }

public static class Journals
{
    public static readonly string[] Colors = ["blue", "green", "teal", "purple", "pink", "red", "orange", "amber", "slate"];
    public const string DefaultColor = "blue";
    public static string? ValidColor(string? c) => c is not null && Colors.Contains(c) ? c : null;
}

/// <summary>
/// Who put the tag on the entry. Section: a journal named by a hashtag line in the text (<see cref="Services.JournalSections"/>);
/// only that part of the entry is in the journal, and the tag comes and goes with the hashtag.
/// </summary>
public enum TagSource { User = 0, Ai = 1, Import = 2, Section = 3 }

public class EntryTag
{
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;
    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;
    public TagSource Source { get; set; }
}
