using System.Security.Claims;
using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

public enum FindingDecision { Verified, Rejected, NeedsHumanReview }
// این خروجی نقش مستقل است؛ تا کنترل شاهد و freshness، verdict مدل حقیقت نیست.
public sealed record FindingAssessment(Guid ClaimId,FindingDecision Decision,string Precondition,string ChangeImpact,string CounterCase,
    IReadOnlyList<CitationClaim> Citations,IReadOnlyList<Guid> CounterEvidenceIds,bool Deletion=false):IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(ClaimId);ContractGuard.Enum(Decision);PlannerGuard.Text(Precondition,400);PlannerGuard.Text(ChangeImpact,400);PlannerGuard.Text(CounterCase,400);
        PlannerGuard.Items(Citations,8);PlannerGuard.Ids(CounterEvidenceIds,8);
        foreach(var c in Citations){ContractGuard.Id(c.EvidenceId);ContractGuard.Require(ContractGuard.Text(c.Quote,12000),"نقل قول لازم است.");}
    }
}
public sealed record FindingVerification(Guid ClaimId,FindingDecision Decision,string Reason,IReadOnlyList<Guid> EvidenceIds,bool CanInline=false);
public sealed record ReconciledFinding(string Fingerprint,IReadOnlyList<Guid> ClaimIds,IReadOnlyList<Guid> ContributorTasks,
    FindingDecision Decision,IReadOnlyList<FindingVerification> Assessments,bool Disagreement);

