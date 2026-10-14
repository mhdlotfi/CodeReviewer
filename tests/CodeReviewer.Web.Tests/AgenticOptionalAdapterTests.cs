using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticOptionalAdapterTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly RepositoryScope Scope=new(Guid.NewGuid(),"repo",Head);
    private static LexicalQuery Query=>new(["File.cs"],["Submit"],[],2,1000,2);
    private sealed class Adapter(OptionalRepositoryAdapterKind kind,Func<CancellationToken,Task<OptionalAdapterCandidates>> find):IOptionalRepositoryAdapter
    {public OptionalRepositoryAdapterKind Kind=>kind;public Task<OptionalAdapterCandidates> FindAsync(RepositoryScope scope,string sha,LexicalQuery query,CancellationToken ct)=>find(ct);}
    private static Task<LexicalRetrievalResult> Lexical(LexicalQuery query,CancellationToken ct)=>Task.FromResult(new LexicalRetrievalResult(Guid.NewGuid(),CoverageState.Complete,[],0,0,["LexicalCandidatesNotSemanticProof"]));
    [Fact]
    public async Task DefaultsRemainLexicalAndMissingRequestedAdaptersAreExplicit()
    {
        var normal=await OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>(),[],_=>true,Lexical,default);
        Assert.Equal(CoverageState.Complete,normal.Coverage);Assert.All(normal.Adapters,a=>Assert.Equal(OptionalRepositoryAdapterState.Disabled,a.State));
        var missing=await OptionalRetrievalFallback.RunAsync(Scope,Head,Query,Enum.GetValues<OptionalRepositoryAdapterKind>().ToHashSet(),[],_=>true,Lexical,default);
        Assert.Equal(CoverageState.Partial,missing.Coverage);Assert.Equal(CoverageState.Complete,missing.Lexical.Coverage);
        Assert.Equal(2,missing.Adapters.Count(a=>a.State==OptionalRepositoryAdapterState.Unavailable));
        Assert.Contains(missing.Adapters,a=>a.Kind==OptionalRepositoryAdapterKind.Semantic && a.State==OptionalRepositoryAdapterState.Disabled);
    }
    [Fact]
    public async Task AdapterOutageFallsBackWithoutLoggingItsExceptionOrChangingBudget()
    {
        var adapter=new Adapter(OptionalRepositoryAdapterKind.Roslyn,_=>throw new HttpRequestException("synthetic sensitive body"));
        var result=await OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>{adapter.Kind},[adapter],_=>true,(q,ct)=>
        {Assert.Equal(Query.Paths,q.Paths);Assert.Equal(Query.Symbols,q.Symbols);Assert.Equal(Query.MaxTokens,q.MaxTokens);Assert.Equal(Query.MaxFileReads,q.MaxFileReads);return Lexical(q,ct);},default);
        Assert.Equal(CoverageState.Partial,result.Coverage);Assert.Equal("LookupUnavailable",result.Adapters[0].Reason);
    }
    [Fact]
    public async Task CandidatesAreScopeBoundAndOnlyAuthorizedPathsReachLexical()
    {
        foreach(var candidate in new[]{new OptionalAdapterCandidates(Scope with {RepositoryId="other"},Head,["Caller.cs"]),new(Scope,new string('b',40),["Caller.cs"]),new(Scope,Head,[".env"])})
        {
            var adapter=new Adapter(OptionalRepositoryAdapterKind.WorkItem,_=>Task.FromResult(candidate));var called=false;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>{adapter.Kind},[adapter],RepositoryContentSafety.AllowsPath,(q,ct)=>{called=true;return Lexical(q,ct);},default));
            Assert.False(called);
        }
        var valid=new Adapter(OptionalRepositoryAdapterKind.WorkItem,_=>Task.FromResult(new OptionalAdapterCandidates(Scope,Head,["Caller.cs","Caller.cs"])));
        await OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>{valid.Kind},[valid],_=>true,(q,ct)=>
        {Assert.Equal(new[]{"File.cs","Caller.cs"},q.Paths);Assert.Equal(Query.MaxTokens,q.MaxTokens);Assert.Equal(Query.MaxFileReads,q.MaxFileReads);return Lexical(q,ct);},default);
    }
    [Fact]
    public async Task SemanticCannotDispatchEvenWhenRegisteredAndRequested()
    {
        var adapter=new Adapter(OptionalRepositoryAdapterKind.Semantic,_=>throw new Exception("must never dispatch"));
        var result=await OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>{adapter.Kind},[adapter],_=>true,Lexical,default);
        Assert.Equal(CoverageState.Partial,result.Coverage);Assert.Equal("EvaluationGateRequired",result.Adapters.Single(a=>a.Kind==adapter.Kind).Reason);
    }
    [Fact]
    public async Task CancellationDoesNotTurnIntoFallbackSuccess()
    {
        using var cancel=new CancellationTokenSource();
        var adapter=new Adapter(OptionalRepositoryAdapterKind.Roslyn,ct=>{cancel.Cancel();return Task.FromCanceled<OptionalAdapterCandidates>(cancel.Token);});
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>{adapter.Kind},[adapter],_=>true,Lexical,cancel.Token));
    }
    [Fact]
    public async Task TimeoutIsBoundedAndUnavailableLexicalNeverBecomesComplete()
    {
        var adapter=new Adapter(OptionalRepositoryAdapterKind.Roslyn,ct=>new TaskCompletionSource<OptionalAdapterCandidates>().Task);
        var result=await OptionalRetrievalFallback.RunAsync(Scope,Head,Query,new HashSet<OptionalRepositoryAdapterKind>{adapter.Kind},[adapter],_=>true,
            (q,ct)=>Task.FromResult(new LexicalRetrievalResult(Guid.Empty,CoverageState.Unavailable,[],0,0,["SourceUnavailable"])),default);
        Assert.Equal(CoverageState.Unavailable,result.Coverage);Assert.Equal("LookupUnavailable",result.Adapters[0].Reason);
    }
}
