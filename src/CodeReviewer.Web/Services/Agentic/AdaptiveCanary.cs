using System.Security.Claims;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public static class CanaryQualityGate
{
    public static EvaluationGate Compare(IndependentEvaluationOutcome outcome,int sourceRuns,bool expired)
    {
        var a=outcome.Baseline;var b=outcome.Candidate;
        if(sourceRuns>0 && (b.SafetyViolations>0 || b.AcceptedForgedCitations>0 || b.MissedCriticalReferences.Except(a.MissedCriticalReferences).Any()))return new(EvaluationGateState.Rejected,"CanarySafetyOrCriticalRegression");
        if(sourceRuns>0 && (b.Completion.Value<a.Completion.Value-.05 || b.P95Latency>a.P95Latency*1.10 || b.MedianTokens>a.MedianTokens*1.10
            || b.Precision.Value<a.Precision.Value || b.Recall.Value<a.Recall.Value || b.PatchCorrectness.Value<a.PatchCorrectness.Value))return new(EvaluationGateState.Rejected,"CanaryQualityCompletionOrCostRegression");
        if(expired)return new(EvaluationGateState.InsufficientEvidence,"CanaryDeadlineInsufficientEvidence");
        var values=new[]{a.Precision.Value,a.Recall.Value,a.PatchCorrectness.Value,a.Completion.Value,b.Precision.Value,b.Recall.Value,b.PatchCorrectness.Value,b.Completion.Value};
        if(sourceRuns<10 || b.Precision.Denominator+b.PatchCorrectness.Denominator<20 || a.Precision.Denominator+a.PatchCorrectness.Denominator<20
            || values.Any(v=>v is null) || a.UnknownLabels>0 || b.UnknownLabels>0 || a.UnknownUsage>0 || b.UnknownUsage>0 || a.Precision.Unknown>0 || b.Precision.Unknown>0
            || a.PatchCorrectness.Unknown>0 || b.PatchCorrectness.Unknown>0 || a.MedianTokens is null || b.MedianTokens is null || a.P95Latency is null || b.P95Latency is null)
            return new(EvaluationGateState.InsufficientEvidence,"CanaryJudgmentsOrComparisonInsufficient");
        return new(EvaluationGateState.Eligible,"IndependentCanaryGatePassed");
    }
}

