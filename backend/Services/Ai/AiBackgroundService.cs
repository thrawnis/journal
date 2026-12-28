using Journal.Data;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// Keeps summaries, AI tags and embeddings up to date for users who turned
/// AI on. An entry is processed once its text has been left alone for a
/// couple of minutes (so autosave doesn't trigger a call per keystroke);
/// a failure is retried after 30 minutes.
/// </summary>
public class AiBackgroundService(IServiceScopeFactory scopes, IAiClient ai, BusyTracker busy, ILogger<AiBackgroundService> log) : BackgroundService
{
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2), RetryAfter = TimeSpan.FromMinutes(30);
    private const int BatchSize = 25;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!ai.IsConfigured) { log.LogInformation("AI is not configured; background AI processing is off."); return; }
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var didWork = false;
            try { didWork = await RunOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "Background AI pass failed"); }
            await Task.Delay(didWork ? TimeSpan.FromSeconds(5) : TimeSpan.FromSeconds(60), stoppingToken);
        }
    }

    public async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        var settled = now - Settle;
        var retry = now - RetryAfter;
        var embeddings = ai.EmbeddingsConfigured;
        var work = await db.Entries.AsNoTracking()
            .Where(e => e.User.AiEnabled && (e.User.AiAutoSummary || e.User.AiAutoTags || e.User.AiBlurSuggest || (e.User.AiSearch && embeddings)))
            .Where(e => e.UpdatedAt < settled)
            .Where(e => e.Ai == null || e.Ai.ProcessedHash == null || e.Ai.ProcessedHash != e.ContentHash || (e.Ai.Retag && e.User.AiAutoTags)
                        || (embeddings && e.User.AiSearch && e.Ai.EmbeddingEncrypted == null && e.ContentEncrypted != ""))
            .Where(e => e.Ai == null || e.Ai.AttemptAt == null || e.Ai.AttemptAt < retry || e.Ai.AttemptAt < e.UpdatedAt)
            .OrderByDescending(e => e.EntryDate)
            .Select(e => new { e.Id, e.UserId })
            .Take(BatchSize).ToListAsync(ct);
        if (work.Count == 0) return false;

        using var _ = busy.Ai();
        foreach (var item in work)
        {
            ct.ThrowIfCancellationRequested();
            using var itemScope = scopes.CreateScope();
            var sp = itemScope.ServiceProvider;
            var user = await sp.GetRequiredService<AppDbContext>().Users.FirstOrDefaultAsync(u => u.Id == item.UserId, ct);
            if (user is null || !user.AiEnabled) continue;
            await sp.GetRequiredService<AiEntryProcessor>().ProcessAsync(user, item.Id, ct, background: true);
        }
        return true;
    }
}
