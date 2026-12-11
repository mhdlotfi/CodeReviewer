using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticEngineRouterTests
{
    private sealed class UnsupportedPlannerEngine:IAgenticReviewEngine
    {
        public Task<ReviewResult> ReviewAsync(ReviewInvocation invocation,ReviewEngineSelection selection,CancellationToken ct)
            =>throw new PlannerProtocolUnavailableException();
    }
    [Fact]
    public async Task UnsupportedPlannerRunsLegacyOnceWithReasonAndFrozenPublicationChoice()
    {
        var router=new ReviewEngineRouter(new ConfigurationBuilder().Build(),[new UnsupportedPlannerEngine()]);
        var invocation=Invocation(ReviewEngineMode.Agentic);var selected=router.Select(ReviewEngineMode.Agentic,new(Enabled:true));var calls=0;
        var result=await router.DispatchAsync(invocation,selected,(call,_)=>{calls++;Assert.False(call.PublishToMergeRequest);return Task.FromResult(new ReviewResult(call.Request,[],1));},default);
        Assert.Equal(1,calls);Assert.Equal("PlannerProtocolUnsupported",result.FallbackReason);
    }
    private sealed class RecordingEngine : IAgenticReviewEngine
    {
        public ReviewInvocation? Received { get; private set; }
        public Task<ReviewResult> ReviewAsync(ReviewInvocation invocation, ReviewEngineSelection selection, CancellationToken ct)
        {
            Received = invocation;
            return Task.FromResult(new ReviewResult(invocation.Request, [], 0));
        }
    }

    private static ReviewInvocation Invocation(ReviewEngineMode mode) => new(
        new(Guid.NewGuid(), "fixture", 1, "fixture", "head", "https://example.invalid", "fixture"),
        Guid.NewGuid(), new() { EngineMode = mode }, null, false);

    [Fact]
    public async Task DefaultLegacyRoutesWithoutAgentEngineOrExternalCall()
    {
        var engine = new RecordingEngine();
        var router = new ReviewEngineRouter(new ConfigurationBuilder().Build(), [engine]);
        var call = Invocation(ReviewEngineMode.Legacy);
        var selection = router.Select(call.Profile.EngineMode);
        var legacyCalls = 0;
        await router.DispatchAsync(call, selection, (request, _) => { legacyCalls++; return Task.FromResult(new ReviewResult(request.Request, [], 1)); }, default);
        Assert.Equal(1, legacyCalls); Assert.Null(engine.Received);
        Assert.Equal("LegacyRequested", selection.ReasonCode);
    }

    [Theory]
    [InlineData(false, "AgenticDisabled")]
    [InlineData(true, "AgenticUnavailable")]
    public void RequestedAgenticWithoutSupportHasExplicitFallback(bool enabled, string reason)
    {
        var router = new ReviewEngineRouter(new ConfigurationBuilder().Build(), []);
        var selection = router.Select(ReviewEngineMode.Agentic, new(enabled));
        Assert.Equal(ReviewEngineMode.Legacy, selection.Selected);
        Assert.Equal(reason, selection.ReasonCode);
        Assert.NotEmpty(selection.Reason);
    }

    [Fact]
    public async Task FrozenFeaturesIgnoreLaterConfigChangesAndPreservePublicationOptOut()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["ReviewEngine:Agentic:Enabled"] = "true", ["ReviewEngine:Agentic:Memory"] = "true" }).Build();
        var frozen = AgenticFeatureSnapshot.Read(config);
        config["ReviewEngine:Agentic:Enabled"] = "false";
        var engine = new RecordingEngine();
        var router = new ReviewEngineRouter(config, [engine]);
        var call = Invocation(ReviewEngineMode.Agentic);
        var selection = router.Select(call.Profile.EngineMode, frozen);
        await router.DispatchAsync(call, selection, (_, _) => throw new InvalidOperationException("unexpected legacy"), default);
        Assert.True(selection.Features.Memory);
        Assert.Equal(ReviewEngineMode.Agentic, selection.Selected);
        Assert.False(engine.Received!.PublishToMergeRequest);
        Assert.Equal(ReviewEngineMode.Legacy, router.Select(call.Profile.EngineMode).Selected);
    }

    [Fact]
    public async Task CancellationDoesNotDispatchAndSelectionCannotOverrideProfile()
    {
        var router = new ReviewEngineRouter(new ConfigurationBuilder().Build(), []);
        var call = Invocation(ReviewEngineMode.Legacy);
        var selection = router.Select(call.Profile.EngineMode);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => router.DispatchAsync(call, selection, (_, _) => throw new Exception("must not dispatch"), new CancellationToken(true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.DispatchAsync(call, selection with { Requested = ReviewEngineMode.Agentic }, (_, _) => throw new Exception("must not dispatch"), default));
    }
}
