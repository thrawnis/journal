using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// A photo in an entry's gallery. This row holds only what's needed to list it (order, size, type);
/// the picture itself is in <see cref="EntryPhotoData"/>, encrypted with the user's key, so lists of
/// entries never load image bytes. Photos are made small in the browser before upload (which also drops
/// their hidden details, such as where they were taken) and go with their entry: to the Trash and back,
/// and away with it.
/// </summary>
public class EntryPhoto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;
    [Required]
    public string UserId { get; set; } = null!;
    /// <summary>Order in the gallery (0 first).</summary>
    public int Position { get; set; }
    /// <summary>image/jpeg or image/png.</summary>
    [MaxLength(20)]
    public string ContentType { get; set; } = "image/jpeg";
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>The size of the picture before encryption, in bytes.</summary>
    public int Bytes { get; set; }
    /// <summary>Keyed fingerprint of the picture (HMAC with the user's key): an import doesn't add a photo the entry already has.</summary>
    [MaxLength(64)]
    public string Hash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public EntryPhotoData Data { get; set; } = null!;
}

/// <summary>A photo's picture and its small preview, each encrypted with the user's key (<see cref="Auth.Purpose.Photo"/>, <see cref="Auth.Purpose.PhotoThumb"/>).</summary>
public class EntryPhotoData
{
    [Key]
    public Guid PhotoId { get; set; }
    [Required]
    public string ImageEncrypted { get; set; } = null!;
    /// <summary>The preview ("" when there's none: the picture itself is shown).</summary>
    public string ThumbEncrypted { get; set; } = "";
}
