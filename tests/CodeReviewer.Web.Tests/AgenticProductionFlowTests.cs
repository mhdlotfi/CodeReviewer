using System.Security.Claims;
using System.Security.Cryptography;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodeReviewer.Web.Tests;

public class AgenticProductionFlowTests
{
    private sealed class Source:ISourceControlProvider
    {
        public string Kind=>"GitLab";public string Head=new('a',40);public int Writes;
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ChangedFile>>([new("File.cs","@@ -1 +1 @@\n-old\n+new",false,false)]);
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>Task.FromResult<IReadOnlyList<MergeRequestItem>>([new(c.Id,repo,1,"fixture",Head,"https://example.invalid","fixture")]);
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> PublishReviewAsync(SourceConnection c,ReviewRun run,CancellationToken ct){Writes++;return Task.FromResult("https://example.invalid/comment");}
    }
    private sealed class Planner:IReviewPlanner
    {
        public int Calls;
        public Task<ReviewPlan> DecideAsync(PlannerTurn turn,CancellationToken ct)
        {Calls++;return Task.FromResult(new ReviewPlan(turn.RunId,turn.Policy.Scope,[new(Guid.NewGuid(),AgentActionKind.Complete,"بررسی پایان یافت",null,null,[],[],new(),"پایان","fixture")]));}
    }
    private sealed class NoNetwork:IHttpClientFactory
    {public HttpClient CreateClient(string name)=>throw new InvalidOperationException("No live model calls are authorized by this fixture.");}
    private sealed class NativePipeline : INativeReviewPipeline
    {
        public int Calls;
        public bool? PublishAllowed;
        public Task<NativeReviewPipelineResult> ExecuteAsync(NativeReviewPipelineRequest request,CancellationToken ct)
        {request.Validate();ct.ThrowIfCancellationRequested();Calls++;PublishAllowed=request.PublishAllowed;return Task.FromResult(new NativeReviewPipelineResult(request.RunId,Guid.NewGuid(),
            ReviewPipelineManifestState.Incomplete,new string('a',64),1,0,1,["ShadowFixture"]));}
    }

