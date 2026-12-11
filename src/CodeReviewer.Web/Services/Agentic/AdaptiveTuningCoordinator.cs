using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record AdaptiveTuningDiagnostic(Guid ActiveVersion,string VersionHash,string Reason,bool UsesObservedEnvelopeOnly,
    string PromotionRequirement="IndependentOfflineAndCanaryEvidence",string MissingLabelsBehavior="ContinueBaselineReview");

public sealed class AdaptiveTuningCoordinator(AdaptivePolicyStore store,IndependentEvaluator evaluator,EvaluationDatasetStore datasets,
    IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies,IEnumerable<IEvaluationVariantExecutor>? executors=null)
{
    public async Task<AdaptiveTuningDiagnostic> ObserveAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,AdaptivePolicyVersion baseline,
        ModelCapabilitySnapshot capability,IReadOnlySet<Guid> authorizedModels,IReadOnlySet<string> manualOverrides,CancellationToken ct)
    {
        var candidate=store.Propose(user,policy,baseline.ScopeKey,AdaptivePolicyRules.Suggest(capability,null,manualOverrides),capability,authorizedModels,manualOverrides,
            Math.Clamp(config.GetValue<long?>("Tuning:CandidateTokenBudget") ?? 10000,1,120000),datasets.DailyTuningCeiling);
        if(candidate is null)return new(baseline.Id,baseline.Hash,"CandidateCooldownOrBaselineContinuation",true);
        if(candidate.State!=TuningState.Proposed)return new(baseline.Id,baseline.Hash,candidate.Reason,true);
        var executor=executors?.SingleOrDefault();
        if(executor is null || !Guid.TryParse(config["Tuning:EvaluationDatasetId"],out var dataset))
        {
            store.Pause(user,policy,candidate.Id,executor is null?"IndependentEvaluationExecutorUnavailable":"EvaluationDatasetUnavailable");
            return new(baseline.Id,baseline.Hash,"PausedInsufficientIndependentEvidence",true);
        }
        var session=Bind(user,policy,baseline,capability,authorizedModels,manualOverrides,dataset,executor);
        var state=await session.EvaluateAsync(new(candidate.Id,candidate.ParentVersion,candidate.State,new Dictionary<string,JsonElement>(),[]),ct);
        return new(baseline.Id,baseline.Hash,state.ToString(),true);
    }
    public AdaptiveTuningSession Bind(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,AdaptivePolicyVersion baseline,ModelCapabilitySnapshot capability,
        IReadOnlySet<Guid> authorizedModels,IReadOnlySet<string> manualOverrides,Guid? dataset,IEvaluationVariantExecutor executor,long candidateTokenBudget=10000)
        =>new(user,policy,baseline.ScopeKey,capability,authorizedModels.ToHashSet(),manualOverrides.ToHashSet(),dataset,executor,candidateTokenBudget,
            config.GetValue<long?>("Tuning:DailyModelTokenCeiling") ?? 1200000,store,evaluator,datasets,config,protection,policies);
}

