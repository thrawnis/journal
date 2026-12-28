namespace Journal.Services.Ai;

/// <summary>
/// The last requests to the AI server, for the admin page: whether each worked, how long it took and how big it was.
/// Never whose it was, which feature it was for, or any text: problems are the app's own sentences, never what the server
/// said (it can quote the request). Kept in memory only, so a restart clears it.
/// </summary>
public class AiLog
{
    public const int Keep = 200;
    public const string Text = "text", Embedding = "embedding", Speech = "speech";
    public const string Running = "running", Ok = "ok", Failed = "failed", Retried = "retried", Stopped = "stopped";

    /// <param name="Status">The server's HTTP status, when it answered.</param>
    /// <param name="TokensIn">The size of the request, and <paramref name="TokensOut"/> of the reply, when the server says.</param>
    public record Entry(long Id, DateTime At, string Kind, string Model, string State, int Ms, int? Status, int? TokensIn, int? TokensOut, string? Problem);

    private readonly object _lock = new();
    private readonly LinkedList<Entry> _entries = new();
    private readonly DateTime _since = DateTime.UtcNow;
    private long _next;
    private int _ok, _failed;

    public Request Begin(string kind, string? model)
    {
        lock (_lock)
        {
            var node = _entries.AddFirst(new Entry(++_next, DateTime.UtcNow, kind, model ?? "", Running, 0, null, null, null, null));
            if (_entries.Count > Keep) _entries.RemoveLast();
            return new Request(this, node);
        }
    }

    /// <summary>Newest first, with how many worked and failed since the app started.</summary>
    public (DateTime since, int ok, int failed, List<Entry> entries) Read()
    {
        lock (_lock)
            return (_since, _ok, _failed, _entries.Select(e => e.State == Running ? e with { Ms = (int)(DateTime.UtcNow - e.At).TotalMilliseconds } : e).ToList());
    }

    /// <summary>One request, from being sent to its end (only the first end counts).</summary>
    public sealed class Request
    {
        private readonly AiLog _log;
        private readonly LinkedListNode<Entry> _node;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        internal Request(AiLog log, LinkedListNode<Entry> node) { _log = log; _node = node; }

        public int? Status { get; set; }
        public int? TokensIn { get; set; }
        public int? TokensOut { get; set; }

        /// <param name="problem">A sentence of the app's own: never the server's words.</param>
        public void End(string state, string? problem = null)
        {
            lock (_log._lock)
            {
                if (_node.Value.State != Running) return;
                _node.Value = _node.Value with { State = state, Ms = (int)_clock.ElapsedMilliseconds, Status = Status, TokensIn = TokensIn, TokensOut = TokensOut, Problem = problem };
                if (state == Ok) _log._ok++;
                else if (state == Failed) _log._failed++;
            }
        }

        public void Fail(Exception ex, CancellationToken ct)
        {
            if (ex is OperationCanceledException && ct.IsCancellationRequested) End(Stopped);
            else if (ex is AiUnavailableException { ForLog: { } said }) End(Failed, said);
            else End(Failed, "The reply wasn't understood.");
        }
    }
}
