using System.Net;
using System.Text.Json;
using Journal.Services.Email;

namespace Journal.Services;

/// <summary>What the backup container last reported (backup/backup.sh writes it to the shared status folder).</summary>
public record BackupHealth(string State, DateTimeOffset? LastSuccess, string? LastFile, string? LastSize, DateTimeOffset? LastFailure, string? LastError)
{
    /// <summary>Backups aren't reporting here (no status folder): nothing to watch.</summary>
    public const string Unknown = "unknown";
    public const string Ok = "ok";
    /// <summary>The newest attempt failed.</summary>
    public const string Failing = "failing";
    /// <summary>No good backup for over <see cref="BackupMonitor.StaleAfter"/>: the backup container may have stopped.</summary>
    public const string Stale = "stale";

    /// <summary>One alert per problem: the same key means the same problem, already told. Failures (retried hourly
    /// when misconfigured) are one problem until a backup succeeds.</summary>
    public string? ProblemKey => State switch
    {
        Failing => $"failing:{LastSuccess:O}",
        Stale => $"stale:{LastSuccess:O}",
        _ => null,
    };
}

/// <summary>
/// Reads the backup status files and emails the server owner (Backup:AlertEmail, from BACKUP_ALERT_EMAIL) when
/// backups fail or stop, once per problem, and once more when they work again. The emails hold no journal text.
/// </summary>
public class BackupMonitor(IConfiguration config, IEmailSender email, ILogger<BackupMonitor> log)
{
    /// <summary>Daily backups, plus slack for a late catch-up.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(30);

    public string StatusDir => config["Backup:StatusPath"] is { Length: > 0 } p ? p : "/app/backup-status";
    public string? AlertEmail => config["Backup:AlertEmail"] is { Length: > 0 } a ? a.Trim() : null;
    private string StateFile => Path.Combine(config["DataProtection:KeysPath"] is { Length: > 0 } k ? k : Path.GetTempPath(), "backup-alert.txt");
    private string AppName => config["App:Name"] ?? "Journal";

    public BackupHealth Check(DateTimeOffset now)
    {
        if (!Directory.Exists(StatusDir)) return new(BackupHealth.Unknown, null, null, null, null, null);
        var ok = Read(Path.Combine(StatusDir, "last-success.json"));
        var bad = Read(Path.Combine(StatusDir, "last-failure.json"));
        DateTimeOffset? okAt = Time(ok), badAt = Time(bad);
        if (okAt is null && badAt is null) return new(BackupHealth.Unknown, null, null, null, null, null);
        var state = badAt is { } b && (okAt is null || b > okAt) ? BackupHealth.Failing
            : okAt is { } o && now - o > StaleAfter ? BackupHealth.Stale
            : BackupHealth.Ok;
        return new(state, okAt, Text(ok, "file"), Text(ok, "size"), badAt, Text(bad, "error"));
    }

    /// <summary>One pass: alerts about a new problem, or says it's fixed. Returns what it sent, if anything.</summary>
    public async Task<EmailMessage?> RunOnceAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        var health = Check(now);
        if (health.State == BackupHealth.Unknown) return null;
        var told = File.Exists(StateFile) ? (await File.ReadAllTextAsync(StateFile, ct)).Trim() : "";
        var key = health.ProblemKey;
        if (key == (told.Length == 0 ? null : told)) return null;

        EmailMessage? message = null;
        if (key is not null) message = ProblemEmail(health);
        else if (told.Length > 0) message = FixedEmail(health);

        if (message is not null)
        {
            if (AlertEmail is null || !email.IsConfigured)
            {
                if (key is not null) log.LogError("Backups need attention ({State}): {Error}. Set BACKUP_ALERT_EMAIL and SMTP to be emailed about this.", health.State, health.LastError);
            }
            else
            {
                await email.SendAsync(message with { To = AlertEmail }, ct);
            }
        }
        await File.WriteAllTextAsync(StateFile, key ?? "", ct);
        return message;
    }

    private EmailMessage ProblemEmail(BackupHealth h)
    {
        var last = h.LastSuccess is { } s ? $"The last good backup was on {s:yyyy-MM-dd HH:mm} ({s:zzz})." : "There is no good backup yet.";
        var (subject, what) = h.State == BackupHealth.Failing
            ? ($"{AppName}: the backup failed", $"The backup at {h.LastFailure:yyyy-MM-dd HH:mm} failed: {h.LastError ?? "no reason given"}")
            : ($"{AppName}: no backup for over a day", "No backup has finished for over a day. The backup container may have stopped.");
        var text = $"""
            {what}

            {last}

            Check it with: docker compose logs db-backup
            Take one now with: docker compose exec db-backup backup-now

            You're getting this because BACKUP_ALERT_EMAIL is set on the {AppName} server. You'll get one more email when backups work again.
            """;
        return new EmailMessage("", subject, text, Html(text));
    }

    private EmailMessage FixedEmail(BackupHealth h)
    {
        var text = $"""
            Backups are working again. The newest good backup is {h.LastFile} ({h.LastSize}), made {h.LastSuccess:yyyy-MM-dd HH:mm}.

            You're getting this because BACKUP_ALERT_EMAIL is set on the {AppName} server.
            """;
        return new EmailMessage("", $"{AppName}: backups are working again", text, Html(text));
    }

    private static string Html(string text) =>
        "<div style=\"font-family:system-ui,sans-serif;line-height:1.5\">" +
        string.Join("", text.Split("\n\n").Select(p => $"<p>{WebUtility.HtmlEncode(p.Trim()).Replace("\n", "<br>")}</p>")) + "</div>";

    private static JsonElement? Read(string path)
    {
        try { return File.Exists(path) ? JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone() : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
    private static string? Text(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static DateTimeOffset? Time(JsonElement? e) => DateTimeOffset.TryParse(Text(e, "at"), out var t) ? t : null;
}

/// <summary>Checks the backups every 30 minutes.</summary>
public class BackupMonitorService(BackupMonitor monitor, ILogger<BackupMonitorService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromMinutes(2), ct);
        while (!ct.IsCancellationRequested)
        {
            try { await monitor.RunOnceAsync(DateTimeOffset.UtcNow, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning(ex, "Backup check failed"); }
            await Task.Delay(TimeSpan.FromMinutes(30), ct);
        }
    }
}
