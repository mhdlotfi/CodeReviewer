using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodeReviewer.Web.Services.Agentic;

public interface IAgentContract { void Validate(); }

public sealed record ContractEnvelope<T>(int Version, T Payload) where T : IAgentContract;

public static class AgentContractJson
{
    public const int Version = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static string Write<T>(T value) where T : IAgentContract
    {
        ArgumentNullException.ThrowIfNull(value);
        value.Validate();
        return JsonSerializer.Serialize(new ContractEnvelope<T>(Version, value), Options);
    }

    public static T Read<T>(string json) where T : IAgentContract
    {
        var envelope = JsonSerializer.Deserialize<ContractEnvelope<T>>(json, Options)
            ?? throw new JsonException("قرارداد خالی است.");
        if (envelope.Version != Version || envelope.Payload is null)
            throw new JsonException("نسخه یا محتوای قرارداد معتبر نیست.");
        envelope.Payload.Validate();
        return envelope.Payload;
    }
}

internal static class ContractGuard
{
    public static void Require(bool condition, string message)
    {
        if (!condition) throw new ArgumentException(message);
    }
    public static bool Text(string? value, int max = 2000) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
    public static bool Hash(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    public static bool Path(string? value) => Text(value) && !value!.Contains('\\') && !value.Contains(':')
        && !value.StartsWith('/') && value.Split('/').All(p => p.Length > 0 && p is not "." and not "..");
    public static void Id(Guid value) => Require(value != Guid.Empty, "شناسه خالی است.");
    public static void Items<T>(IReadOnlyList<T>? values) => Require(values is not null && values.Count <= 256 && values.All(v => v is not null), "فهرست قرارداد معتبر نیست.");
    public static void Enum<T>(T value) where T : struct, Enum => Require(System.Enum.IsDefined(value), "مقدار قرارداد شناخته‌شده نیست.");
}

public enum ReviewEngineMode { Legacy, Agentic }
public enum AgentRole { ContextScout, DomainReviewer, FindingVerifier, RepairAgent, Orchestrator }
public enum AgentTaskState { Pending, Ready, Running, Succeeded, RetryPending, Failed, Cancelled, BudgetExceeded, Unsupported }
public enum AgentActionKind { CreateTask, RequestEvidence, RequestVerification, RequestRepair, Complete, NeedKnowledge }
public enum CapabilityStatus { Unknown, Supported, Unsupported, Unavailable }
public enum ModelProtocol { Plain, JsonSchema, ValidatedPlan, NativeTools }
public enum TokenParameter { MaxTokens, MaxCompletionTokens }
public enum ProbeState { Unknown, Ready, Unavailable, Unsupported }
public enum CapabilityConfidence { Unknown, SyntheticObserved, AdapterDeclared }
public enum ModelErrorKind { Authentication, Authorization, InvalidEndpoint, UnsupportedCapability, InputTooLarge, RateLimited, ProviderTransient, AttemptTimeout, InvalidSchema, TruncatedOutput, ToolUnavailable, BudgetExceeded }
public enum EvidenceSourceKind { HeadCode, BaseCode, Test, Documentation, BusinessRule, ReviewMemory }
public enum CoverageState { Complete, Partial, Unavailable, Disabled }
public enum MemoryTrust { Hypothesis, VerifiedFinding, RejectedFinding, VerifiedRule, Superseded, UnverifiedHistorical }
public enum RepairStage { Proposed, ExampleOnly, ApplyValidated, BuildPassed, BuildFailed, TestsPassed, TestsFailed, FullyValidated, InfrastructureUnavailable, UnsupportedValidation, Stale, Rejected }
public enum TuningState { Proposed, OfflineEvaluating, Rejected, Eligible, Canary, Active, RolledBack, PausedInsufficientEvidence }
public enum ReviewToolKind { ReadFileAtSha, SearchRepository, FindSymbolReferences, FindRelatedTests, GetBusinessRules, SearchReviewMemory }
public enum BuildExecutionState { Pending, Running, Passed, Failed, TimedOut, Cancelled, InfrastructureError }

public sealed record RepositoryScope(Guid ConnectionId, string RepositoryId, string HeadSha, string? BaseSha = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(ConnectionId);
        ContractGuard.Require(ContractGuard.Text(RepositoryId, 200) && ContractGuard.Text(HeadSha, 64)
            && (BaseSha is null || ContractGuard.Text(BaseSha, 64)), "محدودهٔ مخزن معتبر نیست.");
    }
}

