using System.Net;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;
using System.Text;

namespace CodeReviewer.Web.Tests;

public class AgenticDurabilityTests
{
    private static readonly string Success="""
        {"id":"fixture","object":"chat.completion","created":1,"model":"fixture","choices":[{"index":0,"message":{"role":"assistant","content":"{\"findings\":[]}"},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":10,"total_tokens":20}}
        """;
    private static AiConnection Model()=>new(){Name="fixture",Endpoint="https://example.invalid/v1",Model="fixture",ApiKey="fixture-key"};
    private static Guid Run(SqlDataStore database)
        =>database.StartReview(new(Guid.NewGuid(),"fixture",1,"fixture","head","https://example.invalid/mr/1","fixture"),"fixture");
    private sealed class ReviewSource(MergeRequestItem request,ChangedFile file,bool stale=false) : ISourceControlProvider
    {
        public string Kind=>"GitLab"; public int Reads; public int Writes;
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>Task.FromResult<IReadOnlyList<RepositoryItem>>([]);
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)
            =>Task.FromResult<IReadOnlyList<MergeRequestItem>>([stale && ++Reads>=3 ? request with {Sha="new-head"} : request]);
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ChangedFile>>([file]);
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>Task.FromResult("fixture");
        public Task<string> PublishReviewAsync(SourceConnection c,ReviewRun run,CancellationToken ct){Writes++;return Task.FromResult(request.WebUrl);}
    }
    private static ChangedFile LargeFile()=>new("Fixture.cs","@@ -0,0 +1,60 @@\n"+string.Join('\n',Enumerable.Range(1,60).Select(i=>"+"+new string('a',45)+i+" = 1;")),false,false);
    private static (AiReviewService Service,MergeRequestItem Request,AiConnection Model,ReviewSource Source) Review(
        AgenticSqlDatabase fixture,SqlDataStore database,IHttpClientFactory provider,ChangedFile file,bool stale=false)
    {
        var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,database);
        var sourceConnection=new SourceConnection{Name="fixture",BaseUrl="https://example.invalid",Token="fixture-token"}; var model=Model();
        catalog.Upsert(sourceConnection); catalog.Upsert(model);
        var request=new MergeRequestItem(sourceConnection.Id,"fixture",1,"fixture","head","https://example.invalid/mr/1","fixture");
        var source=new ReviewSource(request,file,stale);
        return(new AiReviewService(catalog,new SourceControlService(catalog,[source],database),database,provider),request,model,source);
    }

    [SqlServerFact]
    public async Task GroupedTimeoutSplitsAndRetainsCoverageOnResume()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        provider.Add(HttpStatusCode.RequestTimeout,"{}"); provider.Add(HttpStatusCode.OK,Success); provider.Add(HttpStatusCode.OK,Success);
        var setup=Review(fixture,database,provider,LargeFile()); Guid run=default;
        var profile=new ReviewProfile {ConcurrentFiles=1,ModelRetryCount=0};
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:profile,onStarted:id=>{run=id;return Task.CompletedTask;});
        var report=database.History(id:run).Single();
        Assert.Equal("Completed",report.Status); Assert.Equal(3,provider.RequestBodies.Count);
        Assert.Equal(2,Assert.Single(report.Coverage!).CompletedParts);
        fixture.Execute("UPDATE dbo.ReviewRuns SET Status='Running',FinishedUtc=NULL WHERE Id=@run",("@run",run));
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:profile,existingRunId:run);
        Assert.Equal(3,provider.RequestBodies.Count);
        Assert.Equal("Completed",database.History(id:run).Single().Status);
    }

    [SqlServerFact]
    public async Task GroupedTruncatedPatchCannotBeMarkedComplete()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        var setup=Review(fixture,database,provider,new("Fixture.cs","@@ -0,0 +1,5 @@\n+int x=1;",false,false)); Guid run=default;
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:new(),onStarted:id=>{run=id;return Task.CompletedTask;});
        var report=database.History(id:run).Single();
        Assert.Equal("Incomplete",report.Status); Assert.Empty(provider.RequestBodies); Assert.True(Assert.Single(report.Coverage!).Truncated);
    }

    [SqlServerFact]
    public async Task OneFailedPartDoesNotPreventOtherPartsAndDomainFromCompleting()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory(); var file=LargeFile();
        var count=DiffChunker.SplitForReview(file.Diff,1000).Count; provider.Add(HttpStatusCode.Unauthorized,"{}");
        for(var i=1;i<count;i++) provider.Add(HttpStatusCode.OK,Success);
        var setup=Review(fixture,database,provider,file); var profile=new ReviewProfile{MaxDiffCharacters=1000,ConcurrentFiles=1,ModelRetryCount=0};
        Guid run=default;
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:profile,onStarted:id=>{run=id;return Task.CompletedTask;});
        var report=database.History(id:run).Single();
        Assert.Equal("Incomplete",report.Status); Assert.Equal(count,provider.RequestBodies.Count);
        Assert.Equal(count-1,Assert.Single(report.Coverage!).CompletedParts); Assert.Equal(0,setup.Source.Writes);
    }

    [SqlServerFact]
    public async Task FailedDomainDoesNotPreventSecondModelDomain()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        provider.Add(HttpStatusCode.Unauthorized,"{}"); provider.Add(HttpStatusCode.OK,Success);
        var setup=Review(fixture,database,provider,new("Fixture.cs","@@ -0,0 +1 @@\n+int x = 1;",false,false));
        var second=Model(); second.Model="second-domain";
        new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,database).Upsert(second);
        var profile=new ReviewProfile{ModelRetryCount=0,ConcurrentFiles=1,Domains=[new(){Key="correctness",ModelId=setup.Model.Id},new(){Key="security",ModelId=second.Id}]}; Guid run=default;
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:profile,onStarted:id=>{run=id;return Task.CompletedTask;});
        Assert.Equal(2,provider.RequestBodies.Count); Assert.Contains("second-domain",provider.RequestBodies[1]);
        Assert.Equal(1,Assert.Single(database.History(id:run).Single().Coverage!).CompletedParts);
        Assert.Equal("Incomplete",database.ReadReviewLog(run)!.Status);
    }

    [SqlServerFact]
    public async Task InputTooLargeIsRepackedWithoutDroppingOriginalDiff()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        provider.Add(HttpStatusCode.RequestEntityTooLarge,"{\"error\":{\"code\":\"context_length_exceeded\"}}");
        provider.Add(HttpStatusCode.OK,Success); provider.Add(HttpStatusCode.OK,Success);
        var setup=Review(fixture,database,provider,LargeFile()); Guid run=default;
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:new(){ModelRetryCount=0},onStarted:id=>{run=id;return Task.CompletedTask;});
        Assert.Equal(3,provider.RequestBodies.Count); Assert.Equal("Completed",database.ReadReviewLog(run)!.Status);
        Assert.Equal(2,Assert.Single(database.History(id:run).Single().Coverage!).CompletedParts);
    }

    [SqlServerFact]
    public async Task TruncatedPartIsSplitOnceAndSuccessfulChildrenAreReusedOnResume()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory(); var file=LargeFile();
        provider.Add(HttpStatusCode.OK,Success.Replace("\"stop\"","\"length\"")); provider.Add(HttpStatusCode.OK,Success); provider.Add(HttpStatusCode.OK,Success);
        var setup=Review(fixture,database,provider,file); var profile=new ReviewProfile{ConcurrentFiles=1,ModelRetryCount=0}; Guid run=default;
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:profile,onStarted:id=>{run=id;return Task.CompletedTask;});
        Assert.Equal("Completed",database.ReadReviewLog(run)!.Status); Assert.Equal(3,provider.RequestBodies.Count);
        // مرز crash پس از checkpointها و پیش از completion نهایی با همان SHA شبیه‌سازی می‌شود.
        fixture.Execute("UPDATE dbo.ReviewRuns SET Status='Running',FinishedUtc=NULL WHERE Id=@run",("@run",run));
        await setup.Service.ReviewAsync(setup.Request,setup.Model.Id,frozenProfile:profile,existingRunId:run);
        Assert.Equal(3,provider.RequestBodies.Count); Assert.Equal("Completed",database.ReadReviewLog(run)!.Status);
        var coverage=Assert.Single(database.History(id:run).Single().Coverage!);
        Assert.Equal(2,coverage.TotalParts); Assert.Equal(2,coverage.CompletedParts);
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE IsRequired=0"));
        Assert.Equal(2,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE ParentId IS NOT NULL AND State='Succeeded'"));
    }

    [SqlServerFact]
    public async Task ChangedHeadIsStaleAndCannotPublish()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory(); provider.Add(HttpStatusCode.OK,Success);
        var setup=Review(fixture,database,provider,new("Fixture.cs","@@ -0,0 +1 @@\n+int x = 1;",false,false),true); Guid run=default;
        await Assert.ThrowsAsync<ReviewStaleException>(()=>setup.Service.ReviewAsync(setup.Request,setup.Model.Id,onStarted:id=>{run=id;return Task.CompletedTask;}));
        Assert.Equal("Stale",database.ReadReviewLog(run)!.Status); Assert.Equal(0,setup.Source.Writes);
    }

    private sealed class LateProvider : IHttpClientFactory
    {
        public TaskCompletionSource<bool> Waiting {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<HttpResponseMessage> Late {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Requests;
        public HttpClient CreateClient(string name)=>new(new Handler(this));
        private sealed class Handler(LateProvider owner):HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                if(Interlocked.Increment(ref owner.Requests)==1) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Success,Encoding.UTF8,"application/json")});
                owner.Waiting.TrySetResult(true); return owner.Late.Task;
            }
        }
    }

    [SqlServerFact]
    public async Task CancellationRetainsCheckpointAndDoesNotAcceptLateProviderResponse()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new LateProvider();
        var setup=Review(fixture,database,provider,LargeFile()); var profile=new ReviewProfile{MaxDiffCharacters=1000,ConcurrentFiles=1,ModelRetryCount=0};
        using var cancel=new CancellationTokenSource(); Guid run=default;
        var operation=setup.Service.ReviewAsync(setup.Request,setup.Model.Id,cancel.Token,frozenProfile:profile,onStarted:id=>{run=id;return Task.CompletedTask;});
        await provider.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10)); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>operation.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("Cancelled",database.ReadReviewLog(run)!.Status);
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps WHERE State='Succeeded'"));
        provider.Late.SetResult(new(HttpStatusCode.OK){Content=new StringContent(Success,Encoding.UTF8,"application/json")});
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps WHERE State='Succeeded'"));
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE State='Cancelled'"));
    }
    private static (ReviewJobQueue Queue,Guid Run) Queue(AgenticSqlDatabase fixture,SqlDataStore database)
    {
        var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,database); var model=Model(); catalog.Upsert(model);
        var profile=new ReviewProfile(); database.SaveProfile(profile);
        var queue=new ReviewJobQueue(fixture.Configuration,database,catalog); queue.Initialize();
        return(queue,queue.Enqueue(new(Guid.NewGuid(),"fixture",1,"fixture","head","https://example.invalid/mr/1","fixture"),model.Id,profile.Id));
    }

    [SqlServerFact]
    public async Task TwoWorkersStartupExpiryAndFencingDoNotStealLiveJob()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var (first,run)=Queue(fixture,database);
        var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,database);
        var second=new ReviewJobQueue(fixture.Configuration,database,catalog); second.Initialize();
        var claims=await Task.WhenAll(Task.Run(first.Claim),Task.Run(second.Claim));
        Assert.Single(claims,c=>c is not null);
        var owner=claims[0] is not null ? first : second; var contender=ReferenceEquals(owner,first) ? second : first;
        var old=owner.Lease(run); contender.Initialize(); database.RecoverInterruptedReviews();
        Assert.Null(contender.Claim()); Assert.True(owner.Heartbeat(run)); Assert.Equal("Running",database.ReadReviewLog(run)!.Status);
        var unrelated=Run(database);
        using(var scope=ReviewLeaseContext.Push(old)) Assert.Throws<ReviewLeaseLostException>(()=>database.AppendReviewEvent(unrelated,"wrong run"));
        Assert.Equal(ReviewDeleteResult.Running,database.DeleteReview(run));
        fixture.Execute("UPDATE dbo.ReviewJobs SET LeaseExpiresUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE RunId=@run",("@run",run));
        Assert.Equal(run,contender.Claim()!.RunId); Assert.True(contender.Lease(run).Fence>old.Fence);
        Assert.False(owner.Heartbeat(run)); Assert.Throws<ReviewLeaseLostException>(()=>owner.Finish(run,false));
        using(var scope=ReviewLeaseContext.Push(old))
        {
            Assert.Throws<ReviewLeaseLostException>(()=>database.AppendReviewEvent(run,"late result"));
            Assert.Throws<ReviewLeaseLostException>(()=>database.FinishReview(run,"Completed",0,[]));
        }
        contender.Finish(run,true); Assert.Equal(run,contender.Claim()!.RunId);
    }

    [SqlServerFact]
    public void AcpConnectionKeepsSelectedModelAndFallsBackToAccountDefault()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore();
        var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,database);

        var selected=new AiConnection{Name="acp",Provider="AgentClientProtocol",Endpoint="acp+stdio://local",
            Model="opencode-go/deepseek-v4-pro",AgentCommand="opencode",AgentArguments="[\"acp\"]"};
        catalog.Upsert(selected);
        Assert.Equal("opencode-go/deepseek-v4-pro",catalog.Snapshot().Models.Single(x=>x.Id==selected.Id).Model);

        var blank=new AiConnection{Name="acp-default",Provider="AgentClientProtocol",Model="",
            AgentCommand="opencode",AgentArguments="[\"acp\"]"};
        catalog.Upsert(blank);
        Assert.Equal(AcpAgentChatClient.DefaultModel,catalog.Snapshot().Models.Single(x=>x.Id==blank.Id).Model);
    }

    [SqlServerFact]
    public void ExistingLegacyQueueUpgradesWithoutPayloadLoss()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var (queue,run)=Queue(fixture,database);
        fixture.Execute("""
            UPDATE dbo.ReviewJobs SET State='Running' WHERE RunId=@run;
            DROP INDEX IX_ReviewJobs_Lease ON dbo.ReviewJobs;
            DECLARE @defaultName nvarchar(200);
            SELECT @defaultName=d.name FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
                WHERE d.parent_object_id=OBJECT_ID('dbo.ReviewJobs') AND c.name='LeaseFence';
            EXEC('ALTER TABLE dbo.ReviewJobs DROP CONSTRAINT ['+@defaultName+']');
            ALTER TABLE dbo.ReviewJobs DROP COLUMN LeaseOwner,LeaseExpiresUtc,HeartbeatUtc,LeaseFence;
            ALTER TABLE dbo.AgentSteps DROP COLUMN AcceptedOutput;
            ALTER TABLE dbo.ModelAttempts DROP COLUMN ModelConnectionId;
            SELECT @defaultName=d.name FROM sys.default_constraints d JOIN sys.columns c ON c.object_id=d.parent_object_id AND c.column_id=d.parent_column_id
                WHERE d.parent_object_id=OBJECT_ID('dbo.AgentTasks') AND c.name='IsRequired';
            EXEC('ALTER TABLE dbo.AgentTasks DROP CONSTRAINT ['+@defaultName+']');
            ALTER TABLE dbo.AgentTasks DROP COLUMN IsRequired;
            DELETE dbo.AppMigrations WHERE Id='agentic-durability-v1';
            """,("@run",run));
        database.Initialize(); queue.Initialize();
        var restored=queue.Claim()!; Assert.Equal(run,restored.RunId); Assert.Equal("head",restored.Request.Sha);
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-durability-v1'"));
    }

    [SqlServerFact]
    public void CompletedCheckpointSurvivesInterruptedTaskAndIsEncrypted()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var run=Run(database);
        var steps=database.CreateReviewStepStore(); var lease=steps.Begin(run,"head","first","model","synthetic-input",Guid.NewGuid())!;
        var attempt=steps.StartAttempt(lease,10); steps.Complete(lease,attempt,new(new([]),10,10,"stop"));
        fixture.Execute("UPDATE dbo.AgentTasks SET State='Running' WHERE Id=@task",("@task",lease.TaskId));
        var resumed=steps.Begin(run,"head","first","model","synthetic-input",Guid.NewGuid())!;
        Assert.NotNull(steps.Read(resumed.StepId)); Assert.Equal(1,steps.AttemptCount(resumed.StepId));
        Assert.Equal(0,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps WHERE ProtectedCheckpoint LIKE '%synthetic-input%' OR AcceptedOutput LIKE '%Findings%'"));
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE State='Succeeded'"));
    }

    [SqlServerFact]
    public void DependenciesAreImmutableAndCannotCrossRunsOrCreateCycles()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var run=Run(database); var steps=database.CreateReviewStepStore();
        var first=steps.Begin(run,"head","first","model","input",Guid.NewGuid())!;
        Assert.Null(steps.Begin(run,"head","second","model","input",Guid.NewGuid(),[first.TaskId]));
        Assert.Throws<SqlException>(()=>steps.Begin(run,"head","first","model","input",Guid.NewGuid(),[first.TaskId]));
        Assert.Throws<SqlException>(()=>steps.Begin(Run(database),"head","third","model","input",Guid.NewGuid(),[first.TaskId]));
        steps.Complete(first,steps.StartAttempt(first,1),new(new([]),1,1,"stop"));
        Assert.NotNull(steps.Begin(run,"head","second","model","input",Guid.NewGuid(),[first.TaskId]));
    }

    [SqlServerFact]
    public void CancelPropagatesAndLateStepResultIsRejected()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var run=Run(database); var steps=database.CreateReviewStepStore();
        var lease=steps.Begin(run,"head","first","model","input",Guid.NewGuid())!; var attempt=steps.StartAttempt(lease,1);
        steps.CancelRun(run);
        Assert.Equal(1,fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE State='Cancelled'"));
        Assert.Throws<ReviewLeaseLostException>(()=>steps.Complete(lease,attempt,new(new([]),1,1,"stop")));
        Assert.Null(steps.Read(lease.StepId));
    }

    [SqlServerFact]
    public async Task ExecutorResumesWithoutSendingCompletedRequestAgain()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var run=Run(database);
        var provider=new ScriptedProviderFactory(); provider.Add(HttpStatusCode.OK,Success);
        var executor=new ReviewModelExecutor(database.CreateReviewStepStore(),provider);
        var model=Model(); var profile=new ReviewProfile(); var logs=new List<string>();
        await executor.ExecuteAsync(run,"head","first","fixture","fixture",model,profile,logs.Add,default);
        await executor.ExecuteAsync(run,"head","first","fixture","fixture",model,profile,logs.Add,default);
        Assert.Single(provider.RequestBodies); Assert.Contains(logs,l=>l.Contains("بازیابی شد"));
    }

    [SqlServerFact]
    public async Task ResumePreservesRetryDueAndAttemptCount()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var run=Run(database); var steps=database.CreateReviewStepStore();
        var lease=steps.Begin(run,"head","retry-resume","model","fixture",Guid.NewGuid())!;
        var attempt=steps.StartAttempt(lease,10); steps.Failed(lease,attempt,ModelErrorKind.RateLimited,false);
        steps.ScheduleRetry(lease,attempt,TimeSpan.FromSeconds(30)); steps.CancelRun(run);
        var clock=new ManualAgenticTimeProvider(); var provider=new ScriptedProviderFactory(); provider.Add(HttpStatusCode.OK,Success);
        await new ReviewModelExecutor(steps,provider,clock,clock.DelayAsync,()=>0).ExecuteAsync(run,"head","retry-resume","fixture","fixture",Model(),new(){ModelRetryCount=1},_=>{},default);
        Assert.InRange(clock.Delays.Sum(d=>d.TotalSeconds),25,30); Assert.Single(provider.RequestBodies);
        Assert.Equal(2,steps.AttemptCount(lease.StepId));
    }

    [SqlServerFact]
    public async Task InvalidSchemaRepairIsBoundedAndLengthIsClassifiedBeforeJson()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        var invalid=Success.Replace("{\\\"findings\\\":[]}","broken");
        provider.Add(HttpStatusCode.OK,invalid); provider.Add(HttpStatusCode.OK,Success);
        var executor=new ReviewModelExecutor(database.CreateReviewStepStore(),provider); var logs=new List<string>();
        await executor.ExecuteAsync(Run(database),"head","repair","fixture","fixture",Model(),new(),logs.Add,default);
        Assert.Equal(2,provider.RequestBodies.Count); Assert.Contains(logs,l=>l.Contains("اصلاح محدود"));
        var cut=new ScriptedProviderFactory(); cut.Add(HttpStatusCode.OK,invalid.Replace("\"stop\"","\"length\""));
        var failure=await Assert.ThrowsAsync<ModelRepackRequiredException>(()=>new ReviewModelExecutor(database.CreateReviewStepStore(),cut)
            .ExecuteAsync(Run(database),"head","length","fixture","fixture",Model(),new(),_=>{},default));
        Assert.Equal(ModelErrorKind.TruncatedOutput,failure.Kind);
        Assert.Single(cut.RequestBodies);
    }

    [SqlServerFact]
    public async Task VerifiedFallbackIsUsedOnceAndPermanentFailureIsNotRetried()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        provider.Add(HttpStatusCode.BadRequest,"{\"error\":{\"message\":\"private-body\"}}"); provider.Add(HttpStatusCode.OK,Success);
        var model=Model(); var fallback=Model(); fallback.Model="fallback";
        await new ReviewModelExecutor(database.CreateReviewStepStore(),provider).ExecuteAsync(Run(database),"head","fallback","fixture","fixture",model,new(),_=>{},default,verifiedFallback:fallback);
        Assert.Contains("fallback",provider.RequestBodies[1]);
        var denied=new ScriptedProviderFactory(); denied.Add(HttpStatusCode.Unauthorized,"{\"error\":{\"message\":\"private-body\"}}");
        var logs=new List<string>(); var failure=await Assert.ThrowsAsync<ModelRequestFailure>(()=>new ReviewModelExecutor(database.CreateReviewStepStore(),denied)
            .ExecuteAsync(Run(database),"head","denied","fixture","fixture",model,new(),logs.Add,default));
        Assert.Equal(ModelErrorKind.Authentication,failure.Kind); Assert.Single(denied.RequestBodies);
        Assert.All(logs,l=>Assert.DoesNotContain("private-body",l));
    }

    [SqlServerFact]
    public async Task TransientRetryAndBackoffCancellationUseVirtualTime()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory();
        provider.Add(HttpStatusCode.ServiceUnavailable,"{\"error\":{\"message\":\"private-body\"}}"); provider.Add(HttpStatusCode.OK,Success);
        var clock=new ManualAgenticTimeProvider();
        await new ReviewModelExecutor(database.CreateReviewStepStore(),provider,clock,clock.DelayAsync,()=>0)
            .ExecuteAsync(Run(database),"head","retry","fixture","fixture",Model(),new(){ModelRetryCount=1},_=>{},default);
        Assert.Equal(TimeSpan.FromSeconds(5),Assert.Single(clock.Delays));
        using var cancel=new CancellationTokenSource(); var second=new ScriptedProviderFactory(); second.Add(HttpStatusCode.ServiceUnavailable,"{}");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>new ReviewModelExecutor(database.CreateReviewStepStore(),second,clock,(_,_)=>{cancel.Cancel();return Task.FromCanceled(cancel.Token);},()=>0)
            .ExecuteAsync(Run(database),"head","cancel","fixture","fixture",Model(),new(),_=>{},cancel.Token));
        Assert.Single(second.RequestBodies);
    }

    [SqlServerFact]
    public async Task SdkRetryAfterIsRespectedAndWholeDeadlineStopsBackoff()
    {
        using var fixture=new AgenticSqlDatabase(); var database=fixture.CreateStore(); var provider=new ScriptedProviderFactory(); var clock=new ManualAgenticTimeProvider();
        provider.Add(HttpStatusCode.TooManyRequests,"{}",new Dictionary<string,string>{{"Retry-After","30"}}); provider.Add(HttpStatusCode.OK,Success);
        await new ReviewModelExecutor(database.CreateReviewStepStore(),provider,clock,clock.DelayAsync,()=>0)
            .ExecuteAsync(Run(database),"head","rate-limit","fixture","fixture",Model(),new(){ModelRetryCount=1},_=>{},default);
        Assert.Equal(30,clock.Delays.Sum(d=>d.TotalSeconds));
        var slow=new ScriptedProviderFactory(); slow.Add(HttpStatusCode.TooManyRequests,"{}",new Dictionary<string,string>{{"Retry-After","100"}});
        await Assert.ThrowsAsync<TimeoutException>(()=>ModelDeadline.RunAsync(token=>new ReviewModelExecutor(database.CreateReviewStepStore(),slow)
            .ExecuteAsync(Run(database),"head","deadline","fixture","fixture",Model(),new(){ModelRetryCount=1},_=>{},token),TimeSpan.FromMilliseconds(750)));
        Assert.Single(slow.RequestBodies);
    }

    [Theory]
    [InlineData(401,ModelErrorKind.Authentication)]
    [InlineData(403,ModelErrorKind.Authorization)]
    [InlineData(404,ModelErrorKind.InvalidEndpoint)]
    [InlineData(429,ModelErrorKind.RateLimited)]
    [InlineData(503,ModelErrorKind.ProviderTransient)]
    [InlineData(413,ModelErrorKind.InputTooLarge)]
    public void HttpErrorsExposeTypeWithoutProviderBody(int status,ModelErrorKind kind)
        =>Assert.Equal(kind,ModelFailureClassifier.From(new HttpRequestException("private-body",null,(HttpStatusCode)status),DateTimeOffset.UtcNow).Kind);

    [Fact]
    public void RetryAfterAndJitterRemainBoundedAndRepackingPreservesLines()
    {
        var now=new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(30),ModelFailureClassifier.ParseRetryAfter("30",now));
        Assert.Equal(TimeSpan.FromSeconds(30),ModelFailureClassifier.ParseRetryAfter(now.AddSeconds(30).ToString("r"),now));
        Assert.Null(ModelFailureClassifier.ParseRetryAfter("9999999999999999999",now));
        Assert.Null(ModelFailureClassifier.ParseRetryAfter("-1",now));
        Assert.Equal(TimeSpan.FromSeconds(100),ModelFailureClassifier.Backoff(1,TimeSpan.FromSeconds(100),0));
        Assert.InRange(ModelFailureClassifier.Backoff(100,null,1).TotalSeconds,60,62);
        var chunk=new DiffChunk("[added old:- new:1] first\n[added old:- new:2] second\n",[1,2]);
        var split=ReviewChunkRepacker.Split(chunk);
        Assert.Equal(chunk.Text,string.Concat(split.Select(c=>c.Text)));
        Assert.Equal(new[]{1,2},split.SelectMany(c=>c.AddedLines).Order().ToArray());
    }
}
