using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record AdaptiveSettings(int InputTokens,int Concurrency=1,int TopK=5,int ChunkSize=2000,int TimeoutSeconds=120,
    int RetryCount=2,int ResearchDepth=2,string InputPacking="WholeSections",string PromptVersion="baseline-v1",int SchemaVersion=1,
    IReadOnlyDictionary<string,Guid>? RoleModels=null):IAgentContract
{
    public void Validate()
    {
        ContractGuard.Require(InputTokens is >0 and <=120000 && Concurrency is >=1 and <=16 && TopK is >=1 and <=20 && ChunkSize is >=256 and <=16000
            && TimeoutSeconds is >=5 and <=600 && RetryCount is >=0 and <=5 && ResearchDepth is >=0 and <=2
            && InputPacking is "WholeSections" or "Symbols" && PromptVersion is "baseline-v1" or "compact-v1" && SchemaVersion==1
            && (RoleModels is null || RoleModels.Count<=16 && RoleModels.All(p=>(Enum.TryParse<AgentRole>(p.Key,out _) || ReviewDomain.Available.ContainsKey(p.Key)) && p.Value!=Guid.Empty)),"تنظیم تطبیقی معتبر نیست.");
    }
}
public sealed record AdaptivePolicyVersion(Guid Id,Guid? ParentId,string ScopeKey,string ModelFingerprint,AdaptiveSettings Settings,
    AgentBudget Ceiling,string Reason,DateTimeOffset CreatedUtc):IAgentContract
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Hash=>ReviewStepStore.Hash(AgentContractJson.Write(this));
    public void Validate()
    {
        ContractGuard.Id(Id);ContractGuard.Require(ParentId!=Guid.Empty && ContractGuard.Hash(ScopeKey) && ContractGuard.Hash(ModelFingerprint) && ContractGuard.Text(Reason,100),"نسخهٔ تطبیقی معتبر نیست.");
        Settings.Validate();Ceiling.Validate();ContractGuard.Require(Settings.TimeoutSeconds<=Ceiling.TimeoutSeconds && Settings.ResearchDepth<=Ceiling.MaxDepth,"تنظیم از سقف سازمان بیشتر است.");
    }
}
public sealed record AdaptiveCandidate(Guid Id,string ScopeKey,Guid ParentVersion,Guid? VersionId,TuningState State,string Reason,Guid? EvaluationId,
    long TokenBudget,long TokensUsed,bool BudgetExceeded,DateTimeOffset ProposedUtc,DateTimeOffset? CanaryStartedUtc,DateTimeOffset? CanaryDeadlineUtc);
public sealed record EffectiveAdaptivePolicy(Guid RunId,AdaptivePolicyVersion Version,bool IsCanary,Guid? CandidateId,string Reason);
public sealed record AdaptiveProposal(IReadOnlyDictionary<string,JsonElement> Changes,IReadOnlyList<Guid> AssessmentIds,string Reason);

public static class AdaptivePolicyRules
{
    public static string ScopeKey(AuthorizedRetrievalPolicy policy,ModelIdentity model,AgentRole role,AdaptiveSettings baseline,IReadOnlySet<string> overrides)
        =>ReviewStepStore.Hash(JsonSerializer.Serialize(new{policy.Scope.ConnectionId,policy.Scope.RepositoryId,policy.SourceFingerprint,
            Model=ModelCapabilityStore.Fingerprint(model),role,baseline,Overrides=overrides.Order().ToArray()}));
    public static AdaptiveSettings Apply(AdaptivePolicyVersion parent,AdaptiveProposal proposal,ModelCapabilitySnapshot capability,
        IReadOnlySet<Guid> authorizedModels,IReadOnlySet<string> manualOverrides)
    {
        parent.Validate();capability.Validate();ContractGuard.Require(proposal.Changes.Count is >0 and <=10,"پیشنهاد تغییر خالی است.");
        var value=parent.Settings;
        foreach(var (key,json) in proposal.Changes)
        {
            if(manualOverrides.Contains(key))throw new ArgumentException("ManualOverrideProtected");
            try
            {
                value=key switch
                {
                    "InputPacking"=>value with{InputPacking=json.GetString()!},"TopK"=>value with{TopK=json.GetInt32()},"ChunkSize"=>value with{ChunkSize=json.GetInt32()},
                    "TimeoutSeconds"=>value with{TimeoutSeconds=json.GetInt32()},"Concurrency"=>value with{Concurrency=json.GetInt32()},"RetryPolicy"=>value with{RetryCount=json.GetInt32()},
                    "ResearchDepth"=>value with{ResearchDepth=json.GetInt32()},"PromptVersion"=>value with{PromptVersion=json.GetString()!},"SchemaVersion"=>value with{SchemaVersion=json.GetInt32()},
                    "RoleModelAssignment"=>value with{RoleModels=json.Deserialize<Dictionary<string,Guid>>() ?? throw new ArgumentException("InvalidRoleModelAssignment")},
                    _=>throw new ArgumentException("ForbiddenTuningChange")
                };
            }
            catch(Exception e)when(e is JsonException or InvalidOperationException or FormatException){throw new ArgumentException("InvalidTuningValue");}
        }
        value.Validate();
        ContractGuard.Require(value.InputTokens<=Math.Min(capability.ObservedInputTokens,capability.DeclaredInputTokens ?? int.MaxValue)
            && value.TimeoutSeconds<=parent.Ceiling.TimeoutSeconds && value.ResearchDepth<=parent.Ceiling.MaxDepth
            && (value.RoleModels?.Values.All(authorizedModels.Contains) ?? true),"TuningBoundaryExceeded");
        return value;
    }
    public static AdaptiveProposal Suggest(ModelCapabilitySnapshot capability,BehaviorAssessment? assessment,IReadOnlySet<string> manualOverrides)
    {
        capability.Validate();var changes=new Dictionary<string,JsonElement>();var reason="ObservedCapabilityCandidate";
        if(assessment is {IsEvaluation:false} && assessment.Metrics.Duplicates>0 && !manualOverrides.Contains("TopK")){changes["TopK"]=JsonSerializer.SerializeToElement(4);reason="ObservedDuplicationCandidate";}
        else if(!manualOverrides.Contains("InputPacking"))changes["InputPacking"]=JsonSerializer.SerializeToElement("Symbols");
        else if(!manualOverrides.Contains("PromptVersion"))changes["PromptVersion"]=JsonSerializer.SerializeToElement("compact-v1");
        return new(changes,assessment is null?[]:[assessment.Id],reason);
    }
    public static bool CanaryAssignment(Guid candidate,Guid run)
        =>Convert.ToUInt32(ReviewStepStore.Hash(candidate.ToString("N")+":"+run.ToString("N"))[..8],16)%100<10;
}
