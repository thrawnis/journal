using System.Collections.Concurrent;

namespace Journal.Services.Ai;

/// <summary>
/// AI import runs in the background (a long document takes a while), one at a
/// time per person. The result is kept in memory only, for the person who
/// started it, until they collect it (or 30 minutes pass); nothing is saved
/// to their journal until they review it and import.
/// </summary>
public class AiImportJobs(IAiClient ai, BusyTracker busy, ILogger<AiImportJobs> log)
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);

    public class Job
    {
        public Guid Id { get; } = Guid.NewGuid();
        public required string UserId { get; init; }
        public DateTime StartedAt { get; } = DateTime.UtcNow;
        public CancellationTokenSource Cancel { get; } = new();
        public volatile int Done;
        public volatile int Total;
        public AiStructureResult? Result { get; set; }
        public string? Error { get; set; }
        public Task? Task { get; set; }
        public bool Finished => Result is not null || Error is not null;
    }

    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();

    public Job Start(string userId, string markdown, int? year)
    {
        Sweep();
        foreach (var old in _jobs.Values.Where(j => j.UserId == userId)) Remove(old);   // one at a time
        var job = new Job { UserId = userId };
        _jobs[job.Id] = job;
        job.Task = Task.Run(async () =>
        {
            using var _ = busy.Ai();
            try
            {
                job.Result = await AiImportStructurer.StructureAsync(ai, markdown, year, (d, t) => { job.Done = d; job.Total = t; }, job.Cancel.Token);
            }
            catch (OperationCanceledException) { job.Error = "Stopped."; }
            catch (Exception ex) when (ex is AiUnavailableException or Formats.ImportFormatException)
            {
                job.Error = ex.Message;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "AI import failed");
                job.Error = "Something went wrong while the AI read the document.";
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

    /// <summary>Forgets everything a person's jobs hold (sign-out, account deletion).</summary>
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
