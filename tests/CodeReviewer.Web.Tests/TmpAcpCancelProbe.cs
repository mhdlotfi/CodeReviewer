using CodeReviewer.Web.Services;

namespace CodeReviewer.Web.Tests;

public sealed class TmpAcpCancelProbe
{
    [Fact]
    public async Task CancellationStopsUnresponsiveAgent()
    {
        var model = new AiConnection
        {
            Name = "hang", Provider = "AgentClientProtocol", Endpoint = "acp+stdio://local",
            Model = AcpAgentChatClient.DefaultModel,
            AgentCommand = @"C:\Windows\System32\PING.EXE", AgentArguments = "[\"-t\",\"127.0.0.1\"]",
            SupportsJsonSchema = false, Enabled = true
        };
        var started = DateTime.UtcNow;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AcpStdioClient.ListModelsAsync(model, cts.Token));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15), "cancellation took too long");
    }
}
