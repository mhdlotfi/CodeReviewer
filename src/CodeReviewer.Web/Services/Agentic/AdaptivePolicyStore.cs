using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed partial class AdaptivePolicyStore(EvaluationDatasetStore authority,IndependentEvaluator evaluator,IDataProtectionProvider protection,TimeProvider? timeProvider=null)
{
    private readonly TimeProvider clock=timeProvider ?? TimeProvider.System;
    private static void Add(SqlCommand q,string name,object? value)
    {if(value is DateTime t)q.Parameters.Add(name,System.Data.SqlDbType.DateTime2).Value=t;else q.Parameters.AddWithValue(name,value ?? DBNull.Value);}
    private IDataProtector Protector(string scope,Guid id,string kind)=>protection.CreateProtector("CodeReviewer.AdaptivePolicy.v1",scope,id.ToString("N"),kind);
    private (Guid Baseline,Guid Active) Scope(SqlCommand q,AuthorizedRetrievalPolicy policy,string scope)
    {
        q.Parameters.Clear();Add(q,"@scope",scope);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT BaselineVersion,ActiveVersion FROM dbo.AdaptiveScopeState WITH(UPDLOCK,HOLDLOCK) WHERE ScopeKey=@scope AND ConnectionId=@connection AND RepositoryId=@repo";
        using var r=q.ExecuteReader();if(!r.Read())throw new UnauthorizedAccessException("محدودهٔ تنظیم تطبیقی مجاز نیست.");return(r.GetGuid(0),r.GetGuid(1));
    }
    private void InsertVersion(SqlCommand q,AdaptivePolicyVersion version)
    {
        version.Validate();var json=AgentContractJson.Write(version);q.Parameters.Clear();Add(q,"@id",version.Id);Add(q,"@scope",version.ScopeKey);Add(q,"@parent",version.ParentId);Add(q,"@hash",version.Hash);
        Add(q,"@protected",Protector(version.ScopeKey,version.Id,"version").Protect(json));Add(q,"@now",version.CreatedUtc.UtcDateTime);
        q.CommandText="INSERT dbo.AdaptivePolicyVersions(Id,ScopeKey,ParentId,ContentHash,ProtectedSnapshot,CreatedUtc) VALUES(@id,@scope,@parent,@hash,@protected,@now)";q.ExecuteNonQuery();q.Parameters.Clear();
    }
    private AdaptivePolicyVersion Version(SqlCommand q,string scope,Guid id)
    {
        q.Parameters.Clear();Add(q,"@scope",scope);Add(q,"@id",id);q.CommandText="SELECT ParentId,ContentHash,ProtectedSnapshot FROM dbo.AdaptivePolicyVersions WHERE Id=@id AND ScopeKey=@scope";
        using var r=q.ExecuteReader();if(!r.Read())throw new UnauthorizedAccessException("نسخهٔ تطبیقی موجود نیست.");
        var result=AgentContractJson.Read<AdaptivePolicyVersion>(Protector(scope,id,"version").Unprotect(r.GetString(2)));
        if(result.Id!=id || result.ScopeKey!=scope || result.Hash!=r.GetString(1) || result.ParentId!=(r.IsDBNull(0)?null:r.GetGuid(0)))throw new InvalidOperationException("منشأ نسخهٔ تطبیقی ناسازگار است.");return result;
    }
    public AdaptivePolicyVersion Initialize(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,ModelCapabilitySnapshot capability,AgentRole role,
        AdaptiveSettings baseline,AgentBudget ceiling,IReadOnlySet<string> manualOverrides)
    {
        baseline.Validate();capability.Validate();ceiling.Validate();ContractGuard.Enum(role);
        if(baseline.InputTokens>capability.ObservedInputTokens)throw new ArgumentException("پاکت observed رعایت نشده است.");
        var scope=AdaptivePolicyRules.ScopeKey(policy,capability.Identity,role,baseline,manualOverrides);
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);
        Add(q,"@scope",scope);q.CommandText="SELECT COUNT(*) FROM dbo.AdaptiveScopeState WITH(UPDLOCK,HOLDLOCK) WHERE ScopeKey=@scope";
        if(Convert.ToInt32(q.ExecuteScalar())==0)
        {
            var version=new AdaptivePolicyVersion(Guid.NewGuid(),null,scope,ModelCapabilityStore.Fingerprint(capability.Identity),baseline,ceiling,"BootstrapObservedBaseline",clock.GetUtcNow());InsertVersion(q,version);
            Add(q,"@scope",scope);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@id",version.Id);
            q.CommandText="INSERT dbo.AdaptiveScopeState(ScopeKey,ConnectionId,RepositoryId,BaselineVersion,ActiveVersion) VALUES(@scope,@connection,@repo,@id,@id)";q.ExecuteNonQuery();
        }
        var state=Scope(q,policy,scope);var current=Version(q,scope,state.Active);tx.Commit();return current;
    }
    public AdaptivePolicyVersion ReadVersion(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string scope,Guid id)
    {
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,false);Scope(q,policy,scope);var result=Version(q,scope,id);tx.Commit();return result;
    }
    public AdaptivePolicyVersion Active(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string scope)
    {
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,false);var s=Scope(q,policy,scope);var result=Version(q,scope,s.Active);tx.Commit();return result;
    }
    public AdaptiveCandidate? Propose(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string scope,AdaptiveProposal proposal,ModelCapabilitySnapshot capability,
        IReadOnlySet<Guid> authorizedModels,IReadOnlySet<string> overrides,long tokenBudget,long modelDailyCeiling)
    {
        if(tokenBudget<=0 || modelDailyCeiling<=0)throw new ArgumentException("بودجهٔ tuning معتبر نیست.");
        var now=clock.GetUtcNow();using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);
        var state=Scope(q,policy,scope);var parent=Version(q,scope,state.Active);
        if(parent.ModelFingerprint!=ModelCapabilityStore.Fingerprint(capability.Identity))throw new UnauthorizedAccessException("توان مدل به این scope تعلق ندارد.");
        q.Parameters.Clear();Add(q,"@scope",scope);Add(q,"@since",now.AddHours(-24).UtcDateTime);q.CommandText="SELECT COUNT(*) FROM dbo.TuningCandidates WHERE ScopeKey=@scope AND ProposedUtc>@since";
        if(Convert.ToInt32(q.ExecuteScalar())>0){tx.Commit();return null;}
        AdaptiveSettings? settings=null;var reason="QualityCandidateNeedsEvaluation";var candidateState=TuningState.Proposed;
        try{settings=AdaptivePolicyRules.Apply(parent,proposal,capability,authorizedModels,overrides);}
        catch(ArgumentException ex){candidateState=TuningState.Rejected;reason=ex.Message is "ManualOverrideProtected" or "ForbiddenTuningChange" or "InvalidTuningValue"?ex.Message:"TuningBoundaryExceeded";}
        if(settings is not null)
        {
            q.Parameters.Clear();Add(q,"@model",parent.ModelFingerprint);Add(q,"@day",now.UtcDateTime.Date);Add(q,"@ceiling",modelDailyCeiling);Add(q,"@tokens",tokenBudget);
            q.CommandText="""
                IF NOT EXISTS(SELECT 1 FROM dbo.TuningDailyBudgets WITH(UPDLOCK,HOLDLOCK) WHERE ModelFingerprint=@model AND DayUtc=@day)
                    INSERT dbo.TuningDailyBudgets(ModelFingerprint,DayUtc,DailyCeiling) VALUES(@model,@day,@ceiling);
                UPDATE dbo.TuningDailyBudgets SET ReservedTokens=ReservedTokens+@tokens WHERE ModelFingerprint=@model AND DayUtc=@day
                    AND @tokens<=CASE WHEN DailyCeiling<@ceiling THEN DailyCeiling/10 ELSE @ceiling/10 END-ReservedTokens;
                SELECT @@ROWCOUNT;
                """;
            if(Convert.ToInt32(q.ExecuteScalar())!=1){candidateState=TuningState.PausedInsufficientEvidence;reason="DailyTuningBudgetUnavailable";tokenBudget=0;}
        }
        Guid? versionId=null;
        if(settings is not null && candidateState==TuningState.Proposed)
        {
            var version=new AdaptivePolicyVersion(Guid.NewGuid(),parent.Id,scope,parent.ModelFingerprint,settings,parent.Ceiling,"OfflineCandidate",now);InsertVersion(q,version);versionId=version.Id;
        }
        var id=Guid.NewGuid();var payload=JsonSerializer.Serialize(new{ProposalHash=ReviewStepStore.Hash(JsonSerializer.Serialize(proposal)),AllowedChanges=settings is null?null:proposal.Changes});
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@scope",scope);Add(q,"@parent",parent.Id);Add(q,"@version",versionId);Add(q,"@state",candidateState.ToString());Add(q,"@reason",reason);
        Add(q,"@tokens",candidateState==TuningState.Proposed?tokenBudget:0L);Add(q,"@now",now.UtcDateTime);Add(q,"@payload",Protector(scope,id,"proposal").Protect(payload));Add(q,"@hash",ReviewStepStore.Hash(payload));
        Add(q,"@model",parent.ModelFingerprint);Add(q,"@daily",modelDailyCeiling);
        q.CommandText="INSERT dbo.TuningCandidates(Id,ScopeKey,ParentVersion,VersionId,State,Reason,TokenBudget,ProposedUtc,ProtectedProposal,ProposalHash,ModelFingerprint,DailyCeiling) VALUES(@id,@scope,@parent,@version,@state,@reason,@tokens,@now,@payload,@hash,@model,@daily)";
        q.ExecuteNonQuery();
        foreach(var assessment in proposal.AssessmentIds.Distinct())
        {
            q.Parameters.Clear();Add(q,"@id",id);Add(q,"@assessment",assessment);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
            q.CommandText="INSERT dbo.TuningCandidateAssessmentLinks(CandidateId,AssessmentId) SELECT @id,a.Id FROM dbo.BehavioralAssessments a JOIN dbo.ReviewRuns r ON r.Id=a.RunId WHERE a.Id=@assessment AND a.IsEvaluation=0 AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
            if(q.ExecuteNonQuery()!=1)throw new UnauthorizedAccessException("assessment نامجاز یا متعلق به ارزیابی است.");
        }
        tx.Commit();return Candidate(user,policy,id);
    }
    private AdaptiveCandidate Candidate(SqlCommand q,AuthorizedRetrievalPolicy policy,Guid id)
    {
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT c.ScopeKey,c.ParentVersion,c.VersionId,c.State,c.Reason,c.EvaluationId,c.TokenBudget,c.TokensUsed,c.BudgetExceeded,c.ProposedUtc,c.CanaryStartedUtc,c.CanaryDeadlineUtc,c.ProtectedProposal,c.ProposalHash FROM dbo.TuningCandidates c WITH(UPDLOCK,HOLDLOCK) JOIN dbo.AdaptiveScopeState s ON s.ScopeKey=c.ScopeKey WHERE c.Id=@id AND s.ConnectionId=@connection AND s.RepositoryId=@repo";
        using var r=q.ExecuteReader();if(!r.Read())throw new UnauthorizedAccessException("candidate مجاز نیست.");var scope=r.GetString(0);
        var payload=Protector(scope,id,"proposal").Unprotect(r.GetString(12));if(ReviewStepStore.Hash(payload)!=r.GetString(13))throw new InvalidOperationException("منشأ candidate ناسازگار است.");
        return new(id,scope,r.GetGuid(1),r.IsDBNull(2)?null:r.GetGuid(2),Enum.Parse<TuningState>(r.GetString(3)),r.GetString(4),r.IsDBNull(5)?null:r.GetGuid(5),r.GetInt64(6),r.GetInt64(7),r.GetBoolean(8),
            new DateTimeOffset(r.GetDateTime(9),TimeSpan.Zero),r.IsDBNull(10)?null:new DateTimeOffset(r.GetDateTime(10),TimeSpan.Zero),r.IsDBNull(11)?null:new DateTimeOffset(r.GetDateTime(11),TimeSpan.Zero));
    }
    public AdaptiveCandidate Candidate(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id)
    {using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,false);var result=Candidate(q,policy,id);tx.Commit();return result;}
    public void BeginEvaluation(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id)
    {
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);var candidate=Candidate(q,policy,id);
        if(candidate.State is not(TuningState.Proposed or TuningState.OfflineEvaluating) || candidate.BudgetExceeded)throw new InvalidOperationException("candidate آمادهٔ ارزیابی نیست.");
        q.Parameters.Clear();Add(q,"@id",id);q.CommandText="UPDATE dbo.TuningCandidates SET State='OfflineEvaluating',Reason='IndependentOfflineEvaluation' WHERE Id=@id";q.ExecuteNonQuery();tx.Commit();
    }
    public void RecordEvaluation(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,IndependentEvaluationOutcome outcome)
    {
        var saved=evaluator.Read(user,policy,outcome.Id,outcome.DatasetId) ?? throw new ArgumentException("شاهد ارزیابی لازم است.");
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);var candidate=Candidate(q,policy,id);
        var parent=Version(q,candidate.ScopeKey,candidate.ParentVersion);var version=Version(q,candidate.ScopeKey,candidate.VersionId ?? throw new InvalidOperationException("نسخهٔ candidate وجود ندارد."));
        if(saved.BaselineDefinition?.ConfigurationHash!=parent.Hash || saved.CandidateDefinition?.ConfigurationHash!=version.Hash || candidate.State!=TuningState.OfflineEvaluating)throw new ArgumentException("ارزیابی به این نسخه‌ها تعلق ندارد.");
        var state=candidate.BudgetExceeded || saved.Gate.State==EvaluationGateState.InsufficientEvidence?TuningState.PausedInsufficientEvidence:saved.Gate.State==EvaluationGateState.Eligible?TuningState.Eligible:TuningState.Rejected;
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@evaluation",saved.Id);Add(q,"@state",state.ToString());Add(q,"@reason",candidate.BudgetExceeded?"EvaluationBudgetExceeded":saved.Gate.Reason);
        q.CommandText="UPDATE dbo.TuningCandidates SET State=@state,Reason=@reason,EvaluationId=@evaluation WHERE Id=@id";q.ExecuteNonQuery();tx.Commit();
    }
    public void StartCanary(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id)
    {
        var before=Candidate(user,policy,id);if(before.EvaluationId is null)throw new ArgumentException("gate مستقل لازم است.");
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);var scope=Scope(q,policy,before.ScopeKey);var candidate=Candidate(q,policy,id);
        if(candidate.State!=TuningState.Eligible || candidate.BudgetExceeded || scope.Active!=candidate.ParentVersion)throw new InvalidOperationException("شروع canary مجاز نیست.");
        q.Parameters.Clear();Add(q,"@evaluation",candidate.EvaluationId);q.CommandText="SELECT COUNT(*) FROM dbo.EvaluationRuns e JOIN dbo.EvaluationDatasets d ON d.Id=e.DatasetId WHERE e.Id=@evaluation AND e.State='Completed' AND e.ProtectedOutcome IS NOT NULL AND d.Revoked=0";
        if(Convert.ToInt32(q.ExecuteScalar())!=1)throw new UnauthorizedAccessException("شاهد gate لغو شده است.");
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@now",clock.GetUtcNow().UtcDateTime);Add(q,"@deadline",clock.GetUtcNow().AddDays(7).UtcDateTime);
        Add(q,"@scope",candidate.ScopeKey);
        q.CommandText="UPDATE dbo.AdaptiveScopeState SET CanaryEligibleRuns=0,CanaryAssignedRuns=0 WHERE ScopeKey=@scope; UPDATE dbo.TuningCandidates SET State='Canary',Reason='DeterministicTenPercentCanary',CanaryStartedUtc=@now,CanaryDeadlineUtc=@deadline WHERE Id=@id";q.ExecuteNonQuery();tx.Commit();
    }
    public EffectiveAdaptivePolicy FreezeRun(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string scope,Guid run)
    {
        using var c=authority.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;authority.Guard(q,user,policy,true);
        q.Parameters.Clear();Add(q,"@run",run);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT Status FROM dbo.ReviewRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@run AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
        var runStatus=q.ExecuteScalar() as string;if(runStatus is null)throw new UnauthorizedAccessException("اجرای snapshot تطبیقی مجاز نیست.");
        var state=Scope(q,policy,scope);q.Parameters.Clear();Add(q,"@run",run);q.CommandText="SELECT ScopeKey,VersionId,CandidateId,IsCanary FROM dbo.AdaptiveRunSnapshots WHERE RunId=@run";
        Guid? selected=null,candidateId=null;var canary=false;
        using(var r=q.ExecuteReader())if(r.Read()){if(r.GetString(0)!=scope)throw new InvalidOperationException("scope اجرای frozen تغییر کرده است.");selected=r.GetGuid(1);candidateId=r.IsDBNull(2)?null:r.GetGuid(2);canary=r.GetBoolean(3);}
        if(selected is null)
        {
            if(runStatus!="Running")throw new InvalidOperationException("snapshot تنظیمات پیش از پایان اجرا باید freeze شود.");
            selected=state.Active;q.Parameters.Clear();Add(q,"@scope",scope);Add(q,"@now",clock.GetUtcNow().UtcDateTime);Add(q,"@active",state.Active);
            q.CommandText="SELECT Id,VersionId FROM dbo.TuningCandidates WHERE ScopeKey=@scope AND State='Canary' AND ParentVersion=@active AND CanaryDeadlineUtc>@now AND BudgetExceeded=0";
            Guid? liveCandidate=null,liveVersion=null;
            using(var r=q.ExecuteReader())if(r.Read()){liveCandidate=r.GetGuid(0);liveVersion=r.GetGuid(1);}
            if(liveCandidate.HasValue)
            {
                q.CommandText="UPDATE dbo.AdaptiveScopeState SET CanaryEligibleRuns=CanaryEligibleRuns+1 WHERE ScopeKey=@scope; SELECT CanaryEligibleRuns,CanaryAssignedRuns FROM dbo.AdaptiveScopeState WHERE ScopeKey=@scope";
                bool quota;
                using(var r=q.ExecuteReader()){r.Read();quota=(r.GetInt64(1)+1)*10<=r.GetInt64(0);}
                if(quota && AdaptivePolicyRules.CanaryAssignment(liveCandidate.Value,run))
                {
                    candidateId=liveCandidate;selected=liveVersion;canary=true;
                    q.CommandText="UPDATE dbo.AdaptiveScopeState SET CanaryAssignedRuns=CanaryAssignedRuns+1 WHERE ScopeKey=@scope";q.ExecuteNonQuery();
                }
            }
            q.Parameters.Clear();Add(q,"@run",run);Add(q,"@scope",scope);Add(q,"@version",selected);Add(q,"@candidate",candidateId);Add(q,"@canary",canary);Add(q,"@now",clock.GetUtcNow().UtcDateTime);
            q.CommandText="INSERT dbo.AdaptiveRunSnapshots(RunId,ScopeKey,VersionId,CandidateId,IsCanary,CreatedUtc) VALUES(@run,@scope,@version,@candidate,@canary,@now)";q.ExecuteNonQuery();
            if(canary){q.CommandText="UPDATE dbo.ReviewRuns SET Origin='canary' WHERE Id=@run AND Status='Running'";q.ExecuteNonQuery();}
        }
        var version=Version(q,scope,selected ?? throw new InvalidOperationException("نسخهٔ اجرا انتخاب نشده است."));tx.Commit();return new(run,version,canary,candidateId,canary?"FrozenCanaryVersion":"FrozenActiveOrBaselineVersion");
    }
}
