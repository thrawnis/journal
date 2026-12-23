namespace Journal.Models;

/// <summary>A server-wide setting changed from the admin page (overrides configuration). Never user content.</summary>
public class ServerSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
