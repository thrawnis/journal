using Journal.Services.Ai;

namespace Journal.Tests.Unit;

/// <summary>What people are told when the AI server answers with an error.</summary>
public class AiErrorTests
{
    [Fact]
    public void ExplainsAModelServerThatIsDown()
    {
        // LiteLLM's reply when the Ollama behind it isn't running.
        var body = """{"error":{"message":"litellm.APIConnectionError: Ollama_chatException - Cannot connect to host 192.168.1.20:11434 ssl:<ssl.SSLContext object at 0x7aba6a029770> [Connect call failed ('192.168.1.20', 11434)]\n\nLiteLLM: model group 'local-default' failed with the error above. No fallback was attempted.","type":null,"param":null,"code":"500"}}""";
        var said = AiClient.Explain(500, body);
        Assert.Equal("The AI server couldn't reach its model (Ollama isn't answering). Check that Ollama is running and reachable.", said);
        Assert.DoesNotContain("192.168", said);
        Assert.StartsWith("The AI server couldn't reach its model (the connection failed)", AiClient.Explain(502, """{"error":{"message":"Connection refused"}}"""));
    }

    [Theory]
    [InlineData(500, """{"error":{"message":"Request timed out after 600s"}}""", "The AI model took too long to answer. Try again later.")]
    [InlineData(429, """{"error":"slow down"}""", "The AI server is busy (too many requests). Try again shortly.")]
    [InlineData(404, """{"error":{"message":"model 'llama9' not found, try pulling it first"}}""", "The AI server doesn't have the model this app asks for. Check the model name in the settings.")]
    [InlineData(500, """{"detail":"This model's maximum context length is 8192 tokens"}""", "The text was too long for the AI model.")]
    [InlineData(400, """{"error":{"code":400,"message":"the request exceeds the available context size, try increasing it","type":"exceed_context_size_error"}}""", "The text was too long for the AI model.")]
    public void ExplainsCommonCauses(int status, string body, string expected) => Assert.Equal(expected, AiClient.Explain(status, body));

    [Fact]
    public void OtherwiseGivesATrimmedMessageWithoutAddresses()
    {
        Assert.Equal("The AI server returned an error (500): Out of memory on … see …",
            AiClient.Explain(500, """{"error":{"message":"Out of memory on gpu.local:8000 see https://docs.example.com/x"}}"""));
        Assert.Equal("The AI server returned an error (502).", AiClient.Explain(502, "<html><body>Bad gateway</body></html>"));
        Assert.Equal("The AI server returned an error (500).", AiClient.Explain(500, ""));
        Assert.Equal("The AI server couldn't make embeddings (500).", AiClient.Explain(500, "", "couldn't make embeddings"));
        Assert.True(AiClient.Explain(500, $$"""{"error":"{{new string('x', 500)}}"}""").Length < 200);
    }
}
