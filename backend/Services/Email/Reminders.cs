using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Journal.Auth;
using Journal.Data;
using Journal.Models;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Email;

/// <summary>
/// Writing reminders: an email at the hour a person chose (in their time zone)
/// when they haven't written anything for yesterday. Off unless they add and
/// verify an address and turn reminders on. Emails never contain journal text.
/// </summary>
public class Reminders(AppDbContext db, EncryptionService encryption, IEmailSender email, IConfiguration config, ILogger<Reminders> log)
{
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(30);
    public const int DefaultHour = 9;

    public string AppName => config["App:Name"] ?? "Journal";

    /// <summary>Where links in emails point: App:Url, else the first passkey origin.</summary>
    public string AppUrl
    {
        get
        {
            var url = config["App:Url"];
            if (string.IsNullOrWhiteSpace(url))
                url = (config["Passkeys:Origins"] ?? config["Fido2:Origin"] ?? "http://localhost:3000")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
            return url.TrimEnd('/');
        }
    }

    public string? EmailOf(ApplicationUser u) =>
        u.ReminderEmailEncrypted is null ? null : encryption.Open(u.EncryptedDataKey).Decrypt(u.ReminderEmailEncrypted, Purpose.ReminderEmail);

    /// <summary>Unsubscribe links are signed for this user and this address, so they stop working when the address changes.</summary>
    public string UnsubscribeToken(string userId, string address) =>
        encryption.ServerMac("reminder-unsubscribe", userId + "\n" + address.ToLowerInvariant());

