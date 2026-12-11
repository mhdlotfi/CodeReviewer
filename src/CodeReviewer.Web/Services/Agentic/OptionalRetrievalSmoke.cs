using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class OptionalRetrievalSmoke
{
    // Real SQL/provider evidence at an explicit commit. Does not claim the MR's current head or publish.
    public static async Task<bool> RunAsync(IServiceProvider services,IConfiguration config,ReviewRun run,string path,string? sha,CancellationToken ct)
    {
        var user=EngineeringKnowledgeSetup.LocalOwner(config);var scope=new RepositoryScope(run.MergeRequest.ConnectionId,run.MergeRequest.RepositoryId,sha ?? run.MergeRequest.Sha);
        RepositoryReadGuard.Scope(scope.RepositoryId,scope.HeadSha);RepositoryReadGuard.Path(path);
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,scope,
            new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.Documentation},[],20,12000));
        var result=await services.GetRequiredService<OptionalRepositoryRetriever>().RetrieveAsync(user,policy,scope.HeadSha,new([path],[],[],2,6000,2),ct,
            Enum.GetValues<OptionalRepositoryAdapterKind>().ToHashSet());
        var found=result.Lexical.Chunks.Any(c=>c.Chunk.Path==path && c.Chunk.Sha==scope.HeadSha);
        Console.WriteLine(JsonSerializer.Serialize(new {Diagnostic="OptionalRetrievalPinnedCommit",scope.RepositoryId,Sha=scope.HeadSha,
            CurrentMergeRequestHeadChecked=false,ExpectedPathFound=found,Coverage=result.Coverage.ToString(),LexicalCoverage=result.Lexical.Coverage.ToString(),
            result.Lexical.FileReads,Witnesses=result.Lexical.Chunks.Count,Adapters=result.Adapters.Select(a=>new {Kind=a.Kind.ToString(),State=a.State.ToString(),a.Reason}),
            EmbeddingCalls=0,ModelCalls=0,PublicationCalls=0}));
        return found && result.Adapters.Count(a=>a.State==OptionalRepositoryAdapterState.Unavailable)==2 && result.Adapters.Single(a=>a.Kind==OptionalRepositoryAdapterKind.Semantic).State==OptionalRepositoryAdapterState.Disabled;
    }
}
