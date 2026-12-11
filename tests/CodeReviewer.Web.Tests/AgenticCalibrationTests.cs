using System.Net;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticCalibrationTests
{
    [SqlServerFact]
    public async Task ConfiguredOutputProbeStaysWithinServerBudgetAndDoesNotPromoteTruncatedOutput()
    {
        foreach(var (output,ceiling) in new[]{(4096,12000),(8192,20000)})
        foreach(var truncated in new[]{false,true})
        {
            using var fixture=new AgenticSqlDatabase();var db=fixture.CreateStore();var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
            var model=Model();catalog.Upsert(model);model=catalog.Snapshot().Models.Single();var factory=new ScriptedProviderFactory();
            factory.Add(HttpStatusCode.OK,Reply());factory.Add(HttpStatusCode.OK,Reply("{\"ok\":true,\"message\":\"connected\"}"));
            factory.Add(HttpStatusCode.BadRequest,"{\"error\":{\"code\":\"unsupported_parameter\"}}");
            factory.Add(HttpStatusCode.OK,Reply("{\"Action\":\"Complete\"}"));
            factory.Add(HttpStatusCode.OK,Reply(truncated?"":"OK",truncated?"length":"stop"));
            var settings=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Calibration:ObservedOutputProbeTokens",output.ToString()},{"Calibration:MaxProbeTokens",ceiling.ToString()}}).Build();
            var result=await new ModelCapabilityProfiler(new(fixture.Configuration),catalog,factory,configuration:settings)
                .ProfileAsync(ModelCapabilityStore.Identity(model),new(),default);
            Assert.Equal(5,result.ProbeRequests);Assert.InRange(result.ProbeReservedTokens,1,ceiling);
            using var last=JsonDocument.Parse(factory.RequestBodies.Last());Assert.Equal(output,last.RootElement.GetProperty("max_tokens").GetInt32());
            Assert.Equal(truncated?128:output,result.ObservedOutputTokens);
            if(!truncated)Assert.True(result.ObservedInputTokens>4000);
        }
    }
    private static AiConnection Model(string endpoint="https://example.invalid/v1") => new() {Name="synthetic",Endpoint=endpoint,Model="synthetic",ApiKey="secret-canary",CredentialRevision="revision-1"};
    private static ModelCapabilitySnapshot Capability(AiConnection model,int input=8192,int output=1024) => new(Guid.NewGuid(),ModelCapabilityStore.Identity(model),
        CapabilityStatus.Supported,CapabilityStatus.Unsupported,ModelProtocol.ValidatedPlan,null,input,output,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(1),
        ProbeState:ProbeState.Ready,Plan:CapabilityStatus.Supported);
    private static string Reply(string content="OK",string finish="stop",bool usage=false) => JsonSerializer.Serialize(new {
        id="fixture",@object="chat.completion",created=1,model="synthetic",choices=new[]{new {index=0,message=new {role="assistant",content},finish_reason=finish}},
        usage=usage ? new {prompt_tokens=5,completion_tokens=3,total_tokens=8} : null});
    private static void AddProbes(ScriptedProviderFactory factory,bool dialectRejection=false)
    {
        if(dialectRejection) factory.Add(HttpStatusCode.BadRequest,"{\"error\":{\"code\":\"unsupported_parameter\",\"message\":\"secret-canary\"}}");
        factory.Add(HttpStatusCode.OK,Reply());
        factory.Add(HttpStatusCode.OK,Reply("{\"ok\":true,\"message\":\"connected\"}"));
        factory.Add(HttpStatusCode.BadRequest,"{\"error\":{\"code\":\"unsupported_parameter\"}}");
        factory.Add(HttpStatusCode.OK,Reply("{\"Action\":\"Complete\"}"));
        factory.Add(HttpStatusCode.OK,Reply());
    }

    [SqlServerFact]
    public async Task TruncatedReasoningProbeRaisesOutputWithinSameBoundedBudget()
    {
        using var fixture=new AgenticSqlDatabase();var db=fixture.CreateStore();var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model();catalog.Upsert(model);model=catalog.Snapshot().Models.Single();var factory=new ScriptedProviderFactory();
        factory.Add(HttpStatusCode.OK,Reply("",finish:"length"));AddProbes(factory);
        var result=await new ModelCapabilityProfiler(new(fixture.Configuration),catalog,factory).ProfileAsync(ModelCapabilityStore.Identity(model),new(),default);
        Assert.Equal(ProbeState.Ready,result.ProbeState);Assert.Equal(6,result.ProbeRequests);Assert.True(result.ProbeReservedTokens<=12000);
        using var first=JsonDocument.Parse(factory.RequestBodies[0]);using var second=JsonDocument.Parse(factory.RequestBodies[1]);
        Assert.Equal(128,first.RootElement.GetProperty("max_tokens").GetInt32());Assert.Equal(1024,second.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.True(result.ObservedInputTokens>256);Assert.Equal(1024,result.ObservedOutputTokens);
    }
    [SqlServerFact]
    public async Task CapabilityRoundTripExpiryRevisionAndExplicitInvalidation()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var clock=new ManualAgenticTimeProvider();
        var capabilities=new ModelCapabilityStore(fixture.Configuration,clock); var model=Model();
        var snapshot=Capability(model) with {TestedUtc=clock.GetUtcNow(),ExpiresUtc=clock.GetUtcNow().AddHours(24)};
        capabilities.Save(snapshot); Assert.Equal(snapshot,capabilities.Read(snapshot.Identity));
        Assert.Null(capabilities.Read(snapshot.Identity with {Model="changed"}));
        Assert.Null(capabilities.Read(snapshot.Identity with {CredentialRevision="rotated"}));
        Assert.Null(capabilities.Read(snapshot.Identity with {AdapterRevision="v2"}));
        Assert.Null(capabilities.Read(snapshot.Identity with {Endpoint="https://other.invalid/v1/"}));
        await clock.DelayAsync(TimeSpan.FromDays(1),CancellationToken.None); Assert.Null(capabilities.Read(snapshot.Identity));
        snapshot=snapshot with {Id=Guid.NewGuid(),TestedUtc=clock.GetUtcNow(),ExpiresUtc=clock.GetUtcNow().AddDays(1)};
        capabilities.Save(snapshot); capabilities.Invalidate(snapshot.Identity); Assert.Null(capabilities.Read(snapshot.Identity));
        Assert.Equal(2,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelCapabilitySnapshots"));
        Assert.Equal(0,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelCapabilitySnapshots WHERE Snapshot LIKE '%secret-canary%'"));
    }
    [SqlServerFact]
    public void CatalogCredentialRevisionIsPersistedAndChangesOnlyWhenSecretChanges()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); var first=catalog.Snapshot().Models.Single();
        model.ApiKey=""; model.Name="renamed"; catalog.Upsert(model);
        Assert.Equal(first.CredentialRevision,catalog.Snapshot().Models.Single().CredentialRevision);
        model.ApiKey="new-secret"; catalog.Upsert(model);
        Assert.NotEqual(first.CredentialRevision,catalog.Snapshot().Models.Single().CredentialRevision);
        db.Initialize(); Assert.Equal("new-secret",db.ReadCatalog().Models.Single().ApiKey);
    }
    [SqlServerFact]
    public async Task AutomaticProbeIsBoundedSyntheticAndSelectsVerifiedDialect()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single();
        var factory=new ScriptedProviderFactory(); AddProbes(factory,true);
        var capabilities=new ModelCapabilityStore(fixture.Configuration);
        var profiler=new ModelCapabilityProfiler(capabilities,catalog,factory);
        var snapshot=await profiler.ProfileAsync(ModelCapabilityStore.Identity(model),new(),CancellationToken.None);
        Assert.Equal(ProbeState.Ready,snapshot.ProbeState); Assert.Equal(TokenParameter.MaxCompletionTokens,snapshot.TokenParameter);
        Assert.Equal(CapabilityStatus.Supported,snapshot.Schema); Assert.Equal(CapabilityStatus.Unsupported,snapshot.Tools);
        Assert.Equal(ModelProtocol.ValidatedPlan,snapshot.Protocol); Assert.Equal(6,snapshot.ProbeRequests);
        Assert.InRange(snapshot.ProbeReservedTokens,1,12000); Assert.True(snapshot.ObservedInputTokens>=8192);
        Assert.Equal(1024,snapshot.ObservedOutputTokens); Assert.Null(snapshot.DeclaredContextTokens);
        foreach(var body in factory.RequestBodies) { Assert.DoesNotContain("secret-canary",body); Assert.DoesNotContain("DIFF:",body); }
        using var first=JsonDocument.Parse(factory.RequestBodies[0]); Assert.True(first.RootElement.TryGetProperty("max_tokens",out _));
        using var second=JsonDocument.Parse(factory.RequestBodies[1]); Assert.True(second.RootElement.TryGetProperty("max_completion_tokens",out _));
        var again=await profiler.ProfileAsync(snapshot.Identity,new(),CancellationToken.None); Assert.Equal(snapshot,again); Assert.Equal(6,factory.RequestBodies.Count);
        model.Enabled=false; catalog.Upsert(model);
        await Assert.ThrowsAsync<ModelRequestFailure>(()=>profiler.ProfileAsync(snapshot.Identity,new(),CancellationToken.None));
    }
    [SqlServerFact]
    public async Task OutageIsUnavailableAndDoesNotTryAnotherTokenDialect()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single(); var factory=new ScriptedProviderFactory();
        factory.Add(HttpStatusCode.ServiceUnavailable,"{\"error\":{\"message\":\"secret-canary\"}}");
        var profiler=new ModelCapabilityProfiler(new(fixture.Configuration),catalog,factory);
        var snapshot=await profiler.ProfileAsync(ModelCapabilityStore.Identity(model),new(),CancellationToken.None);
        Assert.Equal(ProbeState.Unavailable,snapshot.ProbeState); Assert.Equal(CapabilityStatus.Unknown,snapshot.Schema); Assert.Single(factory.RequestBodies);
    }
    [SqlServerFact]
    public async Task OverallProbeTimeoutIsUnavailableAndCancellationDoesNotSaveFakeSupport()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single(); var capabilities=new ModelCapabilityStore(fixture.Configuration);
        var profiler=new ModelCapabilityProfiler(capabilities,catalog,new HangingFactory());
        var snapshot=await profiler.ProfileAsync(ModelCapabilityStore.Identity(model),new(TimeoutSeconds:1),CancellationToken.None);
        Assert.Equal(ProbeState.Unavailable,snapshot.ProbeState); Assert.Equal(1,snapshot.ProbeRequests);
        capabilities.Invalidate(snapshot.Identity); using var cancel=new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>profiler.ProfileAsync(snapshot.Identity,new(),cancel.Token));
        Assert.Null(capabilities.Read(snapshot.Identity));
    }
    [SqlServerFact]
    public async Task ConcurrentProfilersShareOneBoundedProbeAndNativeToolsAreObserved()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single(); var factory=new ScriptedProviderFactory();
        factory.Add(HttpStatusCode.OK,Reply()); factory.Add(HttpStatusCode.OK,Reply("{\"ok\":true,\"message\":\"connected\"}"));
        factory.Add(HttpStatusCode.OK,"""
            {"id":"fixture","object":"chat.completion","created":1,"model":"synthetic","choices":[{"index":0,"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_fixture","type":"function","function":{"name":"probe_echo","arguments":"{\"marker\":\"synthetic\"}"}}]},"finish_reason":"tool_calls"}]}
            """);
        factory.Add(HttpStatusCode.OK,Reply("{\"Action\":\"Complete\"}")); factory.Add(HttpStatusCode.OK,Reply());
        var profiler=new ModelCapabilityProfiler(new(fixture.Configuration),catalog,factory);
        var identity=ModelCapabilityStore.Identity(model);
        var results=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>profiler.ProfileAsync(identity,new(),CancellationToken.None)));
        Assert.Equal(results[0],results[1]); Assert.Equal(5,factory.RequestBodies.Count);
        Assert.Equal(CapabilityStatus.Supported,results[0].Tools); Assert.Equal(ModelProtocol.NativeTools,results[0].Protocol);
    }

    [Fact]
    public void AllPromptPartsCountAndUnknownUsageRetainsFullReservation()
    {
        var model=Model(); var capability=Capability(model,1000,200) with {DeclaredContextTokens=1350};
        var parts=new ModelInputParts("sys","متن",Schema:"schema",Tools:"tools",History:"history",Evidence:"evidence");
        var basic=ModelTokenAccounting.Allocate(parts,capability,200);
        Assert.True(basic.InputTokens>64+3+3); Assert.Equal(basic.ReservedTokens,ModelTokenAccounting.Charged(basic,1,null));
        Assert.Equal(15,ModelTokenAccounting.Charged(basic,10,5));
        Assert.Throws<ModelRepackRequiredException>(()=>ModelTokenAccounting.Allocate(parts with {Schema=new string('x',1000)},capability,200));
        Assert.Throws<ModelRepackRequiredException>(()=>ModelTokenAccounting.Allocate(parts,capability with {DeclaredContextTokens=100},200));
        var separate=ModelTokenAccounting.Allocate(parts,capability with {SeparateReasoning=true},200,50);
        Assert.Equal(50,separate.SeparateReasoningTokens);
        Assert.Equal(0,ModelTokenAccounting.Allocate(parts,capability,200,50).SeparateReasoningTokens);
        Assert.Throws<ModelRequestFailure>(()=>ModelTokenAccounting.Allocate(parts,capability,200,201));
    }
    [Fact]
    public void BoundarySweepNeverAllocatesAboveAnyModelLimit()
    {
        foreach(var inputLimit in new[]{128,512,2048}) foreach(var outputLimit in new[]{64,128,256})
        foreach(var bytes in Enumerable.Range(0,inputLimit+20).Where(n=>n%11==0))
        {
            var capability=Capability(Model(),inputLimit,outputLimit) with {DeclaredContextTokens=inputLimit+outputLimit+128};
            try
            {
                var allocated=ModelTokenAccounting.Allocate(new("s",new string('x',bytes)),capability,1024);
                Assert.True(allocated.InputTokens<=inputLimit); Assert.True(allocated.OutputTokens<=outputLimit);
                Assert.True(allocated.ReservedTokens<=capability.DeclaredContextTokens);
            }
            catch(ModelRepackRequiredException) { Assert.True(bytes+65>inputLimit); }
        }
    }
    [Fact]
    public void HeterogeneousRolesAndPackingNeedNoManualOverrideAndReportOmittedEvidence()
    {
        var small=Model(); var large=Model("https://other.invalid/v1"); var a=Capability(small,512,128); var b=Capability(large,4096,1024);
        ModelRoleCandidate[] candidates=[new(small,a),new(large,b)]; var scope=new HashSet<Guid>{small.Id,large.Id};
        Assert.Equal(large.Id,ModelRoleSelector.Select(null,candidates,scope)!.ConnectionId);
        Assert.Equal(small.Id,ModelRoleSelector.Select(AgentRole.DomainReviewer,candidates,new HashSet<Guid>{small.Id})!.ConnectionId);
        Assert.Null(ModelRoleSelector.Select(null,candidates, new HashSet<Guid>()));
        var mandatory=new ModelContextSection("required",true); var optional=new ModelContextSection(new string('x',1000),false);
        var packedSmall=ModelInputPacker.Pack(new("sys","prompt"),[mandatory,optional],a,1024);
        var packedLarge=ModelInputPacker.Pack(new("sys","prompt"),[mandatory,optional],b,1024);
        Assert.Equal(CoverageState.Partial,packedSmall.Coverage); Assert.Equal(1,packedSmall.OmittedSections); Assert.Contains("required",packedSmall.Input.Evidence);
        Assert.Equal(CoverageState.Complete,packedLarge.Coverage);
        Assert.Throws<ModelRepackRequiredException>(()=>ModelInputPacker.Pack(new("sys","prompt"),[optional with {Required=true}],a,1024));
    }

    [SqlServerFact]
    public async Task LastEndpointSlotAndBudgetCannotBeReservedTwiceAndUnknownUsageStaysCharged()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var graph=fixture.AddGraph(db);
        var store=new ModelBudgetStore(fixture.Configuration); var identity=ModelCapabilityStore.Identity(Model());
        var request=new RequestBudget(100,100,0,0,1000,30); var limit=new AgentBudget(MaxRequests:3,MaxTokens:400);
        var claims=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>store.Reserve(graph.Run,graph.Task,identity,request,limit,limit))));
        var first=Assert.Single(claims.OfType<ModelReservation>()); Assert.Single(claims,c=>c is null);
        store.Settle(first); store.Settle(first,0,0); Assert.Equal(200,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts"));
        var second=store.Reserve(graph.Run,graph.Task,identity,request,limit,limit)!; store.Settle(second);
        Assert.Throws<ModelRequestFailure>(()=>store.Reserve(graph.Run,graph.Task,identity,request,limit,limit));
        Assert.Equal(2,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
        Assert.Equal(ReviewDeleteResult.Deleted,db.DeleteReview(graph.Run)); Assert.Equal(0,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
    }
    [SqlServerFact]
    public void MeasuredUsageReconcilesButRetryAndFallbackStillConsumeRequests()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var graph=fixture.AddGraph(db); var store=new ModelBudgetStore(fixture.Configuration);
        var identity=ModelCapabilityStore.Identity(Model()); var request=new RequestBudget(100,100,0,0,1000,30); var limit=new AgentBudget(MaxRequests:2,MaxTokens:300);
        var first=store.Reserve(graph.Run,graph.Task,identity,request,limit,limit)!; store.Settle(first,50,25);
        Assert.Equal(75,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts"));
        var fallback=store.Reserve(graph.Run,graph.Task,identity with {ConnectionId=Guid.NewGuid(),Model="fallback"},request,limit,limit)!; store.Settle(fallback,5,5);
        Assert.Equal(85,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts"));
        Assert.Throws<ModelRequestFailure>(()=>store.Reserve(graph.Run,graph.Task,identity,request,limit,limit));
        Assert.ThrowsAny<Exception>(()=>store.Reserve(graph.Run,graph.Task,identity,request,limit with {MaxRequests=3},limit));
    }
    [SqlServerFact]
    public void CrashExpiryReleasesSlotButNotUnknownCostAndOverreportedUsageBlocksFutureDispatch()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var graph=fixture.AddGraph(db); var store=new ModelBudgetStore(fixture.Configuration);
        var identity=ModelCapabilityStore.Identity(Model()); var request=new RequestBudget(100,100,0,0,1000,30); var limit=new AgentBudget(MaxRequests:5,MaxTokens:1000);
        var crashed=store.Reserve(graph.Run,graph.Task,identity,request,limit,limit)!;
        fixture.Execute("UPDATE dbo.ModelReservations SET SlotExpiresUtc=DATEADD(second,-1,SYSUTCDATETIME())");
        var resumed=store.Reserve(graph.Run,graph.Task,identity,request,limit,limit)!; Assert.Equal(400,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts"));
        store.Settle(resumed,900,500); Assert.Equal(1400,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelReservations WHERE Id=@id",("@id",resumed.Id)));
        Assert.Throws<ModelRequestFailure>(()=>store.Reserve(graph.Run,graph.Task,identity,request,limit,limit));
        Assert.Equal(1,fixture.Scalar("SELECT CONVERT(int,Exceeded) FROM dbo.ModelBudgetAccounts"));
    }
    [SqlServerFact]
    public async Task RegistrationToFirstCalibratedReviewFreezesCapabilityAndReusesSuccessfulStep()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single(); var factory=new ScriptedProviderFactory(); AddProbes(factory);
        factory.Add(HttpStatusCode.OK,Reply("{\"Findings\":[]}",usage:true));
        var caps=new ModelCapabilityStore(fixture.Configuration); var budgets=new ModelBudgetStore(fixture.Configuration);
        var runtime=new CalibratedModelRuntime(new(caps,catalog,factory),caps,budgets,db,catalog); var executor=new ReviewModelExecutor(db.CreateReviewStepStore(),factory,calibratedRuntime:runtime);
        var mr=new MergeRequestItem(Guid.NewGuid(),"synthetic",1,"synthetic","head","https://example.invalid","synthetic"); var run=db.StartReview(mr,"synthetic");
        var profile=new ReviewProfile {EngineMode=ReviewEngineMode.Agentic};
        var output=await executor.ExecuteAsync(run,"head","fixture","Synthetic instruction","Synthetic diff",model,profile,_=>{},CancellationToken.None);
        Assert.Empty(output.Result.Findings); Assert.Equal(6,factory.RequestBodies.Count);
        var frozen=db.ReadSnapshot<ModelCapabilitySnapshot>(mr.ConnectionId,$"capability:{run}:{model.Id}")!; Assert.Equal(ProbeState.Ready,frozen.ProbeState);
        caps.Invalidate(frozen.Identity);
        var again=await executor.ExecuteAsync(run,"head","fixture","Synthetic instruction","Synthetic diff",model,profile,_=>{},CancellationToken.None);
        Assert.Equal(output.FinishReason,again.FinishReason); Assert.Equal(6,factory.RequestBodies.Count);
        Assert.Equal(1,fixture.Scalar("SELECT Requests FROM dbo.ModelBudgetAccounts")); Assert.Equal(8,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts"));
        using var request=JsonDocument.Parse(factory.RequestBodies[^1]); Assert.Equal(1024,request.RootElement.GetProperty("max_tokens").GetInt32());
    }
    private sealed class HangingFactory:IHttpClientFactory
    {
        public HttpClient CreateClient(string name)=>new(new HangingHandler()) {Timeout=Timeout.InfiniteTimeSpan};
        private sealed class HangingHandler:HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            { await Task.Delay(Timeout.Infinite,ct); throw new InvalidOperationException(); }
        }
    }
    [SqlServerFact]
    public async Task TinyProbeBudgetAndPermanentRejectionRemainBounded()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single(); var caps=new ModelCapabilityStore(fixture.Configuration); var factory=new ScriptedProviderFactory();
        var profiler=new ModelCapabilityProfiler(caps,catalog,factory); var identity=ModelCapabilityStore.Identity(model);
        var tiny=await profiler.ProfileAsync(identity,new(MaxTokens:100),CancellationToken.None);
        Assert.Equal(ProbeState.Unknown,tiny.ProbeState); Assert.Empty(factory.RequestBodies); Assert.Equal(0,tiny.ProbeReservedTokens);
        caps.Invalidate(identity);
        factory.Add(HttpStatusCode.BadRequest,"{}"); factory.Add(HttpStatusCode.BadRequest,"{}");
        var unsupported=await profiler.ProfileAsync(identity,new(),CancellationToken.None);
        Assert.Equal(ProbeState.Unsupported,unsupported.ProbeState); Assert.Equal(2,unsupported.ProbeRequests); Assert.Equal(2,factory.RequestBodies.Count);
    }
    [Fact]
    public void AdapterRejectsUnobservedModesAndAllowsValidatedPlanWithoutNativeTools()
    {
        var capability=Capability(Model());
        Assert.Throws<ModelRequestFailure>(()=>ModelDialectClient.Options(capability,128,protocol:ModelProtocol.NativeTools));
        Assert.Throws<ModelRequestFailure>(()=>ModelDialectClient.Options(capability with {Schema=CapabilityStatus.Unsupported},128,ChatResponseFormat.ForJsonSchema<ProbeAnswer>()));
        Assert.NotNull(ModelDialectClient.Options(capability,128,protocol:ModelProtocol.ValidatedPlan));
        Assert.Throws<ModelRequestFailure>(()=>ModelDialectClient.Options(capability,1025));
        var invalid=capability with {Identity=capability.Identity with {Endpoint="https://example.invalid?key=secret-canary"}};
        Assert.Throws<ArgumentException>(invalid.Validate);
    }
    [SqlServerFact]
    public async Task ActualReviewAutomaticallySplitsForTwoEnvelopesAndSendsOnlyRequestsThatFit()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var sourceConnection=new SourceConnection {Name="synthetic",BaseUrl="https://source.invalid",Token="synthetic"}; catalog.Upsert(sourceConnection);
        var small=Model(); small.Model="small"; var large=Model("https://other.invalid/v1"); large.Model="large";
        catalog.Upsert(small); catalog.Upsert(large); small=catalog.Snapshot().Models.Single(m=>m.Id==small.Id); large=catalog.Snapshot().Models.Single(m=>m.Id==large.Id);
        var caps=new ModelCapabilityStore(fixture.Configuration); caps.Save(Capability(small,8192,512)); caps.Save(Capability(large,24000,1024));
        var factory=new ScriptedProviderFactory(); for(var i=0;i<40;i++) factory.Add(HttpStatusCode.OK,Reply("{\"Findings\":[]}",usage:true));
        var runtime=new CalibratedModelRuntime(new(caps,catalog,factory),caps,new(fixture.Configuration),db,catalog);
        var executor=new ReviewModelExecutor(db.CreateReviewStepStore(),factory,calibratedRuntime:runtime);
        var mr=new MergeRequestItem(sourceConnection.Id,"synthetic",1,"synthetic","head","https://source.invalid/mr/1","synthetic");
        var file=new ChangedFile("Fixture.cs","@@ -0,0 +1,300 @@\n"+string.Join('\n',Enumerable.Range(1,300).Select(i=>"+"+new string('a',45)+i+" = 1;")),false,false);
        var provider=new SyntheticSource(mr,file);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["ReviewEngine:Agentic:Enabled"]="true" }).Build();
        var service=new AiReviewService(catalog,new(catalog,[provider],db),db,factory,new ReviewEngineRouter(config,[]),modelExecutor:executor,calibratedRuntime:runtime);
        var profile=new ReviewProfile {EngineMode=ReviewEngineMode.Agentic,Domains=[new(){Key="correctness",ModelId=small.Id},new(){Key="security",ModelId=large.Id}]};
        await service.ReviewAsync(mr,small.Id,frozenProfile:profile);
        var run=Assert.Single(db.History()); Assert.Equal("Completed",run.Status); Assert.Equal(0,provider.Writes);
        Assert.True(factory.RequestBodies.Count>2); Assert.Equal(factory.RequestBodies.Count,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
        foreach(var body in factory.RequestBodies)
        {
            using var json=JsonDocument.Parse(body); var root=json.RootElement; var schema=root.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema").GetRawText();
            var messages=root.GetProperty("messages").EnumerateArray().ToArray();
            var count=ModelTokenAccounting.Count(new(messages[0].GetProperty("content").GetString()!,messages[1].GetProperty("content").GetString()!,Schema:schema));
            var isSmall=root.GetProperty("model").GetString()=="small";
            Assert.True(count<=(isSmall?8192:24000)); Assert.Equal(isSmall?512:1024,root.GetProperty("max_tokens").GetInt32());
        }
    }
    private sealed class SyntheticSource(MergeRequestItem request,ChangedFile file):ISourceControlProvider
    {
        public string Kind=>"GitLab"; public int Writes;
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>Task.FromResult<IReadOnlyList<RepositoryItem>>([]);
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>Task.FromResult<IReadOnlyList<MergeRequestItem>>([request]);
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ChangedFile>>([file]);
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>Task.FromResult("synthetic");
        public Task<string> PublishReviewAsync(SourceConnection c,ReviewRun run,CancellationToken ct){Writes++;return Task.FromResult(request.WebUrl);}
    }
    [SqlServerFact]
    public async Task DisabledAgenticFlagKeepsLegacyWireAndDoesNotProbeOrReserve()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var sourceConnection=new SourceConnection {Name="synthetic",BaseUrl="https://source.invalid",Token="synthetic"}; catalog.Upsert(sourceConnection);
        var model=Model(); catalog.Upsert(model); model=catalog.Snapshot().Models.Single(); var factory=new ScriptedProviderFactory(); factory.Add(HttpStatusCode.OK,Reply("{\"Findings\":[]}",usage:true));
        var caps=new ModelCapabilityStore(fixture.Configuration); var runtime=new CalibratedModelRuntime(new(caps,catalog,factory),caps,new(fixture.Configuration),db,catalog);
        var mr=new MergeRequestItem(sourceConnection.Id,"synthetic",1,"synthetic","head","https://source.invalid/mr/1","synthetic");
        var provider=new SyntheticSource(mr,new("Fixture.cs","@@ -0,0 +1 @@\n+var value = 1;",false,false));
        var executor=new ReviewModelExecutor(db.CreateReviewStepStore(),factory,calibratedRuntime:runtime);
        var service=new AiReviewService(catalog,new(catalog,[provider],db),db,factory,modelExecutor:executor,calibratedRuntime:runtime);
        await service.ReviewAsync(mr,model.Id,frozenProfile:new(){EngineMode=ReviewEngineMode.Agentic,Domains=[new(){Key="correctness"}]});
        var run=Assert.Single(db.History()); Assert.Equal("Completed",run.Status); Assert.Equal(ReviewEngineMode.Agentic,run.Profile!.EngineMode);
        Assert.Single(factory.RequestBodies); Assert.Equal(0,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelCapabilitySnapshots"));
        Assert.Equal(0,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
        using var json=JsonDocument.Parse(factory.RequestBodies[0]); Assert.True(json.RootElement.TryGetProperty("max_completion_tokens",out _));
    }
    [SqlServerFact]
    public void RemainingDeadlineAndCrossRunScopeAreEnforcedBeforeDispatch()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var graph=fixture.AddGraph(db); var store=new ModelBudgetStore(fixture.Configuration);
        var model=ModelCapabilityStore.Identity(Model()); var request=new RequestBudget(100,100,0,0,1000,120); var limit=new AgentBudget(TimeoutSeconds:10);
        var reservation=store.Reserve(graph.Run,graph.Task,model,request,limit,limit)!; Assert.InRange(reservation.Budget.TimeoutSeconds,1,10); store.Settle(reservation);
        fixture.Execute("UPDATE dbo.ModelBudgetAccounts SET DeadlineUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE RunId=@run",("@run",graph.Run));
        Assert.Throws<ModelRequestFailure>(()=>store.Reserve(graph.Run,graph.Task,model,request,limit,limit));
        var other=fixture.AddGraph(db); Assert.ThrowsAny<Exception>(()=>store.Reserve(graph.Run,other.Task,model,request,limit,limit));
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations"));
    }
    [SqlServerFact]
    public async Task DistinctEndpointsCannotRacePastTheLastRunTokenBudget()
    {
        using var fixture=new AgenticSqlDatabase(); var db=fixture.CreateStore(); var graph=fixture.AddGraph(db); var store=new ModelBudgetStore(fixture.Configuration);
        var request=new RequestBudget(100,100,0,0,1000,30); var limit=new AgentBudget(MaxTokens:200);
        var identities=new[]{ModelCapabilityStore.Identity(Model()),ModelCapabilityStore.Identity(Model("https://other.invalid/v1"))};
        var results=await Task.WhenAll(identities.Select(identity=>Task.Run(()=>
        {
            try{return store.Reserve(graph.Run,graph.Task,identity,request,limit,limit) is not null;}
            catch(ModelRequestFailure failure) when(failure.Kind==ModelErrorKind.BudgetExceeded) {return false;}
        })));
        Assert.Single(results,r=>r); Assert.Equal(200,fixture.Scalar("SELECT ChargedTokens FROM dbo.ModelBudgetAccounts"));
        Assert.Equal(1,fixture.Scalar("SELECT Requests FROM dbo.ModelBudgetAccounts"));
    }
}
