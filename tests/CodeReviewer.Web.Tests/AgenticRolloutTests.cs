using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticRolloutTests
{
    private sealed class Engine:IAgenticReviewEngine
    {public Task<ReviewResult> ReviewAsync(ReviewInvocation invocation,ReviewEngineSelection selection,CancellationToken ct)=>throw new InvalidOperationException("Paused dispatch must not call Agentic.");}
    [SqlServerFact]
    public async Task DispatchPauseDrainsActiveLeasesPreservesCheckpointAndAllowsLegacyWhileNewRepositoryDefaultsStayExplicit()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var config=(IConfigurationRoot)f.Sql.Configuration;
        var catalog=new ConnectionCatalogStore(f.Sql.Protection,config,f.Db);var model=new AiConnection{Name="fixture",Endpoint="https://model.invalid",Model="fixture",ApiKey="fixture"};catalog.Upsert(model);
        var profile=new ReviewProfile{EngineMode=ReviewEngineMode.Agentic};f.Db.SaveProfile(profile);
        var queue=new ReviewJobQueue(config,f.Db,catalog,new(f.Sql.Protection));var request=f.Db.History(id:f.Run).Single().MergeRequest;
        var history=JsonSerializer.Serialize(f.Db.History(id:f.Run).Single());var active=queue.Enqueue(request,model.Id,profile.Id,user:f.User);queue.Claim();
        var scheduler=new OrchestratorSchedulerStore(config,f.Sql.Protection,f.Policies,new(config,f.Sql.Protection,f.Policies));
        using(ReviewLeaseContext.Push(queue.Lease(active)))scheduler.Initialize(f.User,f.Policy,active,new("synthetic",["File.cs"],["correctness"]),new(),new(true,true));
        config["ReviewEngine:Agentic:DispatchPaused"]="true";
        Assert.True(queue.Owns(active)); // in-flight owner is allowed to drain naturally
        f.Sql.Execute("UPDATE dbo.ReviewJobs SET LeaseExpiresUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE RunId=@run",("@run",active));
        var fresh=queue.Enqueue(request,model.Id,profile.Id,user:f.User);Assert.Equal(fresh,queue.Claim()!.RunId);
        var router=new ReviewEngineRouter(config,[new Engine()],f.Db);var selection=router.Select(ReviewEngineMode.Agentic,new(true,true,true,true,true));
        Assert.Equal(ReviewEngineMode.Legacy,selection.Selected);Assert.Equal("AgenticDispatchPaused",selection.ReasonCode);
        using(ReviewLeaseContext.Push(queue.Lease(fresh)))
        {
            var result=await router.DispatchAsync(new(request,model.Id,profile,fresh,false),selection,(invocation,ct)=>{
                f.Db.FinishReview(fresh,"Completed",0,[]);return Task.FromResult(new ReviewResult(request,[],0));},default);
            Assert.Empty(result.Findings);
        }
        queue.Finish(fresh,false);Assert.Null(queue.Claim());
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.OrchestratorSessions WHERE RunId='"+active+"'"));
        Assert.Equal(history,JsonSerializer.Serialize(f.Db.History(id:f.Run).Single()));
        var defaults=new RepositoryReviewDefaults(config,f.Policies);config["ReviewEngine:Agentic:DefaultForNewRepositories"]="true";
        Assert.Equal(ReviewEngineMode.Legacy,defaults.Resolve(request.ConnectionId,"repo"));
        Assert.Equal(ReviewEngineMode.Agentic,defaults.Resolve(request.ConnectionId,"new-repo"));
        defaults.ResetToLegacy(f.User,f.Policy);Assert.Equal(ReviewEngineMode.Legacy,defaults.Resolve(request.ConnectionId,"repo"));
    }
}
