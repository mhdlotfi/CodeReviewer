namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReflectionCandidate(Guid FindingId, ReviewFinding Finding, FindingAnchorResolutionContract Anchor,
    string FrozenHead, string CurrentHead, string ExpectedDomain, IReadOnlyList<Guid> EvidenceIds);

public sealed record ReflectionCheckResult(bool CanAutoAccept, IReadOnlyList<string> ReasonCodes);
public sealed record ReflectionRetrievalRequest(IReadOnlyList<string> Paths,IReadOnlyList<string> Symbols,
    IReadOnlyList<string> Keywords,int MaxFiles=4,int MaxTokens=4000);

public static class ReflectionEvidenceRetriever
{
    public static async Task<RetrievalResult> RetrieveAsync(IBoundReviewTools tools,AuthorizedRetrievalPolicy policy,
        ReviewStepLease lease,ReflectionCandidate candidate,IReadOnlySet<string> sealedPaths,ReflectionRetrievalRequest request,CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tools);ArgumentNullException.ThrowIfNull(policy);ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if(request.Paths.Count is <1 or >4 || request.MaxFiles is <1 or >4 || request.MaxTokens is <1 or >8000
            || request.Paths.Any(path=>!sealedPaths.Contains(path) || !policy.AllowsPath(path))
            || !sealedPaths.Contains(candidate.Finding.File) || !policy.AllowsPath(candidate.Finding.File)
            || !RepositoryContentSafety.AllowsContent(string.Join('\n',request.Paths.Concat(request.Symbols).Concat(request.Keywords))))
            throw new UnauthorizedAccessException("زمینهٔ reflection خارج از selection مجاز نیست.");
        var args=new RepositoryToolArguments(policy.Scope.HeadSha,request.Paths,request.Symbols,request.Keywords,
            request.MaxFiles,request.MaxTokens,Math.Min(8,request.MaxFiles*2));
        var reference=tools.RegisterArguments(args);
        var kind=request.Symbols.Count>0?ReviewToolKind.FindSymbolReferences:ReviewToolKind.SearchRepository;
        var result=await tools.InvokeAsync(new(lease.TaskId,kind,policy.Scope,policy.Actor,reference,request.MaxTokens),ct);
        ct.ThrowIfCancellationRequested();result.Validate();
        if(result.Evidence.Any(e=>e.Scope!=policy.Scope || !sealedPaths.Contains(e.Path) || !policy.AllowsPath(e.Path)
            || !RepositoryContentSafety.AllowsPath(e.Path)))
            throw new UnauthorizedAccessException("شاهد reflection پس از fetch خارج از scope مجاز نیست.");
        return result;
    }
}

public static class DeterministicReflectionChecks
{
    public static ReflectionCheckResult Check(ReflectionCandidate candidate, IEnumerable<ReflectionCandidate>? peers = null)
    {
        var reasons = new List<string>(); var finding = candidate.Finding;
        if (candidate.FrozenHead != candidate.CurrentHead) reasons.Add("StaleHead");
        if (candidate.Anchor.Status is FindingAnchorStatus.Ambiguous or FindingAnchorStatus.Missing or FindingAnchorStatus.Stale) reasons.Add("InvalidAnchor");
        if (string.IsNullOrWhiteSpace(finding.Impact)) reasons.Add("MissingImpact");
        if (!string.Equals(candidate.ExpectedDomain, finding.Category, StringComparison.OrdinalIgnoreCase)) reasons.Add("DomainMismatch");
        if (candidate.EvidenceIds.Count == 0) reasons.Add("MissingEvidence");
        if (peers is not null && peers.Any(x => x.FindingId != candidate.FindingId && Duplicate(x.Finding, finding))) reasons.Add("Duplicate");
        return new(reasons.Count == 0, reasons.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static bool Duplicate(ReviewFinding a, ReviewFinding b) => a.File == b.File
        && string.Equals(a.Category, b.Category, StringComparison.OrdinalIgnoreCase)
        && Normalize(a.Title) == Normalize(b.Title) && Normalize(a.Evidence) == Normalize(b.Evidence);
    private static string Normalize(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}

public interface IReflectionEvaluator
{
    Task<ReflectionDecisionContract> EvaluateAsync(ReflectionCandidate candidate, CancellationToken ct);
}

public sealed class IndependentReflectionRunner(IReflectionEvaluator evaluator)
{
    public async Task<ReflectionDecisionContract> RunAsync(ReflectionCandidate candidate, IEnumerable<ReflectionCandidate> peers,
        TimeSpan timeout, CancellationToken ct)
    {
        var deterministic = DeterministicReflectionChecks.Check(candidate, peers);
        if (!deterministic.CanAutoAccept && deterministic.ReasonCodes.Any(x => x is "StaleHead" or "InvalidAnchor" or "MissingEvidence"))
            return NeedsHuman(candidate, string.Join(',', deterministic.ReasonCodes));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(timeout);
        try
        {
            var decision = await evaluator.EvaluateAsync(candidate, deadline.Token); decision.Validate();
            if (!deterministic.CanAutoAccept && decision.Disposition == ReflectionDisposition.Accepted)
                return decision with { Disposition = ReflectionDisposition.NeedsHumanReview, ReasonCode = "DeterministicGuard:" + string.Join(',', deterministic.ReasonCodes) };
            return decision;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return NeedsHuman(candidate, "ReflectionTimeout"); }
        catch (Exception e) when (e is ArgumentException or System.Text.Json.JsonException or ReviewPipelineException) { return NeedsHuman(candidate, "ReflectionSchema"); }
    }

    private static ReflectionDecisionContract NeedsHuman(ReflectionCandidate candidate, string reason) => new(candidate.FindingId,
        ReflectionDisposition.NeedsHumanReview, candidate.EvidenceIds, reason, "بررسی مستقل به تصمیم قطعی نرسید.", null, 1, "deterministic-v1");
}

public static class FindingReconciliation
{
    public static ReflectionDisposition Reconcile(ReflectionDecisionContract reflection, FindingAnchorResolutionContract anchor,
        bool citationValid, bool verifiedDefect)
    {
        reflection.Validate(); anchor.Validate();
        if (anchor.Status is FindingAnchorStatus.Ambiguous or FindingAnchorStatus.Missing or FindingAnchorStatus.Stale || !citationValid)
            return ReflectionDisposition.NeedsHumanReview;
        if (reflection.Disposition == ReflectionDisposition.Rejected) return ReflectionDisposition.Rejected;
        return reflection.Disposition == ReflectionDisposition.Accepted && verifiedDefect
            ? ReflectionDisposition.Accepted : ReflectionDisposition.NeedsHumanReview;
    }
}
