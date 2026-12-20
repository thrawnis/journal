namespace Journal.Models;

/// <summary>
/// A single sign-on account (OpenID Connect, e.g. Authelia) linked to a journal account, so signing in there signs in
/// here. Found by the provider's issuer and its subject (the account's opaque, unchanging id there, not anything the
/// person wrote); the name shown in Settings is encrypted with the account's key.
/// </summary>
public class SsoLogin
{
    public int Id { get; set; }
    public required string UserId { get; set; }
    public required string Issuer { get; set; }
    public required string Subject { get; set; }
    /// <summary>"alice" / "alice@example.com", as the provider gave it (Purpose.SsoName), for Settings only.</summary>
    public string? NameEncrypted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
}