    public bool CheckUnsubscribeToken(string userId, string address, string? token) =>
        token is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(token), Encoding.ASCII.GetBytes(UnsubscribeToken(userId, address)));

    public string UnsubscribeApiUrl(string userId, string address) =>
        $"{AppUrl}/api/reminders/unsubscribe?u={Uri.EscapeDataString(userId)}&t={UnsubscribeToken(userId, address)}";

    public string UnsubscribePageUrl(string userId, string address) =>
        $"{AppUrl}/reminders/off?u={Uri.EscapeDataString(userId)}&t={UnsubscribeToken(userId, address)}";

    public static DateTime LocalNow(DateTime utcNow, string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return utcNow;
        try { return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(timeZoneId)); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return utcNow; }
    }

    public EmailMessage ReminderEmail(ApplicationUser u, string address, DateOnly day)
    {
        var dayText = day.ToString("dddd, MMMM d", CultureInfo.GetCultureInfo("en-US"));
        var write = $"{AppUrl}/day/{day:yyyy-MM-dd}?edit=1";
        var off = UnsubscribePageUrl(u.Id, address);
        var settings = $"{AppUrl}/settings/reminders";
        var text = $"""
            You haven't written in your journal for {dayText} yet.

            Write about it now: {write}

            You're getting this because you turned on reminders in {AppName}.
            Change the time or turn them off in Settings: {settings}
            Turn reminders off: {off}
            """;
        var html = Layout($"""
            <p style="font-size:17px;margin:0 0 16px">You haven't written in your journal for <strong>{WebUtility.HtmlEncode(dayText)}</strong> yet.</p>
            <p style="margin:0 0 24px"><a href="{WebUtility.HtmlEncode(write)}" style="display:inline-block;background:#4f46e5;color:#fff;text-decoration:none;padding:10px 18px;border-radius:8px;font-weight:600">Write about {WebUtility.HtmlEncode(day.ToString("dddd", CultureInfo.GetCultureInfo("en-US")))}</a></p>
            """,
            $"""You're getting this because you turned on reminders in {WebUtility.HtmlEncode(AppName)}. <a href="{WebUtility.HtmlEncode(settings)}" style="color:#6b7280">Change the time</a> or <a href="{WebUtility.HtmlEncode(off)}" style="color:#6b7280">turn reminders off</a>.""");
        return new EmailMessage(address, $"A reminder to write about {dayText}", text, html, UnsubscribeApiUrl(u.Id, address));
    }

    public EmailMessage CodeEmail(string address, string code) => new(address,
        $"{code} is your {AppName} confirmation code",
        $"""
            Your code to confirm this address for {AppName} reminders is:

            {code}

            It expires in 30 minutes. If you didn't ask for this, ignore this email and nothing will be sent to you.
            """,
        Layout($"""
            <p style="margin:0 0 12px">Your code to confirm this address for {WebUtility.HtmlEncode(AppName)} reminders is:</p>
            <p style="font-size:28px;font-weight:700;letter-spacing:4px;margin:0 0 16px">{code}</p>
            <p style="margin:0">It expires in 30 minutes.</p>
            """, "If you didn't ask for this, ignore this email and nothing will be sent to you."));

    public EmailMessage TestEmail(ApplicationUser u, string address) => new(address,
        $"Test email from {AppName}",
        $"Email reminders from {AppName} reach you. You'll get one at {HourText(u.ReminderHour)} when you haven't written about the day before.\n\nSettings: {AppUrl}/settings/reminders",
        Layout($"<p style=\"margin:0\">Email reminders from {WebUtility.HtmlEncode(AppName)} reach you. You'll get one at {HourText(u.ReminderHour)} when you haven't written about the day before.</p>",
            $"<a href=\"{WebUtility.HtmlEncode(AppUrl)}/settings/reminders\" style=\"color:#6b7280\">Reminder settings</a>"),
        UnsubscribeApiUrl(u.Id, address));

    public static string HourText(int hour) =>
        new DateTime(2000, 1, 1, hour, 0, 0).ToString("h tt", CultureInfo.GetCultureInfo("en-US")).ToLowerInvariant();

    private string Layout(string body, string footer) => $"""
        <!doctype html><html><body style="margin:0;padding:24px;background:#f5f5f4;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;color:#1c1917">
        <div style="max-width:520px;margin:0 auto;background:#fff;border-radius:12px;padding:24px">
        <p style="margin:0 0 16px;font-weight:700;color:#4f46e5">{WebUtility.HtmlEncode(AppName)}</p>
        {body}
        </div>
        <p style="max-width:520px;margin:16px auto 0;font-size:12px;color:#6b7280">{footer}</p>
        </body></html>
        """;

    /// <summary>
    /// One pass: emails everyone whose reminder hour has come and who hasn't
    /// written about yesterday. Each person's yesterday is checked once; a
    /// failed send is retried after 30 minutes (until their day moves on).
    /// </summary>
    public async Task<int> RunOnceAsync(DateTime utcNow, CancellationToken ct = default)
    {
        if (!email.IsConfigured) return 0;
        var candidates = await db.Users
            .Where(u => u.ReminderEnabled && u.ReminderEmailVerified && u.ReminderEmailEncrypted != null)
            .ToListAsync(ct);
        var sent = 0;
        foreach (var u in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var local = LocalNow(utcNow, u.TimeZoneId);
            var yesterday = DateOnly.FromDateTime(local).AddDays(-1);
            if (u.ReminderCheckedFor is DateOnly done && done >= yesterday) continue;
            if (local.Hour < u.ReminderHour) continue;
            if (u.ReminderError is not null && u.ReminderAttemptAt is DateTime tried && utcNow - tried < RetryAfter) continue;

            // Not for days before the account existed.
            var createdLocal = DateOnly.FromDateTime(LocalNow(u.CreatedAt, u.TimeZoneId));
            var written = await db.Entries.AnyAsync(e => e.UserId == u.Id && e.Precision == DatePrecision.Day && e.EntryDate == yesterday && e.ContentEncrypted != "", ct);
            if (written || createdLocal > yesterday)
            {
                u.ReminderCheckedFor = yesterday;
                await db.SaveChangesAsync(ct);
                continue;
            }
            try
            {
                var address = EmailOf(u)!;
                await email.SendAsync(ReminderEmail(u, address, yesterday), ct);
                u.ReminderCheckedFor = yesterday;
                u.ReminderLastSentAt = utcNow;
                u.ReminderError = null;
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Reminder email failed for user {UserId}", u.Id);
                u.ReminderError = "The last reminder couldn't be sent. The server's email settings may need checking.";
            }
            u.ReminderAttemptAt = utcNow;
            await db.SaveChangesAsync(ct);
        }
        return sent;
    }
}

/// <summary>Runs <see cref="Reminders"/> every few minutes while email is configured.</summary>
public class ReminderService(IServiceScopeFactory scopes, IEmailSender email, ILogger<ReminderService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!email.IsConfigured) { log.LogInformation("Email (SMTP) is not configured; writing reminders are off."); return; }
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<Reminders>().RunOnceAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Reminder pass failed"); }
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        }
    }
}
