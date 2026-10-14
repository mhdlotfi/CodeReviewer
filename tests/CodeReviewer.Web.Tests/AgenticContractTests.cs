using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticContractTests
{
    private static RepositoryScope Scope() => new(Guid.NewGuid(), "fixture", "head", "base");
    private static ArtifactReference Artifact() => new("fixture-artifact", new string('a', 64));

    private static void RoundTrip<T>(T value) where T : IAgentContract
    {
        var json = AgentContractJson.Write(value);
        Assert.Equal(json, AgentContractJson.Write(AgentContractJson.Read<T>(json)));
    }

    [Fact]
    public void EveryPublicBoundaryContractHasAVersionedRoundTrip()
    {
        var scope = Scope(); var artifact = Artifact(); var id = Guid.NewGuid();
        var model = new ModelIdentity(Guid.NewGuid(), "fixture", "https://example.invalid", "scripted", "v1", "v1");
        RoundTrip(scope); RoundTrip(artifact); RoundTrip(new AgentBudget());
        RoundTrip(new RequestBudget(100, 100, 0, 20, 1000, 60));
        RoundTrip(model);
        RoundTrip(new ModelCapabilitySnapshot(id, model, CapabilityStatus.Supported, CapabilityStatus.Unsupported,
            ModelProtocol.ValidatedPlan, null, 1000, 500, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1)));
        RoundTrip(new ModelRequestEnvelope(id, Guid.NewGuid(), model, new(100, 100, 0, 20, 1000, 60), ModelProtocol.ValidatedPlan, artifact, "fixture-v1"));
        RoundTrip(new ModelResponseEnvelope(id, artifact, null, 100, 10));
        var evidence = new EvidenceChunk(id, scope, EvidenceSourceKind.HeadCode, "src/File.cs", 1, 2, "head", artifact);
        RoundTrip(evidence); RoundTrip(new RetrievalResult(CoverageState.Complete, [evidence]));
        RoundTrip(new ReviewContextQuery(scope, ["src/File.cs"], 1, 1000));
        RoundTrip(new AgentAction(AgentActionKind.CreateTask, "inspect", AgentRole.ContextScout, [], [id], new()));
        RoundTrip(new AgentTaskResult(id, AgentTaskState.Succeeded, CoverageState.Complete, [], [id], [], 100));
        RoundTrip(new MemoryEntry(id, scope, Guid.NewGuid(), MemoryTrust.UnverifiedHistorical, "old", artifact));
        RoundTrip(new PatchFile("src/File.cs", artifact.ContentHash, artifact.ContentHash));
        RoundTrip(new RepairProposal(id, Guid.NewGuid(), scope, RepairStage.Proposed,
            [new("src/File.cs", artifact.ContentHash, artifact.ContentHash)], artifact, []));
        RoundTrip(new AuthorizedToolCall(id, ReviewToolKind.ReadFileAtSha, scope, "fixture-actor", artifact, 4096));
        RoundTrip(new BuildTestRequest(id, scope, artifact, "dotnet-test", 60, 1024, 4096));
        RoundTrip(new BuildTestResult(id, BuildExecutionState.Passed, 0, artifact));
    }

    [Fact]
    public void EvidenceRoundTripRetainsSnapshotAndProvenance()
    {
        var original = new EvidenceChunk(Guid.NewGuid(), Scope(), EvidenceSourceKind.HeadCode,
            "src/Example.cs", 3, 8, "head", Artifact());
        var result = AgentContractJson.Read<EvidenceChunk>(AgentContractJson.Write(original));
        Assert.Equal(original, result);
    }

    [Theory]
    [InlineData("{\"Version\":2,\"Payload\":{}}")]
    [InlineData("{\"Payload\":{}}")]
    [InlineData("{\"Version\":1,\"Payload\":null}")]
    [InlineData("{\"Version\":1,\"Payload\":{},\"ExecuteShell\":\"forbidden\"}")]
    public void UnknownOrMissingVersionAndExtraInstructionAreRejected(string json)
        => Assert.Throws<JsonException>(() => AgentContractJson.Read<AgentBudget>(json));

    [Fact]
    public void IncompleteModelIdentityAndUnknownEnumAreRejected()
    {
        Assert.Throws<ArgumentException>(() => AgentContractJson.Read<ModelIdentity>("{\"Version\":1,\"Payload\":{}}"));
        var json = AgentContractJson.Write(new AgentAction(AgentActionKind.CreateTask, "inspect caller",
            AgentRole.ContextScout, [], [], new()));
        Assert.Throws<JsonException>(() => AgentContractJson.Read<AgentAction>(json.Replace("ContextScout", "ExecuteShell")));
        Assert.Throws<ArgumentException>(() => new AgentAction(AgentActionKind.CreateTask, "inspect", null, [], [], new()).Validate());
    }

    [Theory]
    [InlineData("../secret")]
    [InlineData("/absolute/file")]
    [InlineData("C:/outside/file")]
    [InlineData("src\\file.cs")]
    public void EvidenceCannotEscapeRepository(string path)
        => Assert.Throws<ArgumentException>(() => new EvidenceChunk(Guid.NewGuid(), Scope(), EvidenceSourceKind.HeadCode,
            path, 1, 2, "head", Artifact()).Validate());

    [Fact]
    public void WrongShaAndInvalidLineAreRejected()
    {
        var evidence = new EvidenceChunk(Guid.NewGuid(), Scope(), EvidenceSourceKind.HeadCode, "src/File.cs", 1, 2, "old", Artifact());
        Assert.Throws<ArgumentException>(evidence.Validate);
        Assert.Throws<ArgumentException>(() => (evidence with { SourceVersion = "head", EndLine = 0 }).Validate());
        (evidence with { Kind = EvidenceSourceKind.BaseCode, SourceVersion = "base" }).Validate();
    }

    [Fact]
    public void EntireRequestBudgetIncludesOutputReasoningAndFramingWithoutOverflow()
    {
        new RequestBudget(100, 100, 50, 20, 270, 60).Validate();
        Assert.Throws<ArgumentException>(() => new RequestBudget(100, 100, 50, 20, 269, 60).Validate());
        var huge = new RequestBudget(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, 60);
        Assert.True(huge.ReservedTokens > int.MaxValue);
        Assert.Throws<ArgumentException>(huge.Validate);
    }

    [Fact]
    public void ResponseCannotBeBothSuccessAndError()
    {
        Assert.Throws<ArgumentException>(() => new ModelResponseEnvelope(Guid.NewGuid(), Artifact(), ModelErrorKind.InvalidSchema, 1, 1).Validate());
        new ModelResponseEnvelope(Guid.NewGuid(), null, ModelErrorKind.InvalidSchema, null, null).Validate();
    }

    [Fact]
    public void TuningCannotChangePublicationOrOracle()
    {
        var changes = new Dictionary<string, JsonElement> { ["Publication"] = JsonSerializer.SerializeToElement(true) };
        var candidate = new TuningCandidate(Guid.NewGuid(), Guid.NewGuid(), TuningState.Proposed, changes, []);
        Assert.Throws<ArgumentException>(candidate.Validate);
        changes.Clear(); changes.Add("Concurrency", JsonSerializer.SerializeToElement(1));
        AgentContractJson.Read<TuningCandidate>(AgentContractJson.Write(candidate)).Validate();
    }

    [Fact]
    public void ExampleIsNotAnApplicablePatchAndRunnerCannotAcceptShell()
    {
        new RepairProposal(Guid.NewGuid(), Guid.NewGuid(), Scope(), RepairStage.ExampleOnly, [], null, ["unknown contract"]).Validate();
        Assert.Throws<ArgumentException>(() => new RepairProposal(Guid.NewGuid(), Guid.NewGuid(), Scope(), RepairStage.ApplyValidated, [], null, []).Validate());
        Assert.Throws<ArgumentException>(() => new BuildTestRequest(Guid.NewGuid(), Scope(), Artifact(), "dotnet build; forbidden", 60, 1024, 4096).Validate());
        Assert.Throws<ArgumentException>(() => new BuildTestResult(Guid.NewGuid(), BuildExecutionState.Passed, 1, null).Validate());
    }

    [Fact]
    public void HistoricalProfileAndQueuePayloadKeepLegacyDefaults()
    {
        var profile = JsonSerializer.Deserialize<ReviewProfile>("{}")!;
        Assert.Equal(ReviewEngineMode.Legacy, profile.EngineMode);
        profile.Validate();
        var oldPayload = JsonSerializer.Serialize(new { RunId = Guid.NewGuid(), Request = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "fixture", "head", "https://example.invalid", "fixture"), ModelId = Guid.NewGuid(), Profile = profile });
        var job = JsonSerializer.Deserialize<ReviewJob>(oldPayload)!;
        Assert.Null(job.EngineFeatures);
        Assert.False(job.PublishToMergeRequest);
    }
}
