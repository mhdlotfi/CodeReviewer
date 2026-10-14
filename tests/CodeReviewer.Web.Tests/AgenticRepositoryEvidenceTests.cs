using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticRepositoryEvidenceTests
{
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string NextSha="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static ClaimsPrincipal User(string actor,bool admin=false)=>new(new ClaimsIdentity(admin ?
        [new Claim(ClaimTypes.NameIdentifier,actor),new Claim(ClaimTypes.Role,"Admin")] : [new Claim(ClaimTypes.NameIdentifier,actor)],"fixture"));
    private static RetrievalPolicy Policy(int maxFiles=10)=>new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.BaseCode,EvidenceSourceKind.Documentation},["secrets/"],maxFiles,2000);
    private static RepositoryTreeResult Manifest(string sha=Sha,CoverageState coverage=CoverageState.Complete,params string[] paths)
        =>new(sha,coverage,paths.Select(p=>new RepositoryTreeEntry(p,Sha,null)).ToArray());
    private static RepositoryFileResult File(string path="File.cs",string text="synthetic-cache-canary\r\nsecond\n",string sha=Sha)
        =>new(path,sha,RepositoryReadState.Found,text,ReviewStepStore.Hash(text));
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public ConnectionCatalogStore Catalog {get;}
        public SourceConnection Source {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};
        public ClaimsPrincipal Reader {get;}=User("reader");public ClaimsPrincipal Admin {get;}=User("owner",true);
        public RepositoryAccessStore Access {get;}public RepositoryPolicyResolver Resolver {get;}public RepositoryEvidenceStore Cache {get;}
        public AuthorizedRetrievalPolicy Policy {get;}
        public Fixture()
        {
            Db=Sql.CreateStore();Catalog=new(Sql.Protection,Sql.Configuration,Db);Catalog.Upsert(Source);
            Access=new(Sql.Configuration);Access.SetGrant(Admin,Source.Id,"repo",RepositoryAccessStore.Actor(Reader),true);
            Resolver=new(Access,Catalog);Policy=Resolver.Resolve(Reader,new(Source.Id,"repo",Sha),AgenticRepositoryEvidenceTests.Policy());
            Cache=new(Sql.Configuration,Sql.Protection,Resolver);
        }
        public Guid Run(string sha=Sha,string repo="repo")=>Db.StartReview(new(Source.Id,repo,1,"fixture",sha,"https://example.invalid","fixture"),"fixture");
        public void Dispose()=>Sql.Dispose();
    }
    [SqlServerFact]
    public void MigrationAndRepeatedRefreshAreIdempotentAndContentIsProtected()
    {
        using var f=new Fixture();f.Db.Initialize();
        var first=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));Assert.Equal(RepositorySnapshotState.Incomplete,first.State);
        f.Cache.PutFile(f.Reader,f.Policy,first.Id,File());var original=Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,first.Id));
        var second=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));f.Cache.PutFile(f.Reader,f.Policy,second.Id,File());
        Assert.Equal(first.Id,second.Id);Assert.Equal(original,Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,second.Id)));
        Assert.Equal(RepositorySnapshotState.Complete,f.Cache.ReadSnapshot(f.Reader,f.Policy,first.Id).State);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepositorySnapshots"));Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks WHERE ProtectedContent LIKE '%synthetic-cache-canary%'"));
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-repository-evidence-v1'"));
        Assert.Equal("synthetic-cache-canary\r\nsecond\n",original.Text);Assert.Equal(2,original.EndLine);
    }
    [SqlServerFact]
    public void CacheKeysAndReadsIsolateShaPolicySourceRepositoryAndIndexVersion()
    {
        using var f=new Fixture();var first=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));f.Cache.PutFile(f.Reader,f.Policy,first.Id,File());
        var nextPolicy=f.Resolver.Resolve(f.Reader,f.Policy.Scope with {HeadSha=NextSha},Policy());
        var next=f.Cache.Begin(f.Reader,nextPolicy,Manifest(NextSha,paths:["File.cs"]));Assert.NotEqual(first.Id,next.Id);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(f.Reader,nextPolicy,first.Id));
        var restricted=f.Resolver.Resolve(f.Reader,f.Policy.Scope,Policy(2));Assert.NotEqual(first.CacheKey,RepositoryEvidenceStore.CacheKey(restricted,Sha));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadSnapshot(f.Reader,restricted,first.Id));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(f.Reader,f.Policy with {Policy=f.Policy.Policy with {MaxTokens=99999}},first.Id));
        var versioned=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]),indexVersion:2);Assert.NotEqual(first.Id,versioned.Id);
        Assert.Empty(f.Cache.ReadChunks(f.Reader,f.Policy,versioned.Id));
        f.Access.SetGrant(f.Admin,f.Source.Id,"other",RepositoryAccessStore.Actor(f.Reader),true);
        var other=f.Resolver.Resolve(f.Reader,f.Policy.Scope with {RepositoryId="other"},Policy());
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadSnapshot(f.Reader,other,first.Id));
        f.Source.BaseUrl="https://other.invalid";f.Catalog.Upsert(f.Source);Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(f.Reader,f.Policy,first.Id));
    }
    [SqlServerFact]
    public void PartialAndPendingInventoryNeverBecomeCompleteAndTombstonesCannotBeRead()
    {
        using var f=new Fixture();var snapshot=f.Cache.Begin(f.Reader,f.Policy,Manifest(coverage:CoverageState.Partial,paths:["One.cs","Two.cs"]));
        f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File("One.cs"));Assert.Equal(RepositorySnapshotState.Incomplete,f.Cache.ReadSnapshot(f.Reader,f.Policy,snapshot.Id).State);
        f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["One.cs","Two.cs"]));Assert.Equal(RepositorySnapshotState.Incomplete,f.Cache.ReadSnapshot(f.Reader,f.Policy,snapshot.Id).State);
        f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,new("Two.cs",Sha,RepositoryReadState.Unavailable));Assert.Equal(RepositorySnapshotState.Incomplete,f.Cache.ReadSnapshot(f.Reader,f.Policy,snapshot.Id).State);
        f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File("Two.cs"));Assert.Equal(RepositorySnapshotState.Complete,f.Cache.ReadSnapshot(f.Reader,f.Policy,snapshot.Id).State);
        var old=Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id),c=>c.Path=="One.cs");
        var shrunk=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["Two.cs"]));Assert.Equal(RepositorySnapshotState.Complete,shrunk.State);
        Assert.DoesNotContain(f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id),c=>c.Id==old.Id);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks WHERE Tombstoned=1"));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.LinkEvidence(f.Reader,f.Policy,snapshot.Id,old.Id,f.Run()));
    }
    [SqlServerFact]
    public void RemovedFileAtNextShaNeverReturnsPreviousContentAndUntrustedHashInvalidatesSnapshot()
    {
        using var f=new Fixture();var initial=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));f.Cache.PutFile(f.Reader,f.Policy,initial.Id,File());
        var current=f.Resolver.Resolve(f.Reader,f.Policy.Scope with {HeadSha=NextSha},Policy());var next=f.Cache.Begin(f.Reader,current,Manifest(NextSha,paths:["File.cs"]));
        f.Cache.PutFile(f.Reader,current,next.Id,new("File.cs",NextSha,RepositoryReadState.Missing));Assert.Empty(f.Cache.ReadChunks(f.Reader,current,next.Id));
        Assert.Equal(RepositorySnapshotState.Complete,f.Cache.ReadSnapshot(f.Reader,current,next.Id).State);
        Assert.Throws<InvalidOperationException>(()=>f.Cache.PutFile(f.Reader,f.Policy,initial.Id,File(text:"different pinned content")));
        Assert.Equal(RepositorySnapshotState.Invalidated,f.Cache.ReadSnapshot(f.Reader,f.Policy,initial.Id).State);
        Assert.Throws<InvalidOperationException>(()=>f.Cache.ReadChunks(f.Reader,f.Policy,initial.Id));
    }
    [SqlServerFact]
    public void EvidenceIsRunScopedIdempotentAndReviewDeletionKeepsSharedIndex()
    {
        using var f=new Fixture();var snapshot=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File());
        var chunk=Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id));var run=f.Run();
        var task=f.Db.CreateReviewStepStore().Begin(run,Sha,"fixture","fixture","synthetic",Guid.NewGuid())!.TaskId;
        var evidence=f.Cache.LinkEvidence(f.Reader,f.Policy,snapshot.Id,chunk.Id,run,task);
        Assert.Equal(evidence,f.Cache.LinkEvidence(f.Reader,f.Policy,snapshot.Id,chunk.Id,run,task));
        Assert.Equal(chunk.ContentHash,evidence.Content.ContentHash);Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewEvidence"));Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.EvidenceLinks"));
        Assert.ThrowsAny<Exception>(()=>f.Cache.LinkEvidence(f.Reader,f.Policy,snapshot.Id,chunk.Id,f.Run(NextSha)));
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewEvidence"));
        f.Db.FinishReview(run,"Completed",0,[]);Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(run));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewEvidence"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.EvidenceLinks"));
        Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id));
    }
    [SqlServerFact]
    public void RevocationRegrantAndCrossActorCannotRecoverCachedText()
    {
        using var f=new Fixture();var snapshot=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File());
        f.Access.SetGrant(f.Admin,f.Source.Id,"repo",RepositoryAccessStore.Actor(f.Reader),false);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id));
        f.Access.SetGrant(f.Admin,f.Source.Id,"repo",RepositoryAccessStore.Actor(f.Reader),true);
        var fresh=f.Resolver.Resolve(f.Reader,f.Policy.Scope,Policy());Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(f.Reader,fresh,snapshot.Id));
        var other=User("other");f.Access.SetGrant(f.Admin,f.Source.Id,"repo",RepositoryAccessStore.Actor(other),true);
        var otherPolicy=f.Resolver.Resolve(other,f.Policy.Scope,Policy());Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(other,otherPolicy,snapshot.Id));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.ReadChunks(new ClaimsPrincipal(),f.Policy,snapshot.Id));
    }
    [SqlServerFact]
    public void InvalidRangeOrScopeAndSqlFailureRollBackFileAndChunkUpdates()
    {
        using var f=new Fixture();var snapshot=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File());
        var original=Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id));
        Assert.Throws<ArgumentException>(()=>f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File(),[new(1,999,EvidenceSourceKind.HeadCode)]));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File(sha:NextSha)));
        f.Sql.Execute("CREATE TRIGGER dbo.FixtureChunkFailure ON dbo.ContextChunks AFTER INSERT AS THROW 51050,N'fixture failure',1;");
        Assert.ThrowsAny<Exception>(()=>f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File(),[new(1,1,EvidenceSourceKind.HeadCode)]));
        Assert.Equal(original,Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,snapshot.Id)));
        Assert.Equal(RepositorySnapshotState.Complete,f.Cache.ReadSnapshot(f.Reader,f.Policy,snapshot.Id).State);
    }
    [SqlServerFact]
    public async Task ConcurrentRefreshCreatesOneSnapshotAndOneLogicalChunk()
    {
        using var f=new Fixture();var snapshots=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"])))));
        Assert.Equal(snapshots[0].Id,snapshots[1].Id);
        await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>f.Cache.PutFile(f.Reader,f.Policy,snapshots[0].Id,File()))));
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks"));
    }
    [SqlServerFact]
    public async Task RefreshPipelineUsesAuthorizedReaderAndKeepsOutageIncomplete()
    {
        using var f=new Fixture();var provider=new SyntheticRepository();
        var refresher=new RepositorySnapshotRefresher(new(f.Resolver,f.Catalog,[provider]),f.Cache);
        var first=await refresher.RefreshAsync(f.Reader,f.Policy,Sha,default);
        Assert.Equal(RepositorySnapshotState.Complete,first.State);Assert.Equal(2,f.Cache.ReadChunks(f.Reader,f.Policy,first.Id).Count);
        var again=await refresher.RefreshAsync(f.Reader,f.Policy,Sha,default);Assert.Equal(first.Id,again.Id);
        Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks"));
        provider.FailSecond=true;var failed=await refresher.RefreshAsync(f.Reader,f.Policy,Sha,default);
        Assert.Equal(RepositorySnapshotState.Incomplete,failed.State);Assert.Single(f.Cache.ReadChunks(f.Reader,f.Policy,first.Id));
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>refresher.RefreshAsync(f.Reader,f.Policy,Sha,cancel.Token));
    }
    [SqlServerFact]
    public void ChunkStorageQuotaRejectsOverlappingCopiesAndRollsBackAtomically()
    {
        using var f=new Fixture();var snapshot=f.Cache.Begin(f.Reader,f.Policy,Manifest(paths:["File.cs"]));
        var text=new string('a',524288)+"\n"+new string('b',524286)+"\n";
        Assert.ThrowsAny<Exception>(()=>f.Cache.PutFile(f.Reader,f.Policy,snapshot.Id,File(text:text),
            [new(1,2,EvidenceSourceKind.HeadCode),new(1,2,EvidenceSourceKind.Documentation),new(1,1,EvidenceSourceKind.HeadCode)]));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks"));
        Assert.Equal(RepositorySnapshotState.Incomplete,f.Cache.ReadSnapshot(f.Reader,f.Policy,snapshot.Id).State);
    }
    private sealed class SyntheticRepository:ISourceControlProvider
    {
        public string Kind=>"GitLab";public bool FailSecond;
        public Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection c,RepositoryTreeRequest r,CancellationToken ct)
            =>Task.FromResult(Manifest(r.Sha,paths:["One.cs","Two.cs"]));
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)
            =>Task.FromResult(FailSecond && r.Path=="Two.cs" ? new(r.Path,r.Sha,RepositoryReadState.Unavailable) : File(r.Path,sha:r.Sha));
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
}
