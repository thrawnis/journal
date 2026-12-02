using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

public class UserPasskeyCredential
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;

    /// <summary>Raw credential id bytes from the authenticator.</summary>
    public byte[] CredentialId { get; set; } = [];
    /// <summary>COSE-encoded public key.</summary>
    public byte[] PublicKey { get; set; } = [];
    /// <summary>Signature counter (detects cloned authenticators).</summary>
    public uint SignCount { get; set; }

    [MaxLength(100)]
    public string? DeviceName { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastUsedAt { get; set; } = DateTime.UtcNow;
}