public sealed record ArtifactReference(string Id, string ContentHash) : IAgentContract
{
    public void Validate() => ContractGuard.Require(ContractGuard.Text(Id, 200) && ContractGuard.Hash(ContentHash), "ارجاع artifact معتبر نیست.");
}

public sealed record AgentBudget(int MaxRequests = 40, int MaxToolCalls = 64, int MaxTasks = 20,
    int MaxDepth = 2, long MaxTokens = 120000, int TimeoutSeconds = 1800) : IAgentContract
{
    public void Validate() => ContractGuard.Require(MaxRequests > 0 && MaxToolCalls >= 0 && MaxTasks > 0
        && MaxDepth is >= 0 and <= 16 && MaxTokens > 0 && TimeoutSeconds is > 0 and <= 86400, "بودجه معتبر نیست.");
}

public sealed record RequestBudget(int InputTokens, int OutputTokens, int SeparateReasoningTokens,
    int FramingReserve, int? ContextWindowTokens, int TimeoutSeconds) : IAgentContract
{
    public long ReservedTokens => (long)InputTokens + OutputTokens + SeparateReasoningTokens + FramingReserve;
    public void Validate() => ContractGuard.Require(InputTokens > 0 && OutputTokens > 0 && SeparateReasoningTokens >= 0
        && FramingReserve >= 0 && TimeoutSeconds is > 0 and <= 600
        && (ContextWindowTokens is null || ContextWindowTokens > 0 && ReservedTokens <= ContextWindowTokens), "بودجهٔ درخواست از محدوده خارج است.");
}

public sealed record ModelIdentity(Guid ConnectionId, string Provider, string Endpoint, string Model,
    string CredentialRevision, string AdapterRevision) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(ConnectionId);
        ContractGuard.Require(ContractGuard.Text(Provider, 40) && ContractGuard.Text(Model, 200)
            && ContractGuard.Text(CredentialRevision, 100) && ContractGuard.Text(AdapterRevision, 100)
            && Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "acp+stdio")
            && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment), "هویت مدل معتبر نیست.");
    }
}

public sealed record ModelCapabilitySnapshot(Guid Id, ModelIdentity Identity, CapabilityStatus Schema,
    CapabilityStatus Tools, ModelProtocol Protocol, int? DeclaredContextTokens, int ObservedInputTokens,
    int ObservedOutputTokens, DateTimeOffset TestedUtc, DateTimeOffset ExpiresUtc,
    TokenParameter TokenParameter = TokenParameter.MaxTokens, ProbeState ProbeState = ProbeState.Unknown,
    CapabilityStatus Plan = CapabilityStatus.Unknown, int? DeclaredInputTokens = null,
    int? DeclaredOutputTokens = null, bool SeparateReasoning = false, string Tokenizer = "utf8-upper-bound-v1",
    int ProbeRequests = 0, long ProbeReservedTokens = 0, double? LatencyMilliseconds = null,
    CapabilityConfidence Confidence = CapabilityConfidence.Unknown) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ArgumentNullException.ThrowIfNull(Identity); Identity.Validate();
        ContractGuard.Enum(Schema); ContractGuard.Enum(Tools); ContractGuard.Enum(Protocol);
        ContractGuard.Enum(TokenParameter); ContractGuard.Enum(ProbeState); ContractGuard.Enum(Plan);
        ContractGuard.Enum(Confidence);
        ContractGuard.Require((DeclaredInputTokens is null || DeclaredInputTokens > 0)
            && (DeclaredOutputTokens is null || DeclaredOutputTokens > 0) && ContractGuard.Text(Tokenizer,100)
            && ProbeRequests is >= 0 and <= 6 && ProbeReservedTokens is >= 0 and <= 24000
            && (LatencyMilliseconds is null || double.IsFinite(LatencyMilliseconds.Value) && LatencyMilliseconds>=0), "آمار calibration معتبر نیست.");
        ContractGuard.Require((DeclaredContextTokens is null || DeclaredContextTokens > 0) && ObservedInputTokens > 0
            && ObservedOutputTokens > 0 && ExpiresUtc > TestedUtc, "پاکت توان مدل معتبر نیست.");
    }
}