public sealed class AdaptiveTuningSession(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string scope,ModelCapabilitySnapshot capability,
    IReadOnlySet<Guid> authorizedModels,IReadOnlySet<string> manualOverrides,Guid? dataset,IEvaluationVariantExecutor executor,long tokenBudget,long dailyCeiling,
    AdaptivePolicyStore store,IndependentEvaluator evaluator,EvaluationDatasetStore datasets,IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies):IAdaptiveTuningService
{
    public Task<TuningCandidate> ProposeAsync(Guid assessmentId,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);BehaviorAssessment? assessment=null;
        if(assessmentId!=Guid.Empty)
        {
            using var c=datasets.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;datasets.Guard(q,user,policy,false);
            q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@id",assessmentId);EvaluationDatasetStore.Add(q,"@connection",policy.Scope.ConnectionId);EvaluationDatasetStore.Add(q,"@repo",policy.Scope.RepositoryId);
            q.CommandText="SELECT a.RunId FROM dbo.BehavioralAssessments a JOIN dbo.ReviewRuns r ON r.Id=a.RunId WHERE a.Id=@id AND a.IsEvaluation=0 AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
            var run=q.ExecuteScalar() is Guid source?source:throw new UnauthorizedAccessException("assessment معتبر در دسترس نیست.");tx.Commit();
            assessment=BehaviorAssessmentStore.Read(config,protection,policies,user,policy,run).Single(a=>a.Id==assessmentId);
        }
        var proposal=AdaptivePolicyRules.Suggest(capability,assessment,manualOverrides);
        var candidate=store.Propose(user,policy,scope,proposal,capability,authorizedModels,manualOverrides,tokenBudget,dailyCeiling) ?? throw new InvalidOperationException("CandidateCooldown");
        return Task.FromResult(new TuningCandidate(candidate.Id,candidate.ParentVersion,candidate.State,
            candidate.State is TuningState.Rejected or TuningState.PausedInsufficientEvidence?new Dictionary<string,JsonElement>():proposal.Changes,proposal.AssessmentIds));
    }
    public async Task<TuningState> EvaluateAsync(TuningCandidate candidate,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var current=store.Candidate(user,policy,candidate.Id);
        if(current.ParentVersion!=candidate.ParentVersion)throw new UnauthorizedAccessException("والد candidate ناسازگار است.");
        if(current.State is not(TuningState.Proposed or TuningState.OfflineEvaluating))return current.State;
        if(dataset is null){store.Pause(user,policy,current.Id,"EvaluationDatasetUnavailable");return TuningState.PausedInsufficientEvidence;}
        store.BeginEvaluation(user,policy,current.Id);
        var baseline=store.ReadVersion(user,policy,scope,current.ParentVersion);var version=store.ReadVersion(user,policy,scope,current.VersionId!.Value);
        var evaluation=FindingIdentity.DeriveUid(current.Id,ReviewStepStore.Hash("adaptive-offline-v1"),dataset.Value.ToString("N"));
        using var budget=store.BudgetScope(user,policy,current.Id);
        try
        {
            var outcome=await evaluator.RunAsync(user,policy,evaluation,dataset.Value,new("baseline",baseline.Hash,Agentic:true,ModelId:capability.Identity.ConnectionId),
                new("candidate",version.Hash,Agentic:true,ModelId:capability.Identity.ConnectionId),17,executor,ct);
            store.RecordEvaluation(user,policy,current.Id,outcome);var after=store.Candidate(user,policy,current.Id);
            if(after.State==TuningState.Eligible){store.StartCanary(user,policy,current.Id);return TuningState.Canary;}return after.State;
        }
        catch(ModelRequestFailure e)when(e.Kind==ModelErrorKind.BudgetExceeded){store.Pause(user,policy,current.Id,"EvaluationBudgetExceeded");return TuningState.PausedInsufficientEvidence;}
        catch(UnauthorizedAccessException){store.Pause(user,policy,current.Id,"EvaluationEvidenceUnavailable");return TuningState.PausedInsufficientEvidence;}
    }
    public Task<bool> PromoteAsync(Guid candidateId,Guid expectedActiveVersion,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var candidate=store.Candidate(user,policy,candidateId);
        if(candidate.ParentVersion!=expectedActiveVersion)return Task.FromResult(false);
        if(candidate.State==TuningState.Active)return Task.FromResult(store.Active(user,policy,scope).Id==candidate.VersionId);
        var evidence=store.LatestCanaryEvidence(user,policy,candidateId);
        return Task.FromResult(evidence is not null && store.AssessCanary(user,policy,candidateId,evidence.Value.Evaluation,evidence.Value.Dataset,expectedActiveVersion)==TuningState.Active);
    }
    public Task RollbackAsync(Guid candidateId,CancellationToken ct){ct.ThrowIfCancellationRequested();store.Rollback(user,policy,candidateId);return Task.CompletedTask;}
    public AdaptiveTuningDiagnostic Diagnostic()
    {
        var active=store.Active(user,policy,scope);return new(active.Id,active.Hash,active.Reason,true);
    }
}
