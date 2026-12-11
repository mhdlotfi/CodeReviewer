using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record RequiredReviewCoverage(string Path,string Domain,CoverageState Coverage,IReadOnlyList<Guid> Tasks,IReadOnlyList<string> Limitations);
public sealed record AgentTaskTrace(Guid TaskId,Guid? ParentTaskId,AgentRole Role,string? Domain,Guid? ModelConnectionId,
    ModelProtocol? InitialProtocol,AgentTaskState State,AgentActualUsage Usage,IReadOnlyList<Guid> Dependencies);
public sealed record AgenticTerminalReport(string Status,IReadOnlyList<RequiredReviewCoverage> Coverage,IReadOnlyList<ReconciledFinding> Findings,
    IReadOnlyList<AgentTaskTrace> Trace,IReadOnlyList<string> Limitations,bool ReleaseApproved=false,bool PublicationAuthorized=false,
    IReadOnlyList<AgentModelAttemptTrace>? ModelAttempts=null);
public sealed record AgentModelAttemptTrace(Guid TaskId,Guid? ModelConnectionId,string Role,ModelProtocol? Protocol,string? Error,long ReservedTokens,long? InputTokens,long? OutputTokens);

public static class ReviewAggregation
{
    public static AgenticTerminalReport Build(OrchestratorState state,Func<Guid,EvidenceChunk> resolve,bool currentHead)
    {
        var findings=FindingVerificationService.Reconcile(state,resolve);
        if(!currentHead)findings=findings.Select(f=>f with{Decision=FindingDecision.NeedsHumanReview}).ToArray();
        var coverage=state.Seed.ChangedPaths.SelectMany(path=>state.Seed.RequiredDomains.Select(domain=>
        {
            var tasks=state.Tasks.Where(t=>t.Action.Role==AgentRole.DomainReviewer && t.Action.Domain==domain
                && t.Result?.CheckedScopes.Any(s=>s.Path==path && s.Domain==domain)==true).ToArray();
            var reasons=new HashSet<string>();
            if(tasks.Length==0)reasons.Add("RequiredScopeNotReviewed");
            bool HasWitness(ScheduledReviewTask t)=>(t.Result?.EvidenceIds ?? []).Any(id=>
            {try{var e=resolve(id);return e.Path==path && e.SourceVersion==state.Scope.HeadSha
                && (e.Kind is EvidenceSourceKind.HeadCode or EvidenceSourceKind.Test
                    || e.Kind==EvidenceSourceKind.Documentation && LexicalEvidence.Kind(path,state.Scope.HeadSha,state.Scope)==EvidenceSourceKind.Documentation);
            }catch(UnauthorizedAccessException){return false;}});
            if(tasks.Any(t=>!HasWitness(t)))reasons.Add("RequiredScopeWitnessMissing");
            if(tasks.Any(t=>t.State!=AgentTaskState.Succeeded || t.Result?.Coverage!=CoverageState.Complete
                || t.Result.CheckedScopes.Any(s=>s.Path==path && s.Domain==domain && s.Coverage!=CoverageState.Complete)))reasons.Add("RequiredScopeIncomplete");
            if(state.Tasks.Any(t=>t.Action.Role==AgentRole.DomainReviewer && t.Action.Domain==domain && t.State!=AgentTaskState.Succeeded))reasons.Add("RequiredDomainTaskUnsuccessful");
            if(!currentHead)reasons.Add("CurrentHeadUnconfirmed");
            return new RequiredReviewCoverage(path,domain,reasons.Count==0?CoverageState.Complete:CoverageState.Partial,tasks.Select(t=>t.Action.Id).ToArray(),reasons.Order().ToArray());
        })).ToArray();
        var limitations=new HashSet<string>(state.Tasks.SelectMany(t=>(t.Result?.Unknowns ?? []).Where(u=>u!="ChildInvestigationRequested"
            || !state.Tasks.Any(child=>child.Action.ParentTaskId==t.Action.Id) || state.Tasks.Any(child=>child.Action.ParentTaskId==t.Action.Id && child.Result?.Coverage!=CoverageState.Complete))));
        if(state.Tasks.Any(t=>t.Result is null || t.State!=AgentTaskState.Succeeded))limitations.Add("RequiredTasksUnfinishedOrFailed");
        if(findings.Any(f=>f.Decision==FindingDecision.NeedsHumanReview))limitations.Add("FindingVerificationUnresolved");
        if(!currentHead)limitations.Add("CurrentHeadUnconfirmed");
        if(state.StopReason!="CompletionProposedCoverageNotAggregated")limitations.Add(state.StopReason ?? "CompletionNotProposed");
        var status=state.StopReason=="Stale"?"Stale":state.StopReason=="TimedOut"?"TimedOut":state.StopReason=="Cancelled"?"Cancelled":state.StopReason=="Failed"?"Failed":
            limitations.Count==0 && coverage.All(c=>c.Coverage==CoverageState.Complete)?"Completed":"Incomplete";
        return new(status,coverage,findings,state.Tasks.Select(t=>new AgentTaskTrace(t.Action.Id,t.Action.ParentTaskId,t.Action.Role!.Value,t.Action.Domain,
            t.Binding?.Capability.Identity.ConnectionId,t.Binding?.Protocol,t.State,t.Result?.Usage ?? new(null,null,0,0),t.Action.Dependencies)).ToArray(),limitations.Order().ToArray());
    }
}

public sealed class ReviewTerminalAggregator(OrchestratorSchedulerStore scheduler,RepositoryEvidenceStore evidence,
    RepositorySourceReader source,SqlDataStore database)
{
    public async Task<OrchestratorCheckpoint> FinishAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,CancellationToken ct)
    {
        var checkpoint=scheduler.Read(user,policy,run);if(checkpoint.State.Report is not null)return checkpoint;
        var number=database.History(id:run,includeDetails:false).Single().MergeRequest.Number;
        var head=await source.ObserveRequestHeadAsync(user,policy,number,ct);ct.ThrowIfCancellationRequested();scheduler.Guard(user,policy,run);
        var state=head is not null && head!=policy.Scope.HeadSha?checkpoint.State with{StopReason="Stale"}:checkpoint.State;
        var report=ReviewAggregation.Build(state,id=>evidence.ResolveEvidence(user,policy,run,id).Evidence,head==policy.Scope.HeadSha);
        return scheduler.Finish(user,policy,run,checkpoint.Revision,report);
    }
}
