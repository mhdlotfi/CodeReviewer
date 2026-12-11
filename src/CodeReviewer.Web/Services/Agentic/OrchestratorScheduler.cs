using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record OrchestratorSeed(string Goal, IReadOnlyList<string> ChangedPaths, IReadOnlyList<string> RequiredDomains);
public sealed record SpecialistBinding(ModelCapabilitySnapshot Capability,AgentBudget Budget,string Reason,
    string DomainInstructions="",int MaxOutputTokens=1024,int ModelTimeoutSeconds=120,ModelProtocol? Protocol=null);
public sealed record ScheduledReviewTask(PlanAction Action, AgentTaskState State, CompactAgentResult? Result = null,SpecialistBinding? Binding=null);
public sealed record OrchestratorState(Guid RunId, RepositoryScope Scope, string Actor, string PolicyHash,
    OrchestratorSeed Seed, AgentBudget Budget, AgenticFeatureSnapshot Features, IReadOnlyList<ScheduledReviewTask> Tasks,
    string? StopReason = null, IReadOnlyList<string>? KnowledgeQuestions = null,AgenticTerminalReport? Report=null);
public sealed record OrchestratorCheckpoint(long Revision, OrchestratorState State);
public sealed record SchedulerAdvance(string Status, long Revision, IReadOnlyList<ScheduledReviewTask> Tasks, bool PlannerInvoked);

