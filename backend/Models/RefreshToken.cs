using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// A refresh token. Only its SHA-256 hash is stored, so a database leak can't
/// be replayed as sessions. Tokens rotate on every use and belong to a family
/// (one sign-in on one device): a replayed spent token revokes only its family.
/// </summary>
public class RefreshToken
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = null!;
    public ApplicationUser User { get; set; } = null!;

    /// <summary>SHA-256 (hex) of the token value.</summary>
    [Required, MaxLength(64)]
    public string TokenHash { get; set; } = null!;

    public DateTime ExpiresAt { get; set; }
    public bool IsRevoked { get; set; }
    public DateTime? RevokedAt { get; set; }

    [MaxLength(36)]
    public string FamilyId { get; set; } = Guid.NewGuid().ToString();

    /// <summary>Remember-me sessions survive closing the browser.</summary>
    public bool Persistent { get; set; }

    /// <summary>Short device description from the User-Agent, for "signed-in devices".</summary>
    [MaxLength(120)]
    public string? Device { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>When the person last used the app on this sign-in (carried from token to token). With an app lock, a refresh
    /// after more than <see cref="ApplicationUser.AppLockMinutes"/> of no use is refused until they confirm it's them.</summary>
    public DateTime ActiveAt { get; set; } = DateTime.UtcNow;
}
