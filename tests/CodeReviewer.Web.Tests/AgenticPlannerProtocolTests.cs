using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticPlannerProtocolTests
{
    private readonly Guid run = Guid.NewGuid();
    private readonly Guid task = Guid.NewGuid();
    private readonly Guid evidence = Guid.NewGuid();
    private readonly Guid finding = Guid.NewGuid();
    private readonly RepositoryScope scope = new(Guid.NewGuid(), "fixture", new string('a', 40), new string('b', 40));
    private readonly ArtifactReference args = new("registered", new string('c', 64));

    private PlannerReferenceCatalog Catalog() => new(run, scope, [new(task, [])], new HashSet<Guid> { evidence },
        new HashSet<Guid> { finding }, new Dictionary<string, ArtifactReference> { [args.Id] = args });
    private PlanAction Action() => new(Guid.NewGuid(), AgentActionKind.CreateTask, "بررسی قرارداد caller",
        AgentRole.DomainReviewer, "correctness", [task], [evidence], new(), "پس از بررسی شاهد یا اتمام بودجه", "قرارداد فراخواننده روشن نیست");
    private ReviewPlan Plan(params PlanAction[] actions) => new(run, scope, actions.Length == 0 ? [Action()] : actions);
    private CompactAgentResult Result() => new(task, AgentTaskState.Succeeded, CoverageState.Partial,
        [new(finding, AgentClaimKind.FindingCandidate, "نیاز به بررسی caller", [evidence])], [evidence],
        [new("src/File.cs", "correctness", CoverageState.Partial, "caller خوانده نشده")], ["قرارداد caller نامعلوم است"], new(null, null, 1, 1));

    [Fact]
    public void OptionalTaskPathsRoundTripWithoutAcceptingTraversalOrUnboundedAssignments()
    {
        var action=Action() with{Paths=["src/Caller.cs"]};
        Assert.Equal(action.Paths,PlannerProtocol.ReadPlan(PlannerProtocol.WritePlan(Plan(action))).Actions.Single().Paths);
        Assert.Throws<ArgumentException>(()=>(action with{Paths=["../Caller.cs"]}).Validate());
        Assert.Throws<ArgumentException>(()=>(action with{Paths=["a.cs","b.cs","c.cs","d.cs"]}).Validate());
    }

    [Fact]
    public void AllActionsRoundTripAndAreBoundToRegisteredReferences()
    {
        var a = Action();
        PlanAction[] actions = [a, a with { Id = Guid.NewGuid(), Kind = AgentActionKind.RequestEvidence, Role = AgentRole.ContextScout, Domain = null, Tool = ReviewToolKind.ReadFileAtSha, ToolArguments = args },
            a with { Id = Guid.NewGuid(), Kind = AgentActionKind.RequestVerification, Role = AgentRole.FindingVerifier, Domain = null, FindingIds = [finding] },
            a with { Id = Guid.NewGuid(), Kind = AgentActionKind.RequestRepair, Role = AgentRole.RepairAgent, Domain = null, FindingIds = [finding] },
            a with { Id = Guid.NewGuid(), Kind = AgentActionKind.NeedKnowledge, Role = null, Domain = null }];
        foreach (var action in actions.Append(a with { Kind = AgentActionKind.Complete, Role = null, Domain = null }))
        {
            var json = PlannerProtocol.WritePlan(Plan(action));
            Assert.Equal(json, PlannerProtocol.WritePlan(PlannerProtocol.ReadPlan(json)));
            PlannerProtocol.ValidatePlan(PlannerProtocol.ReadPlan(json), Catalog());
        }
        var result = PlannerProtocol.WriteResult(Result());
        Assert.Equal(result, PlannerProtocol.WriteResult(PlannerProtocol.ReadResult(result)));
        Assert.Null(PlannerProtocol.ReadResult(result).Usage.UsedTokens);
        PlannerProtocol.ValidateResult(Result(), Catalog());
    }

    [Theory]
    [InlineData("Kind")]
    [InlineData("StopCondition")]
    [InlineData("EvidenceIds")]
    [InlineData("Budget")]
    public void MissingRequiredActionFieldIsRejected(string property)
    {
        var json = JsonNode.Parse(PlannerProtocol.WritePlan(Plan()))!;
        json["Payload"]!["Actions"]![0]!.AsObject().Remove(property);
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadPlan(json.ToJsonString()));
    }

    [Fact]
    public void UnknownActionVersionAndAuthorityEscalationAreRejected()
    {
        var json = PlannerProtocol.WritePlan(Plan());
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadPlan(json.Replace("CreateTask", "ExecuteShell")));
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadPlan(json.Replace("\"Version\":1", "\"Version\":2")));
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadPlan(json.Replace("\"Kind\":\"CreateTask\"", "\"Kind\":0")));
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadPlan(json.Replace("\"Kind\":\"CreateTask\"", "\"Kind\":\"CreateTask\",\"PublishToMergeRequest\":true")));
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadPlan(json.Replace("\"Kind\":\"CreateTask\"", "\"Kind\":\"Complete\",\"Kind\":\"CreateTask\"")));
    }

    [Fact]
    public void MissingDependencyEvidenceFindingParentAndToolArgumentsAreRejected()
    {
        var a = Action(); var missing = Guid.NewGuid();
        PlanAction[] invalid = [a with { Dependencies = [missing] }, a with { EvidenceIds = [missing] }, a with { ParentTaskId = missing },
            a with { Kind = AgentActionKind.RequestVerification, Role = AgentRole.FindingVerifier, Domain = null, FindingIds = [missing] },
            a with { Kind = AgentActionKind.RequestEvidence, Role = AgentRole.ContextScout, Domain = null, Tool = ReviewToolKind.ReadFileAtSha, ToolArguments = args with { ContentHash = new string('d', 64) } }];
        foreach (var action in invalid) Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(action), Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidateResult(Result() with { EvidenceIds = [missing], Claims = [] }, Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidateResult(Result() with { TaskId = missing }, Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan() with { Scope = scope with { RepositoryId = "another" } }, Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan() with { RunId = missing }, Catalog()));
    }

    [Fact]
    public void CyclesDuplicatesAndReferencesToNonTaskActionsAreRejected()
    {
        var a = Action(); var b = Action() with { Dependencies = [a.Id] };
        a = a with { Dependencies = [b.Id] };
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(a, b), Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(a with { Dependencies = [a.Id] }), Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(a, a), Catalog()));
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(Action() with { Id = task }), Catalog()));
        var question = Action() with { Kind = AgentActionKind.NeedKnowledge, Role = null, Domain = null };
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(question, Action() with { Dependencies = [question.Id] }), Catalog()));
        var badCatalog = Catalog() with { Tasks = [new(task, [b.Id]), new(b.Id, [], task)] };
        Assert.Throws<ArgumentException>(() => PlannerProtocol.ValidatePlan(Plan(Action()), badCatalog));
        // DAG درست با dependency رو به جلو در همان batch هم پذیرفته می‌شود.
        a = Action(); b = Action() with { Dependencies = [a.Id], ParentTaskId = task };
        PlannerProtocol.ValidatePlan(Plan(b, a), Catalog());
    }

    [Fact]
    public void RoleAndClaimCannotForgeVerificationOrCompleteCoverage()
    {
        Assert.Throws<ArgumentException>(() => (Action() with { Domain = null }).Validate());
        Assert.Throws<ArgumentException>(() => (Action() with { Role = AgentRole.RepairAgent }).Validate());
        Assert.Throws<ArgumentException>(() => Plan(Action(), Action() with { Kind = AgentActionKind.Complete, Role = null, Domain = null }).Validate());
        Assert.Throws<ArgumentException>(() => (Result() with { Coverage = CoverageState.Complete }).Validate());
        Assert.Throws<ArgumentException>(() => (Result() with { State = AgentTaskState.Running }).Validate());
        Assert.Throws<ArgumentException>(() => new AgentClaim(finding, AgentClaimKind.FindingCandidate, "ادعا", []).Validate());
        var json = PlannerProtocol.WriteResult(Result());
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadResult(json.Replace("FindingCandidate", "VerifiedFinding")));
        var complete = Result() with { Claims = [], Coverage = CoverageState.Complete, Unknowns = [],
            CheckedScopes = [new("src/File.cs", "correctness", CoverageState.Complete)] };
        PlannerProtocol.ValidateResult(complete, Catalog());
        Assert.Throws<ArgumentException>(() => (complete with { State = AgentTaskState.Failed }).Validate());
    }

    [Fact]
    public void RawTranscriptAndOversizedUtf8ResultAreRejectedWithoutEchoingPayload()
    {
        var result = Result() with { Unknowns = Enumerable.Repeat(new string('ی', 300), 16).ToArray() };
        var error = Assert.Throws<JsonException>(() => PlannerProtocol.WriteResult(result));
        Assert.DoesNotContain(new string('ی', 300), error.Message);
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadInput(new string(' ', PlannerProtocol.MaxTranscriptBytes + 1)));
        var json = PlannerProtocol.WriteResult(Result());
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadResult(json.Replace("\"TaskId\":", "\"Transcript\":\"raw-history\",\"TaskId\":")));
        Assert.Throws<ArgumentException>(() => (Action() with { Goal = "glpat-" + new string('x', 30) }).Validate());
        Assert.Throws<ArgumentException>(() => new CheckedReviewScope(".env", "security", CoverageState.Complete).Validate());
        var many = Enumerable.Range(0, 20).Select(_ => Result() with { TaskId = Guid.NewGuid(),
            Claims = [new(Guid.NewGuid(), AgentClaimKind.Hypothesis, new string('ی', 600), [evidence])],
            Unknowns = [new string('ی', 300), new string('ی', 300)] }).ToArray();
        var input = new PlannerInput(run, scope, many, [], CoverageState.Partial);
        Assert.Throws<JsonException>(() => PlannerProtocol.WriteInput(input));
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadInput(AgentContractJson.Write(input)));
        Assert.True(Encoding.UTF8.GetByteCount(PlannerProtocol.WriteInput(PlannerProtocol.Pack(run, scope, many, 4096))) <= 4096);
    }

    [Fact]
    public void ProviderSchemaSharesKnownActionsAndRequiresVersionedPayload()
    {
        var schema = JsonNode.Parse(PlannerProtocol.PlanJsonSchema())!;
        Assert.Equal(1, schema["properties"]!["Version"]!["const"]!.GetValue<int>());
        Assert.Equal(2, schema["required"]!.AsArray().Count);
        Assert.Contains("RequestVerification", schema.ToJsonString());
        Assert.DoesNotContain("CreatesTask", schema.ToJsonString());
        Assert.DoesNotContain("VerifiedFinding", PlannerProtocol.ResultJsonSchema());
        var json = JsonNode.Parse(PlannerProtocol.WriteResult(Result()))!;
        json["Payload"]!["Usage"]!.AsObject().Remove("InputTokens");
        Assert.Throws<JsonException>(() => PlannerProtocol.ReadResult(json.ToJsonString()));
    }

    [Fact]
    public void PackingPreservesEvidenceUnknownsAndRecordsDroppedTasksWithinExactByteBudget()
    {
        var results = Enumerable.Range(0, 8).Select(_ => Result() with { TaskId = Guid.NewGuid() }).ToArray();
        var input = PlannerProtocol.Pack(run, scope, results, 2200);
        Assert.NotEmpty(input.Results); Assert.NotEmpty(input.OmittedTaskIds);
        Assert.Equal(CoverageState.Partial, input.Coverage);
        Assert.Equal(results.Length, input.Results.Count + input.OmittedTaskIds.Count);
        Assert.All(input.Results, r => { Assert.Equal([evidence], r.EvidenceIds); Assert.NotEmpty(r.Unknowns); });
        var json = PlannerProtocol.WriteInput(input);
        Assert.True(Encoding.UTF8.GetByteCount(json) <= 2200);
        Assert.Equal(json, PlannerProtocol.WriteInput(PlannerProtocol.ReadInput(json)));
        Assert.Equal(json, PlannerProtocol.WriteInput(PlannerProtocol.Pack(run, scope, results, 2200)));
        var exact = PlannerProtocol.Pack(run, scope, results, Encoding.UTF8.GetByteCount(json));
        Assert.True(Encoding.UTF8.GetByteCount(PlannerProtocol.WriteInput(exact)) <= Encoding.UTF8.GetByteCount(json));
        var empty = PlannerProtocol.Pack(run, scope, [], 1024);
        Assert.Equal(CoverageState.Partial, empty.Coverage);
        Assert.Null(new AgentActualUsage(1, null, 1, 0).UsedTokens);
        Assert.Throws<ArgumentException>(() => new AgentActualUsage(long.MaxValue, 1, 1, 0).Validate());
    }
}
