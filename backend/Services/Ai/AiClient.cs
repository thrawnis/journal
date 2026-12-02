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
    /// <summary>How much journal text one "ask" may send.</summary>
    public int MaxContextChars { get; set; } = 40_000;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Model);
    public bool EmbeddingsConfigured => IsConfigured && !string.IsNullOrWhiteSpace(EmbeddingModel);
}

public record ChatMessage(string Role, string Content);

public class AiUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface IAiClient
{
    bool IsConfigured { get; }
    bool EmbeddingsConfigured { get; }
    string? EmbeddingModel { get; }
    Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, bool json, CancellationToken ct = default);
    Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
}

/// <summary>Talks to any OpenAI-compatible server (OpenAI, Ollama, LM Studio, vLLM, OpenRouter…).</summary>
public partial class AiClient(IHttpClientFactory http, Microsoft.Extensions.Options.IOptions<AiOptions> options, ILogger<AiClient> log) : IAiClient
{
    public const string HttpClientName = "ai";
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

    public async Task<string> ChatAsync(IReadOnlyList<ChatMessage> messages, bool json, CancellationToken ct = default)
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

        var text = await SendAsync(body, ct);
        if (text is null && json)
        {
            // Some servers reject response_format; retry once without it.
            body.Remove("response_format");
            text = await SendAsync(body, ct);
        }
        return StripReasoning(text ?? throw new AiUnavailableException("The AI server returned an error."));
    }

    private async Task<string?> SendAsync(Dictionary<string, object?> body, CancellationToken ct)
    {
        using var client = http.CreateClient(HttpClientName);
        HttpResponseMessage res;
        try { res = await client.SendAsync(Request("/chat/completions", body), ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AiUnavailableException("The AI server couldn't be reached.", ex);
        }
        using (res)
        {
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("AI chat failed: {Status} {Body}", (int)res.StatusCode, raw.Length > 300 ? raw[..300] : raw);
                if ((int)res.StatusCode is 401 or 403) throw new AiUnavailableException("The AI server refused the API key.");
                if ((int)res.StatusCode == 400) return null;
                throw new AiUnavailableException($"The AI server returned an error ({(int)res.StatusCode}).");
            }
            try
            {
                var node = JsonNode.Parse(raw);
                return node?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                throw new AiUnavailableException("The AI server's reply wasn't understood.", ex);
            }
        }
    }

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        if (!EmbeddingsConfigured) throw new AiUnavailableException("No embedding model is set up on this server.");
        using var client = http.CreateClient(HttpClientName);
        HttpResponseMessage res;
        try { res = await client.SendAsync(Request("/embeddings", new { model = _o.EmbeddingModel, input = texts }), ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AiUnavailableException("The AI server couldn't be reached.", ex);
        }
        using (res)
        {
            var raw = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("AI embeddings failed: {Status}", (int)res.StatusCode);
                throw new AiUnavailableException($"The AI server couldn't make embeddings ({(int)res.StatusCode}).");
            }
            var data = JsonNode.Parse(raw)?["data"]?.AsArray() ?? throw new AiUnavailableException("The AI server's reply wasn't understood.");
            return data.OrderBy(d => d?["index"]?.GetValue<int>() ?? 0)
                .Select(d => d!["embedding"]!.AsArray().Select(v => v!.GetValue<float>()).ToArray()).ToArray();
        }
    }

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
