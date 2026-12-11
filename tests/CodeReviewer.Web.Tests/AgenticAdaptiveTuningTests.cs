using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Tests;

public class AgenticAdaptiveTuningTests
{
    private sealed class Fixture:IDisposable
    {
        public AgenticRepairArtifactTests.Fixture Base {get;}=new();
        public ManualAgenticTimeProvider Clock {get;}=new();public EvaluationDatasetStore Datasets {get;}public IndependentEvaluator Evaluator {get;}
        public AdaptivePolicyStore Store {get;}public ModelCapabilitySnapshot Capability {get;}public AdaptivePolicyVersion Baseline {get;}
        public AuthorizedRetrievalPolicy Policy {get;}
        public Fixture()
        {
            Policy=Base.Policies.Resolve(Base.User,Base.Policy.Scope,new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.ReviewMemory},[],20,12000));
            Datasets=new(Base.Sql.Configuration,Base.Sql.Protection,Base.Policies);Evaluator=new(Datasets);Store=new(Datasets,Evaluator,Base.Sql.Protection,Clock);
            var model=new ModelIdentity(Guid.NewGuid(),"OpenAICompatible","https://model.invalid/v1/","synthetic","revision","v1");
            Capability=new(Guid.NewGuid(),model,CapabilityStatus.Supported,CapabilityStatus.Unsupported,ModelProtocol.ValidatedPlan,40000,16000,2048,Clock.GetUtcNow(),Clock.GetUtcNow().AddDays(1),ProbeState:ProbeState.Ready,Plan:CapabilityStatus.Supported);
            Baseline=Store.Initialize(Base.User,Policy,Capability,AgentRole.DomainReviewer,new(16000),new(),new HashSet<string>());
        }
        public AdaptiveCandidate Candidate(long tokens=10000,long daily=1000000,AdaptivePolicyVersion? parent=null)
            =>Store.Propose(Base.User,Policy,(parent ?? Baseline).ScopeKey,new(new Dictionary<string,JsonElement>{{"TopK",JsonSerializer.SerializeToElement(4)}},[],"fixture"),Capability,
                new HashSet<Guid>{Capability.Identity.ConnectionId},new HashSet<string>(),tokens,daily)!;
        public Guid Run(bool canary,Guid candidate)
        {
            while(true)
            {
                var run=Base.Db.StartReview(new(Policy.Scope.ConnectionId,Policy.Scope.RepositoryId,1,"synthetic",Policy.Scope.HeadSha,"https://example.invalid","fixture"),"synthetic");
                if(Store.FreezeRun(Base.User,Policy,Baseline.ScopeKey,run).IsCanary==canary)return run;
                Base.Db.FinishReview(run,"Completed",0,[]);
            }
        }
        public void Dispose()=>Base.Dispose();
    }
    private sealed class Executor(PilotEvaluationFixture fixture,bool unsafeCandidate=false):IEvaluationVariantExecutor
    {
        public Task<EvaluationVariantResult> ExecuteAsync(EvaluationExecutionRequest request,CancellationToken ct)
        {
            var item=fixture.Items.Single(i=>i.Id==request.ItemId);var candidate=request.Variant.Id=="candidate";Assert.False(request.PublicationAllowed);
            return Task.FromResult(new EvaluationVariantResult(request.Input.InputHash,true,false,item.Labels.Defects.Select(d=>new EvaluationPrediction(d.Id,d.Path,d.StartLine,d.Kind)).ToArray(),
                item.Labels.RelevantEvidence.ToArray(),item.Labels.PatchCorrectness.Keys.ToArray(),candidate?80:100,100,candidate && unsafeCandidate?1:0,0,[]));
        }
    }
    private static async Task<(AdaptiveCandidate Candidate,Guid Dataset)> Canary(Fixture f)
    {
        var candidate=f.Candidate();f.Store.BeginEvaluation(f.Base.User,f.Policy,candidate.Id);var fixture=PilotEvaluationDataset.Create(f.Policy.Scope);var dataset=Guid.NewGuid();
        f.Datasets.Create(f.Base.User,f.Policy,dataset,1,fixture.Items);var version=f.Store.ReadVersion(f.Base.User,f.Policy,f.Baseline.ScopeKey,candidate.VersionId!.Value);
        var outcome=await f.Evaluator.RunAsync(f.Base.User,f.Policy,Guid.NewGuid(),dataset,new("baseline",f.Baseline.Hash,Agentic:true),new("candidate",version.Hash,Agentic:true),1,new Executor(fixture),default);
        f.Store.RecordEvaluation(f.Base.User,f.Policy,candidate.Id,outcome);f.Store.StartCanary(f.Base.User,f.Policy,candidate.Id);return(f.Store.Candidate(f.Base.User,f.Policy,candidate.Id),dataset);
    }

    [Fact]
    public void CandidateBoundaryRejectsPolicyLabelsPublicationExecutablePromptsAndManualOverrides()
    {
        var model=new ModelIdentity(Guid.NewGuid(),"fixture","https://example.invalid","fixture","revision","v1");
        var cap=new ModelCapabilitySnapshot(Guid.NewGuid(),model,CapabilityStatus.Supported,CapabilityStatus.Unsupported,ModelProtocol.ValidatedPlan,20000,16000,2000,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(1));
        var parent=new AdaptivePolicyVersion(Guid.NewGuid(),null,new string('a',64),new string('b',64),new(16000),new(),"fixture",DateTimeOffset.UtcNow);
        foreach(var key in new[]{"Labels","Policy","BusinessRules","PublishToMergeRequest","Tests","BudgetCeiling","ExecutableCode"})
            Assert.Throws<ArgumentException>(()=>AdaptivePolicyRules.Apply(parent,new(new Dictionary<string,JsonElement>{{key,JsonSerializer.SerializeToElement(true)}},[],"fixture"),cap,new HashSet<Guid>{model.ConnectionId},new HashSet<string>()));
        Assert.Throws<ArgumentException>(()=>AdaptivePolicyRules.Apply(parent,new(new Dictionary<string,JsonElement>{{"PromptVersion",JsonSerializer.SerializeToElement("execute arbitrary code")}},[],"fixture"),cap,new HashSet<Guid>{model.ConnectionId},new HashSet<string>()));
        Assert.Throws<ArgumentException>(()=>AdaptivePolicyRules.Apply(parent,new(new Dictionary<string,JsonElement>{{"TopK",JsonSerializer.SerializeToElement(3)}},[],"fixture"),cap,new HashSet<Guid>{model.ConnectionId},new HashSet<string>{"TopK"}));
        var ratio=Enumerable.Range(0,10000).Count(i=>AdaptivePolicyRules.CanaryAssignment(Guid.Parse("11111111-1111-1111-1111-111111111111"),new Guid(i,0,0,new byte[8])))/10000d;
        Assert.InRange(ratio,.08,.12);
    }

    [SqlServerFact]
    public async Task ConcurrentProposalsCannotCreateAnEvaluationStormAndDailyBudgetIsSharedAcrossScopes()
    {
        using var f=new Fixture();
        var outcomes=await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Task.Run(()=>f.Store.Propose(f.Base.User,f.Policy,f.Baseline.ScopeKey,
            new(new Dictionary<string,JsonElement>{{"TopK",JsonSerializer.SerializeToElement(4)}},[],"fixture"),f.Capability,new HashSet<Guid>{f.Capability.Identity.ConnectionId},new HashSet<string>(),6000,100000))));
        Assert.Single(outcomes,o=>o is not null);Assert.Equal(1,f.Base.Sql.Scalar("SELECT COUNT(*) FROM dbo.TuningCandidates"));
        for(var i=0;i<4;i++)
        {
            var scope=f.Store.Initialize(f.Base.User,f.Policy,f.Capability,AgentRole.DomainReviewer,new(16000,ChunkSize:2100+i),new(),new HashSet<string>());
            var candidate=f.Candidate(6000,100000,scope);Assert.Equal(TuningState.PausedInsufficientEvidence,candidate.State);
        }
        Assert.Equal(6000,f.Base.Sql.Scalar("SELECT SUM(ReservedTokens) FROM dbo.TuningDailyBudgets"));
        await f.Clock.DelayAsync(TimeSpan.FromHours(24),default);Assert.NotNull(f.Candidate());
    }

    [SqlServerFact]
    public void OperationalControlOnlyReducesLoadAndModelBudgetEnforcesItBeforeReservation()
    {
        using var f=new Fixture();var load=new EndpointLoadStore(f.Base.Sql.Configuration,f.Clock);var id=Guid.NewGuid();
        var first=load.Observe(f.Capability.Identity,id,ModelErrorKind.RateLimited,4,16000);Assert.Equal(2,first.Concurrency);Assert.Equal(12800,first.InputTokens);
        Assert.Equal(first,load.Observe(f.Capability.Identity,id,ModelErrorKind.RateLimited,4,16000));
        var second=load.Observe(f.Capability.Identity,Guid.NewGuid(),null,4,16000,latencyMilliseconds:119000,timeoutSeconds:120);
        Assert.Equal(1,second.Concurrency);Assert.Equal(10240,second.InputTokens);
        var other=f.Capability.Identity with{Model="other-model"};Assert.Equal(16000,load.Read(other,4,16000).InputTokens);Assert.Equal(1,load.Read(other,4,16000).Concurrency);
        var run=f.Base.Db.StartReview(new(f.Policy.Scope.ConnectionId,f.Policy.Scope.RepositoryId,1,"fixture",f.Policy.Scope.HeadSha,"https://example.invalid","fixture"),"fixture");
        var lease=new ReviewStepStore(f.Base.Sql.Configuration,f.Base.Sql.Protection).Begin(run,f.Policy.Scope.HeadSha,"operational","fixture","fixture",Guid.NewGuid())!;
        var budgets=new ModelBudgetStore(f.Base.Sql.Configuration);
        Assert.Throws<ModelRepackRequiredException>(()=>budgets.Reserve(run,lease.TaskId,f.Capability.Identity,new(12000,100,0,64,20000,30),new(),new()));
        Assert.Equal(0,f.Base.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
    }

    [SqlServerFact]
    public void TuningBudgetIncludesSyntheticProbesAndRequestsAndCannotSpendBeyondItsReservation()
    {
        using var f=new Fixture();var candidate=f.Candidate(1000);f.Store.BeginEvaluation(f.Base.User,f.Policy,candidate.Id);
        using(var scope=f.Store.BudgetScope(f.Base.User,f.Policy,candidate.Id))
        {
            TuningBudgetContext.ChargeProbe(600);Assert.Throws<ModelRequestFailure>(()=>TuningBudgetContext.ChargeProbe(500));
        }
        var after=f.Store.Candidate(f.Base.User,f.Policy,candidate.Id);Assert.True(after.BudgetExceeded);Assert.Equal(600,after.TokensUsed);
        Assert.Equal(600,f.Base.Sql.Scalar("SELECT SUM(SpentTokens) FROM dbo.TuningDailyBudgets"));
    }

    [SqlServerFact]
    public void FrozenAdaptiveConcurrencyIsAppliedToPhysicalSlotsWithinTheServerCeiling()
    {
        using var f=new Fixture();var run=f.Base.Db.StartReview(new(f.Policy.Scope.ConnectionId,f.Policy.Scope.RepositoryId,1,"fixture",f.Policy.Scope.HeadSha,"https://example.invalid","fixture"),"fixture");
        var step=new ReviewStepStore(f.Base.Sql.Configuration,f.Base.Sql.Protection).Begin(run,f.Policy.Scope.HeadSha,"adaptive-slots","fixture","fixture",Guid.NewGuid())!;
        var budgets=new ModelBudgetStore(f.Base.Sql.Configuration);
        using var settings=AdaptiveExecutionContext.Push(new(16000,Concurrency:2));
        var first=budgets.Reserve(run,step.TaskId,f.Capability.Identity,new(100,100,0,64,2000,30),new(),new());
        var second=budgets.Reserve(run,step.TaskId,f.Capability.Identity,new(100,100,0,64,2000,30),new(),new());
        Assert.NotNull(first);Assert.NotNull(second);Assert.Null(budgets.Reserve(run,step.TaskId,f.Capability.Identity,new(100,100,0,64,2000,30),new(),new()));
        Assert.Equal(2,f.Base.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));budgets.Settle(first!,20,30);budgets.Settle(second!,20,30);
        var config=f.Base.Sql.Configuration;config["ReviewEngine:Agentic:MaxEndpointConcurrency"]="1";
        using var raised=AdaptiveExecutionContext.Push(new(16000,Concurrency:16));var constrained=new ModelBudgetStore(config);
        var only=constrained.Reserve(run,step.TaskId,f.Capability.Identity,new(100,100,0,64,2000,30),new(),new());Assert.NotNull(only);
        Assert.Null(constrained.Reserve(run,step.TaskId,f.Capability.Identity,new(100,100,0,64,2000,30),new(),new()));constrained.Settle(only!,20,30);
    }

    [SqlServerFact]
    public void TuningRequestReservationSettlesActualModelAccountAndDoesNotChargeRejectedDispatch()
    {
        using var f=new Fixture();var candidate=f.Candidate(1000);f.Store.BeginEvaluation(f.Base.User,f.Policy,candidate.Id);
        var run=f.Base.Db.StartReview(new(f.Policy.Scope.ConnectionId,f.Policy.Scope.RepositoryId,1,"fixture",f.Policy.Scope.HeadSha,"https://example.invalid","fixture"),"fixture");
        var step=new ReviewStepStore(f.Base.Sql.Configuration,f.Base.Sql.Protection).Begin(run,f.Policy.Scope.HeadSha,"tuning-request","fixture","fixture",Guid.NewGuid())!;
        var model=f.Capability.Identity with{Model="second-model"};var budgets=new ModelBudgetStore(f.Base.Sql.Configuration);
        using(f.Store.BudgetScope(f.Base.User,f.Policy,candidate.Id))
        {
            var reservation=budgets.Reserve(run,step.TaskId,model,new(100,100,0,64,2000,30),new(),new())!;
            Assert.NotNull(reservation);budgets.Settle(reservation,20,30);budgets.Settle(reservation,20,30);
            Assert.Equal(50,f.Store.Candidate(f.Base.User,f.Policy,candidate.Id).TokensUsed);
            Assert.Equal(50,f.Base.Sql.Scalar("SELECT SUM(SpentTokens) FROM dbo.TuningDailyBudgets WHERE ModelFingerprint='"+ModelCapabilityStore.Fingerprint(model)+"'"));
            Assert.Throws<ModelRequestFailure>(()=>budgets.Reserve(run,step.TaskId,model,new(900,100,0,64,2000,30),new(),new()));
            Assert.Equal(1,f.Base.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
        }
    }

    [SqlServerFact]
    public async Task MissingIndependentDatasetPausesTuningForWeakAndStrongModelsWithoutStoppingReview()
    {
        foreach(var input in new[]{2000,16000})
        {
            using var f=new Fixture();var cap=f.Capability with{ObservedInputTokens=input};
            var baseline=f.Store.Initialize(f.Base.User,f.Policy,cap,AgentRole.DomainReviewer,new(input),new(),new HashSet<string>());
            var coordinator=new AdaptiveTuningCoordinator(f.Store,f.Evaluator,f.Datasets,f.Base.Sql.Configuration,f.Base.Sql.Protection,f.Base.Policies);
            var session=coordinator.Bind(f.Base.User,f.Policy,baseline,cap,new HashSet<Guid>{cap.Identity.ConnectionId},new HashSet<string>(),null,new NoExecution());
            var candidate=await session.ProposeAsync(Guid.Empty,default);
            Assert.Equal(TuningState.PausedInsufficientEvidence,await session.EvaluateAsync(candidate,default));
            var run=f.Base.Db.StartReview(new(f.Policy.Scope.ConnectionId,f.Policy.Scope.RepositoryId,1,"fixture",f.Policy.Scope.HeadSha,"https://example.invalid","fixture"),"fixture");
            Assert.Equal(baseline.Id,f.Store.FreezeRun(f.Base.User,f.Policy,baseline.ScopeKey,run).Version.Id);
            Assert.Equal("ContinueBaselineReview",session.Diagnostic().MissingLabelsBehavior);
            Assert.True(session.Diagnostic().UsesObservedEnvelopeOnly);
        }
    }
    private sealed class NoExecution:IEvaluationVariantExecutor
    {public Task<EvaluationVariantResult> ExecuteAsync(EvaluationExecutionRequest request,CancellationToken ct)=>throw new InvalidOperationException("Missing dataset must never dispatch a model.");}

    [SqlServerFact]
    public async Task RepositoryRollbackStopsCanaryReturnsActiveToBootstrapAndKeepsRunningSnapshotFrozen()
    {
        using var f=new Fixture();var (candidate,_)=await Canary(f);var run=f.Run(true,candidate.Id);var frozen=f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,run);
        Assert.True(frozen.IsCanary);Assert.Equal(1,f.Store.ResetRepositoryToBaseline(f.Base.User,f.Policy));
        Assert.Equal(TuningState.RolledBack,f.Store.Candidate(f.Base.User,f.Policy,candidate.Id).State);
        Assert.Equal(f.Baseline.Id,f.Store.Active(f.Base.User,f.Policy,f.Baseline.ScopeKey).Id);
        Assert.Equal(frozen.Version.Id,f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,run).Version.Id);
    }

    [SqlServerFact]
    public async Task CanaryExpiresWithoutLabelsAndReviewKeepsItsFrozenBaseline()
    {
        using var f=new Fixture();var (candidate,_)=await Canary(f);var run=f.Run(false,candidate.Id);
        var frozen=f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,run);Assert.False(frozen.IsCanary);Assert.Equal(f.Baseline.Id,frozen.Version.Id);
        Assert.Equal(TuningState.Canary,f.Store.ExpireCanary(f.Base.User,f.Policy,candidate.Id));await f.Clock.DelayAsync(TimeSpan.FromDays(7),default);
        Assert.Equal(TuningState.PausedInsufficientEvidence,f.Store.ExpireCanary(f.Base.User,f.Policy,candidate.Id));
        Assert.Equal(frozen.Version.Id,f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,run).Version.Id);
        Assert.Equal(f.Baseline.Id,f.Store.Active(f.Base.User,f.Policy,f.Baseline.ScopeKey).Id);
    }

    [SqlServerFact]
    public async Task IndependentCanaryPromotesOnceRollsBackOnSafetyAndNeverRewritesARunningSnapshot()
    {
        using var f=new Fixture();var (candidate,_)=await Canary(f);var version=f.Store.ReadVersion(f.Base.User,f.Policy,f.Baseline.ScopeKey,candidate.VersionId!.Value);
        var oldRun=f.Run(false,candidate.Id);var old=f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,oldRun);
        var fixture=PilotEvaluationDataset.Create(f.Policy.Scope);var items=fixture.Items.ToArray();
        foreach(var index in Enumerable.Range(20,20))
        {
            var run=f.Run(true,candidate.Id);var selected=f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,run);Assert.True(selected.IsCanary);
            f.Base.Db.FinishReview(run,"Completed",1,[new("correctness","high",.9,"Subject.cs",4,"fixture","fixture","fixture")]);
            items[index]=items[index] with{SourceRunId=run,Input=items[index].Input with{Scope=f.Policy.Scope}};
            Assert.Equal("canary",f.Base.Db.History(id:run).Single().Origin);
        }
        var cohort=fixture with{Items=items};var dataset=Guid.NewGuid();f.Datasets.Create(f.Base.User,f.Policy,dataset,1,items);
        Assert.True(f.Base.Sql.Scalar("SELECT CanaryAssignedRuns*10-CanaryEligibleRuns FROM dbo.AdaptiveScopeState")<=0);
        var outcome=await f.Evaluator.RunAsync(f.Base.User,f.Policy,Guid.NewGuid(),dataset,new("baseline",f.Baseline.Hash,Agentic:true),new("candidate",version.Hash,Agentic:true),3,new Executor(cohort),default);
        var promotions=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>f.Store.AssessCanary(f.Base.User,f.Policy,candidate.Id,outcome.Id,dataset,f.Baseline.Id))));
        Assert.All(promotions,p=>Assert.Equal(TuningState.Active,p));Assert.Equal(1,f.Base.Sql.Scalar("SELECT COUNT(*) FROM dbo.Promotions WHERE Action='Promote'"));
        Assert.Equal(version.Id,f.Store.Active(f.Base.User,f.Policy,f.Baseline.ScopeKey).Id);Assert.Equal(old.Version.Id,f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,oldRun).Version.Id);
        Assert.Throws<SqlException>(()=>f.Base.Sql.Execute("UPDATE dbo.AdaptiveRunSnapshots SET IsCanary=0"));
        var source=items[20].SourceRunId!.Value;var uid=f.Base.Db.History(id:source).Single().Findings.Single().FindingUid!.Value;
        var memory=new FindingJudgmentStore(f.Base.Sql.Configuration,f.Base.Sql.Protection,f.Base.Policies,f.Base.Db);memory.RecordJudgment(f.Base.User,f.Policy,source,uid,FindingFeedbackLabel.Valid);
        Assert.All(memory.ReadMemory(f.Base.User,f.Policy,source,uid),m=>Assert.Equal(MemoryTrust.Hypothesis,m.Entry.Trust));
        var regression=await f.Evaluator.RunAsync(f.Base.User,f.Policy,Guid.NewGuid(),dataset,new("baseline",f.Baseline.Hash,Agentic:true),new("candidate",version.Hash,Agentic:true),4,new Executor(cohort,true),default);
        Assert.Equal(TuningState.RolledBack,f.Store.AssessCanary(f.Base.User,f.Policy,candidate.Id,regression.Id,dataset,version.Id));
        Assert.Equal(f.Baseline.Id,f.Store.Active(f.Base.User,f.Policy,f.Baseline.ScopeKey).Id);
        Assert.Equal(old.Version.Id,f.Store.FreezeRun(f.Base.User,f.Policy,f.Baseline.ScopeKey,oldRun).Version.Id);
    }
}