public sealed class OrchestratorSchedulerStore(IConfiguration config, IDataProtectionProvider protection,
    RepositoryPolicyResolver policies, RepositoryEvidenceStore evidence)
{
    private readonly IDataProtector protector = protection.CreateProtector("CodeReviewer.OrchestratorState.v1");
    internal static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private SqlConnection Open() { var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    private static void Add(SqlCommand q, string name, object? value) => q.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Guard(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid run)
    {
        policies.Revalidate(user, policy);
        if (ReviewLeaseContext.Current is not { } root || root.RunId != run) throw new ReviewLeaseLostException();
        using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx;
        Guard(q, user, policy, run); tx.Commit();
    }

    private void Guard(SqlCommand q, ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid run,bool allowCancellation=false)
    {
        policies.Revalidate(user, policy);
        if (ReviewLeaseContext.Current is not { } root || root.RunId != run) throw new ReviewLeaseLostException();
        ReviewLeaseContext.Guard(q, run);
        q.CommandText = """
            SELECT COUNT(*) FROM dbo.ReviewRuns r JOIN dbo.ReviewJobs j ON j.RunId=r.Id
            WHERE r.Id=@run AND r.Status='Running' AND (j.CancelRequested=0 OR @allowCancellation=1)
                AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection
                AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo
                AND JSON_VALUE(r.MergeRequest,'$.Sha') COLLATE Latin1_General_100_BIN2=@head;
            """;
        Add(q,"@run",run);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@head",policy.Scope.HeadSha);
        Add(q,"@allowCancellation",allowCancellation);
        if (Convert.ToInt32(q.ExecuteScalar()) != 1) throw new ReviewLeaseLostException(); q.Parameters.Clear();
    }

    public OrchestratorCheckpoint Initialize(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid run,
        OrchestratorSeed seed, AgentBudget budget, AgenticFeatureSnapshot features)
    {
        PlannerGuard.Text(seed.Goal,800); PlannerGuard.Items(seed.ChangedPaths,256); PlannerGuard.Items(seed.RequiredDomains,11); budget.Validate();
        ContractGuard.Require(seed.ChangedPaths.Count>0 && seed.ChangedPaths.Count<=policy.Policy.MaxFiles && seed.ChangedPaths.All(policy.AllowsPath)
            && seed.RequiredDomains.Count>0 && seed.RequiredDomains.All(ReviewDomain.Available.ContainsKey)
            && seed.RequiredDomains.Distinct().Count()==seed.RequiredDomains.Count && features.Enabled, "محدودهٔ برنامهٔ اولیه معتبر نیست.");
        var state = new OrchestratorState(run,policy.Scope,policy.Actor,policy.Hash,seed,budget,features,[]);
        var payload = Serialize(state);
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);
        q.CommandText="""
            IF NOT EXISTS(SELECT 1 FROM dbo.AgentRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@run)
                INSERT dbo.AgentRuns(Id,HeadSha,BaseSha,EngineVersion,ActorReference,State,Budgets,SnapshotReferences,ProtectedSnapshot)
                    VALUES(@run,@head,@base,'orchestrator-v1',@actor,'Running',@budget,'[]',@protected);
            IF NOT EXISTS(SELECT 1 FROM dbo.OrchestratorSessions WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run)
                INSERT dbo.OrchestratorSessions(RunId,StateHash,ProtectedState) VALUES(@run,@hash,@protected);
            """;
        Add(q,"@run",run);Add(q,"@head",policy.Scope.HeadSha);Add(q,"@base",policy.Scope.BaseSha);Add(q,"@actor",policy.Actor);
        Add(q,"@budget",JsonSerializer.Serialize(budget));Add(q,"@hash",ReviewStepStore.Hash(payload));Add(q,"@protected",protector.Protect(payload));q.ExecuteNonQuery();tx.Commit();
        var saved=Read(user,policy,run);
        ContractGuard.Require(JsonSerializer.Serialize(saved.State.Seed,Json)==JsonSerializer.Serialize(seed,Json)
            && saved.State.Budget==budget && saved.State.Features==features,"تنظیمات برنامهٔ اجرا immutable هستند.");
        return saved;
    }

    public OrchestratorCheckpoint Read(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);
        var checkpoint=Read(q,user,policy,run);tx.Commit();return checkpoint;
    }
    public OrchestratorCheckpoint ReadReport(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        policies.Revalidate(user,policy);
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        var checkpoint=Read(q,user,policy,run);policies.Revalidate(user,policy);tx.Commit();return checkpoint;
    }
    private OrchestratorCheckpoint ReadForCancellation(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,true);
        var checkpoint=Read(q,user,policy,run);tx.Commit();return checkpoint;
    }
    private OrchestratorCheckpoint Read(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        q.CommandText="SELECT Revision,StateHash,ProtectedState FROM dbo.OrchestratorSessions WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run";Add(q,"@run",run);
        long revision;string hash,payload;
        using(var r=q.ExecuteReader()) {if(!r.Read())throw new InvalidOperationException("برنامهٔ اجرا ثبت نشده است.");revision=r.GetInt64(0);hash=r.GetString(1);payload=protector.Unprotect(r.GetString(2));}q.Parameters.Clear();
        ContractGuard.Require(payload.Length<=262144 && ReviewStepStore.Hash(payload)==hash,"checkpoint برنامه ناسازگار است.");
        var state=JsonSerializer.Deserialize<OrchestratorState>(payload,Json) ?? throw new JsonException("checkpoint خالی است.");
        if(state.RunId!=run || state.Scope!=policy.Scope || state.Actor!=RepositoryAccessStore.Actor(user) || state.PolicyHash!=policy.Hash)
            throw new UnauthorizedAccessException("checkpoint خارج از scope مجاز است.");
        return new(revision,state);
    }

    public PlannerReferenceCatalog References(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,OrchestratorState state)
    {
        Guard(user,policy,state.RunId);
        var ids=state.Tasks.SelectMany(t=>t.Action.EvidenceIds.Concat(t.Result?.EvidenceIds ?? [])).Distinct().ToHashSet();
        foreach(var id in ids) evidence.ResolveEvidence(user,policy,state.RunId,id);
        var findings=state.Tasks.SelectMany(t=>t.Result?.Claims ?? []).Where(c=>c.Kind==AgentClaimKind.FindingCandidate).Select(c=>c.Id).ToHashSet();
        return new(state.RunId,state.Scope,state.Tasks.Select(t=>new PlannerTaskNode(t.Action.Id,t.Action.Dependencies,t.Action.ParentTaskId)).ToArray(),ids,findings,new Dictionary<string,ArtifactReference>());
    }

    public OrchestratorCheckpoint AcceptPlan(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,long expectedRevision,ReviewPlan plan)
    {
        var before=Read(user,policy,run);RequireRevision(before,expectedRevision);ValidateForScheduling(user,policy,before,plan);
        var stop=plan.Actions.Any(a=>a.Kind==AgentActionKind.Complete)?"CompletionProposedCoverageNotAggregated":null;
        var questions=plan.Actions.Where(a=>a.Kind==AgentActionKind.NeedKnowledge).Select(a=>a.Goal).ToArray();
        if(questions.Length>0)stop="NeedKnowledge";
        var tasks=before.State.Tasks.Concat(plan.Actions.Where(a=>a.CreatesTask).Select(a=>new ScheduledReviewTask(a,
            a.Dependencies.All(id=>before.State.Tasks.Any(t=>t.Action.Id==id && t.State==AgentTaskState.Succeeded))?AgentTaskState.Ready:AgentTaskState.Pending))).ToArray();
        var next=before.State with {Tasks=tasks,StopReason=stop,KnowledgeQuestions=questions};
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);
        var locked=Read(q,user,policy,run);RequireRevision(locked,expectedRevision);
        foreach(var task in tasks.Skip(before.State.Tasks.Count))
        {
            q.CommandText="""
                INSERT dbo.AgentTasks(Id,RunId,ParentId,Role,LogicalKey,Sequence,State,Dependencies,InputReferences,ModelSnapshotReference,ReservedTokens,InvestigationBudget)
                    VALUES(@id,@run,@parent,@role,@key,@sequence,@state,@deps,@refs,'PendingAssignment',0,@budget);
                """;
            Add(q,"@id",task.Action.Id);Add(q,"@run",run);Add(q,"@parent",task.Action.ParentTaskId);Add(q,"@role",task.Action.Role!.Value.ToString());
            Add(q,"@key",ReviewStepStore.Hash("scheduled:"+task.Action.Id));Add(q,"@sequence",Array.IndexOf(tasks,task));Add(q,"@state",task.State.ToString());
            Add(q,"@deps",JsonSerializer.Serialize(task.Action.Dependencies));Add(q,"@refs",JsonSerializer.Serialize(task.Action.EvidenceIds));Add(q,"@budget",JsonSerializer.Serialize(task.Action.Budget));q.ExecuteNonQuery();q.Parameters.Clear();
        }
        Save(q,next,expectedRevision);policies.Revalidate(user,policy);ReviewLeaseContext.Guard(q,run);tx.Commit();return new(expectedRevision+1,next);
    }

    public void ValidateForScheduling(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,OrchestratorCheckpoint before,ReviewPlan plan)
    {
        var current=Read(user,policy,before.State.RunId);RequireRevision(current,before.Revision);
        var refs=References(user,policy,current.State);PlannerProtocol.ValidatePlan(plan,refs);
        ContractGuard.Require(current.State.StopReason is null,"برنامهٔ جاری پایان یافته است.");
        foreach(var action in plan.Actions)
        {
            ContractGuard.Require(action.Domain is null || before.State.Seed.RequiredDomains.Contains(action.Domain),"حوزهٔ action خارج از پروفایل اجرا است.");
            ContractGuard.Require((action.Paths ?? []).All(policy.AllowsPath),"مسیر وظیفه خارج از محدودهٔ مجاز است.");
            ContractGuard.Require(action.Budget.MaxRequests<=before.State.Budget.MaxRequests && action.Budget.MaxToolCalls<=before.State.Budget.MaxToolCalls
                && action.Budget.MaxTasks<=before.State.Budget.MaxTasks && action.Budget.MaxDepth<=before.State.Budget.MaxDepth
                && action.Budget.MaxTokens<=before.State.Budget.MaxTokens && action.Budget.TimeoutSeconds<=before.State.Budget.TimeoutSeconds,"پیشنهاد بودجه از سقف اجرا بیشتر است.");
            if(action.Kind==AgentActionKind.RequestEvidence) throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable); // ثبت آرگومان ابزار در ۶.۳
            if(action.Kind==AgentActionKind.RequestRepair)
            {
                if(!before.State.Features.Repair)throw new ModelRequestFailure(ModelErrorKind.Authorization);
                var verified=FindingVerificationService.Reconcile(before.State,id=>evidence.ResolveEvidence(user,policy,before.State.RunId,id).Evidence);
                ContractGuard.Require((action.FindingIds ?? []).All(id=>verified.Any(f=>f.Decision==FindingDecision.Verified && f.ClaimIds.Contains(id))),"اصلاح به یافتهٔ تأییدشده نیاز دارد.");
            }
        }
        InvestigationSafety.Validate(before.State,plan,id=>evidence.ResolveEvidence(user,policy,before.State.RunId,id).Evidence.Content.ContentHash);
    }

    public OrchestratorCheckpoint Stop(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,string reason)
    {
        var before=reason=="Cancelled"?ReadForCancellation(user,policy,run):Read(user,policy,run);if(before.State.StopReason is not null)return before;
        var terminal=reason=="Cancelled"?AgentTaskState.Cancelled:AgentTaskState.BudgetExceeded;
        var tasks=before.State.Tasks.Select(t=>t.Result is not null?t:t with{State=terminal,
            Result=new(t.Action.Id,terminal,CoverageState.Partial,[],[],[],[reason],new ReviewStepStore(config,protection).Usage(t.Action.Id,0))}).ToArray();
        var next=before.State with{StopReason=reason,Tasks=tasks};
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,reason=="Cancelled");RequireRevision(Read(q,user,policy,run),before.Revision);
        q.CommandText="UPDATE dbo.AgentTasks SET State=@terminal,LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE RunId=@run AND State IN ('Ready','Running','Pending','RetryPending')";Add(q,"@run",run);Add(q,"@terminal",terminal.ToString());q.ExecuteNonQuery();q.Parameters.Clear();
        Save(q,next,before.Revision);tx.Commit();return new(before.Revision+1,next);
    }

    public void CheckDeadline(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid? task=null)
    {
        Guard(user,policy,run);using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT COUNT(*) FROM dbo.AgentRuns a JOIN dbo.ReviewRuns r ON r.Id=a.Id WHERE a.Id=@run AND DATEDIFF(second,r.StartedUtc,SYSUTCDATETIME())>=TRY_CONVERT(int,JSON_VALUE(a.Budgets,'$.TimeoutSeconds'))";Add(q,"@run",run);
        if(Convert.ToInt32(q.ExecuteScalar())!=0)throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        q.Parameters.Clear();if(task.HasValue)InvestigationSafety.GuardAncestors(q,run,task.Value,timeOnly:true);
    }

    public OrchestratorCheckpoint RequestChild(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid parent,PlanAction request)
    {
        var before=Read(user,policy,run);var p=before.State.Tasks.Single(t=>t.Action.Id==parent);
        ContractGuard.Require(p.Result is null && p.State is AgentTaskState.Ready or AgentTaskState.Running,"والد دیگر در حال تحقیق نیست.");
        ContractGuard.Require(request.Kind==AgentActionKind.CreateTask,"فرزند فقط تحقیق خواندنی درخواست می‌کند.");
        var action=request with{ParentTaskId=parent};
        return AcceptPlan(user,policy,run,before.Revision,new(run,policy.Scope,[action]));
    }

    public OrchestratorCheckpoint RecordResult(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,CompactAgentResult result)
    {
        var before=Read(user,policy,run);
        var refs=References(user,policy,before.State);
        // شاهد جدید فقط پس از resolve در storage همان run وارد catalog می‌شود.
        foreach(var id in result.EvidenceIds)evidence.ResolveEvidence(user,policy,run,id);
        refs=refs with {EvidenceIds=refs.EvidenceIds.Concat(result.EvidenceIds).ToHashSet()};PlannerProtocol.ValidateResult(result,refs);
        ContractGuard.Require(result.CheckedScopes.All(s=>policy.AllowsPath(s.Path) && before.State.Seed.RequiredDomains.Contains(s.Domain)),"scope نتیجه مجاز نیست.");
        var current=before.State.Tasks.Single(t=>t.Action.Id==result.TaskId);
        ContractGuard.Require(current.Action.Role!=AgentRole.FindingVerifier || result.Claims.Count==0,"verifier یافتهٔ تازهٔ خود را قضاوت نمی‌کند.");
        ContractGuard.Require(!before.State.Tasks.Where(t=>t.Action.Id!=result.TaskId).SelectMany(t=>t.Result?.Claims ?? []).Any(c=>result.Claims.Any(n=>n.Id==c.Id)),"شناسهٔ ادعای وظیفهٔ دیگر قابل استفاده نیست.");
        ContractGuard.Require((result.Verifications?.Count ?? 0)==0 || current.Action.Role==AgentRole.FindingVerifier
            && result.Verifications!.All(v=>(current.Action.FindingIds ?? []).Contains(v.ClaimId) && v.EvidenceIds.All(result.EvidenceIds.Contains)),"نتیجهٔ verification خارج از تخصیص نقش است.");
        if(current.Result is not null)
        {
            ContractGuard.Require(PlannerProtocol.WriteResult(current.Result)==PlannerProtocol.WriteResult(result),"نتیجهٔ پذیرفته‌شده قابل بازنویسی نیست.");return before;
        }
        ContractGuard.Require(before.State.StopReason is null && current.State is AgentTaskState.Ready or AgentTaskState.Running
            && current.Action.Dependencies.All(id=>before.State.Tasks.Any(t=>t.Action.Id==id && t.State==AgentTaskState.Succeeded)),"وظیفه آمادهٔ دریافت نتیجه نیست.");
        var tasks=before.State.Tasks.Select(t=>t.Action.Id==result.TaskId?t with {State=result.State,Result=result}:t).ToArray();
        tasks=tasks.Select(t=>t.State==AgentTaskState.Pending && t.Action.Dependencies.All(id=>tasks.Any(d=>d.Action.Id==id && d.State==AgentTaskState.Succeeded))?t with {State=AgentTaskState.Ready}:t).ToArray();
        var next=before.State with {Tasks=tasks};
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);RequireRevision(Read(q,user,policy,run),before.Revision);
        foreach(var task in tasks)
        {
            q.CommandText="UPDATE dbo.AgentTasks SET State=@state WHERE Id=@id AND RunId=@run";Add(q,"@state",task.State.ToString());Add(q,"@id",task.Action.Id);Add(q,"@run",run);
            if(q.ExecuteNonQuery()!=1)throw new InvalidOperationException("وظیفهٔ SQL موجود نیست.");q.Parameters.Clear();
        }
        Save(q,next,before.Revision);policies.Revalidate(user,policy);ReviewLeaseContext.Guard(q,run);tx.Commit();return new(before.Revision+1,next);
    }

    public SpecialistBinding BindSpecialist(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid taskId,SpecialistBinding binding)
    {
        binding.Capability.Validate();binding.Budget.Validate();
        var before=Read(user,policy,run);var task=before.State.Tasks.Single(t=>t.Action.Id==taskId);
        if(task.Binding is not null)return task.Binding;
        ContractGuard.Require(task.State==AgentTaskState.Ready && task.Action.Role is AgentRole.ContextScout or AgentRole.DomainReviewer or AgentRole.FindingVerifier or AgentRole.RepairAgent
            && binding.Budget==task.Action.Budget,"تخصیص نقش یا بودجه معتبر نیست.");
        var next=before.State with{Tasks=before.State.Tasks.Select(t=>t.Action.Id==taskId?t with{Binding=binding}:t).ToArray()};
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);RequireRevision(Read(q,user,policy,run),before.Revision);
        Save(q,next,before.Revision);policies.Revalidate(user,policy);ReviewLeaseContext.Guard(q,run);tx.Commit();return binding;
    }

    private static void RequireRevision(OrchestratorCheckpoint checkpoint,long expected)
    {if(checkpoint.Revision!=expected)throw new InvalidOperationException("نسخهٔ scheduler تغییر کرده است؛ snapshot تازه لازم است.");}
    public OrchestratorCheckpoint Finish(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,long revision,AgenticTerminalReport report)
    {
        var before=report.Status=="Cancelled"?ReadForCancellation(user,policy,run):Read(user,policy,run);RequireRevision(before,revision);
        if(before.State.Report is not null)return before;
        ContractGuard.Require(before.State.StopReason is not null && report.Status is "Completed" or "Incomplete" or "Failed" or "TimedOut" or "Cancelled" or "Stale"
            && !report.ReleaseApproved && !report.PublicationAuthorized,"جمع‌بندی یا اختیار انتشار معتبر نیست.");
        var next=before.State with{Report=report};
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,report.Status=="Cancelled");RequireRevision(Read(q,user,policy,run),revision);
        q.CommandText="SELECT t.Id,a.ModelConnectionId,t.Role,a.Protocol,a.ErrorKind,a.ReservedTokens,a.InputTokens,a.OutputTokens FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run ORDER BY a.StartedUtc";Add(q,"@run",run);
        var attempts=new List<AgentModelAttemptTrace>();
        using(var r=q.ExecuteReader())while(r.Read())attempts.Add(new(r.GetGuid(0),r.IsDBNull(1)?null:r.GetGuid(1),r.GetString(2),r.IsDBNull(3)?null:Enum.Parse<ModelProtocol>(r.GetString(3)),r.IsDBNull(4)?null:r.GetString(4),r.GetInt64(5),r.IsDBNull(6)?null:r.GetInt64(6),r.IsDBNull(7)?null:r.GetInt64(7)));q.Parameters.Clear();
        report=report with{ModelAttempts=attempts};next=next with{Report=report};
        q.CommandText="UPDATE dbo.AgentRuns SET State=@status WHERE Id=@run";Add(q,"@status",report.Status);Add(q,"@run",run);q.ExecuteNonQuery();q.Parameters.Clear();
        Save(q,next,revision);tx.Commit();return new(revision+1,next);
    }
    private static string Serialize(OrchestratorState state)
    {
        var json=JsonSerializer.Serialize(state,Json);
        ContractGuard.Require(Encoding.UTF8.GetByteCount(json)<=262144 && RepositoryContentSafety.AllowsContent(json),"اندازه یا محتوای checkpoint معتبر نیست.");return json;
    }
    private void Save(SqlCommand q,OrchestratorState state,long revision)
    {
        var json=Serialize(state);q.CommandText="UPDATE dbo.OrchestratorSessions SET Revision=Revision+1,StateHash=@hash,ProtectedState=@state,UpdatedUtc=SYSUTCDATETIME() WHERE RunId=@run AND Revision=@revision";
        Add(q,"@hash",ReviewStepStore.Hash(json));Add(q,"@state",protector.Protect(json));Add(q,"@run",state.RunId);Add(q,"@revision",revision);
        if(q.ExecuteNonQuery()!=1)throw new InvalidOperationException("نسخهٔ scheduler ناسازگار است.");q.Parameters.Clear();
    }
}

