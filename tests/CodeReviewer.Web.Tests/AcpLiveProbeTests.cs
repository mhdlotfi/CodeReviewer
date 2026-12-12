using CodeReviewer.Web.Services;
using Xunit.Abstractions;

namespace CodeReviewer.Web.Tests;

public sealed class AcpLiveProbeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ProbeOpencodeAcp()
    {
        var model = new AiConnection
        {
            Name = "probe", Provider = "AgentClientProtocol", Endpoint = "acp+stdio://local",
            Model = AcpAgentChatClient.DefaultModel, AgentCommand = "C:/Users/User/AppData/Roaming/npm/node_modules/@opencode/cli/bin/opencode.exe", AgentArguments = "[\"acp\"]",
            SupportsJsonSchema = false, Enabled = true
        };
        var dir = Path.Combine(Path.GetTempPath(), "acp-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var turn = await AcpStdioClient.RunAsync(model, "Reply with the single word OK.", dir, new CancellationTokenSource(TimeSpan.FromSeconds(90)).Token);
            output.WriteLine($"STOP={turn.StopReason} AGENT={turn.AgentName} TEXT={turn.Text}");
        }
        catch (Exception ex)
        {
            output.WriteLine("FAILED: " + ex.GetType().FullName + " :: " + ex.Message);
            throw;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
