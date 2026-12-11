using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticLexicalRetrievalTests
{
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Base="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static LexicalQuery Query(int tokens=4000,int files=10,int reads=10)=>new(["OrderService.cs"],["Submit"],["order"],files,tokens,reads);
    private static ClaimsPrincipal User(string name,bool admin=false)=>new(new ClaimsIdentity(admin?
        [new Claim(ClaimTypes.NameIdentifier,name),new Claim(ClaimTypes.Role,"Admin")]:[new Claim(ClaimTypes.NameIdentifier,name)],"fixture"));
    private sealed class Repository:ISourceControlProvider
    {
        public string Kind=>"GitLab";public int TreeReads,FileReads;public bool FailCaller,FailTree;public Action? AfterFile;
        public Dictionary<string,string> Files {get;}=new(StringComparer.Ordinal)
        {
            ["OrderService.cs"]="public class OrderService\n{\n public void Submit()\n {\n  Validate();\n }\n private void Validate() { }\n}\n",
            ["IOrderService.cs"]="public interface IOrderService\n{\n void Submit();\n}\n",
            ["Checkout.cs"]="public class Checkout\n{\n public void Pay(IOrderService order)\n {\n  order.Submit();\n }\n}\n",
            ["tests/OrderServiceTests.cs"]="public class OrderServiceTests\n{\n public void RejectInvalidOrder()\n {\n  new OrderService().Submit();\n }\n}\n",
            ["Unrelated.cs"]="public class Unrelated { public void Run() { } }\n"
        };
        public Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection c,RepositoryTreeRequest r,CancellationToken ct)
        {TreeReads++;return Task.FromResult(new RepositoryTreeResult(r.Sha,FailTree?CoverageState.Unavailable:CoverageState.Complete,FailTree?[]:Files.Keys.Reverse().Select(p=>new RepositoryTreeEntry(p,Sha,null)).ToArray()));}
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)
        {
            FileReads++;AfterFile?.Invoke();
            return Task.FromResult(FailCaller && r.Path=="Checkout.cs"?new(r.Path,r.Sha,RepositoryReadState.Unavailable):
                new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,Files[r.Path],ReviewStepStore.Hash(Files[r.Path])));
        }
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public ClaimsPrincipal Reader {get;}=User("reader");public ClaimsPrincipal Admin {get;}=User("admin",true);
        public SourceConnection Source {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};
        public RepositoryAccessStore Access {get;}public RepositoryPolicyResolver Resolver {get;}public RepositoryEvidenceStore Cache {get;}
        public AuthorizedRetrievalPolicy Policy {get;}public LexicalRepositoryRetriever Retriever {get;}public Repository Repo {get;}=new();
        public Fixture()
        {
            var db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,db);catalog.Upsert(Source);
            Access=new(Sql.Configuration);Access.SetGrant(Admin,Source.Id,"repo",RepositoryAccessStore.Actor(Reader),true);
            Resolver=new(Access,catalog);Policy=Resolver.Resolve(Reader,new(Source.Id,"repo",Sha,Base),
                new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.BaseCode,EvidenceSourceKind.Test,EvidenceSourceKind.Documentation},[],20,20000));
            Cache=new(Sql.Configuration,Sql.Protection,Resolver);Retriever=new(new(Resolver,catalog,[Repo]),Cache,Resolver);
        }
        public void Dispose()=>Sql.Dispose();
    }
    [SqlServerFact]
    public async Task OptionalAdapterAbsencePreservesActualSqlEvidenceAndExplicitCoverage()
    {
        using var f=new Fixture();var router=new OptionalRepositoryRetriever(f.Retriever,f.Resolver,[]);
        var result=await router.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),default,Enum.GetValues<OptionalRepositoryAdapterKind>().ToHashSet());
        Assert.Equal(CoverageState.Partial,result.Coverage);Assert.Equal(CoverageState.Complete,result.Lexical.Coverage);
        Assert.Contains(result.Lexical.Chunks,c=>c.Chunk.Path=="Checkout.cs");
        Assert.Contains(result.Lexical.Chunks,c=>c.Chunk.Path=="tests/OrderServiceTests.cs");
        Assert.Equal(2,result.Adapters.Count(a=>a.State==OptionalRepositoryAdapterState.Unavailable));
        f.Access.SetGrant(f.Admin,f.Source.Id,"repo",RepositoryAccessStore.Actor(f.Reader),false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>router.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),default));
    }
    [SqlServerFact]
    public async Task OnDemandFindsCallerInterfaceAndTestsBeyondDiffAndReusesCompleteCache()
    {
        using var f=new Fixture();var result=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        Assert.Equal(CoverageState.Complete,result.Coverage);Assert.Equal(5,result.FileReads);
        Assert.Contains(result.Chunks,c=>c.Chunk.Path=="Checkout.cs" && c.Reasons.Contains("symbol-reference"));
        Assert.Contains(result.Chunks,c=>c.Chunk.Path=="IOrderService.cs");
        Assert.Contains(result.Chunks,c=>c.Chunk.Path=="tests/OrderServiceTests.cs" && c.Chunk.Kind==EvidenceSourceKind.Test);
        Assert.DoesNotContain(result.Chunks,c=>c.Chunk.Path=="Unrelated.cs");
        Assert.All(result.Chunks,c=>{Assert.Equal(Sha,c.Chunk.Sha);Assert.Equal(ReviewStepStore.Hash(c.Chunk.Text),c.Chunk.ContentHash);});
        var again=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        Assert.Equal(0,again.FileReads);Assert.Equal(1,f.Repo.TreeReads);
        Assert.Equal(result.Chunks.Select(c=>c.Chunk.Id),again.Chunks.Select(c=>c.Chunk.Id));
    }
    [SqlServerFact]
    public async Task LimitedPackingIsDeterministicDeduplicatedAndPartial()
    {
        using var f=new Fixture();var full=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        var limited=Query(500,2);var first=LexicalEvidence.Pack(full.SnapshotId,full.Chunks.Select(c=>c.Chunk).Concat(full.Chunks.Select(c=>c.Chunk)),limited,CoverageState.Complete,0);
        var second=LexicalEvidence.Pack(full.SnapshotId,full.Chunks.Select(c=>c.Chunk).Reverse(),limited,CoverageState.Complete,0);
        Assert.NotEmpty(first.Chunks);Assert.Equal(CoverageState.Partial,first.Coverage);Assert.Contains("EvidenceBudget",first.Limitations);
        Assert.True(first.Tokens<=500);Assert.True(first.Chunks.Select(c=>c.Chunk.Path).Distinct().Count()<=2);
        Assert.Equal(first.Chunks.Select(c=>c.Chunk.Id),second.Chunks.Select(c=>c.Chunk.Id));
        Assert.Equal(first.Chunks.Count,first.Chunks.Select(c=>c.Chunk.Id).Distinct().Count());
        var empty=LexicalEvidence.Pack(full.SnapshotId,full.Chunks.Select(c=>c.Chunk),Query(1),CoverageState.Complete,0);
        Assert.Empty(empty.Chunks);Assert.Equal(CoverageState.Partial,empty.Coverage);
    }
    [SqlServerFact]
    public async Task ReadBudgetAndOutageStayPartialAndIncompleteSnapshotResumes()
    {
        using var f=new Fixture();var small=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(reads:1),CancellationToken.None);
        Assert.Equal(1,small.FileReads);Assert.Equal(CoverageState.Partial,small.Coverage);
        f.Repo.FailCaller=true;var failed=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        Assert.Equal(CoverageState.Partial,failed.Coverage);Assert.DoesNotContain(failed.Chunks,c=>c.Chunk.Path=="Checkout.cs");
        f.Repo.FailCaller=false;var recovered=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        Assert.Equal(1,recovered.FileReads);Assert.Equal(CoverageState.Complete,recovered.Coverage);
        Assert.Equal(small.SnapshotId,recovered.SnapshotId);
    }
    [SqlServerFact]
    public async Task BaseEvidenceIsSeparateAndRevocationAndCancellationPreventDelivery()
    {
        using var f=new Fixture();var head=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        var baseline=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Base,Query(),CancellationToken.None);
        Assert.NotEqual(head.SnapshotId,baseline.SnapshotId);Assert.All(baseline.Chunks,c=>Assert.Equal(EvidenceSourceKind.BaseCode,c.Chunk.Kind));
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),cancellation.Token));
        f.Access.SetGrant(f.Admin,f.Source.Id,"repo",RepositoryAccessStore.Actor(f.Reader),false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None));
    }
    [SqlServerFact]
    public async Task UnavailableTreeFallsBackToExplicitPinnedPathAndStaysPartial()
    {
        using var f=new Fixture();f.Repo.FailTree=true;
        var result=await f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None);
        Assert.NotEmpty(result.Chunks);Assert.Equal(1,result.FileReads);Assert.Equal(CoverageState.Partial,result.Coverage);
        Assert.All(result.Chunks,c=>Assert.Equal("OrderService.cs",c.Chunk.Path));
        Assert.Equal(RepositorySnapshotState.Incomplete,f.Cache.ReadSnapshot(f.Reader,f.Policy,result.SnapshotId).State);
    }
    [SqlServerFact]
    public async Task DifferentPartialQueriesCannotGrowSnapshotPastPolicyQuota()
    {
        using var f=new Fixture();var policy=f.Resolver.Resolve(f.Reader,f.Policy.Scope,f.Policy.Policy with {MaxFiles=2});
        var first=await f.Retriever.RetrieveAsync(f.Reader,policy,Sha,Query(),CancellationToken.None);
        var next=await f.Retriever.RetrieveAsync(f.Reader,policy,Sha,Query() with {Paths=["Checkout.cs"]},CancellationToken.None);
        Assert.Equal(first.SnapshotId,next.SnapshotId);Assert.Equal(CoverageState.Partial,next.Coverage);Assert.Contains("CacheCapacity",next.Limitations);
        Assert.True(f.Cache.ReadSnapshot(f.Reader,policy,first.SnapshotId).ExpectedFiles<=2);
    }
    [SqlServerFact]
    public async Task RevocationDuringReadRejectsIndexAndReturnsNoContent()
    {
        using var f=new Fixture();f.Repo.AfterFile=()=>f.Access.SetGrant(f.Admin,f.Source.Id,"repo",RepositoryAccessStore.Actor(f.Reader),false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Retriever.RetrieveAsync(f.Reader,f.Policy,Sha,Query(),CancellationToken.None));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks"));
    }
    [Fact]
    public void ChunkingPreservesCompleteMethodsInterfacesSectionsAndIgnoresQuotedBraces()
    {
        var code="public class C\r\n{\r\n public void Submit()\r\n {\r\n  var s = \"}\"; // {\r\n  Run();\r\n }\r\n}\r\n";
        var blocks=LexicalEvidence.Chunk("C.cs",code,EvidenceSourceKind.HeadCode);
        Assert.Contains(blocks,c=>c.StartLine==3 && c.EndLine==7);
        Assert.Single(LexicalEvidence.Chunk("IC.cs","public interface IC\n{\n void Submit();\n}\n",EvidenceSourceKind.HeadCode));
        var sections=LexicalEvidence.Chunk("rules.md","intro\n# One\na\n# Two\nb\n",EvidenceSourceKind.Documentation);
        Assert.Equal(new[]{(1,1),(2,3),(4,5)},sections.Select(c=>(c.StartLine,c.EndLine)));
    }
    [Fact]
    public void ManyChangedPathsDoNotStarveRelatedFilesAndFocusedDirectoriesAreBounded()
    {
        var changed=Enumerable.Range(0,30).Select(i=>$"src/App/Orders/Commands/Change{i}.cs").ToArray();
        var query=new LexicalQuery(changed,["OrderService"],[]);
        var order=LexicalEvidence.OrderPaths(changed.Concat(["src/Contracts/Orders/IOrderService.cs","src/App/Orders/Queries/Caller.cs"]),query);
        Assert.Contains(order.Take(4),p=>!changed.Contains(p,StringComparer.Ordinal));
        Assert.True(LexicalEvidence.FocusedDirectories(query).Count<=2);
        Assert.Contains("src/App/Orders/Commands",LexicalEvidence.FocusedDirectories(query));
        var chunks=changed.Select(p=>new CachedContextChunk(Guid.NewGuid(),p,Sha,1,1,EvidenceSourceKind.HeadCode,"hash","hash","OrderService();\n"))
            .Append(new(Guid.NewGuid(),"src/Contracts/Orders/IOrderService.cs",Sha,1,1,EvidenceSourceKind.HeadCode,"hash","hash","interface IOrderService {}\n"));
        var packed=LexicalEvidence.Pack(Guid.Empty,chunks,query with {MaxTokens=500,MaxFiles=2},CoverageState.Complete,0);
        Assert.Contains(packed.Chunks,c=>c.Chunk.Path=="src/Contracts/Orders/IOrderService.cs");Assert.Equal(CoverageState.Partial,packed.Coverage);
    }
    [Fact]
    public void SymbolLookupUsesIdentifierBoundariesAndRejectsBadInput()
    {
        var query=new LexicalQuery([], ["Submit"], []);
        Assert.Equal(0,LexicalEvidence.Rank("Other.cs","SubmitLater();",query).Score);
        Assert.True(LexicalEvidence.Rank("Other.cs","Submit();",query).Score>0);
        Assert.Equal(0,LexicalEvidence.Rank("OrderService.cs","}\r\n",Query()).Score);
        Assert.Throws<ArgumentException>(()=>LexicalEvidence.Validate(query with {Paths=["../outside"]}));
        Assert.Throws<ArgumentException>(()=>LexicalEvidence.Validate(query with {MaxTokens=0}));
    }
}