public sealed record ModelRequestEnvelope(Guid RequestId, Guid TaskId, ModelIdentity Model,
    RequestBudget Budget, ModelProtocol Protocol, ArtifactReference Input, string SchemaId) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RequestId); ContractGuard.Id(TaskId); ContractGuard.Enum(Protocol);
        ArgumentNullException.ThrowIfNull(Model); Model.Validate();
        ArgumentNullException.ThrowIfNull(Budget); Budget.Validate();
        ArgumentNullException.ThrowIfNull(Input); Input.Validate();
        ContractGuard.Require(ContractGuard.Text(SchemaId, 100), "شناسهٔ schema لازم است.");
    }
}

public sealed record ModelResponseEnvelope(Guid RequestId, ArtifactReference? Output, ModelErrorKind? Error,
    long? InputTokens, long? OutputTokens, string? ProviderRequestId = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RequestId);
        ContractGuard.Require((Output is null) != (Error is null) && (InputTokens is null || InputTokens >= 0)
            && (OutputTokens is null || OutputTokens >= 0) && (ProviderRequestId is null || ContractGuard.Text(ProviderRequestId, 200)), "پاسخ درخواست معتبر نیست.");
        Output?.Validate(); if (Error.HasValue) ContractGuard.Enum(Error.Value);
    }
}

public sealed record EvidenceChunk(Guid Id, RepositoryScope Scope, EvidenceSourceKind Kind, string Path,
    int StartLine, int EndLine, string SourceVersion, ArtifactReference Content) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Enum(Kind);
        ArgumentNullException.ThrowIfNull(Scope); Scope.Validate(); ArgumentNullException.ThrowIfNull(Content); Content.Validate();
        ContractGuard.Require(ContractGuard.Path(Path) && StartLine > 0 && EndLine >= StartLine
            && ContractGuard.Text(SourceVersion, 200), "محل شاهد معتبر نیست.");
        if (Kind is EvidenceSourceKind.HeadCode or EvidenceSourceKind.Test or EvidenceSourceKind.Documentation)
            ContractGuard.Require(SourceVersion == Scope.HeadSha, "شاهد متعلق به Head نیست.");
        if (Kind == EvidenceSourceKind.BaseCode)
            ContractGuard.Require(Scope.BaseSha is not null && SourceVersion == Scope.BaseSha, "شاهد متعلق به Base نیست.");
    }
}

public sealed record ReviewContextQuery(RepositoryScope Scope, IReadOnlyList<string> Paths, int MaxFiles, int MaxTokens) : IAgentContract
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Scope); Scope.Validate(); ContractGuard.Items(Paths);
        ContractGuard.Require(Paths.All(ContractGuard.Path) && MaxFiles > 0 && MaxTokens > 0, "درخواست زمینه معتبر نیست.");
    }
}

public sealed record RetrievalResult(CoverageState Coverage, IReadOnlyList<EvidenceChunk> Evidence,BusinessKnowledgeResult? Knowledge=null,IReadOnlyList<OptionalAdapterDiagnostic>? Adapters=null,MemorySearchResult? Memory=null) : IAgentContract
{
    public void Validate() { ContractGuard.Enum(Coverage); ContractGuard.Items(Evidence); foreach (var item in Evidence) item.Validate();Memory?.Validate();
        if(Adapters is not null) {ContractGuard.Require(Adapters.Count<=3 && Adapters.Select(a=>a.Kind).Distinct().Count()==Adapters.Count,"وضعیت adapter معتبر نیست.");foreach(var a in Adapters) {ContractGuard.Enum(a.Kind);ContractGuard.Enum(a.State);ContractGuard.Require(ContractGuard.Text(a.Reason,100),"دلیل adapter معتبر نیست.");}} }
}

