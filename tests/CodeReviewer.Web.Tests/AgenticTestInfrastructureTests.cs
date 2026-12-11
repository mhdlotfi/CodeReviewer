using CodeReviewer.Web.Services.Agentic;
using CodeReviewer.Web.Services;

namespace CodeReviewer.Web.Tests;

public class AgenticTestInfrastructureTests
{
    [Fact]
    public async Task ProviderStubExercisesRealSdkWithoutExternalNetwork()
    {
        var provider = new ScriptedProviderFactory();
        provider.Add(System.Net.HttpStatusCode.OK, """
            {"id":"fixture","object":"chat.completion","created":1,"model":"fixture","choices":[{"index":0,"message":{"role":"assistant","content":"{\"findings\":[]}"},"finish_reason":"stop"}]}
            """);
        var diagnostic = await ModelDiagnostics.ProbeReviewAsync(provider,
            new AiConnection { Endpoint = "https://example.invalid/v1", Model = "fixture", ApiKey = "fixture-key" });
        Assert.Contains("findings=0", diagnostic);
        Assert.Single(provider.RequestBodies);
        Assert.Contains("max_completion_tokens", provider.RequestBodies[0]);
    }
    [Fact]
    public async Task ScriptedModelAndVirtualDelayDoNotNeedNetworkOrRealWaits()
    {
        var executor = new ScriptedModelExecutor(); var clock = new ManualAgenticTimeProvider();
        var start = clock.GetUtcNow();
        executor.Add((request, _) => Task.FromResult(new ModelResponseEnvelope(request.RequestId, null, ModelErrorKind.RateLimited, null, null)));
        executor.Add((request, _) => Task.FromResult(new ModelResponseEnvelope(request.RequestId, new("fixture-output", new string('a', 64)), null, 100, 10)));
        var request = new ModelRequestEnvelope(Guid.NewGuid(), Guid.NewGuid(),
            new(Guid.NewGuid(), "fixture", "https://example.invalid", "scripted", "v1", "v1"),
            new(100, 100, 0, 20, 1000, 60), ModelProtocol.ValidatedPlan,
            new("fixture-input", new string('a', 64)), "fixture-v1");
        Assert.Equal(ModelErrorKind.RateLimited, (await executor.ExecuteAsync(request, default)).Error);
        await clock.DelayAsync(TimeSpan.FromSeconds(5), default);
        Assert.Null((await executor.ExecuteAsync(request with { RequestId = Guid.NewGuid() }, default)).Error);
        Assert.Equal(start + TimeSpan.FromSeconds(5), clock.GetUtcNow());
        Assert.Equal(2, executor.Requests.Count);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(request, new CancellationToken(true)));
        Assert.Equal(2, executor.Requests.Count);
    }
}
