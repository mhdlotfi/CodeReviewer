using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticToolCitationTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",Base="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private sealed class Provider:ISourceControlProvider
    {
        public string Kind=>"GitLab";public int Reads;public Action? AfterRead;public Dictionary<string,string> Texts {get;}=[];
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)
        {Reads++;AfterRead?.Invoke();var text=Texts.GetValueOrDefault(r.Path,"first\nsecond\nthird\n");return Task.FromResult(new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,text,ReviewStepStore.Hash(text)));}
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
            Policy=Resolver.Resolve(User,new(source.Id,"repo",Head,Base),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.BaseCode,EvidenceSourceKind.Test,EvidenceSourceKind.BusinessRule,EvidenceSourceKind.ReviewMemory},[],20,12000));
            Cache=new(Sql.Configuration,Sql.Protection,Resolver);var reader=new RepositorySourceReader(Resolver,catalog,[Source]);var rules=new BusinessRuleStore(Sql.Configuration,Sql.Protection,Resolver);
            var memory=new ReviewMemorySearch(Sql.Configuration,Resolver,new(Sql.Configuration,Sql.Protection,Resolver,Db),new(Sql.Configuration,Sql.Protection,Resolver,Db));
            Gateway=new(Sql.Configuration,Resolver,reader,Cache,new(reader,Cache,Resolver),new(rules,new(Db),Resolver),Db,memory:memory);Validator=new(Cache,Resolver);
            Run=Db.StartReview(new(source.Id,"repo",1,"fixture",Head,"https://example.invalid","fixture"),"fixture",profile:new());
            Lease=new ReviewStepStore(Sql.Configuration,Sql.Protection).Begin(Run,Head,"tool-test","fixture","synthetic",Guid.NewGuid())!;
        }
        public AuthorizedToolCall Call(BoundReviewTools tools,string sha=Head,ReviewToolKind kind=ReviewToolKind.ReadFileAtSha)
            =>new(Lease.TaskId,kind,Policy.Scope,Policy.Actor,tools.RegisterArguments(new(sha,["File.cs"],[],[])),12000);
        public void Dispose()=>Sql.Dispose();
    }
    private static IReadOnlyDictionary<string,IReadOnlySet<int>> Anchors=>new Dictionary<string,IReadOnlySet<int>> { ["File.cs"]=new HashSet<int>{2} };
    [SqlServerFact]
    public async Task VerifiedRequiresCurrentChangeAndAnExplicitUnsafeCallerWitness()
    {
        using var f=new Fixture();f.Source.Texts["File.cs"]="value.Trim();\n";f.Source.Texts["Caller.cs"]="Invoke(null);\n";
        var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);var e=Assert.Single((await tools.InvokeAsync(f.Call(tools),default)).Evidence);
        var call=new AuthorizedToolCall(f.Lease.TaskId,ReviewToolKind.ReadFileAtSha,f.Policy.Scope,f.Policy.Actor,tools.RegisterArguments(new(Head,["Caller.cs"],[],[])),12000);
        var caller=Assert.Single((await tools.InvokeAsync(call,default)).Evidence);var claim=new AgentClaim(Guid.NewGuid(),AgentClaimKind.FindingCandidate,"فراخوانی null بدون شرط ایمنی",[e.Id]);
        var assessment=new FindingAssessment(claim.Id,FindingDecision.Verified,"caller صریحاً null می‌فرستد","دسترسی به مقدار بدون guard است","مسیر فاقد شرط ایمنی است",
            [new(e.Id,e.Kind,e.Path,1,1,Head,e.Content.ContentHash,"value.Trim();\n"),new(caller.Id,caller.Kind,caller.Path,1,1,Head,caller.Content.ContentHash,"Invoke(null);\n")],[caller.Id]);
        var result=await new FindingVerificationService(f.Cache,f.Validator,f.Resolver).ValidateAsync(f.User,f.Policy,f.Run,claim,assessment,new HashSet<Guid>{e.Id,caller.Id},_=>Task.FromResult<string?>(Head),default);
        Assert.Equal(FindingDecision.Verified,result.Decision);Assert.Equal("IndependentPreconditionAndImpactChecked",result.Reason);Assert.False(result.CanInline);
    }
    [SqlServerFact]
    public async Task IndependentVerificationChecksCounterexampleForgeryDeletionAndFreshness()
    {
        using var f=new Fixture();f.Source.Texts["File.cs"]="value.Trim();\n";f.Source.Texts["Caller.cs"]="if (value is null) return;\nInvoke(value);\n";
        var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);
        var e=Assert.Single((await tools.InvokeAsync(f.Call(tools),default)).Evidence);
        var callerCall=new AuthorizedToolCall(f.Lease.TaskId,ReviewToolKind.ReadFileAtSha,f.Policy.Scope,f.Policy.Actor,tools.RegisterArguments(new(Head,["Caller.cs"],[],[])),12000);
        var caller=Assert.Single((await tools.InvokeAsync(callerCall,default)).Evidence);
        var claim=new AgentClaim(Guid.NewGuid(),AgentClaimKind.FindingCandidate,"ورودی null ممکن است خطا بدهد",[e.Id]);
        var citation=new CitationClaim(e.Id,e.Kind,e.Path,1,1,Head,e.Content.ContentHash,"value.Trim();\n");
        var counter=new CitationClaim(caller.Id,caller.Kind,caller.Path,1,1,Head,caller.Content.ContentHash,"if (value is null) return;\n");
        var assessment=new FindingAssessment(claim.Id,FindingDecision.Rejected,"caller مقدار null را پیش از فراخوانی رد می‌کند","مسیر فراخوانی به ورودی null نمی‌رسد","شرط مخالف در caller موجود است",[citation,counter],[caller.Id]);
        var verifier=new FindingVerificationService(f.Cache,f.Validator,f.Resolver);var delivered=new HashSet<Guid>{e.Id,caller.Id};
        Task<FindingVerification> Check(FindingAssessment a,string? head=Head)=>verifier.ValidateAsync(f.User,f.Policy,f.Run,claim,a,delivered,_=>Task.FromResult(head),default);
        Assert.Equal(FindingDecision.Rejected,(await Check(assessment)).Decision);
        Assert.Equal("IndependentCounterexample",(await Check(assessment)).Reason);
        Assert.Equal(FindingDecision.NeedsHumanReview,(await Check(assessment with{Decision=FindingDecision.Verified,CounterEvidenceIds=[]})).Decision);
        Assert.Equal(FindingDecision.NeedsHumanReview,(await Check(assessment with{Decision=FindingDecision.Verified,Deletion=true})).Decision);
        Assert.Equal(FindingDecision.Rejected,(await Check(assessment with{Decision=FindingDecision.Verified,Citations=[citation with{Quote="invented\n"},counter]})).Decision);
        Assert.Equal(FindingDecision.Rejected,(await Check(assessment with{Citations=[citation with{EvidenceId=Guid.NewGuid()}]})).Decision);
        Assert.Equal(FindingDecision.NeedsHumanReview,(await Check(assessment,Base)).Decision);
        Assert.Equal(FindingDecision.NeedsHumanReview,(await Check(assessment,null)).Decision);
        f.Sql.Execute("UPDATE dbo.ContextChunks SET Tombstoned=1");
        Assert.Equal(FindingDecision.Rejected,(await Check(assessment)).Decision);
    }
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
    public async Task MemoryToolReturnsHistoricalProvenanceWithoutCreatingCurrentCodeWitness()
    {
        using var f=new Fixture();var prior=f.Db.StartReview(new(f.Policy.Scope.ConnectionId,"repo",2,"fixture",Head,"https://example.invalid","fixture"),"fixture","manual");
        f.Db.FinishReview(prior,"Completed",1,[new("Correctness","high",.9,"File.cs",2,"missing guard","failure","add guard")]);
        new ReviewMemoryStore(f.Sql.Configuration,f.Sql.Protection,f.Resolver,f.Db).ImportHistorical(f.User,f.Policy,prior);
        var tools=f.Gateway.Bind(f.User,f.Policy,f.Run,f.Lease);var result=await tools.InvokeAsync(f.Call(tools,kind:ReviewToolKind.SearchReviewMemory),default);
        Assert.NotNull(result.Memory);Assert.Empty(result.Evidence);Assert.Equal(prior,Assert.Single(result.Memory.Hits).Entry.SourceRunId);
        Assert.Equal(MemoryTrust.UnverifiedHistorical,result.Memory.Hits[0].EffectiveTrust);Assert.True(result.Memory.Hits[0].NeedsHeadRevalidation);Assert.Equal(0,f.Source.Reads);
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
