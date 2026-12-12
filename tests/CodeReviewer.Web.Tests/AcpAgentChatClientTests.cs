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

    [Fact]
    public void ModelsAreReadFromNegotiatedConfigOptions()
    {
        using var json = JsonDocument.Parse("""
            {"sessionId":"s1","configOptions":[{"id":"model","name":"Model","currentValue":"gpt-5",
              "options":[{"value":"gpt-5","name":"GPT-5"},{"value":"fast","name":"Fast"}]}]}
            """);

        var session = AcpStdioClient.ParseSession(json.RootElement);

        Assert.Equal("s1", session.SessionId);
        Assert.Equal("gpt-5", session.CurrentModelId);
        Assert.Equal("model", session.ModelConfigId);
        Assert.Equal(["gpt-5", "fast"], session.Models.Select(x => x.Id));
    }

    [Fact]
    public void ModelsAreReadFromSessionModelState()
    {
        using var json = JsonDocument.Parse("""
            {"sessionId":"s2","models":{"currentModelId":"m1",
              "availableModels":[{"modelId":"m1","name":"Model One"},{"modelId":"m2","name":"Model Two"}]}}
            """);

        var session = AcpStdioClient.ParseSession(json.RootElement);

        Assert.Equal("s2", session.SessionId);
        Assert.Equal("m1", session.CurrentModelId);
        Assert.Null(session.ModelConfigId);
        Assert.Equal(["m1", "m2"], session.Models.Select(x => x.Id));
    }

    [Fact]
    public void SessionWithoutModelOptionsHasEmptyModelList()
    {
        using var json = JsonDocument.Parse("""{"sessionId":"s3"}""");

        var session = AcpStdioClient.ParseSession(json.RootElement);

        Assert.Empty(session.Models);
        Assert.Null(session.CurrentModelId);
        Assert.False(session.SupportsModelSelection);
    }

    [Fact]
    public void AgentInfoCarriesVersionAuthMethodsAndSessionCapability()
    {
        using var json = JsonDocument.Parse("""
            {"protocolVersion":1,"agentInfo":{"name":"opencode","title":"OpenCode","version":"2.5.1"},
             "agentCapabilities":{"loadSession":true},
             "authMethods":[{"id":"oauth","name":"Sign in with OpenCode"},{"id":"token"}]}
            """);

        var agent = AcpStdioClient.ParseAgentInfo(json.RootElement);

        Assert.Equal("opencode", agent.Name);
        Assert.Equal("OpenCode", agent.Title);
        Assert.Equal("2.5.1", agent.Version);
        Assert.True(agent.LoadSession);
        Assert.Equal(["Sign in with OpenCode", "token"], agent.AuthMethods);
    }

    [Fact]
    public void AuthGuidanceReplacesKeyAndSchemaHintsForAcp()
    {
        var text = CodeReviewer.Web.Services.AcpErrors.Describe(
            new CodeReviewer.Web.Services.Agentic.ModelRequestFailure(
                CodeReviewer.Web.Services.Agentic.ModelErrorKind.Authentication));

        Assert.Contains("login", text);
        Assert.DoesNotContain("کلید API", text);
    }

    [Fact]
    public void AgentRpcErrorIsForwardedToTheOperator()
    {
        var text = CodeReviewer.Web.Services.AcpErrors.Describe(
            new AcpJsonRpcException(-32603, "This model is hosted outside your region."));

        Assert.Contains("-32603", text);
        Assert.Contains("outside your region", text);
    }

    [Fact]
    public void CmdShimIsLaunchedThroughCmdInsteadOfBlockingOnRedirectedStdin()
    {
        if (!OperatingSystem.IsWindows()) return;

        var start = AcpExecutable.StartInfo(@"C:\Program Files\nodejs\opencode.cmd", ["acp"], @"C:\work");

        Assert.Equal("cmd.exe", start.FileName);
        Assert.Equal("/d /s /c \"\"C:\\Program Files\\nodejs\\opencode.cmd\" acp\"", start.Arguments);
    }

    private static AiConnection Model() => new()
    {
        Name = "local", Provider = "AgentClientProtocol", Endpoint = "acp+stdio://local",
        Model = AcpAgentChatClient.DefaultModel, AgentCommand = "fixture-acp", AgentArguments = "[\"serve\"]",
        SupportsJsonSchema = false, Enabled = true
    };
}
