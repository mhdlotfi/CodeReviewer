using System.Net;
using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticOrchestratorTests
{
    [SqlServerFact]
    public void BoundedPathWindowDeclaresUnseenPathsAndNeverChangesRequiredCoverage()
    {
        using var fixture=new Fixture(fileCount:38);
        using var json=JsonDocument.Parse(PlannerPrompt.Build(fixture.Turn(),3,1));
        var seed=json.RootElement.GetProperty("Seed");
        Assert.Equal(38,seed.GetProperty("TotalPaths").GetInt32());Assert.Equal(35,seed.GetProperty("OmittedPaths").GetInt32());
        Assert.Equal("Partial",json.RootElement.GetProperty("ContextCoverage").GetString());
        Assert.Equal(38,fixture.Store.Read(fixture.User,fixture.Policy,fixture.Run).State.Seed.ChangedPaths.Count);
        var report=ReviewAggregation.Build(fixture.Turn().State,_=>throw new UnauthorizedAccessException(),false);
        Assert.Equal(76,report.Coverage.Count);Assert.All(report.Coverage,c=>Assert.NotEqual(CoverageState.Complete,c.Coverage));
    }
    [SqlServerFact]
    public async Task ReplanFitsByExplicitlyReferencingLargeChildResultWithoutDeletingIt()
    {
        using var fixture=new Fixture(observedInput:3300,declaredContext:null,observedOutput:1024);
        var action=fixture.Action();fixture.Reply(fixture.Plan(action));
        await fixture.Orchestrator().AdvanceAsync(fixture.User,fixture.Policy,fixture.Run,fixture.Model,fixture.Profile,default);
        var result=fixture.Result(action.Id) with{Unknowns=Enumerable.Range(0,16).Select(i=>$"Unknown{i}:"+new string('x',270)).ToArray()};
        fixture.Store.RecordResult(fixture.User,fixture.Policy,fixture.Run,result);
        fixture.Reply(fixture.Plan(new PlanAction(Guid.NewGuid(),AgentActionKind.NeedKnowledge,"نیاز به مرجع",null,null,[],[],new(),"توقف","ابهام باقی است")));
        await fixture.Orchestrator().AdvanceAsync(fixture.User,fixture.Policy,fixture.Run,fixture.Model,fixture.Profile,default);
        Assert.Equal(2,fixture.Provider.RequestBodies.Count);
        using var request=JsonDocument.Parse(fixture.Provider.RequestBodies.Last());
        using var packed=JsonDocument.Parse(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
        var input=packed.RootElement.GetProperty("Input");
        Assert.Equal("Partial",input.GetProperty("Coverage").GetString());
        Assert.Contains(action.Id,input.GetProperty("OmittedTaskIds").EnumerateArray().Select(v=>v.GetGuid()));
        Assert.Equal(16,fixture.Store.Read(fixture.User,fixture.Policy,fixture.Run).State.Tasks.Single().Result!.Unknowns.Count);
    }
    [SqlServerFact]
    public async Task LongDirectoryPrefixesFitReducedEnvelopeWithoutLosingAnyRequiredPath()
    {
        var paths=Enumerable.Range(1,38).Select(i=>$"src/Backend/01. Core/Example.Backend.ApplicationService/Dashboards/Commands/Change{i}/Change{i}Validator.cs").ToArray();
        using var fixture=new Fixture(fileCount:38,changedPaths:paths,observedInput:8335,declaredContext:null,observedOutput:1024);
        var load=new EndpointLoadStore(fixture.Sql.Configuration);
        load.Observe(ModelCapabilityStore.Identity(fixture.Model),Guid.NewGuid(),null,1,8335,100000,120);
        load.Observe(ModelCapabilityStore.Identity(fixture.Model),Guid.NewGuid(),null,1,8335,100000,120);
        var limit=load.Read(ModelCapabilityStore.Identity(fixture.Model),1,8335);
        Assert.Equal(5334,limit.InputTokens);
        var action=fixture.Action();fixture.Reply(fixture.Plan(action));
        var result=await fixture.Orchestrator().AdvanceAsync(fixture.User,fixture.Policy,fixture.Run,fixture.Model,fixture.Profile,default);
        Assert.Equal("TasksScheduled",result.Status);Assert.Single(fixture.Provider.RequestBodies);
        using var request=JsonDocument.Parse(fixture.Provider.RequestBodies.Single());
        var prompt=request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        using var packed=JsonDocument.Parse(prompt);
        var reconstructed=new List<string>();
        void Expand(JsonElement tree,string prefix)
        {
            foreach(var entry in tree.EnumerateObject())
                if(entry.Value.ValueKind==JsonValueKind.Null)reconstructed.Add(prefix+entry.Name);
                else Expand(entry.Value,prefix+entry.Name);
        }
        Expand(packed.RootElement.GetProperty("Seed").GetProperty("ChangedPathTree"),"");
        Assert.NotEmpty(reconstructed);Assert.All(reconstructed,p=>Assert.Contains(p,paths));
        Assert.Equal(paths.Length-reconstructed.Count,packed.RootElement.GetProperty("Seed").GetProperty("OmittedPaths").GetInt32());
        if(reconstructed.Count<paths.Length)Assert.Equal("Partial",packed.RootElement.GetProperty("ContextCoverage").GetString());
        reconstructed.Clear();using var full=JsonDocument.Parse(JsonSerializer.Serialize(PlannerPrompt.PathTree(paths)));
        Expand(full.RootElement,"");Assert.Equal(paths.Order(StringComparer.Ordinal),reconstructed.Order(StringComparer.Ordinal));
        Assert.Equal(38,fixture.Store.Read(fixture.User,fixture.Policy,fixture.Run).State.Seed.ChangedPaths.Count);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(prompt)<limit.InputTokens);
    }
    [SqlServerFact]
    public void ConfiguredLargerReviewKeepsEveryRequiredPathInCheckpointAndCoverage()
    {
        using var fixture=new Fixture(fileCount:38);
        var checkpoint=fixture.Store.Read(fixture.User,fixture.Policy,fixture.Run);
        Assert.Equal(38,checkpoint.State.Seed.ChangedPaths.Count);
        var report=ReviewAggregation.Build(checkpoint.State,_=>throw new InvalidOperationException("No evidence was submitted."),false);
        Assert.Equal(76,report.Coverage.Count);
        Assert.Equal(38,report.Coverage.Select(c=>c.Path).Distinct().Count());
        Assert.All(report.Coverage,c=>Assert.NotEqual(CoverageState.Complete,c.Coverage));
    }

    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private sealed class Fixture : IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();
        public ClaimsPrincipal User {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"reader"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public SqlDataStore Db {get;} public ConnectionCatalogStore Catalog {get;} public Guid Run {get;}
        public RepositoryPolicyResolver Resolver {get;} public RepositoryAccessStore Access {get;} public AuthorizedRetrievalPolicy Policy {get;}
        public ReviewStepStore Steps {get;} public OrchestratorSchedulerStore Store {get;} public ModelReviewPlanner Planner {get;}
        public ScriptedProviderFactory Provider {get;}=new();public AiConnection Model {get;} public ReviewProfile Profile {get;}=new(){MaxOutputTokens=4096,ModelRetryCount=0};
        private readonly IDisposable lease;private readonly bool native;
        public Fixture(bool native=false,bool plan=true,AgentBudget? budget=null,int fileCount=1,IReadOnlyList<string>? changedPaths=null,int observedInput=65536,int? declaredContext=80000,int observedOutput=4096)
        {
            this.native=native;
            Db=Sql.CreateStore();Catalog=new(Sql.Protection,Sql.Configuration,Db);
            var source=new SourceConnection{Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};Catalog.Upsert(source);
            Catalog.Upsert(new AiConnection{Name="scripted",Endpoint="https://example.invalid/v1",Model="scripted",ApiKey="fixture"});Model=Catalog.Snapshot().Models.Single();
            Access=new(Sql.Configuration);Access.SetGrant(User,source.Id,"repo",RepositoryAccessStore.Actor(User),true);Resolver=new(Access,Catalog);
            Policy=Resolver.Resolve(User,new(source.Id,"repo",Head),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test},[],Math.Max(20,fileCount),16000));
            Run=Db.StartReview(new(source.Id,"repo",1,"fixture",Head,"https://example.invalid","fixture"),"scripted",profile:Profile);
            var root=new ReviewLease(Run,Guid.NewGuid(),1);
            Sql.Execute("INSERT dbo.ReviewJobs(RunId,Payload,State,LeaseOwner,LeaseFence,LeaseExpiresUtc) VALUES(@run,'{}','Running',@owner,1,DATEADD(minute,10,SYSUTCDATETIME()))",("@run",Run),("@owner",root.Owner));
            lease=ReviewLeaseContext.Push(root);
            Store=new(Sql.Configuration,Sql.Protection,Resolver,new(Sql.Configuration,Sql.Protection,Resolver));Steps=new(Sql.Configuration,Sql.Protection);
            var paths=changedPaths ?? (fileCount==1?new[]{"File.cs"}:Enumerable.Range(1,fileCount).Select(i=>$"File{i}.cs").ToArray());
            Store.Initialize(User,Policy,Run,new("بررسی قرارداد تغییر",paths,["correctness","security"]),budget ?? new(),new(Enabled:true,Retrieval:true));
            var capabilities=new ModelCapabilityStore(Sql.Configuration);
            capabilities.Save(new(Guid.NewGuid(),ModelCapabilityStore.Identity(Model),CapabilityStatus.Supported,native?CapabilityStatus.Supported:CapabilityStatus.Unsupported,native?ModelProtocol.NativeTools:ModelProtocol.ValidatedPlan,
                declaredContext,observedInput,observedOutput,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1),ProbeState:ProbeState.Ready,Plan:plan?CapabilityStatus.Supported:CapabilityStatus.Unsupported));
            var budgets=new ModelBudgetStore(Sql.Configuration);
            var runtime=new CalibratedModelRuntime(new(capabilities,Catalog,Provider),capabilities,budgets,Db,Catalog,new EndpointLoadStore(Sql.Configuration));
            Planner=new(Steps,runtime,budgets,Catalog,Provider,Store,Db);
        }
        public ReviewOrchestrator Orchestrator()=>new(Store,Planner);
        public PlanAction Action(string goal="بررسی فایل تغییر یافته",IReadOnlyList<Guid>? deps=null)
            =>new(Guid.NewGuid(),AgentActionKind.CreateTask,goal,AgentRole.ContextScout,null,deps ?? [],[],new(),"پس از بررسی شاهد یا پایان بودجه","تحقیق اولیه لازم است");
        public ReviewPlan Plan(params PlanAction[] actions)=>new(Run,Policy.Scope,actions);
        public void Reply(ReviewPlan plan)
            =>ReplyText(PlannerProtocol.WritePlan(plan));
        public void ReplyText(string text,bool? nativeOverride=null)
        {
            var useNative=nativeOverride ?? native;
            object message=useNative?new{role="assistant",content=(string?)null,tool_calls=new[]{new{id="call_plan",type="function",function=new{name="submit_review_plan",arguments=JsonSerializer.Serialize(new{payload=text})}}}}:
                new{role="assistant",content=text};
            Provider.Add(HttpStatusCode.OK,JsonSerializer.Serialize(new{id="fixture",@object="chat.completion",created=1,model="scripted",choices=new[]{new{index=0,message,finish_reason=useNative?"tool_calls":"stop"}},usage=new{prompt_tokens=500,completion_tokens=200,total_tokens=700}}));
        }
        public CompactAgentResult Result(Guid task,string unknown="caller هنوز بررسی نشده")=>new(task,AgentTaskState.Succeeded,CoverageState.Partial,[],[],
            [new("File.cs","correctness",CoverageState.Partial,unknown)],[unknown],new(null,null,0,0));
        public PlannerTurn Turn()
        {
            var state=Store.Read(User,Policy,Run);var refs=Store.References(User,Policy,state.State);
            return new(Run,state.Revision,state.State,PlannerProtocol.Pack(Run,Policy.Scope,[],4096),refs,User,Policy,Model,Profile);
        }
        public void Dispose(){lease.Dispose();Sql.Dispose();}
    }

    [SqlServerFact]
    public void CancellationRevokesDispatchButLetsTheCurrentOwnerPersistAnHonestTerminalReport()
    {
        using var f=new Fixture();var action=f.Action();f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(action));
        f.Sql.Execute("UPDATE dbo.ReviewJobs SET CancelRequested=1 WHERE RunId=@run",("@run",f.Run));
        Assert.Throws<ReviewLeaseLostException>(()=>f.Store.Guard(f.User,f.Policy,f.Run));
        var stopped=f.Store.Stop(f.User,f.Policy,f.Run,"Cancelled");
        Assert.Equal(AgentTaskState.Cancelled,Assert.Single(stopped.State.Tasks).State);
        var report=ReviewAggregation.Build(stopped.State,_=>throw new UnauthorizedAccessException(),false);
        f.Store.Finish(f.User,f.Policy,f.Run,stopped.Revision,report);Assert.Equal("Cancelled",report.Status);
        Assert.False(report.PublicationAuthorized);Assert.Empty(f.Provider.RequestBodies);
        f.Sql.Execute("UPDATE dbo.ReviewJobs SET LeaseFence=LeaseFence+1 WHERE RunId=@run",("@run",f.Run));
        Assert.Throws<ReviewLeaseLostException>(()=>f.Store.Stop(f.User,f.Policy,f.Run,"Cancelled"));
    }

    [SqlServerFact]
    public async Task SecondInvestigationUsesChildResultAndTheSecondModelResponse()
    {
        foreach(var goal in new[]{"بررسی caller خارجی","بررسی تست امنیتی caller"})
        {
            using var f=new Fixture();var first=f.Action();f.Reply(f.Plan(first));
            var start=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
            Assert.Equal("TasksScheduled",start.Status);Assert.Equal(first.Id,Assert.Single(start.Tasks).Action.Id);
            Assert.Equal(AgentTaskState.Ready,start.Tasks[0].State);
            var waiting=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
            Assert.Equal("WaitingForChildren",waiting.Status);Assert.Single(f.Provider.RequestBodies);
            f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(first.Id));
            var follow=f.Action(goal,[first.Id]) with{Role=AgentRole.DomainReviewer,Domain=goal.Contains("امنیتی")?"security":"correctness"};
            f.Reply(f.Plan(follow));
            var next=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
            Assert.Equal(goal,next.Tasks.Last().Action.Goal);Assert.Equal(follow.Id,next.Tasks.Last().Action.Id);
            Assert.Equal(AgentTaskState.Ready,next.Tasks.Last().State);Assert.Equal(2,f.Provider.RequestBodies.Count);
            Assert.Contains("caller",f.Provider.RequestBodies[1]);Assert.Contains(first.Id.ToString(),f.Provider.RequestBodies[1]);
            Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts"));
            Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE Role='Orchestrator'"));
            Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE Role<>'Orchestrator'"));
            Assert.Equal(1400,f.Sql.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts WHERE RunId=@run",("@run",f.Run)));
            Assert.DoesNotContain(goal,f.Provider.RequestBodies[1]); // scheduler goal از پاسخ می‌آید، نه prompt/fan-out
        }
    }

    [SqlServerFact]
    public async Task NativePlannerReplansFromAChildEvenWithoutJsonPlanCapability()
    {
        using var f=new Fixture(native:true,plan:false);var first=f.Action();f.Reply(f.Plan(first));
        await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(first.Id));
        var next=f.Action("تحقیق تازه در caller",[first.Id]);f.Reply(f.Plan(next));
        var result=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal(next.Id,result.Tasks.Last().Action.Id);Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE Protocol='NativeTools'"));
        Assert.All(f.Provider.RequestBodies,b=>Assert.Contains("submit_review_plan",b));
    }

    [SqlServerFact]
    public async Task UnsupportedPlannerSignalsLegacyBeforeAnyModelRequest()
    {
        using var f=new Fixture(plan:false);
        await Assert.ThrowsAsync<PlannerProtocolUnavailableException>(()=>f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default));
        Assert.Empty(f.Provider.RequestBodies);Assert.Empty(f.Store.Read(f.User,f.Policy,f.Run).State.Tasks);
    }

    [SqlServerFact]
    public async Task CrashAfterAcceptedModelCheckpointSchedulesOnceWithoutAnotherRequest()
    {
        using var f=new Fixture();var action=f.Action();f.Reply(f.Plan(action));
        var plan=await f.Planner.DecideAsync(f.Turn(),default);Assert.Single(f.Provider.RequestBodies);
        Assert.Empty(f.Store.Read(f.User,f.Policy,f.Run).State.Tasks);
        var next=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal(action.Id,Assert.Single(next.Tasks).Action.Id);Assert.Single(f.Provider.RequestBodies);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE Role='ContextScout'"));
        Assert.Throws<InvalidOperationException>(()=>f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,plan));
    }

    [SqlServerFact]
    public async Task NativeSchemaThatCannotFitFallsBackBeforeSendingAndPreservesTheObservedLimit()
    {
        var paths=Enumerable.Range(1,38).Select(i=>$"src/Backend/01. Core/Example.Backend.ApplicationService/Commands/Change{i}/Change{i}Validator.cs").ToArray();
        using var f=new Fixture(native:true,fileCount:38,changedPaths:paths,observedInput:2400,declaredContext:null,observedOutput:1024);
        var action=f.Action();f.ReplyText(PlannerProtocol.WritePlan(f.Plan(action)),nativeOverride:false);
        var result=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal("TasksScheduled",result.Status);Assert.Single(f.Provider.RequestBodies);
        using var request=JsonDocument.Parse(f.Provider.RequestBodies.Single());
        Assert.False(request.RootElement.TryGetProperty("tools",out _));
        Assert.Contains(f.Db.ReadReviewLog(f.Run)!.Events,e=>e.Message.Contains("طرح ابزار بومی در سقف ورودی جا نشد"));
    }

    [SqlServerFact]
    public async Task InvalidNativePlanUsesOneBoundedJsonRepairAndKeepsScopeValidation()
    {
        using var f=new Fixture(native:true);var action=f.Action();
        var valid=PlannerProtocol.WritePlan(f.Plan(action));
        f.ReplyText(valid.Replace("\"Kind\":\"CreateTask\"","\"Kind\":\"secret-canary\""));
        f.ReplyText(valid,nativeOverride:false);
        var result=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal("TasksScheduled",result.Status);Assert.Equal(action.Id,Assert.Single(result.Tasks).Action.Id);
        Assert.Equal(2,f.Provider.RequestBodies.Count);
        using var request=JsonDocument.Parse(f.Provider.RequestBodies.Last());
        Assert.False(request.RootElement.TryGetProperty("tools",out _));
        var system=request.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("Payload.Actions[0].Kind",system);Assert.Contains("Required Payload fields: RunId,Scope,Actions",system);
        var events=f.Db.ReadReviewLog(f.Run)!.Events;
        Assert.Contains(events,e=>e.Message.Contains("قالب پاسخ برنامه‌ریز: InvalidJsonSchema در $.Payload.Actions[0].Kind"));
        Assert.DoesNotContain(events,e=>e.Message.Contains("secret-canary"));
    }

    [SqlServerFact]
    public async Task InvalidModelReferencesGetOneRepairAndNeverCreateAChild()
    {
        using var f=new Fixture();var action=f.Action() with{Dependencies=[Guid.NewGuid()]};f.Reply(f.Plan(action));f.Reply(f.Plan(action));
        var end=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal("Incomplete",end.Status);Assert.Equal(2,f.Provider.RequestBodies.Count);
        Assert.Contains("PlannerFailure:InvalidSchema",f.Store.Read(f.User,f.Policy,f.Run).State.Report!.Limitations);
        foreach(var body in f.Provider.RequestBodies)
        {
            using var request=JsonDocument.Parse(body);var messages=request.RootElement.GetProperty("messages").EnumerateArray().ToArray();
            Assert.Equal(2,messages.Length);Assert.Equal("system",messages[0].GetProperty("role").GetString());Assert.Equal("user",messages[1].GetProperty("role").GetString());
        }
        Assert.Empty(f.Store.Read(f.User,f.Policy,f.Run).State.Tasks);
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE Role<>'Orchestrator'"));
        Assert.Equal("Incomplete",(await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default)).Status);
        Assert.Equal(2,f.Provider.RequestBodies.Count);
    }

    [SqlServerFact]
    public async Task TruncatedPlanHasOneCompactRecoveryWithinTheSameRunBudget()
    {
        using var f=new Fixture();f.Provider.Add(HttpStatusCode.OK,"""
            {"id":"fixture","object":"chat.completion","created":1,"model":"scripted","choices":[{"index":0,"message":{"role":"assistant","content":"{"},"finish_reason":"length"}],"usage":{"prompt_tokens":500,"completion_tokens":4096}}
            """);
        var action=f.Action();f.Reply(f.Plan(action));
        var next=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal(action.Id,Assert.Single(next.Tasks).Action.Id);Assert.Equal(2,f.Provider.RequestBodies.Count);
        Assert.Contains("Actions:[one action]",f.Provider.RequestBodies[1]);
        Assert.True(f.Provider.RequestBodies[1].Length<f.Provider.RequestBodies[0].Length);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE ErrorKind='TruncatedOutput'"));
        Assert.Equal(4096,f.Sql.Scalar("SELECT OutputTokens FROM dbo.ModelAttempts WHERE ErrorKind='TruncatedOutput'"));
        Assert.Equal(2,f.Sql.Scalar("SELECT Requests FROM dbo.ModelBudgetAccounts WHERE RunId=@run",("@run",f.Run)));
    }

    [SqlServerFact]
    public void SchedulerRejectsScopeDomainBudgetAndKeepsTransactionAtomic()
    {
        using var f=new Fixture();var a=f.Action();
        Assert.Throws<ArgumentException>(()=>f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(a) with{Scope=f.Policy.Scope with{RepositoryId="other"}}));
        Assert.Throws<ArgumentException>(()=>f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(a with{Role=AgentRole.DomainReviewer,Domain="business"})));
        Assert.Throws<ArgumentException>(()=>f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(a with{Budget=new(MaxTokens:200000)})));
        f.Sql.Execute("CREATE TRIGGER dbo.FailScheduledTask ON dbo.AgentTasks AFTER INSERT AS IF EXISTS(SELECT 1 FROM inserted WHERE Role<>'Orchestrator') THROW 51902,N'fixture insert failure',1;");
        Assert.Throws<Microsoft.Data.SqlClient.SqlException>(()=>f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(a)));
        Assert.Equal(0,f.Store.Read(f.User,f.Policy,f.Run).Revision);Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks"));
    }

    [SqlServerFact]
    public void RevokeCancellationAndLeaseLossPreventFurtherPlanning()
    {
        using var f=new Fixture();f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,"repo",RepositoryAccessStore.Actor(f.User),false);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Read(f.User,f.Policy,f.Run));
        f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,"repo",RepositoryAccessStore.Actor(f.User),true);
        var refreshed=f.Resolver.Resolve(f.User,f.Policy.Scope,f.Policy.Policy);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Read(f.User,refreshed,f.Run)); // frozen grant revision
        f.Sql.Execute("UPDATE dbo.ReviewJobs SET LeaseFence=2");
        Assert.Throws<ReviewLeaseLostException>(()=>f.Store.Guard(f.User,refreshed,f.Run));
        Assert.Empty(f.Provider.RequestBodies);
    }

    [SqlServerFact]
    public async Task GrantRevokedDuringModelResponseCannotCheckpointOrScheduleIt()
    {
        using var f=new Fixture();f.Reply(f.Plan(f.Action()));
        f.Provider.BeforeResponse=()=>f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,"repo",RepositoryAccessStore.Actor(f.User),false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE Role<>'Orchestrator'"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps WHERE AcceptedOutput IS NOT NULL"));
    }

    [SqlServerFact]
    public async Task CancellationDuringModelResponseRejectsTheLatePlan()
    {
        using var f=new Fixture();using var cancellation=new CancellationTokenSource();f.Reply(f.Plan(f.Action()));
        f.Provider.BeforeResponse=()=>cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,cancellation.Token));
        Assert.Empty(f.Store.Read(f.User,f.Policy,f.Run).State.Tasks);
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps WHERE AcceptedOutput IS NOT NULL"));
    }

    [SqlServerFact]
    public async Task ResultsAreImmutableDependenciesReleaseAndCompleteIsOnlyAProposal()
    {
        using var f=new Fixture();var a=f.Action();var b=f.Action("بررسی قرارداد بعدی",[a.Id]);f.Reply(f.Plan(a,b));
        var next=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal(AgentTaskState.Pending,next.Tasks.Last().State);
        Assert.Throws<ArgumentException>(()=>f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(b.Id)));
        var first=f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(a.Id));
        Assert.Equal(AgentTaskState.Ready,first.State.Tasks.Last().State);
        Assert.Equal(first.Revision,f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(a.Id)).Revision);
        Assert.Throws<ArgumentException>(()=>f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(a.Id,"تغییر قضاوت بدون مجوز")));
        f.Store.RecordResult(f.User,f.Policy,f.Run,f.Result(b.Id));
        f.Reply(f.Plan(f.Action() with{Kind=AgentActionKind.Complete,Role=null}));
        var end=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal("Incomplete",end.Status);
        Assert.NotNull(f.Store.Read(f.User,f.Policy,f.Run).State.Report);
        Assert.Equal("Running",f.Db.History(id:f.Run).Single().Status);
        Assert.Equal(2,f.Provider.RequestBodies.Count);
        var repeated=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.False(repeated.PlannerInvoked);Assert.Equal(2,f.Provider.RequestBodies.Count);
        f.Db.FinishReview(f.Run,"Incomplete",0,[]);f.Sql.Execute("UPDATE dbo.ReviewJobs SET State='Completed' WHERE RunId=@run",("@run",f.Run));
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.OrchestratorSessions"));
    }

    [SqlServerFact]
    public async Task PlannerLoopStopsWithoutAnotherRepairAndKeepsTheAcceptedChild()
    {
        using var f=new Fixture();var first=f.Action();f.Reply(f.Plan(first));
        await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        var child=f.Result(first.Id);f.Store.RecordResult(f.User,f.Policy,f.Run,child);
        f.Reply(f.Plan(first with{Id=Guid.NewGuid()}));
        var end=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal("Incomplete",end.Status);Assert.Equal(PlannerProtocol.WriteResult(child),PlannerProtocol.WriteResult(Assert.Single(end.Tasks).Result!));
        Assert.Contains("NoveltyExhausted",f.Store.Read(f.User,f.Policy,f.Run).State.Report!.Limitations);
        await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal(2,f.Provider.RequestBodies.Count);
    }

    [SqlServerFact]
    public void ChildDepthAndParentRequestAndToolBudgetsAreSharedDurably()
    {
        using var f=new Fixture();var limit=new AgentBudget(MaxRequests:1,MaxToolCalls:1,MaxTokens:2000);
        var parent=f.Action() with{Budget=limit};f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(parent));
        var child=f.Action("بررسی caller فرزند") with{Budget=limit};f.Store.RequestChild(f.User,f.Policy,f.Run,parent.Id,child);
        var nested=f.Action("بررسی تست فرزند") with{Budget=limit};f.Store.RequestChild(f.User,f.Policy,f.Run,child.Id,nested);
        Assert.Throws<InvestigationLimitException>(()=>f.Store.RequestChild(f.User,f.Policy,f.Run,nested.Id,f.Action("تحقیق بیش از عمق") with{Budget=limit}));
        var cap=new ModelCapabilitySnapshot(Guid.NewGuid(),ModelCapabilityStore.Identity(f.Model),CapabilityStatus.Supported,CapabilityStatus.Unsupported,ModelProtocol.ValidatedPlan,8000,6000,1000,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1));
        var binding=new SpecialistBinding(cap,limit,"fixture");
        var childLease=f.Steps.BeginScheduled(f.Run,child.Id,"tool","fixture",binding);
        InvestigationSafety.ReserveTool(f.Sql.Configuration,f.Run,childLease,ReviewStepStore.Hash("fixture"));
        var parentLease=f.Steps.BeginScheduled(f.Run,parent.Id,"tool","fixture",binding);
        Assert.Throws<ModelRequestFailure>(()=>InvestigationSafety.ReserveTool(f.Sql.Configuration,f.Run,parentLease,ReviewStepStore.Hash("other")));
        var budgets=new ModelBudgetStore(f.Sql.Configuration);var request=new RequestBudget(100,100,0,0,8000,10);
        var reserved=budgets.Reserve(f.Run,child.Id,cap.Identity,request,new(),limit)!;budgets.Settle(reserved,100,100);
        Assert.Throws<ModelRequestFailure>(()=>budgets.Reserve(f.Run,parent.Id,cap.Identity,request,new(),limit));
        Assert.Equal(1,f.Sql.Scalar("SELECT SUM(ToolCalls) FROM dbo.AgentSteps"));
        Assert.Equal(1,f.Sql.Scalar("SELECT SUM(Requests) FROM dbo.ModelTaskBudgets"));
    }

    [SqlServerFact]
    public async Task ConcurrentChildrenCannotSpendTheParentsLastToolOrRequestTwice()
    {
        using var f=new Fixture();var limit=new AgentBudget(MaxRequests:1,MaxToolCalls:1,MaxTokens:2000);
        var parent=f.Action() with{Budget=limit};f.Store.AcceptPlan(f.User,f.Policy,f.Run,0,f.Plan(parent));
        var children=new[]{f.Action("تحقیق caller اول") with{Budget=limit},f.Action("تحقیق caller دوم") with{Budget=limit}};
        foreach(var child in children)f.Store.RequestChild(f.User,f.Policy,f.Run,parent.Id,child);
        var cap=new ModelCapabilitySnapshot(Guid.NewGuid(),ModelCapabilityStore.Identity(f.Model),CapabilityStatus.Supported,CapabilityStatus.Unsupported,ModelProtocol.ValidatedPlan,8000,6000,1000,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1));
        var leases=children.Select(child=>f.Steps.BeginScheduled(f.Run,child.Id,"tool","fixture",new(cap,limit,"fixture"))).ToArray();
        var toolWins=await Task.WhenAll(leases.Select(l=>Task.Run(()=>{try{InvestigationSafety.ReserveTool(f.Sql.Configuration,f.Run,l,ReviewStepStore.Hash(l.TaskId.ToString()));return true;}catch(ModelRequestFailure e) when(e.Kind==ModelErrorKind.BudgetExceeded){return false;}})));
        Assert.Single(toolWins,x=>x);Assert.Equal(1,f.Sql.Scalar("SELECT SUM(ToolCalls) FROM dbo.AgentSteps"));
        var requestWins=await Task.WhenAll(children.Select(child=>Task.Run(()=>{try{return new ModelBudgetStore(f.Sql.Configuration).Reserve(f.Run,child.Id,cap.Identity,new(100,100,0,0,8000,10),new(),limit) is not null;}catch(ModelRequestFailure e) when(e.Kind==ModelErrorKind.BudgetExceeded){return false;}})));
        Assert.Single(requestWins,x=>x);Assert.Equal(1,f.Sql.Scalar("SELECT SUM(Requests) FROM dbo.ModelTaskBudgets"));
    }
    [SqlServerFact]
    public async Task ExpiredInvestigationStopsBeforeDispatchAndKeepsItsHistory()
    {
        using var f=new Fixture();f.Sql.Execute("UPDATE dbo.ReviewRuns SET StartedUtc=DATEADD(hour,-1,SYSUTCDATETIME()) WHERE Id=@run",("@run",f.Run));
        var end=await f.Orchestrator().AdvanceAsync(f.User,f.Policy,f.Run,f.Model,f.Profile,default);
        Assert.Equal("TimedOut",end.Status);Assert.Empty(f.Provider.RequestBodies);Assert.NotNull(f.Store.Read(f.User,f.Policy,f.Run).State.Report);
    }
}
