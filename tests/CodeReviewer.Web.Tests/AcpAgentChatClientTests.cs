using System.Text;
using System.Text.Json;
using CodeReviewer.Web.Services;
using Microsoft.Extensions.AI;

namespace CodeReviewer.Web.Tests;

public sealed class AcpAgentChatClientTests
{
    [Fact]
    public async Task ClientUsesProviderNeutralTurnRunner()
    {
        string? captured = null;
        var client = new AcpAgentChatClient(Model(), (_, prompt, _, _) =>
        {
            captured = prompt;
            return Task.FromResult(new AcpTurnResult("{\"ok\":true}", "end_turn", "fixture"));
        });

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.Equal("{\"ok\":true}", response.Text);
        Assert.Contains("USER:\nhello", captured);
        Assert.Equal(ChatFinishReason.Stop, response.FinishReason);
    }

    [Fact]
    public void PromptCarriesJsonSchemaWithoutDependingOnAgentName()
    {
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"ok":{"type":"boolean"}},"required":["ok"]}""");
        var options = new ChatOptions { ResponseFormat = new ChatResponseFormatJson(schema.RootElement.Clone()), MaxOutputTokens = 100 };

        var prompt = AcpAgentChatClient.BuildPrompt([new ChatMessage(ChatRole.System, "rules"), new ChatMessage(ChatRole.User, "input")], options);

        Assert.Contains("JSON Schema", prompt);
        Assert.Contains("\"ok\"", prompt);
        Assert.Contains("100 output tokens", prompt);
    }

    [Fact]
    public void AgentMessageChunksAreCollectedFromStandardAcpNotification()
    {
        using var json = JsonDocument.Parse("""
            {"jsonrpc":"2.0","method":"session/update","params":{"sessionId":"s1","update":{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"answer"}}}}
            """);
        var text = new StringBuilder();

        AcpStdioClient.AppendAgentText(json.RootElement, text);

        Assert.Equal("answer", text.ToString());
    }

    [Theory]
    [InlineData("[\"acp\"]", 1)]
    [InlineData("[]", 0)]
    public void ArgumentsUseJsonArrayInsteadOfShellParsing(string json, int count)
        => Assert.Equal(count, ConnectionCatalogStore.ValidateAgentArguments(json).Length);

    [Fact]
    public void InvalidArgumentShapeIsRejected()
        => Assert.Throws<ArgumentException>(() => ConnectionCatalogStore.ValidateAgentArguments("acp --stdio"));

    private static AiConnection Model() => new()
    {
        Name = "local", Provider = "AgentClientProtocol", Endpoint = "acp+stdio://local",
        Model = AcpAgentChatClient.DefaultModel, AgentCommand = "fixture-acp", AgentArguments = "[\"serve\"]",
        SupportsJsonSchema = false, Enabled = true
    };
}
