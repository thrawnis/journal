using System.Net.Http.Headers;
using System.Text.Json;

namespace Journal.Services.Ai;

/// <summary>Turns a recording into text. Only for people who turned AI on; recordings aren't kept by it.</summary>
public interface ITranscriber
{
    bool IsConfigured { get; }
    Task<string> TranscribeAsync(byte[] audio, string contentType, CancellationToken ct = default);
}

/// <summary>
/// An OpenAI-compatible <c>/audio/transcriptions</c> endpoint (OpenAI, a local Whisper server such as Speaches or LocalAI…):
/// AI_TRANSCRIBE_MODEL, with AI_TRANSCRIBE_BASE_URL and AI_TRANSCRIBE_API_KEY when it isn't the main AI server
/// (Ollama has no transcription).
/// </summary>
public class Transcriber(IHttpClientFactory http, Microsoft.Extensions.Options.IOptions<AiOptions> options, ILogger<Transcriber> log, AiLog requests) : ITranscriber
{
    private readonly AiOptions _o = options.Value;
    private string? BaseUrl => string.IsNullOrWhiteSpace(_o.TranscribeBaseUrl) ? _o.BaseUrl : _o.TranscribeBaseUrl;
    private string? ApiKey => string.IsNullOrWhiteSpace(_o.TranscribeBaseUrl) ? _o.ApiKey : _o.TranscribeApiKey;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(_o.TranscribeModel);

    public async Task<string> TranscribeAsync(byte[] audio, string contentType, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new AiUnavailableException("Transcription isn't set up on this server.");
        var entry = requests.Begin(AiLog.Speech, _o.TranscribeModel);
        try
        {
            var text = await SendAsync(audio, contentType, entry, ct);
            entry.End(AiLog.Ok);   // (no words is an answer too: silence)
            return text;
        }
        catch (Exception ex) { entry.Fail(ex, ct); throw; }
    }

    private static AiUnavailableException Failure(string message, Exception? inner = null) => new(message, inner) { ForLog = message };

    private async Task<string> SendAsync(byte[] audio, string contentType, AiLog.Request entry, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", "voice" + VoiceNoteService.Extension(contentType));
        form.Add(new StringContent(_o.TranscribeModel!), "model");
        form.Add(new StringContent("json"), "response_format");
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl!.TrimEnd('/') + "/audio/transcriptions") { Content = form };
        if (!string.IsNullOrWhiteSpace(ApiKey)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        try
        {
            using var res = await http.CreateClient(AiClient.HttpClientName).SendAsync(req, ct);
            entry.Status = (int)res.StatusCode;
            var body = await res.Content.ReadAsStringAsync(ct);
            if (!res.IsSuccessStatusCode)
            {
                log.LogWarning("Transcription failed: {Status}", (int)res.StatusCode);
                throw Failure($"The transcription server said {(int)res.StatusCode}.");
            }
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.TryGetProperty("text", out var t) ? (t.GetString() ?? "").Trim() : "";
        }
        catch (HttpRequestException ex) { throw Failure("The transcription server couldn't be reached.", ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw Failure("The transcription server took too long.", ex); }
        catch (JsonException ex) { throw Failure("The transcription server's answer couldn't be read.", ex); }
    }
}