public sealed record AgentAction(AgentActionKind Kind, string Goal, AgentRole? Role,
    IReadOnlyList<Guid> Dependencies, IReadOnlyList<Guid> EvidenceIds, AgentBudget Budget) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Enum(Kind); if (Role.HasValue) ContractGuard.Enum(Role.Value);
        ContractGuard.Require(ContractGuard.Text(Goal) && (Kind != AgentActionKind.CreateTask || Role.HasValue), "هدف یا نقش action معتبر نیست.");
        ContractGuard.Items(Dependencies); ContractGuard.Items(EvidenceIds);
        ContractGuard.Require(Dependencies.All(id => id != Guid.Empty) && EvidenceIds.All(id => id != Guid.Empty)
            && Dependencies.Distinct().Count() == Dependencies.Count && EvidenceIds.Distinct().Count() == EvidenceIds.Count, "ارجاع action معتبر نیست.");
        ArgumentNullException.ThrowIfNull(Budget); Budget.Validate();
    }
}

public sealed record AgentTaskResult(Guid TaskId, AgentTaskState State, CoverageState Coverage,
    IReadOnlyList<Guid> FindingIds, IReadOnlyList<Guid> EvidenceIds, IReadOnlyList<string> Unknowns, long UsedTokens) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(TaskId); ContractGuard.Enum(State); ContractGuard.Enum(Coverage);
        ContractGuard.Items(FindingIds); ContractGuard.Items(EvidenceIds); ContractGuard.Items(Unknowns);
        ContractGuard.Require(FindingIds.All(id => id != Guid.Empty) && EvidenceIds.All(id => id != Guid.Empty)
            && Unknowns.All(s => ContractGuard.Text(s)) && UsedTokens >= 0
            && (State != AgentTaskState.Succeeded || Coverage != CoverageState.Unavailable), "نتیجهٔ وظیفه معتبر نیست.");
    }
}

public sealed record MemoryEntry(Guid Id, RepositoryScope Scope, Guid SourceRunId, MemoryTrust Trust,
    string SourceVersion, ArtifactReference Content, Guid? SupersedesId = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Id(SourceRunId); ContractGuard.Enum(Trust);
        ArgumentNullException.ThrowIfNull(Scope); Scope.Validate(); ArgumentNullException.ThrowIfNull(Content); Content.Validate();
        ContractGuard.Require(ContractGuard.Text(SourceVersion, 200) && SupersedesId != Id && SupersedesId != Guid.Empty, "منشأ حافظه معتبر نیست.");
    }
}

public sealed record PatchFile(string Path, string? PreimageHash, string? ResultHash) : IAgentContract
{
    public void Validate() => ContractGuard.Require(ContractGuard.Path(Path)
        && (PreimageHash is null || ContractGuard.Hash(PreimageHash)) && (ResultHash is null || ContractGuard.Hash(ResultHash))
        && (PreimageHash is not null || ResultHash is not null), "فایل patch معتبر نیست.");
}

public sealed record RepairProposal(Guid Id, Guid FindingId, RepositoryScope Scope, RepairStage Stage,
    IReadOnlyList<PatchFile> Files, ArtifactReference? Patch, IReadOnlyList<string> Assumptions) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Id(FindingId); ContractGuard.Enum(Stage);
        ArgumentNullException.ThrowIfNull(Scope); Scope.Validate(); ContractGuard.Items(Files); ContractGuard.Items(Assumptions);
        foreach (var file in Files) file.Validate(); Patch?.Validate();
        ContractGuard.Require(Files.Select(f => f.Path).Distinct(StringComparer.Ordinal).Count() == Files.Count
            && Assumptions.All(a => ContractGuard.Text(a))
            && (Stage is RepairStage.ExampleOnly or RepairStage.Rejected || Files.Count > 0 && Patch is not null), "پیشنهاد اصلاح معتبر نیست.");
    }
}

