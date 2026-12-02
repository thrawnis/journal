using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// A short-lived, single-use proof that the signed-in user just re-confirmed
/// their identity (password, authenticator code or passkey). Required before
/// sensitive changes: passkeys, authenticator, recovery codes, export, account deletion.
/// Only the token's hash is stored.
/// </summary>
public class ReauthToken
{
    public int Id { get; set; }
    [Required] public string UserId { get; set; } = null!;
    [Required, MaxLength(64)] public string TokenHash { get; set; } = null!;
    public DateTime ExpiresAt { get; set; }
    public bool IsUsed { get; set; }
}