public sealed class FindingVerificationService(RepositoryEvidenceStore evidence,CitationValidator citations,RepositoryPolicyResolver policies)
{
    public async Task<FindingVerification> ValidateAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,AgentClaim claim,
        FindingAssessment assessment,IReadOnlySet<Guid> delivered,Func<CancellationToken,Task<string?>> observeHead,CancellationToken ct)
    {
        assessment.Validate();policies.Revalidate(user,policy);
        FindingVerification Result(FindingDecision d,string reason)=>new(claim.Id,d,reason,assessment.Citations.Select(c=>c.EvidenceId).Concat(assessment.CounterEvidenceIds).Distinct().ToArray());
        if(assessment.ClaimId!=claim.Id || assessment.Citations.Count==0 || assessment.Citations.Select(c=>c.EvidenceId).Concat(assessment.CounterEvidenceIds).Any(id=>!delivered.Contains(id)))
            return Result(FindingDecision.Rejected,"MissingAuthorizedWitness");
        var current=false;
        foreach(var citation in assessment.Citations)
        {
            var checkedCitation=await citations.ValidateAsync(user,policy,run,citation,observeHead,new Dictionary<string,IReadOnlySet<int>>(),ct);
            if(!checkedCitation.ValidWitness)return Result(checkedCitation.Reason is "StaleHead" or "HeadUnavailable"?FindingDecision.NeedsHumanReview:FindingDecision.Rejected,checkedCitation.Reason);
            current|=checkedCitation.CanSupportVerification;
        }
        foreach(var id in assessment.CounterEvidenceIds)
        {
            var counter=evidence.ResolveEvidence(user,policy,run,id).Evidence;
            if(counter.SourceVersion!=policy.Scope.HeadSha || counter.Kind is not(EvidenceSourceKind.HeadCode or EvidenceSourceKind.Test))return Result(FindingDecision.NeedsHumanReview,"CounterWitnessNotCurrent");
        }
        // شاهد base و حذف خط، نبود رفتار در head را ثابت نمی‌کنند.
        if(assessment.Deletion || assessment.Citations.Any(c=>c.Deletion || c.Kind==EvidenceSourceKind.BaseCode))return Result(FindingDecision.NeedsHumanReview,"DeletionNeedsIndependentAbsenceProof");
        if(!current || assessment.CounterEvidenceIds.Count==0 || assessment.CounterEvidenceIds.Any(id=>!assessment.Citations.Any(c=>c.EvidenceId==id))
            || !assessment.Citations.Any(c=>claim.EvidenceIds.Contains(c.EvidenceId)))
            return Result(FindingDecision.NeedsHumanReview,"PreconditionOrChangeWitnessIncomplete");
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        return Result(assessment.Decision,assessment.Decision==FindingDecision.Rejected?"IndependentCounterexample":assessment.Decision==FindingDecision.Verified?"IndependentPreconditionAndImpactChecked":"IndependentReviewUncertain");
    }

    public static IReadOnlyList<ReconciledFinding> Reconcile(OrchestratorState state,Func<Guid,EvidenceChunk> resolve)
    {
        string Fingerprint(AgentClaim c)
        {
            var witnesses=c.EvidenceIds.Select(id=>{try{var e=resolve(id);return $"{e.Kind}:{e.Path}:{e.StartLine}:{e.EndLine}:{e.Content.ContentHash}";}catch(UnauthorizedAccessException){return "unavailable:"+id;}}).Order();
            return ReviewStepStore.Hash(Regex.Replace(c.Summary.Normalize().Trim(),@"\s+"," ")+"|"+string.Join('|',witnesses));
        }
        var claims=state.Tasks.SelectMany(t=>(t.Result?.Claims ?? []).Where(c=>c.Kind==AgentClaimKind.FindingCandidate).Select(c=>new{Task=t.Action.Id,Claim=c}));
        return claims.GroupBy(x=>Fingerprint(x.Claim)).Select(group=>
        {
            var ids=group.Select(x=>x.Claim.Id).Distinct().ToArray();
            var results=state.Tasks.Where(t=>t.Action.Role==AgentRole.FindingVerifier && t.Result?.State==AgentTaskState.Succeeded)
                .SelectMany(t=>t.Result!.Verifications ?? []).Where(v=>ids.Contains(v.ClaimId)).ToArray();
            var witnessesAvailable=true;
            foreach(var id in group.SelectMany(x=>x.Claim.EvidenceIds).Concat(results.SelectMany(v=>v.EvidenceIds)).Distinct())
                try{resolve(id);}catch(UnauthorizedAccessException){witnessesAvailable=false;}
            var disagreement=results.Select(v=>v.Decision).Distinct().Count()>1;
            var decision=!witnessesAvailable || disagreement || ids.Any(id=>!results.Any(r=>r.ClaimId==id)) || results.Any(r=>r.Decision==FindingDecision.NeedsHumanReview)
                ?FindingDecision.NeedsHumanReview:results.All(r=>r.Decision==FindingDecision.Verified)?FindingDecision.Verified:FindingDecision.Rejected;
            return new ReconciledFinding(group.Key,ids,group.Select(x=>x.Task).Distinct().ToArray(),decision,results,disagreement);
        }).ToArray();
    }

    public static FindingDecision Reconcile(FindingVerification verification, FindingAnchorResolutionContract anchor,
        ReflectionDecisionContract reflection, bool citationValid)
    {
        var disposition = FindingReconciliation.Reconcile(reflection, anchor, citationValid, verification.Decision == FindingDecision.Verified);
        return disposition switch { ReflectionDisposition.Accepted => FindingDecision.Verified,
            ReflectionDisposition.Rejected => FindingDecision.Rejected, _ => FindingDecision.NeedsHumanReview };
    }
}

public sealed record AnchoredCitationResult(FindingAnchorResolutionContract Anchor,CitationValidation Citation,bool VerifiedDefect);
public sealed class AnchoredCitationValidator(FindingAnchorResolver resolver,CitationValidator citations)
{
    public async Task<AnchoredCitationResult> ResolveThenValidateAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,
        AnchorCandidate candidate,IReadOnlyList<DiffLine> diff,IReadOnlyList<HeadFile> headFiles,CitationClaim original,
        Func<CancellationToken,Task<string?>> observeHead,IReadOnlyDictionary<string,IReadOnlySet<int>> addedLines,CancellationToken ct)
    {
        var anchor=await resolver.ResolveAsync(candidate,diff,headFiles,ct);
        if(anchor.Status is not(FindingAnchorStatus.ExactHunk or FindingAnchorStatus.ExactHead or FindingAnchorStatus.UniqueCrossFile))
            return new(anchor,new(false,false,false,"Anchor"+anchor.Status),false);
        var corrected=original with{Path=anchor.Path!,StartLine=anchor.StartLine!.Value,EndLine=anchor.EndLine!.Value,Quote=candidate.Quote};
        var citation=await citations.ValidateAsync(user,policy,run,corrected,observeHead,addedLines,ct);
        return new(anchor,citation,false); // location validation alone never verifies a defect.
    }
}