public sealed record TuningCandidate(Guid Id, Guid ParentVersion, TuningState State,
    IReadOnlyDictionary<string, JsonElement> Changes, IReadOnlyList<Guid> AssessmentIds) : IAgentContract
{
    private static readonly HashSet<string> Allowed = ["InputPacking", "TopK", "ChunkSize", "TimeoutSeconds", "Concurrency", "RoleModelAssignment", "RetryPolicy", "ResearchDepth", "PromptVersion", "SchemaVersion"];
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Id(ParentVersion); ContractGuard.Enum(State); ContractGuard.Items(AssessmentIds);
        ContractGuard.Require(Changes is not null && Changes.Count<=10 && (Changes.Count>0 || State is TuningState.Rejected or TuningState.PausedInsufficientEvidence)
            && Changes.All(c => Allowed.Contains(c.Key) && c.Value.ValueKind is not JsonValueKind.Undefined)
            && AssessmentIds.All(id => id != Guid.Empty), "تغییر tuning خارج از محدوده است.");
    }
}

public interface IModelCapabilityProfiler { Task<ModelCapabilitySnapshot> ProfileAsync(ModelIdentity model, AgentBudget budget, CancellationToken ct); }
public interface IModelRequestExecutor { Task<ModelResponseEnvelope> ExecuteAsync(ModelRequestEnvelope request, CancellationToken ct); }
public interface IReviewContextRetriever { Task<RetrievalResult> RetrieveAsync(ReviewContextQuery query, CancellationToken ct); }
public interface IReviewOrchestrator { Task<AgentTaskResult> AdvanceAsync(Guid runId, long leaseFence, CancellationToken ct); }
public interface IReviewMemory { Task<IReadOnlyList<MemoryEntry>> SearchAsync(ReviewContextQuery query, CancellationToken ct); Task RecordOutcomeAsync(MemoryEntry outcome, CancellationToken ct); }
public interface IRepairService { Task<RepairProposal> GenerateAsync(Guid verifiedFindingId, AgentBudget budget, CancellationToken ct); }
public interface IPatchValidator { Task<RepairStage> ValidateAsync(RepairProposal patch, CancellationToken ct); }
public sealed record AuthorizedToolCall(Guid TaskId, ReviewToolKind Tool, RepositoryScope Scope,
    string ActorReference, ArtifactReference Arguments, int MaxBytes) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(TaskId); ContractGuard.Enum(Tool);
        ArgumentNullException.ThrowIfNull(Scope); Scope.Validate(); ArgumentNullException.ThrowIfNull(Arguments); Arguments.Validate();
        ContractGuard.Require(ContractGuard.Text(ActorReference, 300) && MaxBytes is > 0 and <= 1048576, "درخواست ابزار معتبر نیست.");
    }
}
public sealed record BuildTestRequest(Guid RunId, RepositoryScope Scope, ArtifactReference Patch,
    string PresetId, int TimeoutSeconds, int MemoryMegabytes, int MaxOutputBytes) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RunId); ArgumentNullException.ThrowIfNull(Scope); Scope.Validate();
        ArgumentNullException.ThrowIfNull(Patch); Patch.Validate();
        ContractGuard.Require(ContractGuard.Text(PresetId, 100) && PresetId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && TimeoutSeconds is > 0 and <= 1800 && MemoryMegabytes > 0 && MaxOutputBytes is > 0 and <= 1048576,
            "preset یا محدودیت runner معتبر نیست.");
    }
}
public sealed record BuildTestResult(Guid ExecutionId, BuildExecutionState State, int? ExitCode,
    ArtifactReference? RedactedOutput) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(ExecutionId); ContractGuard.Enum(State); RedactedOutput?.Validate();
        ContractGuard.Require(State != BuildExecutionState.Passed || ExitCode == 0, "نتیجهٔ runner معتبر نیست.");
    }
}
public interface IReviewToolGateway { Task<RetrievalResult> InvokeAsync(AuthorizedToolCall call, CancellationToken ct); }
public interface IBoundReviewTools : IReviewToolGateway { ArtifactReference RegisterArguments(RepositoryToolArguments input); }
public interface IBuildTestRunner { Task<BuildTestResult> SubmitAsync(BuildTestRequest request, CancellationToken ct); }
public interface IAdaptiveTuningService
{
    Task<TuningCandidate> ProposeAsync(Guid assessmentId, CancellationToken ct);
    Task<TuningState> EvaluateAsync(TuningCandidate candidate, CancellationToken ct);
    Task<bool> PromoteAsync(Guid candidateId, Guid expectedActiveVersion, CancellationToken ct);
    Task RollbackAsync(Guid candidateId, CancellationToken ct);
}