public sealed record PlannerTurn(Guid RunId,long Revision,OrchestratorState State,PlannerInput Input,PlannerReferenceCatalog References,
    ClaimsPrincipal User,AuthorizedRetrievalPolicy Policy,AiConnection Model,ReviewProfile Profile);
public interface IReviewPlanner { Task<ReviewPlan> DecideAsync(PlannerTurn turn,CancellationToken ct); }

public sealed class ReviewOrchestrator(OrchestratorSchedulerStore store,IReviewPlanner planner,SpecialistAgentRunner? specialists=null,ReviewTerminalAggregator? aggregator=null)
{
    public async Task<IReadOnlyList<CompactAgentResult>> RunChildrenAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid primary,
        IReadOnlySet<Guid> authorized,ReviewProfile profile,CancellationToken ct)
        =>await (specialists ?? throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable)).RunReadyAsync(user,policy,run,primary,authorized,profile,ct);
    public async Task<SchedulerAdvance> AdvanceAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,AiConnection model,ReviewProfile profile,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var checkpoint=store.Read(user,policy,run);var state=checkpoint.State;
        if(state.StopReason is not null)return await Terminal(checkpoint,false);
        try{store.CheckDeadline(user,policy,run);}catch(ModelRequestFailure error) when(error.Kind==ModelErrorKind.BudgetExceeded){return await Terminal(store.Stop(user,policy,run,"TimedOut"),false);}
        // تصمیم تازه فقط پس از پایان فرزندان جاری؛ fan-out ثابت وجود ندارد.
        if(state.Tasks.Any(t=>t.State==AgentTaskState.Pending) && !state.Tasks.Any(t=>t.State is AgentTaskState.Ready or AgentTaskState.Running))
            return await Terminal(store.Stop(user,policy,run,"DependencyBlocked"),false);
        if(state.Tasks.Any(t=>t.State is AgentTaskState.Ready or AgentTaskState.Running or AgentTaskState.Pending))
            return new("WaitingForChildren",checkpoint.Revision,state.Tasks,false);
        var refs=store.References(user,policy,state);
        var input=PlannerProtocol.Pack(run,policy.Scope,state.Tasks.Where(t=>t.Result is not null).Select(t=>t.Result!).ToArray(),Math.Min(8192,policy.Policy.MaxTokens));
        PlannerProtocol.ValidateInput(input,refs);
        try
        {
            var plan=await planner.DecideAsync(new(run,checkpoint.Revision,state,input,refs,user,policy,model,profile),ct);
            ct.ThrowIfCancellationRequested();store.Guard(user,policy,run);
            var next=store.AcceptPlan(user,policy,run,checkpoint.Revision,plan);
            return next.State.StopReason is not null?await Terminal(next,true):new("TasksScheduled",next.Revision,next.State.Tasks,true);
        }
        catch(InvestigationLimitException error){return await Terminal(store.Stop(user,policy,run,error.Reason),true);}
        catch(ModelRequestFailure error) when(error.Kind==ModelErrorKind.BudgetExceeded)
        {return await Terminal(store.Stop(user,policy,run,"BudgetExceeded"),true);}
        catch(ModelRequestFailure error)
        {return await Terminal(store.Stop(user,policy,run,"PlannerFailure:"+error.Kind),true);}
        async Task<SchedulerAdvance> Terminal(OrchestratorCheckpoint end,bool invoked)
        {
            if(end.State.Report is null)
            {
                if(aggregator is not null)end=await aggregator.FinishAsync(user,policy,run,ct);
                else end=store.Finish(user,policy,run,end.Revision,ReviewAggregation.Build(end.State,id=>throw new UnauthorizedAccessException(),false));
            }
            return new(end.State.Report!.Status,end.Revision,end.State.Tasks,invoked);
        }
    }
}
