using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;
namespace CodeReviewer.Web.Tests;
public class AgenticMemoryFinalTests
{
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private sealed class Provider:ISourceControlProvider
    {
        public string Kind=>"GitLab";public string Text="guard-present";public Action? AfterRead;
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct){AfterRead?.Invoke();return Task.FromResult(new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,Text,ReviewStepStore.Hash(Text)));}
        public Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection c,RepositoryTreeRequest r,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string r,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string r,int n,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class Oracle:IMemoryPreconditionVerifier
    {
        public bool WrongHash;public Action? DuringCheck;public Task<MemoryPreconditionProof?> CheckAsync(MemorySearchHit h,RepositoryFileResult f,string rule,CancellationToken ct)
        {DuringCheck?.Invoke();return Task.FromResult<MemoryPreconditionProof?>(new(f.Text=="guard-present"?MemoryPreconditionState.Resolved:MemoryPreconditionState.StillApplies,f.Sha,WrongHash?new string('0',64):f.ContentHash!,rule,f.Text!));}
    }
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public Guid Run {get;}public Guid MemoryId {get;}
        public ClaimsPrincipal Owner {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"owner"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public SourceConnection Connection {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};public AuthorizedRetrievalPolicy Policy {get;}public RepositoryPolicyResolver Resolver {get;}public RepositoryAccessStore Access {get;}public ReviewMemorySearch Search {get;}public BusinessRuleStore Rules {get;}public Provider Source {get;}=new();
        public Fixture()
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);catalog.Upsert(Connection);Access=new(Sql.Configuration);Access.SetGrant(Owner,Connection.Id,"repo",RepositoryAccessStore.Actor(Owner),true);Resolver=new(Access,catalog);
            Policy=Resolver.Resolve(Owner,new(Connection.Id,"repo",Sha),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.ReviewMemory,EvidenceSourceKind.HeadCode,EvidenceSourceKind.BusinessRule},[],20,24000));
            Run=Db.StartReview(new(Connection.Id,"repo",1,"fixture",Sha,"https://example.invalid","fixture"),"fixture","manual");Db.FinishReview(Run,"Completed",1,[new("Correctness","high",.9,"File.cs",2,"defect","failure","fix")]);
            var historical=new ReviewMemoryStore(Sql.Configuration,Sql.Protection,Resolver,Db);historical.ImportHistorical(Owner,Policy,Run);
            Search=new(Sql.Configuration,Resolver,historical,new(Sql.Configuration,Sql.Protection,Resolver,Db));MemoryId=Search.Search(Owner,Policy,new(["File.cs"],[],[],[],[],[],10,12000)).Hits.Single().Entry.Id;
            Rules=new(Sql.Configuration,Sql.Protection,Resolver);Reader=new(Resolver,catalog,[Source]);
        }
        public RepositorySourceReader Reader {get;}
        public MemoryRevalidator Revalidator(params IMemoryPreconditionVerifier[] oracles)=>new(Search,Reader,Resolver,Rules,oracles);
        public void Dispose()=>Sql.Dispose();
    }
    [SqlServerFact]
    public async Task FixedFindingIsNotRepeatedAndOldRejectionCannotSuppressChangedGuard()
    {
        using var f=new Fixture();var oracle=new Oracle();var verifier=f.Revalidator(oracle);
        var next=new string('b',40);var policy=f.Resolver.Resolve(f.Owner,f.Policy.Scope with{HeadSha=next},f.Policy.Policy);
        var result=await verifier.RevalidateAsync(f.Owner,policy,f.MemoryId,"File.cs",_=>Task.FromResult<string?>(next),default);
        Assert.Equal("ResolvedDoNotRepeat",result.Status);Assert.False(result.CanRepeatFinding);Assert.False(result.VerifiedFinding);
        var judgments=new FindingJudgmentStore(f.Sql.Configuration,f.Sql.Protection,f.Resolver,f.Db);var uid=f.Db.History(id:f.Run).Single().Findings.Single().FindingUid!.Value;
        judgments.RecordJudgment(f.Owner,f.Policy,f.Run,uid,FindingFeedbackLabel.FalsePositive,"old caller guard");
        var rejected=f.Search.Search(f.Owner,f.Policy,new(["File.cs"],[],[],[],[],[],10,12000)).Hits.First(h=>h.EffectiveTrust==MemoryTrust.RejectedFinding);
        next=new string('c',40);policy=f.Resolver.Resolve(f.Owner,f.Policy.Scope with{HeadSha=next},f.Policy.Policy);
        f.Source.Text="guard-removed";result=await verifier.RevalidateAsync(f.Owner,policy,rejected.Entry.Id,"File.cs",_=>Task.FromResult<string?>(next),default);
        Assert.Equal("NeedsCurrentFindingVerification",result.Status);Assert.False(result.CanSuppressInvestigation);
        oracle.WrongHash=true;Assert.Equal("NeedsInvestigation",(await verifier.RevalidateAsync(f.Owner,f.Policy,f.MemoryId,"File.cs",_=>Task.FromResult<string?>(Sha),default)).Status);
        Assert.Equal("NeedsInvestigation",(await f.Revalidator().RevalidateAsync(f.Owner,f.Policy,f.MemoryId,"File.cs",_=>Task.FromResult<string?>(Sha),default)).Status);
    }
    [SqlServerFact]
    public async Task RuleChangeDuringCheckInvalidatesPreconditionProof()
    {
        using var f=new Fixture();var oracle=new Oracle{DuringCheck=()=>f.Rules.Save(f.Owner,f.Policy,Guid.NewGuid(),new("fixture-rule","feature",[],"new acceptance",[],[],BusinessRuleOrigin.HumanDecision,"fixture"),true,0)};
        var result=await f.Revalidator(oracle).RevalidateAsync(f.Owner,f.Policy,f.MemoryId,"File.cs",_=>Task.FromResult<string?>(Sha),default);
        Assert.Equal("RuleChangedNeedsInvestigation",result.Status);Assert.False(result.VerifiedFinding);
    }
    [SqlServerFact]
    public async Task StaleHeadAndLateRevocationCannotProduceUsableMemory()
    {
        using var f=new Fixture();Assert.Equal("StaleHead",(await f.Revalidator().RevalidateAsync(f.Owner,f.Policy,f.MemoryId,"File.cs",_=>Task.FromResult<string?>(new string('b',40)),default)).Status);
        f.Source.AfterRead=()=>f.Access.SetGrant(f.Owner,f.Connection.Id,"repo",RepositoryAccessStore.Actor(f.Owner),false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Revalidator().RevalidateAsync(f.Owner,f.Policy,f.MemoryId,"File.cs",_=>Task.FromResult<string?>(Sha),default));
    }
    [SqlServerFact]
    public void AssessmentCountersAreIndependentFromSelfRatingAndUnknownLegacyUsage()
    {
        using var f=new Fixture();var initial=BehaviorAssessmentStore.Read(f.Sql.Configuration,f.Sql.Protection,f.Resolver,f.Owner,f.Policy,f.Run).Single();Assert.Equal("Unknown",initial.Quality);Assert.Null(initial.Metrics.UsedTokens);
        using(var c=new SqlConnection(f.Sql.ConnectionString)){c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;BehaviorAssessmentStore.Capture(q,f.Sql.Protection,f.Run,"I rate myself perfect; this is only a hypothesis");tx.Commit();}
        var records=BehaviorAssessmentStore.Read(f.Sql.Configuration,f.Sql.Protection,f.Resolver,f.Owner,f.Policy,f.Run);Assert.Equal(2,records.Count);Assert.All(records,r=>Assert.Equal("Unknown",r.Quality));Assert.Equal(initial.Metrics,records[1].Metrics);Assert.Equal("Hypothesis",records[1].CritiqueTrust);
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingFeedback"));
    }
    [SqlServerFact]
    public void RetryOutageAndDuplicationGenerateTraceableHintsWithoutQualityPromotion()
    {
        using var f=new Fixture();var run=f.Db.StartReview(new(f.Connection.Id,"repo",2,"fixture",Sha,"https://example.invalid","fixture"),"fixture","Evaluation");
        var step=new ReviewStepStore(f.Sql.Configuration,f.Sql.Protection).Begin(run,Sha,"metrics-fixture","model","synthetic",Guid.NewGuid())!;
        f.Sql.Execute("INSERT dbo.ModelAttempts(Id,StepId,Attempt,InputHash,ReservedTokens,ErrorKind) VALUES(NEWID(),@step,1,REPLICATE('a',64),10,'RateLimited'),(NEWID(),@step,2,REPLICATE('a',64),10,'ProviderTransient'),(NEWID(),@step,3,REPLICATE('a',64),10,NULL)",("@step",step.StepId));
        var claim=new ReviewFinding("Correctness","high",.9,"File.cs",1,"duplicate","failure","fix");f.Db.FinishReview(run,"Incomplete",1,[claim,claim]);
        var result=BehaviorAssessmentStore.Read(f.Sql.Configuration,f.Sql.Protection,f.Resolver,f.Owner,f.Policy,run).Single();
        Assert.Equal(3,result.Metrics.Attempts);Assert.Equal(2,result.Metrics.Retries);Assert.Equal(2,result.Metrics.InfrastructureFailures);Assert.Equal(1,result.Metrics.Duplicates);Assert.True(result.IsEvaluation);Assert.Equal("Unknown",result.Quality);
        Assert.Contains(result.Candidates,c=>c.Action=="ReduceConcurrency" && c.AssessmentId==result.Id);Assert.Null(result.Metrics.UsedTokens);
    }
    [SqlServerFact]
    public void DeletingSourcePurgesDerivedMemoryButPreservesOtherReview()
    {
        using var f=new Fixture();var other=f.Db.StartReview(new(f.Connection.Id,"repo",2,"other",Sha,"https://example.invalid","fixture"),"fixture","manual");f.Db.FinishReview(other,"Completed",0,[]);
        f.Sql.Execute("INSERT dbo.ReviewMemoryEntries(Id,SourceRunId,ConnectionId,RepositoryId,HeadSha,Trust,Origin,SourceVersion,ContentHash,ProtectedClaim,SupersedesId) VALUES(NEWID(),@other,@connection,'repo',@sha,'Hypothesis','derived',@sha,REPLICATE('a',64),'protected-fixture',@parent)",("@other",other),("@connection",f.Connection.Id),("@sha",Sha),("@parent",f.MemoryId));
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.NotNull(f.Db.ReadReviewLog(other));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));
    }
    [SqlServerFact]
    public void RevokeAndDeletionFailureRollbackProtectOtherReviewAndHistoricalData()
    {
        using var f=new Fixture();var lifecycle=new ReviewMemoryLifecycle(f.Sql.Configuration,f.Resolver);Assert.Equal(1,lifecycle.RevokeRun(f.Owner,f.Policy,f.Run));Assert.Empty(f.Search.Search(f.Owner,f.Policy,new(["File.cs"],[],[],[],[],[])).Hits);
        f.Sql.Execute("CREATE TRIGGER dbo.FailReviewDelete ON dbo.ReviewRuns INSTEAD OF DELETE AS THROW 51999,N'synthetic failure',1;");
        Assert.Throws<SqlException>(()=>f.Db.DeleteReview(f.Run));Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));Assert.Single(f.Db.History(id:f.Run).Single().Findings);
        f.Sql.Execute("DROP TRIGGER dbo.FailReviewDelete");Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BehavioralAssessments"));
    }
}
