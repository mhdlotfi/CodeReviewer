using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CodeReviewer.Web.Services.Agentic;

public enum NativeReviewMode { Off, PreviewOnly, Shadow, Pilot, Default }
public enum ReviewSelectionState { Selected, Excluded, Deleted, TooLarge, Denied }
public enum ReviewPipelineItemState { Pending, Running, Completed, Reused, Failed, Waived }
public enum ReviewPipelineGroupState { Pending, Running, Completed, Reused, Failed, Waived }
public enum ReviewPipelineManifestState { Draft, Sealed, Running, Completed, Incomplete, Failed, TimedOut, Cancelled, Stale }
public enum ReviewPipelineFailureClass { Transient, Permanent, Input, Schema, Truncation, Tool, Budget, Authorization, Integrity, Cancelled }
public enum FindingAnchorStatus { ExactHunk, ExactHead, UniqueCrossFile, Ambiguous, Missing, Stale }
public enum ReflectionDisposition { Accepted, Rejected, NeedsHumanReview }
public enum ReviewPipelinePhase { FreezeInput, SelectAndSeal, ResolveRules, PlanGroups, DispatchReview, ResolveAnchors, ReflectAndVerify, AggregateManifest, ProjectFindings, ExportOnDemand }
public enum ReviewRuleLayer { Server, Organization, Repository, Profile, Run }
public enum ReviewRuleMergeMode { Replace, MergeWithLower }
public enum ReviewRuleAuthority { System, Administrator, RepositoryOwner, Reviewer }
public enum FindingComparisonState { New, Persisting, Resolved, NotReviewed }

public sealed record NativeReviewPipelineRequest(
    Guid RunId,
    RepositoryScope Scope,
    string Actor,
    NativeReviewMode Mode,
    string DiffFingerprint,
    string PolicyFingerprint,
    string ProfileFingerprint,
    string CapabilityFingerprint,
    string BudgetFingerprint,
    string PipelineVersion,
    bool PublishAllowed = false,
    Guid? ModelId = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RunId);
        ArgumentNullException.ThrowIfNull(Scope);
        Scope.Validate();
        ContractGuard.Enum(Mode);
        ContractGuard.Require(ContractGuard.Text(Actor, 300) && ContractGuard.Hash(DiffFingerprint)
            && ContractGuard.Hash(PolicyFingerprint) && ContractGuard.Hash(ProfileFingerprint)
            && ContractGuard.Hash(CapabilityFingerprint) && ContractGuard.Hash(BudgetFingerprint)
            && ContractGuard.Text(PipelineVersion, 100), "درخواست pipeline معتبر نیست.");
        ContractGuard.Require(ModelId is null || ModelId != Guid.Empty, "شناسهٔ مدل معتبر نیست.");
        ContractGuard.Require(!PublishAllowed || Mode is NativeReviewMode.Pilot or NativeReviewMode.Default,
            "انتشار فقط در حالت Pilot یا Default مجاز است.");
    }
}

public sealed record NativeReviewPipelineResult(
    Guid RunId,
    Guid ManifestId,
    ReviewPipelineManifestState State,
    string InputIdentity,
    int Selected,
    int Completed,
    int Failed,
    IReadOnlyList<string> Limitations) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RunId); ContractGuard.Id(ManifestId); ContractGuard.Enum(State);
        ContractGuard.Require(ContractGuard.Hash(InputIdentity) && Selected >= 0 && Completed >= 0
            && Failed >= 0 && Completed + Failed <= Selected, "نتیجهٔ pipeline معتبر نیست.");
        ContractGuard.Items(Limitations);
        ContractGuard.Require(Limitations.All(x => ContractGuard.Text(x, 200)), "محدودیت pipeline معتبر نیست.");
    }
}

public sealed record ReviewSelectionDecision(
    int Index,
    string Path,
    string DiffHash,
    ReviewSelectionState State,
    string ReasonCode,
    bool Required,
    string? WaiverActor = null,
    string? WaiverReason = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Enum(State);
        ContractGuard.Require(Index >= 0 && ContractGuard.Path(Path) && ContractGuard.Hash(DiffHash)
            && ContractGuard.Text(ReasonCode, 100) && (WaiverActor is null || ContractGuard.Text(WaiverActor, 300))
            && (WaiverReason is null || ContractGuard.Text(WaiverReason, 500))
            && ((WaiverActor is null) == (WaiverReason is null)), "تصمیم selection معتبر نیست.");
    }
}

