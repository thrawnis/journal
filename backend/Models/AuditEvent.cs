using System.ComponentModel.DataAnnotations;

namespace Journal.Models;

/// <summary>Security events (sign-ins, factor changes, exports…), shown to the user as "Recent activity". Never holds journal content.</summary>
public class AuditEvent
{
    public long Id { get; set; }
    [MaxLength(450)] public string? UserId { get; set; }
    [Required, MaxLength(60)] public string Event { get; set; } = null!;
    [MaxLength(300)] public string? Detail { get; set; }
    [MaxLength(64)] public string? Ip { get; set; }
    [MaxLength(120)] public string? Device { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}