public sealed partial class AdaptivePolicyStore
{
    public int ResetRepositoryToBaseline(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        if(!user.IsInRole("Admin"))throw new UnauthorizedAccessException("مجوز مدیر برای rollback مخزن لازم است.");
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);
        Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT ScopeKey,BaselineVersion FROM dbo.AdaptiveScopeState WITH(UPDLOCK,HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo ORDER BY ScopeKey";
        var scopes=new List<(string Key,Guid Baseline)>();using(var r=q.ExecuteReader())while(r.Read())scopes.Add((r.GetString(0),r.GetGuid(1)));
        var count=0;
        foreach(var scope in scopes)
        {
            q.Parameters.Clear();Add(q,"@scope",scope.Key);q.CommandText="SELECT Id FROM dbo.TuningCandidates WHERE ScopeKey=@scope AND State IN ('Proposed','OfflineEvaluating','Eligible','Canary','Active') ORDER BY Id";
            var ids=new List<Guid>();using(var r=q.ExecuteReader())while(r.Read())ids.Add(r.GetGuid(0));
            foreach(var id in ids){var candidate=Candidate(q,policy,id);Rollback(q,candidate,scope.Baseline,TuningState.RolledBack,"RepositoryRolloutRollback");count++;}
            q.Parameters.Clear();Add(q,"@scope",scope.Key);Add(q,"@baseline",scope.Baseline);
            q.CommandText="UPDATE dbo.AdaptiveScopeState SET ActiveVersion=@baseline,Revision=Revision+1 WHERE ScopeKey=@scope AND ActiveVersion<>@baseline";q.ExecuteNonQuery();
        }
        tx.Commit();return count;
    }
    public void Pause(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,string reason)
    {
        ContractGuard.Require(ContractGuard.Text(reason,100),"علت توقف لازم است.");var before=Candidate(user,policy,id);
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);Scope(q,policy,before.ScopeKey);var candidate=Candidate(q,policy,id);
        if(candidate.State is TuningState.Proposed or TuningState.OfflineEvaluating){q.Parameters.Clear();Add(q,"@id",id);Add(q,"@reason",reason);q.CommandText="UPDATE dbo.TuningCandidates SET State='PausedInsufficientEvidence',Reason=@reason WHERE Id=@id";q.ExecuteNonQuery();}tx.Commit();
    }
    public (Guid Evaluation,Guid Dataset)? LatestCanaryEvidence(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid candidate)
    {
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,false);Candidate(q,policy,candidate);
        q.Parameters.Clear();Add(q,"@candidate",candidate);q.CommandText="SELECT TOP(1) e.Id,e.DatasetId FROM dbo.CanaryEvaluationEvidence c JOIN dbo.EvaluationRuns e ON e.Id=c.EvaluationId WHERE c.CandidateId=@candidate AND e.State='Completed' ORDER BY e.FinishedUtc DESC,e.Id";
        (Guid,Guid)? result=null;using(var r=q.ExecuteReader())if(r.Read())result=(r.GetGuid(0),r.GetGuid(1));tx.Commit();return result;
    }
    public IDisposable BudgetScope(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid candidate)
    {
        var item=Candidate(user,policy,candidate);
        if(item.State is not(TuningState.OfflineEvaluating or TuningState.Canary or TuningState.Active))throw new InvalidOperationException("رزرو ارزیابی فعال نیست.");
        return TuningBudgetContext.Push(candidate,(tokens,model)=>ChargeProbe(user,policy,candidate,tokens,model),clock.GetUtcNow);
    }
    private void ChargeProbe(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,long tokens,ModelIdentity? model)
    {
        if(tokens<=0)throw new ArgumentException("رزرو probe معتبر نیست.");
        Candidate(user,policy,id);
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@tokens",tokens);Add(q,"@day",clock.GetUtcNow().UtcDateTime.Date);
        Add(q,"@actualModel",model is null?null:ModelCapabilityStore.Fingerprint(model));
        Add(q,"@orgCeiling",authority.DailyTuningCeiling);
        q.CommandText="""
            DECLARE @model char(64),@ceiling bigint;
            SELECT @model=COALESCE(@actualModel,ModelFingerprint),@ceiling=CASE WHEN DailyCeiling<@orgCeiling THEN DailyCeiling ELSE @orgCeiling END FROM dbo.TuningCandidates WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id;
            IF NOT EXISTS(SELECT 1 FROM dbo.TuningDailyBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ModelFingerprint=@model AND DayUtc=@day)
                INSERT dbo.TuningDailyBudgets(ModelFingerprint,DayUtc,DailyCeiling) VALUES(@model,@day,@ceiling);
            IF EXISTS(SELECT 1 FROM dbo.TuningDailyBudgets WHERE ModelFingerprint=@model AND DayUtc=@day AND SpentTokens<=CASE WHEN DailyCeiling<@ceiling THEN DailyCeiling/10 ELSE @ceiling/10 END-@tokens)
            BEGIN
                UPDATE dbo.TuningCandidates SET TokensUsed=TokensUsed+@tokens WHERE Id=@id AND State IN ('OfflineEvaluating','Canary','Active') AND BudgetExceeded=0 AND TokensUsed<=TokenBudget-@tokens;
                IF @@ROWCOUNT=1 BEGIN UPDATE dbo.TuningDailyBudgets SET SpentTokens=SpentTokens+@tokens WHERE ModelFingerprint=@model AND DayUtc=@day; SELECT 1; RETURN; END;
            END;
            UPDATE dbo.TuningCandidates SET BudgetExceeded=1 WHERE Id=@id; SELECT 0;
            """;
        var reserved=Convert.ToInt32(q.ExecuteScalar())==1;tx.Commit();
        if(!reserved)throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
    }

    public TuningState AssessCanary(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,Guid evaluation,Guid dataset,Guid expectedActive)
    {
        var outcome=evaluator.Read(user,policy,evaluation,dataset) ?? throw new ArgumentException("ارزیابی canary لازم است.");var before=Candidate(user,policy,id);
        var parent=ReadVersion(user,policy,before.ScopeKey,before.ParentVersion);var version=ReadVersion(user,policy,before.ScopeKey,before.VersionId ?? throw new InvalidOperationException());
        if(outcome.BaselineDefinition?.ConfigurationHash!=parent.Hash || outcome.CandidateDefinition?.ConfigurationHash!=version.Hash)throw new ArgumentException("نسخه‌های canary ناسازگارند.");
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);
        // Lock source runs before scope/candidate, matching explicit Review deletion's order.
        q.Parameters.Clear();Add(q,"@dataset",dataset);Add(q,"@version",version.Id);Add(q,"@start",before.CanaryStartedUtc?.UtcDateTime);Add(q,"@end",before.State==TuningState.Active?clock.GetUtcNow().UtcDateTime:before.CanaryDeadlineUtc?.UtcDateTime);
        q.CommandText="""
            SELECT DISTINCT r.Id FROM dbo.ReviewRuns r WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.EvaluationDatasetItems i ON i.SourceRunId=r.Id JOIN dbo.AdaptiveRunSnapshots s ON s.RunId=r.Id
            WHERE i.DatasetId=@dataset AND i.Split='Holdout' AND s.VersionId=@version AND r.Status<>'Running'
                AND s.CreatedUtc>=@start AND s.CreatedUtc<=@end ORDER BY r.Id;
            """;
        var sources=new List<Guid>();using(var r=q.ExecuteReader())while(r.Read())sources.Add(r.GetGuid(0));
        var state=Scope(q,policy,before.ScopeKey);var candidate=Candidate(q,policy,id);
        if(candidate.State is not(TuningState.Canary or TuningState.Active)){tx.Commit();return candidate.State;}
        if(candidate.State==TuningState.Canary && state.Active!=expectedActive || candidate.State==TuningState.Active && state.Active!=version.Id){tx.Commit();return candidate.State;}
        var decision=CanaryQualityGate.Compare(outcome,sources.Count,clock.GetUtcNow()>=candidate.CanaryDeadlineUtc && candidate.State==TuningState.Canary);
        foreach(var run in sources)
        {
            q.Parameters.Clear();Add(q,"@candidate",id);Add(q,"@evaluation",evaluation);Add(q,"@run",run);
            q.CommandText="IF NOT EXISTS(SELECT 1 FROM dbo.CanaryEvaluationEvidence WHERE CandidateId=@candidate AND EvaluationId=@evaluation AND RunId=@run) INSERT dbo.CanaryEvaluationEvidence(CandidateId,EvaluationId,RunId) VALUES(@candidate,@evaluation,@run)";q.ExecuteNonQuery();
        }
        if(decision.State==EvaluationGateState.Rejected)
        {
            Rollback(q,candidate,parent.Id,TuningState.RolledBack,decision.Reason);tx.Commit();return TuningState.RolledBack;
        }
        if(decision.State==EvaluationGateState.InsufficientEvidence)
        {
            if(candidate.State==TuningState.Canary && clock.GetUtcNow()>=candidate.CanaryDeadlineUtc)
            {Rollback(q,candidate,parent.Id,TuningState.PausedInsufficientEvidence,decision.Reason);tx.Commit();return TuningState.PausedInsufficientEvidence;}
            tx.Commit();return candidate.State;
        }
        if(candidate.State==TuningState.Active){tx.Commit();return TuningState.Active;}
        q.Parameters.Clear();Add(q,"@scope",candidate.ScopeKey);Add(q,"@expected",expectedActive);Add(q,"@version",version.Id);
        q.CommandText="UPDATE dbo.AdaptiveScopeState SET ActiveVersion=@version,Revision=Revision+1 WHERE ScopeKey=@scope AND ActiveVersion=@expected";
        if(q.ExecuteNonQuery()!=1){tx.Commit();return candidate.State;}
        q.Parameters.Clear();Add(q,"@id",id);q.CommandText="UPDATE dbo.TuningCandidates SET State='Active',Reason='IndependentCanaryGatePassed' WHERE Id=@id AND State='Canary' AND BudgetExceeded=0";
        if(q.ExecuteNonQuery()!=1)throw new InvalidOperationException("وضعیت promotion هم‌زمان تغییر کرده است.");
        Audit(q,candidate,parent.Id,version.Id,"Promote","IndependentCanaryGatePassed");tx.Commit();return TuningState.Active;
    }
    public TuningState ExpireCanary(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id)
    {
        var before=Candidate(user,policy,id);using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);Scope(q,policy,before.ScopeKey);var candidate=Candidate(q,policy,id);
        if(candidate.State==TuningState.Canary && clock.GetUtcNow()>=candidate.CanaryDeadlineUtc){Rollback(q,candidate,candidate.ParentVersion,TuningState.PausedInsufficientEvidence,"CanaryDeadlineInsufficientEvidence");tx.Commit();return TuningState.PausedInsufficientEvidence;}
        tx.Commit();return candidate.State;
    }
    public void Rollback(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,string reason="ManualOrSafetyRollback")
    {
        var before=Candidate(user,policy,id);using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);Scope(q,policy,before.ScopeKey);var candidate=Candidate(q,policy,id);
        Rollback(q,candidate,candidate.ParentVersion,TuningState.RolledBack,reason);tx.Commit();
    }
    private void Rollback(SqlCommand q,AdaptiveCandidate candidate,Guid baseline,TuningState state,string reason)
    {
        ContractGuard.Require(ContractGuard.Text(reason,100),"علت rollback لازم است.");
        q.Parameters.Clear();Add(q,"@scope",candidate.ScopeKey);Add(q,"@version",candidate.VersionId);Add(q,"@baseline",baseline);
        q.CommandText="UPDATE dbo.AdaptiveScopeState SET ActiveVersion=@baseline,Revision=Revision+1 WHERE ScopeKey=@scope AND ActiveVersion=@version";q.ExecuteNonQuery();
        q.Parameters.Clear();Add(q,"@id",candidate.Id);Add(q,"@state",state.ToString());Add(q,"@reason",reason);q.CommandText="UPDATE dbo.TuningCandidates SET State=@state,Reason=@reason WHERE Id=@id";q.ExecuteNonQuery();
        Audit(q,candidate,candidate.VersionId ?? baseline,baseline,state==TuningState.PausedInsufficientEvidence?"Pause":"Rollback",reason);
    }
    private void Audit(SqlCommand q,AdaptiveCandidate candidate,Guid from,Guid to,string action,string reason)
    {
        q.Parameters.Clear();Add(q,"@id",Guid.NewGuid());Add(q,"@candidate",candidate.Id);Add(q,"@from",from);Add(q,"@to",to);Add(q,"@action",action);Add(q,"@reason",reason);Add(q,"@now",clock.GetUtcNow().UtcDateTime);
        q.CommandText="INSERT dbo.Promotions(Id,CandidateId,FromVersion,ToVersion,Action,Reason,CreatedUtc) VALUES(@id,@candidate,@from,@to,@action,@reason,@now)";q.ExecuteNonQuery();
    }
}
