using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// A voice note kept with an entry. This row holds only what's needed to list it; the recording is in
/// <see cref="EntryVoiceNoteData"/>, encrypted with the user's key. Voice notes go with their entry: to the Trash
/// and back, and away with it. A transcript isn't kept here: its words go into the entry's text when the person adds them.
/// </summary>
public class EntryVoiceNote
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EntryId { get; set; }
    public JournalEntry Entry { get; set; } = null!;
    [Required]
    public string UserId { get; set; } = null!;
    /// <summary>audio/webm, audio/ogg, audio/mp4, audio/mpeg or audio/wav.</summary>
    [MaxLength(20)]
    public string ContentType { get; set; } = "audio/webm";
    /// <summary>How long it is, in seconds, as the recorder said (0 when unknown).</summary>
    public int Seconds { get; set; }
    /// <summary>The size of the recording before encryption, in bytes.</summary>
    public int Bytes { get; set; }
    /// <summary>Keyed fingerprint of the recording (HMAC with the user's key): an import doesn't add one the entry already has.</summary>
    [MaxLength(64)]
    public string Hash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public EntryVoiceNoteData Data { get; set; } = null!;
}

/// <summary>A voice note's recording, encrypted with the user's key (<see cref="Auth.Purpose.VoiceNote"/>).</summary>
public class EntryVoiceNoteData
{
    [Key]
    public Guid VoiceNoteId { get; set; }
    [Required]
    public string AudioEncrypted { get; set; } = null!;
}
