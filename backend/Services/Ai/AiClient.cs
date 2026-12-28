using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Journal.Services.Ai;

/// <summary>Server-wide AI settings (.env: AI_BASE_URL, AI_API_KEY, AI_MODEL, AI_EMBEDDING_MODEL).</summary>
public class AiOptions
{
    public string? BaseUrl { get; set; }
    public string? ApiKey { get; set; }
    public string? Model { get; set; }
    public string? EmbeddingModel { get; set; }
    public int TimeoutSeconds { get; set; } = 180;
    /// <summary>Speech to text (voice notes, dictation): an OpenAI-compatible /audio/transcriptions model, on its own server when that's set.</summary>
    public string? TranscribeModel { get; set; }
    public string? TranscribeBaseUrl { get; set; }
    public string? TranscribeApiKey { get; set; }
    /// <summary>
    /// How much journal text one request to the model may carry. 0 = automatic: from the context size the server says
    /// it uses (Ollama: <c>/api/ps</c>, <c>/api/show</c>; llama.cpp: <c>/props</c>), else <see cref="DefaultContextChars"/>.
    /// Ask also halves it on its own when a request turns out too long.
    /// </summary>
    public int MaxContextChars { get; set; }
    public const int DefaultContextChars = 40_000;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Model);
    public bool EmbeddingsConfigured => IsConfigured && !string.IsNullOrWhiteSpace(EmbeddingModel);
}

public record ChatMessage(string Role, string Content);

public class AiUnavailableException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The model said the request was longer than it can take (its context size).</summary>
    /// <summary>What <see cref="AiLog"/> may say about it: a sentence of the app's own, without anything the server sent.</summary>
    public string? ForLog { get; init; }
    public bool TooLong => Message == AiClient.TooLongMessage;
}

public interface IAiClient
{
    bool IsConfigured { get; }
    bool EmbeddingsConfigured { get; }
    string? EmbeddingModel { get; }
    /// <param name="whole">The request must be read whole: fail with <see cref="AiUnavailableException.TooLong"/> rather than
    /// let the server quietly cut it short (Ollama drops the start of a request longer than its context).</param>
    Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, bool json, CancellationToken ct = default, bool whole = false);
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
    /// <summary>How many tokens the model takes in one request, when the server says (Ollama, llama.cpp); otherwise null.</summary>
    Task<int?> ContextTokensAsync(CancellationToken ct = default);
}

/// <summary>Talks to any OpenAI-compatible server (OpenAI, Ollama, LM Studio, vLLM, OpenRouter…).</summary>
public partial class AiClient(IHttpClientFactory http, Microsoft.Extensions.Options.IOptions<AiOptions> options, ILogger<AiClient> log, AiLog requests) : IAiClient
{
    public const string HttpClientName = "ai";
    public const string TooLongMessage = "The text was too long for the AI model.";
    private readonly AiOptions _o = options.Value;

    public bool IsConfigured => _o.IsConfigured;
    public bool EmbeddingsConfigured => _o.EmbeddingsConfigured;
    public string? EmbeddingModel => _o.EmbeddingModel;

    private HttpRequestMessage Request(string path, object body)
    {
        var url = _o.BaseUrl!.TrimEnd('/') + path;
        var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(_o.ApiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.ApiKey);
        return req;
    }

