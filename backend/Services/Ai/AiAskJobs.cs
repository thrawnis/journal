using System.Collections.Concurrent;
using Journal.Data;
using Microsoft.EntityFrameworkCore;

namespace Journal.Services.Ai;

/// <summary>
/// Ask runs in the background: reading a whole year with a local model can take minutes, longer than a request
/// should be held open. One question at a time per person; the answer is kept in memory only, for the person who
/// asked, until the page collects it (or 30 minutes pass).
/// </summary>
public class AiAskJobs(IServiceScopeFactory scopes, BusyTracker busy, ILogger<AiAskJobs> log)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);

    public class Job
    {
        public Guid Id { get; } = Guid.NewGuid();
        public required string UserId { get; init; }
        public DateTime StartedAt { get; } = DateTime.UtcNow;
        public CancellationTokenSource Cancel { get; } = new();
        public volatile AskProgress Progress = new("Starting");
        public AskResponse? Result { get; set; }
        public string? Error { get; set; }
        public Task? Task { get; set; }
        public bool Finished => Result is not null || Error is not null;
    }

    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();

    /// <param name="hiddenJournalIds">The private journals the asking request can't see: the answer mustn't either.</param>
    public Job Start(string userId, AskRequest request, int[] hiddenJournalIds)
    {
        Sweep();
        RemoveAllFor(userId);   // one at a time
        var job = new Job { UserId = userId };
        _jobs[job.Id] = job;
        job.Task = Task.Run(async () =>
        {
            using var _ = busy.Ai();
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                db.HiddenJournalIds = hiddenJournalIds;
                var user = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, job.Cancel.Token);
                var ask = scope.ServiceProvider.GetRequiredService<AiAskService>();
                job.Result = await ask.AskAsync(user, request, p => job.Progress = p, job.Cancel.Token);
            }
            catch (OperationCanceledException) { job.Error = "Stopped."; }
            catch (Exception ex) when (ex is AiUnavailableException or ArgumentException) { job.Error = ex.Message; }
            catch (Exception ex)
            {
                log.LogError(ex, "Ask failed");
                job.Error = "Something went wrong while the AI read your journal.";
            }
        });
        return job;
    }

    /// <summary>The person's own job, or null (someone else's id reads as not found).</summary>
    public Job? Get(string userId, Guid id)
    {
        Sweep();
        return _jobs.TryGetValue(id, out var j) && j.UserId == userId ? j : null;
    }

    public void Remove(Job job)
    {
        if (_jobs.TryRemove(job.Id, out _)) job.Cancel.Cancel();
    }

    /// <summary>Stops and forgets a person's questions (AI or Ask turned off, account deleted).</summary>
    public void RemoveAllFor(string userId)
    {
        foreach (var j in _jobs.Values.Where(j => j.UserId == userId)) Remove(j);
    }

    private void Sweep()
    {
        var cutoff = DateTime.UtcNow - KeepFor;
        foreach (var j in _jobs.Values.Where(j => j.StartedAt < cutoff)) Remove(j);
    }
}