public sealed record ReviewGroupContract(
    Guid Id,
    int Sequence,
    string Label,
    string Strategy,
    string Fingerprint,
    IReadOnlyList<int> ItemIndexes,
    ReviewPipelineGroupState State = ReviewPipelineGroupState.Pending) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Enum(State); ContractGuard.Items(ItemIndexes);
        ContractGuard.Require(Sequence >= 0 && ContractGuard.Text(Label, 120) && ContractGuard.Text(Strategy, 50)
            && ContractGuard.Hash(Fingerprint) && ItemIndexes.Count > 0 && ItemIndexes.All(x => x >= 0)
            && ItemIndexes.Distinct().Count() == ItemIndexes.Count, "گروه review معتبر نیست.");
    }
}

public sealed record FindingAnchorResolutionContract(
    Guid FindingId,
    FindingAnchorStatus Status,
    string Method,
    string? Path,
    int? StartLine,
    int? EndLine,
    string QuoteHash,
    string HeadSha,
    int Version = 1) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(FindingId); ContractGuard.Enum(Status);
        ContractGuard.Require(Version > 0 && ContractGuard.Text(Method, 50) && ContractGuard.Hash(QuoteHash)
            && ContractGuard.Text(HeadSha, 64) && (Path is null || ContractGuard.Path(Path))
            && ((StartLine is null && EndLine is null) || StartLine > 0 && EndLine >= StartLine), "anchor معتبر نیست.");
        if (Status is FindingAnchorStatus.ExactHunk or FindingAnchorStatus.ExactHead or FindingAnchorStatus.UniqueCrossFile)
            ContractGuard.Require(Path is not null && StartLine.HasValue, "anchor معتبر باید مکان دقیق داشته باشد.");
    }
}

public sealed record ReflectionDecisionContract(
    Guid FindingId,
    ReflectionDisposition Disposition,
    IReadOnlyList<Guid> EvidenceIds,
    string ReasonCode,
    string Explanation,
    string? CounterCase,
    double Uncertainty,
    string EvaluatorVersion) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(FindingId); ContractGuard.Enum(Disposition); ContractGuard.Items(EvidenceIds);
        ContractGuard.Require(EvidenceIds.All(x => x != Guid.Empty) && EvidenceIds.Distinct().Count() == EvidenceIds.Count
            && ContractGuard.Text(ReasonCode, 100) && ContractGuard.Text(Explanation, 4000)
            && (CounterCase is null || ContractGuard.Text(CounterCase, 2000))
            && double.IsFinite(Uncertainty) && Uncertainty is >= 0 and <= 1
            && ContractGuard.Text(EvaluatorVersion, 100), "تصمیم reflection معتبر نیست.");
    }
}

public static class NativeReviewContractJson
{
    public const int Version = 1;
    public const int MaxPayloadBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static string Write<T>(T value) where T : IAgentContract
    {
        ArgumentNullException.ThrowIfNull(value);
        value.Validate();
        var json = JsonSerializer.Serialize(new ContractEnvelope<T>(Version, value), Options);
        EnsureSize(json);
        return json;
    }

    public static T Read<T>(string json) where T : IAgentContract
    {
        ArgumentNullException.ThrowIfNull(json);
        EnsureSize(json);
        var envelope = JsonSerializer.Deserialize<ContractEnvelope<T>>(json, Options)
            ?? throw new JsonException("قرارداد pipeline خالی است.");
        if (envelope.Version != Version || envelope.Payload is null)
            throw new JsonException("نسخهٔ قرارداد pipeline پشتیبانی نمی‌شود.");
        envelope.Payload.Validate();
        return envelope.Payload;
    }

    private static void EnsureSize(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
            throw new JsonException("payload قرارداد pipeline بیش از سقف مجاز است.");
    }
}
