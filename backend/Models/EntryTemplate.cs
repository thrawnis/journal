namespace Journal.Models;

/// <summary>
/// A starting point for writing (a gratitude list, a daily review), made by the person. Name and text are encrypted
/// with the account's key; names are unique per account by their blind index.
/// </summary>
public class EntryTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string UserId { get; set; }
    /// <summary>Purpose.TemplateName.</summary>
    public required string NameEncrypted { get; set; }
    /// <summary>Keyed hash of the folded name, for uniqueness.</summary>
    public required string NameIndex { get; set; }
    /// <summary>Markdown (Purpose.TemplateContent).</summary>
    public required string ContentEncrypted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
