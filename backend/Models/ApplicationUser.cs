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
    /// <summary>How wide pages may grow on large screens: normal, wide, wider or full.</summary>
    public string PageWidth { get; set; } = "normal";

    /// <summary>Show the 1–5 rating on each day (off until the person turns it on).</summary>
    public bool MoodEnabled { get; set; }

    /// <summary>App lock: after this many minutes away, the app asks for a passkey, code or password before showing anything
    /// (without signing out). 0 = off.</summary>
    public int AppLockMinutes { get; set; }

    /// <summary>Writing goal: days a week to write (0 = none, 1–7).</summary>
    public int GoalDaysPerWeek { get; set; }
    /// <summary>Writing goal: words a day (0 = none).</summary>
    public int GoalWordsPerDay { get; set; }

    /// <summary>Offline writing: the drafts public key (SubjectPublicKeyInfo, base64) the person's devices seal drafts with ("" until first asked).</summary>
    public string DraftPublicKey { get; set; } = "";
    /// <summary>Its private key (PKCS#8), encrypted with the user's key (<see cref="Auth.Purpose.DraftKey"/>): only the server opens drafts.</summary>
    public string DraftPrivateKeyEncrypted { get; set; } = "";

    /// <summary>The template offered first on a blank day: an <see cref="EntryTemplate"/> id, or a built-in's name ("gratitude"). Null = none.</summary>
    [System.ComponentModel.DataAnnotations.MaxLength(64)]
    public string? DefaultTemplate { get; set; }

    /// <summary>Saved searches (names and filters, as JSON), encrypted with the user's key (<see cref="Auth.Purpose.SavedSearches"/>).</summary>
    public string? SavedSearchesEncrypted { get; set; }
    /// <summary>First day shown in date pickers: 0 = Sunday, 1 = Monday.</summary>
    public int WeekStartsOn { get; set; } = 0;

    // ── AI (off until the user turns it on; the AI server is set in .env) ──
    public bool AiEnabled { get; set; }
    public bool AiAutoSummary { get; set; } = true;
    public bool AiAutoTags { get; set; } = true;
    /// <summary>Let AI search and "ask your journal" read entries.</summary>
    public bool AiSearch { get; set; } = true;
    /// <summary>Let the AI suggest passages to blur, on the topics in <see cref="AiBlurTopics"/>.</summary>
    public bool AiBlurSuggest { get; set; } = true;
    /// <summary><see cref="Services.BlurTopics"/> flags.</summary>
    public int AiBlurTopics { get; set; } = (int)Journal.Services.BlurTopics.All;

    // ── Writing reminders by email (off until the user adds and confirms an address; needs SMTP in .env) ──
    /// <summary>Where reminders go, encrypted with the account's key.</summary>
    public string? ReminderEmailEncrypted { get; set; }
    public bool ReminderEmailVerified { get; set; }
    public bool ReminderEnabled { get; set; }
    /// <summary>The daily "you haven't written about yesterday" reminder (journals can have reminders of their own).</summary>
    public bool ReminderDaily { get; set; } = true;
    /// <summary>The daily reminder is about today (sent at the chosen time if today has no entry yet) instead of yesterday.</summary>
    public bool ReminderSameDay { get; set; }
    /// <summary>The journal new entries go in (an id only; a journal tag that isn't private), or null.</summary>
    public int? DefaultJournalId { get; set; }
    /// <summary>Local time (in TimeZoneId) to check yesterday and send reminders: the hour (0–23)…</summary>
    public int ReminderHour { get; set; } = Journal.Services.Email.Reminders.DefaultHour;
    /// <summary>…and the minute (0–59). Reminders go out within a few minutes of it (the check runs every 5 minutes).</summary>
    public int ReminderMinute { get; set; }
    /// <summary>The newest day the daily reminder has handled (reminded, or nothing needed): yesterday, or today with <see cref="ReminderSameDay"/>.</summary>
    public DateOnly? ReminderCheckedFor { get; set; }
    public DateTime? ReminderAttemptAt { get; set; }
    public DateTime? ReminderLastSentAt { get; set; }
    public string? ReminderError { get; set; }
    /// <summary>Confirmation code for the address (hash only), when it was sent and how many wrong tries.</summary>
    public string? ReminderCodeHash { get; set; }
    public DateTime? ReminderCodeSentAt { get; set; }
    public int ReminderCodeAttempts { get; set; }

    public ICollection<RefreshToken> RefreshTokens { get; set; } = [];
    public ICollection<UserPasskeyCredential> PasskeyCredentials { get; set; } = [];
}
