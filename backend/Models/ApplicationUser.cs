using Microsoft.AspNetCore.Identity;

namespace Journal.Models;

/// <summary>
/// A journal account. Signs in with a username (no email needed: nothing about
/// the person is collected beyond what they write). A second factor is always
/// required: a passkey and/or an authenticator app (TOTP).
/// </summary>
public class ApplicationUser : IdentityUser
{
    /// <summary>True when the user has at least one second factor (passkey and/or TOTP).</summary>
    public bool MfaEnrolled { get; set; }
    /// <summary>The authenticator app (TOTP) is set up.</summary>
    public bool TotpEnrolled { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>This account's data encryption key (AES-256), wrapped with the server master key.</summary>
    public string EncryptedDataKey { get; set; } = string.Empty;

    /// <summary>IANA time zone from the browser at sign-up; used for server-side "today" (AI scheduling).</summary>
    public string? TimeZoneId { get; set; }

    // ── Preferences (not sensitive) ──
    /// <summary>system | light | dark</summary>
    public string Theme { get; set; } = "system";
    /// <summary>Editor/reading text size: small | medium | large | xlarge</summary>
    public string FontSize { get; set; } = "medium";
    /// <summary>First day shown in date pickers: 0 = Sunday, 1 = Monday.</summary>
    public int WeekStartsOn { get; set; } = 0;

    // ── AI (off until the user turns it on; the AI server is set in .env) ──
    public bool AiEnabled { get; set; }
    public bool AiAutoSummary { get; set; } = true;
    public bool AiAutoTags { get; set; } = true;
    /// <summary>Let AI search and "ask your journal" read entries.</summary>
    public bool AiSearch { get; set; } = true;

    public ICollection<RefreshToken> RefreshTokens { get; set; } = [];
    public ICollection<UserPasskeyCredential> PasskeyCredentials { get; set; } = [];
}
