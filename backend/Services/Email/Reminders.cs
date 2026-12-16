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
/// Writing reminders: an email at the time a person chose (in their time zone)
/// when they haven't written anything for yesterday (or, if they prefer, for today so far), and for journals they haven't
/// written in for the days they chose. Off unless they add and verify an address and
/// turn reminders on. Emails never contain journal text (journal names, but never a private journal's).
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

    /// <param name="today">Whether <paramref name="day"/> is the person's today (a same-day reminder).</param>
    public EmailMessage ReminderEmail(ApplicationUser u, string address, DateOnly day, bool today = false)
    {
        var dayText = day.ToString("dddd, MMMM d", CultureInfo.GetCultureInfo("en-US"));
        if (today) return TodayEmail(u, address, day, dayText);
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

    private EmailMessage TodayEmail(ApplicationUser u, string address, DateOnly day, string dayText)
    {
        var write = $"{AppUrl}/day/{day:yyyy-MM-dd}?edit=1";
        var off = UnsubscribePageUrl(u.Id, address);
        var settings = $"{AppUrl}/settings/reminders";
        var text = $"""
            You haven't written in your journal today ({dayText}) yet.

            Write about today: {write}

            You're getting this because you turned on reminders in {AppName}.
            Change the time or turn them off in Settings: {settings}
            Turn reminders off: {off}
            """;
        var html = Layout($"""
            <p style="font-size:17px;margin:0 0 16px">You haven't written in your journal today (<strong>{WebUtility.HtmlEncode(dayText)}</strong>) yet.</p>
            <p style="margin:0 0 24px"><a href="{WebUtility.HtmlEncode(write)}" style="display:inline-block;background:#4f46e5;color:#fff;text-decoration:none;padding:10px 18px;border-radius:8px;font-weight:600">Write about today</a></p>
            """,
            $"""You're getting this because you turned on reminders in {WebUtility.HtmlEncode(AppName)}. <a href="{WebUtility.HtmlEncode(settings)}" style="color:#6b7280">Change the time</a> or <a href="{WebUtility.HtmlEncode(off)}" style="color:#6b7280">turn reminders off</a>.""");
        return new EmailMessage(address, "A reminder to write about today", text, html, UnsubscribeApiUrl(u.Id, address));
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

    private static string WhenText(ApplicationUser u) => u.ReminderSameDay ? "when you haven't written that day yet" : "when you haven't written about the day before";

    public EmailMessage TestEmail(ApplicationUser u, string address) => new(address,
        $"Test email from {AppName}",
        $"Email reminders from {AppName} reach you. You'll get one at {TimeText(u.ReminderHour, u.ReminderMinute)} {WhenText(u)}.\n\nSettings: {AppUrl}/settings/reminders",
        Layout($"<p style=\"margin:0\">Email reminders from {WebUtility.HtmlEncode(AppName)} reach you. You'll get one at {TimeText(u.ReminderHour, u.ReminderMinute)} {WhenText(u)}.</p>",
            $"<a href=\"{WebUtility.HtmlEncode(AppUrl)}/settings/reminders\" style=\"color:#6b7280\">Reminder settings</a>"),
        UnsubscribeApiUrl(u.Id, address));

    /// <summary>"9 am", "9:30 pm".</summary>
    public static string TimeText(int hour, int minute = 0) =>
        new DateTime(2000, 1, 1, hour, minute, 0).ToString(minute == 0 ? "h tt" : "h:mm tt", CultureInfo.GetCultureInfo("en-US")).ToLowerInvariant();

    private string Layout(string body, string footer) => $"""
        <!doctype html><html><body style="margin:0;padding:24px;background:#f5f5f4;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;color:#1c1917">
        <div style="max-width:520px;margin:0 auto;background:#fff;border-radius:12px;padding:24px">
        <p style="margin:0 0 16px;font-weight:700;color:#4f46e5">{WebUtility.HtmlEncode(AppName)}</p>
        {body}
        </div>
        <p style="max-width:520px;margin:16px auto 0;font-size:12px;color:#6b7280">{footer}</p>
        </body></html>
        """;

    /// <summary>A journal that's due a reminder: its name (null for a private journal, never named in email) and the days since it was last written in.</summary>
    public record DueJournal(int Id, string? Name, int Days);

    public EmailMessage JournalReminderEmail(ApplicationUser u, string address, IReadOnlyList<DueJournal> due)
    {
        static string Label(DueJournal j) => j.Name is null ? "a private journal" : $"your {j.Name} journal";
        var off = UnsubscribePageUrl(u.Id, address);
        var settings = $"{AppUrl}/settings/journals";
        var lines = due.Select(j => (text: $"It's been {j.Days} days since you wrote in {Label(j)}.", link: $"{AppUrl}/?journal={j.Id}")).ToList();
        var text = string.Join("\n\n", lines.Select(l => $"{l.text}\nWrite in it: {l.link}")) + $"""


            You're getting this because you turned on reminders for {(due.Count == 1 ? "this journal" : "these journals")} in {AppName}.
            Change them in Settings: {settings}
            Turn reminders off: {off}
            """;
        var html = Layout(string.Concat(lines.Select(l => $"""
            <p style="font-size:17px;margin:0 0 12px">{WebUtility.HtmlEncode(l.text)}</p>
            <p style="margin:0 0 24px"><a href="{WebUtility.HtmlEncode(l.link)}" style="display:inline-block;background:#4f46e5;color:#fff;text-decoration:none;padding:10px 18px;border-radius:8px;font-weight:600">Write in it</a></p>
            """)),
            $"""You're getting this because you turned on journal reminders in {WebUtility.HtmlEncode(AppName)}. <a href="{WebUtility.HtmlEncode(settings)}" style="color:#6b7280">Change them</a> or <a href="{WebUtility.HtmlEncode(off)}" style="color:#6b7280">turn reminders off</a>.""");
        var subject = due.Count == 1 ? $"A reminder to write in {Label(due[0])}" : $"A reminder to write in {due.Count} of your journals";
        return new EmailMessage(address, subject, text, html, UnsubscribeApiUrl(u.Id, address));
    }

    /// <summary>
    /// The person's journals with a reminder that are due one today: nothing written in them (an entry made or changed)
    /// for at least their number of days since the reminder was set, and no reminder for them in that many days.
    /// </summary>
    public async Task<List<DueJournal>> DueJournalsAsync(ApplicationUser u, DateOnly today, CancellationToken ct = default)
    {
        var journals = await db.Tags.Where(t => t.UserId == u.Id && t.Kind == TagKind.Journal && t.ReminderDays != null).ToListAsync(ct);
        var due = new List<DueJournal>();
        if (journals.Count == 0) return due;
        var key = encryption.Open(u.EncryptedDataKey);
        foreach (var j in journals)
        {
            var every = j.ReminderDays!.Value;
            if (j.ReminderSentOn is { } sent && today.DayNumber - sent.DayNumber < every) continue;
            var lastUtc = await db.EntryTags.Where(et => et.TagId == j.Id && et.Entry.UserId == u.Id).MaxAsync(et => (DateTime?)et.Entry.UpdatedAt, ct);
            var since = j.ReminderSince ?? today;
            if (lastUtc is { } l && DateOnly.FromDateTime(LocalNow(l, u.TimeZoneId)) is var last && last > since) since = last;
            var days = today.DayNumber - since.DayNumber;
            if (days >= every) due.Add(new DueJournal(j.Id, j.Private ? null : key.Decrypt(j.NameEncrypted, Purpose.TagName), days));
        }
        return due;
    }

    /// <summary>
    /// One pass: at the time each person chose (to the minute), emails those who haven't written about yesterday, or about
    /// today so far if they chose same-day reminders (if they want the daily reminder at all), and those with journals that
    /// haven't been written in for the days they chose. Each day is checked once; a failed send is retried after 30 minutes.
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
            var today = DateOnly.FromDateTime(local);
            // The day the daily reminder is about: yesterday, or today for same-day reminders.
            var day = u.ReminderSameDay ? today : today.AddDays(-1);
            if (local.TimeOfDay < new TimeSpan(u.ReminderHour, u.ReminderMinute, 0)) continue;
            if (u.ReminderError is not null && u.ReminderAttemptAt is DateTime tried && utcNow - tried < RetryAfter) continue;
            var attempted = false;
            var failed = false;

            async Task Send(EmailMessage message, Action done)
            {
                attempted = true;
                try
                {
                    await email.SendAsync(message, ct);
                    done();
                    u.ReminderLastSentAt = utcNow;
                    sent++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    log.LogWarning(ex, "Reminder email failed for user {UserId}", u.Id);
                    failed = true;
                }
            }

            // The daily reminder (switching from same-day to next-day leaves today handled, so it isn't asked about twice).
            if (u.ReminderDaily && !(u.ReminderCheckedFor is DateOnly done && done >= day))
            {
                // Not for days before the account existed.
                var createdLocal = DateOnly.FromDateTime(LocalNow(u.CreatedAt, u.TimeZoneId));
                var written = await db.Entries.AnyAsync(e => e.UserId == u.Id && e.Precision == DatePrecision.Day && e.EntryDate == day && e.ContentEncrypted != "", ct);
                if (written || createdLocal > day) u.ReminderCheckedFor = day;
                else await Send(ReminderEmail(u, EmailOf(u)!, day, today: u.ReminderSameDay), () => u.ReminderCheckedFor = day);
            }

            // Journals not written in for a while.
            if (!failed)
            {
                var due = await DueJournalsAsync(u, today, ct);
                if (due.Count > 0)
                    await Send(JournalReminderEmail(u, EmailOf(u)!, due), () =>
                    {
                        var ids = due.Select(d => d.Id).ToHashSet();
                        foreach (var t in db.Tags.Local.Where(t => ids.Contains(t.Id))) t.ReminderSentOn = today;
                    });
            }

            if (attempted)
            {
                u.ReminderAttemptAt = utcNow;
                u.ReminderError = failed ? "The last reminder couldn't be sent. The server's email settings may need checking." : null;
            }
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