    [SqlServerFact]
    public Task DurableDispatchUsesFrozenActorAndDoesNotFabricateCompleteCoverageOrPublish()=>ProductionFlow(false);
    [SqlServerFact]
    public Task FrozenOptInDoesNotAuthorizeUnverifiedDriftedOrEvaluationPublication()=>ProductionFlow(true);
    [SqlServerFact]
    public Task ShadowCallsNativeOnceButPreservesBaselineStatusFindingsAndPublication()=>ProductionFlow(false,NativeReviewMode.Shadow);
    [SqlServerFact]
    public Task ShadowWithFrozenPublicationOptInStillUsesReadOnlyNativeRequest()=>ProductionFlow(true,NativeReviewMode.Shadow);
    private async Task ProductionFlow(bool publishAllowed,NativeReviewMode nativeMode=NativeReviewMode.Off)
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var catalog=new ConnectionCatalogStore(f.Sql.Protection,f.Sql.Configuration,f.Db);
        var engineConfig=new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddConfiguration(f.Sql.Configuration)
            .AddInMemoryCollection(new Dictionary<string,string?>{{"ReviewEngine:NativePipeline:Mode",nativeMode.ToString()}}).Build();
        var model=new AiConnection{Name="fixture",Provider="OpenAICompatible",Endpoint="https://model.invalid/v1",Model="fixture",ApiKey="fixture"};catalog.Upsert(model);
        model=catalog.Snapshot().Models.Single(m=>m.Id==model.Id);
        var profile=new ReviewProfile{EngineMode=ReviewEngineMode.Agentic};f.Db.SaveProfile(profile);
        var actors=new ReviewActor(f.Sql.Protection);var queue=new ReviewJobQueue(f.Sql.Configuration,f.Db,catalog,actors);
        var request=f.Db.History(id:f.Run).Single().MergeRequest;var run=queue.Enqueue(request,model.Id,profile.Id,publishAllowed,user:f.User);
        var job=queue.Claim()!;Assert.Equal(run,job.RunId);
        var capabilities=new ModelCapabilityStore(f.Sql.Configuration);var identity=ModelCapabilityStore.Identity(model);
        var cap=new ModelCapabilitySnapshot(Guid.NewGuid(),identity,CapabilityStatus.Supported,CapabilityStatus.Unsupported,ModelProtocol.ValidatedPlan,40000,16000,2048,
            DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(1),ProbeState:ProbeState.Ready,Plan:CapabilityStatus.Supported);
        var client=new NoNetwork();var profiler=new ModelCapabilityProfiler(capabilities,catalog,client);
        var runtime=new CalibratedModelRuntime(profiler,capabilities,new(f.Sql.Configuration),f.Db,catalog);
        var contexts=new AgenticRunContextStore(f.Db,f.Sql.Protection,f.Policies);var evidence=new RepositoryEvidenceStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);
        var scheduler=new OrchestratorSchedulerStore(f.Sql.Configuration,f.Sql.Protection,f.Policies,evidence);var provider=new Source();
        var reader=new RepositorySourceReader(f.Policies,catalog,[provider]);var planner=new Planner();
        var orchestrator=new ReviewOrchestrator(scheduler,planner,aggregator:new(scheduler,evidence,reader,f.Db));
        var datasets=new EvaluationDatasetStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);
        var native=new NativePipeline();
        var engine=new AgenticReviewEngine(f.Db,catalog,new(catalog,[provider],f.Db),f.Policies,contexts,scheduler,orchestrator,runtime,
            new(datasets,new(datasets),f.Sql.Protection),evidence,engineConfig,reader,nativePipeline:native);
        using(var lease=ReviewLeaseContext.Push(queue.Lease(run)))
        using(var actor=ReviewActorContext.Push(actors.Read(run,job.ProtectedActor!)))
        {
            f.Db.SaveSnapshot(request.ConnectionId,$"planner-capability:{model.Id}:{run}",cap);
            var result=await engine.ReviewAsync(new(request,model.Id,profile,run,publishAllowed),new(ReviewEngineMode.Agentic,ReviewEngineMode.Agentic,new(true,true),"fixture","fixture"),default);
            Assert.Empty(result.Findings);Assert.Equal("Incomplete",f.Db.History(id:run).Single().Status);
        }
        queue.Finish(run,false);Assert.Equal(1,planner.Calls);Assert.Equal(0,provider.Writes);
        Assert.Equal(nativeMode==NativeReviewMode.Shadow?1:0,native.Calls);
        if(nativeMode==NativeReviewMode.Shadow)Assert.False(native.PublishAllowed);
        var context=contexts.Read(f.User,run)!;Assert.Equal(publishAllowed,context.PublishAllowed);Assert.Contains(EvidenceSourceKind.HeadCode,context.Sources);
        Assert.Equal("Incomplete",scheduler.ReadReport(f.User,context.Policy(),run).State.Report!.Status);
        using(var services=new Microsoft.Extensions.DependencyInjection.ServiceCollection().AddLogging()
            .AddSingleton(f.Db).AddSingleton(contexts).AddSingleton(scheduler).AddSingleton(evidence).AddSingleton(f.Store)
            .AddSingleton<Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider>(new Authentication(f.User)).BuildServiceProvider())
        {
            await using var renderer=new Microsoft.AspNetCore.Components.Web.HtmlRenderer(services,services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
            var html=await renderer.Dispatcher.InvokeAsync(async()=>{
                var rendered=await renderer.RenderComponentAsync<CodeReviewer.Web.Components.AgenticReport>(Microsoft.AspNetCore.Components.ParameterView.FromDictionary(new Dictionary<string,object?>{{"RunId",run}}));return rendered.ToHtmlString();});
            Assert.Contains("Incomplete",html);Assert.Contains("RequiredScopeNotReviewed",html);
        }
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.SourceSnapshots WHERE Scope LIKE 'agentic-context:%' AND Payload LIKE '%repairer%'"));
        var guard=new AgenticPublicationGuard(f.Db,contexts,scheduler,evidence,reader);
        using(var actor=ReviewActorContext.Push(f.User))
        {
            if(!publishAllowed)await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>guard.ValidateAsync(f.Db.History(id:run).Single(),default));
            else
            {
                var service=new SourceControlService(catalog,[provider],f.Db,guard);
                await service.PublishReviewAsync(f.Db.History(id:run).Single());Assert.Equal(1,provider.Writes);
                provider.Head=new('b',40);
                await Assert.ThrowsAsync<InvalidOperationException>(()=>service.PublishReviewAsync(f.Db.History(id:run).Single()));Assert.Equal(1,provider.Writes);
                provider.Head=context.Scope.HeadSha;
                f.Sql.Execute("INSERT dbo.Findings(ReviewId,Category,Severity,Confidence,FilePath,Line,Title,Description,Suggestion) VALUES(@run,'correctness','high',0.9,'File.cs',1,'unverified','fixture','fixture')",("@run",run));
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.PublishReviewAsync(f.Db.History(id:run).Single()));Assert.Equal(1,provider.Writes);
                f.Sql.Execute("UPDATE dbo.ReviewRuns SET Origin='Evaluation' WHERE Id=@run",("@run",run));
                await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.PublishReviewAsync(f.Db.History(id:run).Single()));Assert.Equal(1,provider.Writes);
            }
        }
        f.Access.SetGrant(f.User,context.Scope.ConnectionId,context.Scope.RepositoryId,context.Actor,false);
        Assert.Throws<UnauthorizedAccessException>(()=>contexts.Read(f.User,run));
    }
    private sealed class Authentication(ClaimsPrincipal user):Microsoft.AspNetCore.Components.Authorization.AuthenticationStateProvider
    {public override Task<Microsoft.AspNetCore.Components.Authorization.AuthenticationState> GetAuthenticationStateAsync()=>Task.FromResult(new Microsoft.AspNetCore.Components.Authorization.AuthenticationState(user));}

    [Fact]
    public void ActorEnvelopeCannotBeMovedToAnotherRunAndAmbientActorRestoresOnExit()
    {
        var protection=new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();var actors=new ReviewActor(protection);
        var user=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"owner"),new Claim(ClaimTypes.Role,"Reviewer")],"fixture"));
        var run=Guid.NewGuid();var value=actors.Freeze(run,user);var restored=actors.Read(run,value);
        Assert.Equal(RepositoryAccessStore.Actor(user),RepositoryAccessStore.Actor(restored));Assert.True(restored.IsInRole("Reviewer"));Assert.False(restored.IsInRole("Admin"));
        Assert.Throws<CryptographicException>(()=>actors.Read(Guid.NewGuid(),value));
        using(ReviewActorContext.Push(restored))Assert.Same(restored,ReviewActorContext.Current);
        Assert.Null(ReviewActorContext.Current);
    }

    [Theory]
    [InlineData("Evaluation")][InlineData("Comparison")][InlineData("Calibration")][InlineData("Canary")][InlineData("Tuning")][InlineData("SyntheticSmoke")]
    public void EvaluationAndTuningOriginsCannotReachPublication(string origin)
        =>Assert.Throws<UnauthorizedAccessException>(()=>AgenticPublicationGuard.EnsureProductionOrigin(origin));
}
