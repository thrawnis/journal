using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>
/// Private journals shown on one sign-in (a refresh-token family, named in the access token's <c>sfm</c> claim)
/// after the person confirmed it's them. It lasts while they keep using the app (<see cref="Services.PrivateJournals.Idle"/>),
/// until they hide them again or sign out.
/// </summary>
public class PrivateUnlock
{
    public int Id { get; set; }
    [Required] public string UserId { get; set; } = null!;
    [Required, MaxLength(64)] public string FamilyId { get; set; } = null!;
    public DateTime ExpiresAt { get; set; }
}
