using Journal.Services;
using Journal.Services.Email;
using Journal.Tests.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Journal.Tests.Unit;

/// <summary>Backup alerts: the server owner hears once when backups fail or stop, and once when they're back.</summary>
public sealed class BackupMonitorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("backup-monitor").FullName;
    private string Status => Path.Combine(_root, "status");
    private readonly FakeEmail _email = new();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    public void Dispose() => Directory.Delete(_root, true);

    private BackupMonitor Monitor(string? alertTo = "owner@example.com") => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Backup:StatusPath"] = Status, ["Backup:AlertEmail"] = alertTo, ["DataProtection:KeysPath"] = _root, ["App:Name"] = "Journal",
    }).Build(), _email, NullLogger<BackupMonitor>.Instance);

    private void Succeeded(DateTimeOffset at) => File.WriteAllText(Path.Combine(Status, "last-success.json"),
        $$"""{"file":"journal-{{at:yyyy-MM-dd_HHmm}}.dump.gpg","at":"{{at:yyyy-MM-ddTHH:mm:sszzz}}","size":"12M"}""");
    private void Failed(DateTimeOffset at, string error) => File.WriteAllText(Path.Combine(Status, "last-failure.json"),
        $$"""{"at":"{{at:yyyy-MM-ddTHH:mm:sszzz}}","error":"{{error}}"}""");

    [Fact]
    public async Task StaysQuietWhenBackupsDontReportHere()
    {
        Assert.Equal(BackupHealth.Unknown, Monitor().Check(Now).State);
        Directory.CreateDirectory(Status);
        Assert.Equal(BackupHealth.Unknown, Monitor().Check(Now).State);
        Assert.Null(await Monitor().RunOnceAsync(Now));
    }

    [Fact]
    public async Task OkWhileTheLastBackupIsRecentAndGood()
    {
        Directory.CreateDirectory(Status);
        Failed(Now.AddDays(-3), "pg_dump failed");
        Succeeded(Now.AddHours(-10));
        var h = Monitor().Check(Now);
        Assert.Equal(BackupHealth.Ok, h.State);
        Assert.Equal("12M", h.LastSize);
        Assert.Null(await Monitor().RunOnceAsync(Now));
        Assert.Empty(_email.To("owner@example.com"));
    }

    [Fact]
    public async Task AFailureIsToldOnceThenTheFixIsToldOnce()
    {
        Directory.CreateDirectory(Status);
        Succeeded(Now.AddDays(-1));
        Failed(Now.AddHours(-1), "The backup could not be verified; the previous backups are kept.");
        var m = Monitor();
        Assert.Equal(BackupHealth.Failing, m.Check(Now).State);
        await m.RunOnceAsync(Now);
        await m.RunOnceAsync(Now.AddMinutes(30));
        await Monitor().RunOnceAsync(Now.AddHours(1));   // after a restart too
        var sent = Assert.Single(_email.To("owner@example.com"));
        Assert.Equal("Journal: the backup failed", sent.Subject);
        Assert.Contains("could not be verified", sent.Text);
        Assert.Contains("The last good backup was on", sent.Text);

        // Failing again (say, hourly while misconfigured) is the same problem until a backup works.
        Failed(Now.AddHours(2), "pg_dump failed; the previous backups are kept.");
        await m.RunOnceAsync(Now.AddHours(2));
        Assert.Single(_email.To("owner@example.com"));

        Succeeded(Now.AddDays(2));
        await m.RunOnceAsync(Now.AddDays(2));
        await m.RunOnceAsync(Now.AddDays(2).AddHours(1));
        Assert.Equal(2, _email.To("owner@example.com").Count);
        Assert.Equal("Journal: backups are working again", _email.To("owner@example.com").Last().Subject);

        // Failing after that good backup is a new problem.
        Failed(Now.AddDays(3), "pg_dump failed; the previous backups are kept.");
        await m.RunOnceAsync(Now.AddDays(3));
        Assert.Equal(3, _email.To("owner@example.com").Count);
    }

    [Fact]
    public async Task NoBackupForOverADayMeansTheyMayHaveStopped()
    {
        Directory.CreateDirectory(Status);
        Succeeded(Now.AddHours(-31));
        Assert.Equal(BackupHealth.Stale, Monitor().Check(Now).State);
        await Monitor().RunOnceAsync(Now);
        Assert.Equal("Journal: no backup for over a day", Assert.Single(_email.To("owner@example.com")).Subject);
    }

    [Fact]
    public async Task WithoutAnAlertAddressNothingIsSentButItIsRemembered()
    {
        Directory.CreateDirectory(Status);
        Failed(Now.AddHours(-1), "pg_dump failed");
        Assert.NotNull(await Monitor(alertTo: null).RunOnceAsync(Now));
        Assert.Null(await Monitor(alertTo: null).RunOnceAsync(Now));
        Assert.Empty(_email.To("owner@example.com"));
    }

    [Fact]
    public void BadFilesAreIgnored()
    {
        Directory.CreateDirectory(Status);
        File.WriteAllText(Path.Combine(Status, "last-failure.json"), "{not json");
        Succeeded(Now.AddHours(-1));
        Assert.Equal(BackupHealth.Ok, Monitor().Check(Now).State);
    }
}