    public async Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, bool json, CancellationToken ct = default, bool whole = false)
    {
        if (!IsConfigured) throw new AiUnavailableException("No AI server is set up on this server.");
        var body = new Dictionary<string, object?>
        {
            ["model"] = _o.Model,
            ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }).ToList(),
            ["temperature"] = 0.3,
            ["stream"] = false,
        };
        if (json) body["response_format"] = new { type = "json_object" };

        var limit = whole ? await ContextTokensAsync(ct) : null;
        var text = await SendAsync(body, limit, ct);
        if (text is null && json)
        {
            // Some servers reject response_format; retry once without it.
            body.Remove("response_format");
            text = await SendAsync(body, limit, ct);
        }
        return StripReasoning(text ?? throw new AiUnavailableException("The AI server returned an error."));
    }

    private static AiUnavailableException Failure(string message, Exception? inner = null, string? forLog = null) => new(message, inner) { ForLog = forLog ?? message };

    private AiUnavailableException Unreachable(Exception ex) =>
        Failure("The AI server couldn't be reached.", ex, ex is TaskCanceledException ? $"No answer within {_o.TimeoutSeconds} seconds." : null);

    /// <summary>An error reply as an exception: the person may see what the server said, the log only what the app made of it.</summary>
    private static AiUnavailableException Refused(int status, string raw, string what = "returned an error") => status is 401 or 403
        ? Failure("The AI server refused the API key.")
        : Failure(Explain(status, raw, what), forLog: KnownReason(status, ServerMessage(raw)) ?? $"The AI server {what} ({status}).");

    private static int? Tokens(JsonNode? reply, string name) => reply?["usage"] is JsonObject u && u[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    /// <summary>Sends one chat request, kept in the AI log. Null: the server didn't take the request as it was (400).</summary>
    private async Task<string?> SendAsync(Dictionary<string, object?> body, int? contextTokens, CancellationToken ct)
    {
        var json = body.ContainsKey("response_format");
        var entry = requests.Begin(AiLog.Text, _o.Model);
        try
        {
            var text = await SendAsync(body, contextTokens, entry, ct);
            if (text is null) entry.End(json ? AiLog.Retried : AiLog.Failed, json ? "The server didn't take the request as it was, so it was sent again without asking for JSON." : "The AI server returned an error (400).");
            else if (StripReasoning(text).Length == 0) entry.End(AiLog.Failed, "The reply was empty.");
            else if (json && ExtractJson(StripReasoning(text)) is null) entry.End(AiLog.Failed, "The model's reply wasn't in the format asked for.");
            else entry.End(AiLog.Ok);
            return text;
        }
        catch (Exception ex) { entry.Fail(ex, ct); throw; }
    }

    private async Task<string?> SendAsync(Dictionary<string, object?> body, int? contextTokens, AiLog.Request entry, CancellationToken ct)
    {
        using var client = http.CreateClient(HttpClientName);
        HttpResponseMessage res;
        try { res = await client.SendAsync(Request("/chat/completions", body), ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw Unreachable(ex);
        }
        using (res)
        {
            entry.Status = (int)res.StatusCode;
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("AI chat failed: {Status} {Body}", (int)res.StatusCode, raw.Length > 300 ? raw[..300] : raw);
                var refused = Refused((int)res.StatusCode, raw);
                if ((int)res.StatusCode == 400 && !refused.TooLong) return null;
                throw refused;
            }
            try
            {
                var node = JsonNode.Parse(raw);
                entry.TokensIn = Tokens(node, "prompt_tokens");
                entry.TokensOut = Tokens(node, "completion_tokens");
                // A prompt that filled the whole context was cut short by the server (Ollama does this without an error).
                if (contextTokens is int limit && entry.TokensIn is int n && Truncated(n, limit))
                    throw Failure(TooLongMessage);
                return node?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw Failure("The AI server's reply wasn't understood.", ex);
            }
        }
    }

    /// <summary>Whether a prompt of this many tokens filled (so was cut to) a context of this size.</summary>
    public static bool Truncated(int promptTokens, int contextTokens) => promptTokens >= contextTokens * 0.97;

    private (DateTime at, int? tokens)? _context;

    public async Task<int?> ContextTokensAsync(CancellationToken ct = default)
    {
        if (!IsConfigured) return null;
        if (_context is { } c && DateTime.UtcNow - c.at < TimeSpan.FromMinutes(10)) return c.tokens;
        int? tokens = null;
        try
        {
            // Ollama and llama.cpp serve these beside /v1. Other servers answer 404, which is fine.
            var root = Regex.Replace(_o.BaseUrl!.TrimEnd('/'), @"/v1$", "");
            using var client = http.CreateClient(HttpClientName);
            async Task<string?> Get(string path, object? post = null)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(post is null ? 5 : 60));
                using var req = new HttpRequestMessage(post is null ? HttpMethod.Get : HttpMethod.Post, root + path);
                if (post is not null) req.Content = new StringContent(JsonSerializer.Serialize(post), Encoding.UTF8, "application/json");
                if (!string.IsNullOrWhiteSpace(_o.ApiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.ApiKey);
                using var res = await client.SendAsync(req, cts.Token);
                return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync(cts.Token) : null;
            }

            if (await Get("/api/version") is not null)
            {
                // Ollama: the context the loaded model really uses (its Modelfile's num_ctx or OLLAMA_CONTEXT_LENGTH).
                // If it isn't loaded, a one-word request loads it the way Ask will use it.
                tokens = OllamaLoadedContext(await Get("/api/ps"), _o.Model!);
                if (tokens is null)
                {
                    await Get("/v1/chat/completions", new { model = _o.Model, messages = new[] { new { role = "user", content = "Hi" } }, max_tokens = 1, stream = false });
                    tokens = OllamaLoadedContext(await Get("/api/ps"), _o.Model!);
                }
                tokens ??= OllamaModelfileContext(await Get("/api/show", new { model = _o.Model })) ?? OllamaDefaultContext;
            }
            else if (await Get("/props") is { } props) tokens = ContextTokensFrom(props);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException && !ct.IsCancellationRequested) { }
        _context = (DateTime.UtcNow, tokens);
        return tokens;
    }

    /// <summary>Ollama's own default when neither the Modelfile nor OLLAMA_CONTEXT_LENGTH sets one.</summary>
    public const int OllamaDefaultContext = 4096;

    /// <summary>The context size of this model in Ollama's /api/ps reply (only while it's loaded; newer Ollama versions).</summary>
    public static int? OllamaLoadedContext(string? ps, string model)
    {
        if (ps is null) return null;
        static string Name(string n) => n.EndsWith(":latest", StringComparison.Ordinal) ? n[..^7] : n;
        var models = JsonNode.Parse(ps)?["models"] as JsonArray;
        var m = models?.OfType<JsonObject>().FirstOrDefault(x =>
            Name(x["name"]?.ToString() ?? "") == Name(model) || Name(x["model"]?.ToString() ?? "") == Name(model));
        return m?["context_length"] is JsonValue v && v.TryGetValue<int>(out var i) && i > 0 ? i : null;
    }

    /// <summary>num_ctx from the model's Modelfile parameters in Ollama's /api/show reply.</summary>
    public static int? OllamaModelfileContext(string? show)
    {
        if (show is null) return null;
        var parameters = JsonNode.Parse(show)?["parameters"]?.ToString() ?? "";
        var m = Regex.Match(parameters, @"(?m)^\s*num_ctx\s+(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var i) && i > 0 ? i : null;
    }

    /// <summary>The context size in a llama.cpp /props reply (per slot), if there is one.</summary>
    public static int? ContextTokensFrom(string props)
    {
        var node = JsonNode.Parse(props);
        var n = node?["default_generation_settings"]?["n_ctx"] ?? node?["default_generation_settings"]?["params"]?["n_ctx"] ?? node?["n_ctx"];
        return n is JsonValue v && v.TryGetValue<int>(out var i) && i > 0 ? i : null;
    }

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        if (!EmbeddingsConfigured) throw new AiUnavailableException("No embedding model is set up on this server.");
        var entry = requests.Begin(AiLog.Embedding, _o.EmbeddingModel);
        try
        {
            var vectors = await EmbedAsync(texts, entry, ct);
            entry.End(AiLog.Ok);
            return vectors;
        }
        catch (Exception ex) { entry.Fail(ex, ct); throw; }
    }

    private async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, AiLog.Request entry, CancellationToken ct)
    {
        using var client = http.CreateClient(HttpClientName);
        HttpResponseMessage res;
        try { res = await client.SendAsync(Request("/embeddings", new { model = _o.EmbeddingModel, input = texts }), ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw Unreachable(ex);
        }
        using (res)
        {
            entry.Status = (int)res.StatusCode;
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("AI embeddings failed: {Status} {Body}", (int)res.StatusCode, raw.Length > 300 ? raw[..300] : raw);
                throw Refused((int)res.StatusCode, raw, "couldn't make embeddings");
            }
            var node = JsonNode.Parse(raw);
            entry.TokensIn = Tokens(node, "prompt_tokens");
            var data = node?["data"]?.AsArray() ?? throw Failure("The AI server's reply wasn't understood.");
            return data.OrderBy(d => d?["index"]?.GetValue<int>() ?? 0)
                .Select(d => d!["embedding"]!.AsArray().Select(v => v!.GetValue<float>()).ToArray()).ToArray();
        }
    }

    /// <summary>
    /// A short, plain reason for an error reply, shown to the person (on the entry, in Ask, on import).
    /// Proxies such as LiteLLM say why in their error body; the common causes get a sentence of their
    /// own, anything else a trimmed copy of the message with addresses and links taken out.
    /// </summary>
    public static string Explain(int status, string body, string what = "returned an error")
    {
        var message = ServerMessage(body);
        if (KnownReason(status, message) is { } known) return known;
        var clean = Addresses().Replace(message.ReplaceLineEndings(" "), "…").Trim();
        if (clean.StartsWith('{') || clean.StartsWith('<')) clean = "";   // an unreadable body (e.g. an HTML error page)
        if (clean.Length > 140) clean = clean[..139] + "…";
        return clean.Length == 0 ? $"The AI server {what} ({status})." : $"The AI server {what} ({status}): {clean}";
    }

    private static string ServerMessage(string body)
    {
        string? message = null;
        try
        {
            var node = JsonNode.Parse(body);
            message = (node?["error"] is JsonObject e ? e["message"] : node?["error"] ?? node?["message"] ?? node?["detail"])?.ToString();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return message ?? body;
    }

    /// <summary>The app's own sentence for a common cause, or null.</summary>
    private static string? KnownReason(int status, string message)
    {
        var m = message.ToLowerInvariant();
        string? backend = m.Contains("ollama") ? "Ollama" : m.Contains("vllm") ? "vLLM" : m.Contains("lm studio") || m.Contains("lmstudio") ? "LM Studio" : null;
        if (m.Contains("cannot connect to host") || m.Contains("connect call failed") || m.Contains("connection refused")
            || m.Contains("apiconnectionerror") || m.Contains("name or service not known") || m.Contains("no route to host"))
            return backend is null
                ? "The AI server couldn't reach its model (the connection failed). Check that the model server is running."
                : $"The AI server couldn't reach its model ({backend} isn't answering). Check that {backend} is running and reachable.";
        if (m.Contains("timed out") || m.Contains("timeout")) return "The AI model took too long to answer. Try again later.";
        if (status == 429 || m.Contains("rate limit")) return "The AI server is busy (too many requests). Try again shortly.";
        if ((m.Contains("model") && (m.Contains("not found") || m.Contains("does not exist") || m.Contains("invalid model"))))
            return "The AI server doesn't have the model this app asks for. Check the model name in the settings.";
        if (m.Contains("context length") || m.Contains("context window") || m.Contains("too many tokens") || m.Contains("maximum context")
            || m.Contains("context size") || m.Contains("exceed_context"))
            return TooLongMessage;
        return null;
    }

    // Links, IP addresses, host:port and Python object reprs: not for people to read, and not to show them.
    [GeneratedRegex(@"https?://\S+|\b\d{1,3}(?:\.\d{1,3}){3}(?::\d+)?\b|\b[\w.-]+\.[a-z]{2,}:\d+\b|<[^<>]*object at 0x[0-9a-f]+>", RegexOptions.IgnoreCase)]
    private static partial Regex Addresses();

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)] private static partial Regex Think();

    /// <summary>Removes "thinking" blocks some local models print before their answer.</summary>
    public static string StripReasoning(string text)
    {
        var s = Think().Replace(text, "");
        var open = s.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
        if (open >= 0) s = s[..open];
        return s.Trim();
    }

    /// <summary>The first JSON object in a reply (models sometimes wrap it in prose or ``` fences).</summary>
    public static JsonObject? ExtractJson(string reply)
    {
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try { return JsonNode.Parse(reply[start..(end + 1)]) as JsonObject; }
        catch (JsonException) { return null; }
    }
}

public static class Vectors
{
    public static byte[] ToBytes(float[] v)
    {
        var bytes = new byte[v.Length * 4];
        Buffer.BlockCopy(v, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public static float[] FromBytes(byte[] b)
    {
        var v = new float[b.Length / 4];
        Buffer.BlockCopy(b, 0, v, 0, v.Length * 4);
        return v;
    }

    public static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na == 0 || nb == 0 ? 0 : dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }
}
