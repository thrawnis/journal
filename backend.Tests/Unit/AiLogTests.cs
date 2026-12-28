using System.Net;
using System.Text.Json;
using Journal.Services.Ai;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Journal.Tests.Unit;

/// <summary>The admin page's AI log: how each request went, and never anything that was in it.</summary>
public class AiLogTests
{
    private const string Secret = "I saw Dr. Hart about the divorce";

    private sealed class Server(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => answer(request, ct);
    }

    private readonly AiLog _log = new();
    private static readonly IOptions<AiOptions> Options = Microsoft.Extensions.Options.Options.Create(new AiOptions { BaseUrl = "http://ai/v1", Model = "llama", EmbeddingModel = "embed", TranscribeModel = "whisper", TimeoutSeconds = 9 });
    private static HttpResponseMessage Reply(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body) };
    private static HttpResponseMessage Said(string text) => Reply(200, JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = text } } }, usage = new { prompt_tokens = 120, completion_tokens = 7 } }));
    private AiClient Client(params Func<HttpResponseMessage>[] answers)
    {
        var n = 0;
        return new AiClient(new Server((_, _) => Task.FromResult(answers[Math.Min(n++, answers.Length - 1)]())), Options, NullLogger<AiClient>.Instance, _log);
    }
    private static Task<string> Chat(AiClient c, bool json = false, CancellationToken ct = default) => c.ChatAsync([new ChatMessage("user", Secret)], json, ct);
    private AiLog.Entry Last => _log.Read().entries[0];

    [Fact]
    public async Task RecordsWhatWorkedWithItsSizeAndNoText()
    {
        await Chat(Client(() => Said($"You wrote: {Secret}")));
        Assert.Equal(("text", "llama", "ok", 200, 120, 7, null), (Last.Kind, Last.Model, Last.State, Last.Status, Last.TokensIn, Last.TokensOut, Last.Problem));
        await Client(() => Reply(200, "{\"data\":[{\"index\":0,\"embedding\":[0.1]}]}")).EmbedAsync([Secret]);
        Assert.Equal(("embedding", "embed", "ok"), (Last.Kind, Last.Model, Last.State));
        await new Transcriber(new Server((_, _) => Task.FromResult(Reply(200, JsonSerializer.Serialize(new { text = Secret })))), Options, NullLogger<Transcriber>.Instance, _log).TranscribeAsync([1], "audio/webm");
        Assert.Equal(("speech", "whisper", "ok"), (Last.Kind, Last.Model, Last.State));
        Assert.Equal((3, 0), (_log.Read().ok, _log.Read().failed));
        Assert.DoesNotContain("Hart", JsonSerializer.Serialize(_log.Read().entries));
    }

    [Fact]
    public async Task NeverRepeatsWhatTheServerSaid()
    {
        // The person who asked sees the server's reason, which can quote their text; the log doesn't.
        var ex = await Assert.ThrowsAsync<AiUnavailableException>(() => Chat(Client(() => Reply(500, $"{{\"error\":{{\"message\":\"bad input: {Secret}\"}}}}"))));
        Assert.Contains("Hart", ex.Message);
        Assert.Equal(("failed", 500, "The AI server returned an error (500)."), (Last.State, Last.Status, Last.Problem));
        await Assert.ThrowsAsync<AiUnavailableException>(() => Client(() => Reply(422, Secret)).EmbedAsync([Secret]));
        Assert.Equal("The AI server couldn't make embeddings (422).", Last.Problem);
        await Assert.ThrowsAsync<AiUnavailableException>(() => Chat(Client(() => Reply(404, "{\"error\":\"model 'llama' not found\"}"))));
        Assert.StartsWith("The AI server doesn't have the model", Last.Problem);
        Assert.DoesNotContain("Hart", JsonSerializer.Serialize(_log.Read().entries));
    }

    [Fact]
    public async Task ShowsARetryAndRepliesThatAreNoUse()
    {
        await Chat(Client(() => Reply(400, "response_format isn't supported"), () => Said("{}")), json: true);
        Assert.Equal(["ok", "retried"], _log.Read().entries.Select(e => e.State));
        await Chat(Client(() => Said("Sure! Here you go")), json: true);
        Assert.Equal(("failed", "The model's reply wasn't in the format asked for."), (Last.State, Last.Problem));
        await Chat(Client(() => Said("<think>hm</think>")));
        Assert.Equal("The reply was empty.", Last.Problem);
        Assert.Equal((1, 2), (_log.Read().ok, _log.Read().failed));
    }

    [Fact]
    public async Task TellsRunningTimedOutUnreachableAndStoppedApart()
    {
        AiClient With(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> f) => new(new Server(f), Options, NullLogger<AiClient>.Instance, _log);
        await Assert.ThrowsAsync<AiUnavailableException>(() => Chat(With((_, _) => throw new TaskCanceledException())));
        Assert.Equal(("failed", "No answer within 9 seconds."), (Last.State, Last.Problem));
        await Assert.ThrowsAsync<AiUnavailableException>(() => Chat(With((_, _) => throw new HttpRequestException("nope"))));
        Assert.Equal("The AI server couldn't be reached.", Last.Problem);
        using var stop = new CancellationTokenSource();
        var going = Chat(With(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; }), ct: stop.Token);
        Assert.Equal("running", Last.State);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => going);
        Assert.Equal(("stopped", null), (Last.State, Last.Problem));
    }

    [Fact]
    public void KeepsOnlyTheNewest()
    {
        for (var i = 0; i < AiLog.Keep + 5; i++) _log.Begin("text", "m").End("ok");
        var (_, ok, _, entries) = _log.Read();
        Assert.Equal((AiLog.Keep + 5, AiLog.Keep, AiLog.Keep + 5L), (ok, entries.Count, entries[0].Id));
    }
}
