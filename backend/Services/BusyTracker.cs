namespace Journal.Services;

/// <summary>
/// Counts work that a restart would cut off part-way (imports, AI runs).
/// rebuild.sh asks GET /api/system/busy before restarting the app.
/// </summary>
public class BusyTracker
{
    private int _imports, _ai;
    public bool ImportRunning => Volatile.Read(ref _imports) > 0;
    public bool AiRunning => Volatile.Read(ref _ai) > 0;

    public IDisposable Import() { Interlocked.Increment(ref _imports); return new Release(() => Interlocked.Decrement(ref _imports)); }
    public IDisposable Ai() { Interlocked.Increment(ref _ai); return new Release(() => Interlocked.Decrement(ref _ai)); }

    private sealed class Release(Action a) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) a(); }
    }
}
