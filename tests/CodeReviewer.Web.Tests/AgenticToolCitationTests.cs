using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticToolCitationTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Base="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private sealed class Provider:ISourceControlProvider
    {
        public string Kind=>"GitLab";public int Reads;public Action? AfterRead;
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)
        {Reads++;AfterRead?.Invoke();var text="first\nsecond\nthird\n";return Task.FromResult(new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,text,ReviewStepStore.Hash(text)));}
        public Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection c,RepositoryTreeRequest r,CancellationToken ct)=>Task.FromResult(new RepositoryTreeResult(r.Sha,CoverageState.Complete,[new("File.cs",Head,null)]));
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public Guid Run {get;}public ReviewStepLease Lease {get;}
        public ClaimsPrincipal User {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"reader"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public AuthorizedRetrievalPolicy Policy {get;}public RepositoryPolicyResolver Resolver {get;}public RepositoryEvidenceStore Cache {get;}
        public ReviewToolGateway Gateway {get;}public CitationValidator Validator {get;}public Provider Source {get;}=new();
        public Fixture()
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);var source=new SourceConnection {Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};catalog.Upsert(source);
            var access=new RepositoryAccessStore(Sql.Configuration);access.SetGrant(User,source.Id,"repo",RepositoryAccessStore.Actor(User),true);Resolver=new(access,catalog);
            Policy=Resolver.Resolve(User,new(source.Id,"repo",Head,Base),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.BaseCode,EvidenceSourceKind.Test,EvidenceSourceKind.BusinessRule},[],20,12000));
            Cache=new(Sql.Configuration,Sql.Protection,Resolver);var reader=new RepositorySourceReader(Resolver,catalog,[Source]);var rules=new BusinessRuleStore(Sql.Configuration,Sql.Protection,Resolver);
            Gateway=new(Sql.Configuration,Resolver,reader,Cache,new(reader,Cache,Resolver),new(rules,new(Db),Resolver),Db);Validator=new(Cache,Resolver);
            Run=Db.StartReview(new(source.Id,"repo",1,"fixture",Head,"https://example.invalid","fixture"),"fixture",profile:new());
            Lease=new ReviewStepStore(Sql.Configuration,Sql.Protection).Begin(Run,Head,"tool-test","fixture","synthetic",Guid.NewGuid())!;
        }
        public AuthorizedToolCall Call(BoundReviewTools tools,string sha=Head,ReviewToolKind kind=ReviewToolKind.ReadFileAtSha)
            =>new(Lease.TaskId,kind,Policy.Scope,Policy.Actor,tools.RegisterArguments(new(sha,["File.cs"],[],[])),12000);
        public void Dispose()=>Sql.Dispose();
    }
    private static IReadOnlyDictionary<string,IReadOnlySet<int>> Anchors=>new Dictionary<string,IReadOnlySet<int>> { ["File.cs"]=new HashSet<int>{2} };
    [SqlServerFact]
    public async Task RealWitnessSupportsOnlyExactQuoteAndTrustedAddedLine()
    {
        using var f=new Fixture();var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);var result=await tools.InvokeAsync(f.Call(tools),default);
        var evidence=Assert.Single(result.Evidence);Assert.Equal(EvidenceSourceKind.HeadCode,evidence.Kind);
        var claim=new CitationClaim(evidence.Id,evidence.Kind,evidence.Path,2,2,Head,evidence.Content.ContentHash,"second\n");
        var valid=await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim,_=>Task.FromResult<string?>(Head),Anchors,default);
        Assert.True(valid.ValidWitness);Assert.True(valid.CanInline);Assert.Equal("ValidQuoteNotVerifiedFinding",valid.Reason);
        foreach(var bad in new[]{claim with {StartLine=50,EndLine=50},claim with {ContentHash=new string('0',64)},claim with {Quote="invented\n"},claim with {Kind=EvidenceSourceKind.BaseCode},claim with {EvidenceId=Guid.NewGuid()},claim with {SourceVersion=Base}})
            Assert.False((await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,bad,_=>Task.FromResult<string?>(Head),Anchors,default)).ValidWitness);
        Assert.False((await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim,_=>Task.FromResult<string?>(Base),Anchors,default)).ValidWitness);
        var unavailable=await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim,_=>throw new HttpRequestException("synthetic outage"),Anchors,default);
        Assert.False(unavailable.ValidWitness);Assert.False(unavailable.CanInline);Assert.Equal("HeadUnavailable",unavailable.Reason);
        Assert.False((await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim with {StartLine=1,EndLine=1,Quote="first\n"},_=>Task.FromResult<string?>(Head),Anchors,default)).CanInline);
    }
    [SqlServerFact]
    public async Task WitnessInvalidatedDuringFinalHeadObservationCannotSupportVerification()
    {
        using var f=new Fixture();var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);
        var evidence=Assert.Single((await tools.InvokeAsync(f.Call(tools),default)).Evidence);
        var claim=new CitationClaim(evidence.Id,evidence.Kind,evidence.Path,2,2,Head,evidence.Content.ContentHash,"second\n");
        var observations=0;
        var result=await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim,_=>
        {
            if(++observations==2) f.Sql.Execute("UPDATE dbo.ContextChunks SET Tombstoned=1");
            return Task.FromResult<string?>(Head);
        },Anchors,default);
        Assert.Equal(2,observations);Assert.False(result.ValidWitness);Assert.False(result.CanSupportVerification);
        Assert.False(result.CanInline);Assert.Equal("MissingAuthorizedWitness",result.Reason);
    }
    [SqlServerFact]
    public async Task BaseOrDeletionQuoteNeverGrantsInlineOrCurrentFindingVerification()
    {
        using var f=new Fixture();var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);var evidence=Assert.Single((await tools.InvokeAsync(f.Call(tools,Base),default)).Evidence);
        var claim=new CitationClaim(evidence.Id,EvidenceSourceKind.BaseCode,"File.cs",1,1,Base,evidence.Content.ContentHash,"first\n",true);
        var valid=await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim,_=>Task.FromResult<string?>(Head),Anchors,default);
        Assert.True(valid.ValidWitness);Assert.False(valid.CanInline);Assert.False(valid.CanSupportVerification);
        Assert.False((await f.Validator.ValidateAsync(f.User,f.Policy,f.Run,claim with {Deletion=false},_=>Task.FromResult<string?>(Head),Anchors,default)).CanSupportVerification);
    }
    [SqlServerFact]
    public async Task ScopeActorArgumentHashAndCallBudgetAreEnforcedBeforeFetch()
    {
        using var f=new Fixture();var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease,3);var call=f.Call(tools);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>tools.InvokeAsync(call with {ActorReference="forged"},default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>tools.InvokeAsync(call with {Scope=f.Policy.Scope with {RepositoryId="other"}},default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>tools.InvokeAsync(call with {Arguments=call.Arguments with {ContentHash=new string('0',64)}},default));
        await Assert.ThrowsAsync<ModelRequestFailure>(()=>tools.InvokeAsync(call,default));Assert.Equal(0,f.Source.Reads);
        var another=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>another.InvokeAsync(call,default));
    }
    [SqlServerFact]
    public async Task LateToolResultAfterLeaseLossCannotCreateEvidence()
    {
        using var f=new Fixture();var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);var call=f.Call(tools);
        f.Source.AfterRead=()=>f.Sql.Execute("UPDATE dbo.AgentTasks SET State='Cancelled' WHERE Id=@id",("@id",f.Lease.TaskId));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>tools.InvokeAsync(call,default));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewEvidence"));
    }
    [SqlServerFact]
    public async Task BusinessToolReturnsScopedKnowledgeWithoutInventingCodeWitness()
    {
        using var f=new Fixture();var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);
        var result=await tools.InvokeAsync(f.Call(tools,kind:ReviewToolKind.GetBusinessRules),default);
        Assert.NotNull(result.Knowledge);Assert.Empty(result.Evidence);Assert.Equal(CoverageState.Partial,result.Coverage);
        Assert.Contains(result.Knowledge.Questions,q=>q.Code=="UnknownBusinessKnowledge");Assert.Equal(0,f.Source.Reads);
    }
}
