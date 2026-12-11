using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record RepositoryToolArguments(string Sha,IReadOnlyList<string> Paths,IReadOnlyList<string> Symbols,IReadOnlyList<string> Keywords,int MaxFiles=5,int MaxTokens=4000,int MaxFileReads=10,
    IReadOnlyList<string>? Features=null,IReadOnlyList<string>? RuleVersions=null,IReadOnlyList<string>? ErrorFingerprints=null);
public sealed class ReviewToolGateway(IConfiguration config,RepositoryPolicyResolver policies,RepositorySourceReader source,RepositoryEvidenceStore cache,LexicalRepositoryRetriever lexical,BusinessKnowledgeRetriever knowledge,SqlDataStore database,OptionalRepositoryRetriever? optional=null,ReviewMemorySearch? memory=null)
{
    public BoundReviewTools Bind(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,ReviewStepLease lease,int maxCalls=64)
        =>new(this,user,policy,run,lease,maxCalls);
    internal void Guard(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,ReviewStepLease lease)
    {
        policies.Revalidate(user,policy);using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        ReviewLeaseContext.Guard(q,run);
        q.CommandText="SELECT COUNT(*) FROM dbo.AgentTasks t JOIN dbo.ReviewRuns r ON r.Id=t.RunId WHERE t.RunId=@run AND t.Id=@task AND t.State='Running' AND t.LeaseOwner=@owner AND t.LeaseFence=@fence AND t.LeaseExpiresUtc>SYSUTCDATETIME() AND r.Status='Running' AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo AND JSON_VALUE(r.MergeRequest,'$.Sha')=@head";
        q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@task",lease.TaskId);q.Parameters.AddWithValue("@owner",lease.Owner);q.Parameters.AddWithValue("@fence",lease.Fence);
        q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);q.Parameters.AddWithValue("@head",policy.Scope.HeadSha);
        if(Convert.ToInt32(q.ExecuteScalar())!=1) throw new ReviewLeaseLostException();tx.Commit();
    }
    internal async Task<RetrievalResult> Execute(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,ReviewStepLease lease,AuthorizedToolCall call,RepositoryToolArguments args,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();Guard(user,policy,run,lease);
        InvestigationSafety.ReserveTool(config,run,lease,ReviewStepStore.Hash(JsonSerializer.Serialize(new{call.Tool,args})));
        if(args.Sha!=policy.Scope.HeadSha && args.Sha!=policy.Scope.BaseSha) throw new UnauthorizedAccessException("SHA ابزار خارج از محدوده است.");
        var query=new LexicalQuery(args.Paths,args.Symbols,args.Keywords,Math.Min(args.MaxFiles,AdaptiveExecutionContext.Current?.TopK ?? args.MaxFiles),Math.Min(args.MaxTokens,call.MaxBytes),args.MaxFileReads);LexicalEvidence.Validate(query);
        if(query.Paths.Any(p=>!policy.AllowsPath(p))) throw new UnauthorizedAccessException("مسیر ابزار مجاز نیست.");
        if(call.Tool==ReviewToolKind.SearchReviewMemory)
        {
            if(args.Sha!=policy.Scope.HeadSha) throw new ArgumentException("جست‌وجوی حافظه از scope جاری آغاز می‌شود.");
            if(memory is null) return new(CoverageState.Unavailable,[]);
            var result=memory.Search(user,policy,new(args.Paths,args.Features ?? [],args.Symbols,args.Keywords,args.RuleVersions ?? [],args.ErrorFingerprints ?? [],Math.Min(100,args.MaxFiles),Math.Min(call.MaxBytes,args.MaxTokens)));
            ct.ThrowIfCancellationRequested();Guard(user,policy,run,lease);
            return System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result))<=Math.Min(call.MaxBytes,policy.Policy.MaxTokens)?new(result.Coverage,[],Memory:result):new(CoverageState.Partial,[],Memory:new(CoverageState.Partial,[],["MemoryEnvelopeBudget"],result.ScannedCandidates));
        }
        if(call.Tool==ReviewToolKind.GetBusinessRules)
        {
            if(args.Paths.Count!=1 || args.Sha!=policy.Scope.HeadSha) throw new ArgumentException("دانش بیزینس یک مسیر در head می‌پذیرد.");
            var result=knowledge.Retrieve(user,policy,args.Paths[0],database.History(id:run,includeDetails:false).Single().Profile ?? new());
            var knowledgeBytes=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result));
            Guard(user,policy,run,lease);
            return knowledgeBytes<=Math.Min(call.MaxBytes,policy.Policy.MaxTokens)?new(result.Coverage,[],result):new(CoverageState.Partial,[]);
        }
        Guid snapshot;IReadOnlyList<CachedContextChunk> chunks;CoverageState coverage;IReadOnlyList<OptionalAdapterDiagnostic>? diagnostics=null;
        if(call.Tool==ReviewToolKind.ReadFileAtSha)
        {
            if(args.Paths.Count!=1) throw new ArgumentException("خواندن فایل فقط یک مسیر می‌پذیرد.");
            var path=args.Paths[0];var existing=cache.FindSnapshot(user,policy,args.Sha,LexicalRepositoryRetriever.IndexVersion);
            var file=await source.ReadFileAsync(user,policy,args.Sha,path,Math.Min(65536,call.MaxBytes),ct,LexicalEvidence.Kind(path,args.Sha,policy.Scope));
            Guard(user,policy,run,lease);
            if(file.State!=RepositoryReadState.Found) return new(CoverageState.Partial,[]);
            var state=existing ?? cache.Begin(user,policy,new(args.Sha,CoverageState.Partial,[new(path,"",null)]),LexicalRepositoryRetriever.IndexVersion);
            cache.PutFile(user,policy,state.Id,file,LexicalEvidence.Chunk(path,file.Text!,LexicalEvidence.Kind(path,args.Sha,policy.Scope)));
            snapshot=state.Id;chunks=cache.ReadChunks(user,policy,snapshot).Where(c=>c.Path==path).ToArray();coverage=CoverageState.Complete;
        }
        else if(call.Tool is ReviewToolKind.SearchRepository or ReviewToolKind.FindSymbolReferences or ReviewToolKind.FindRelatedTests)
        {
            if(call.Tool==ReviewToolKind.FindSymbolReferences && args.Symbols.Count==0) throw new ArgumentException("symbol لازم است.");
            var routed=optional is null?null:await optional.RetrieveAsync(user,policy,args.Sha,query,ct);
            var result=routed?.Lexical ?? await lexical.RetrieveAsync(user,policy,args.Sha,query,ct);snapshot=result.SnapshotId;coverage=routed?.Coverage ?? result.Coverage;diagnostics=routed?.Adapters;
            chunks=result.Chunks.Select(c=>c.Chunk).Where(c=>call.Tool!=ReviewToolKind.FindRelatedTests || LexicalEvidence.Kind(c.Path,policy.Scope.HeadSha,policy.Scope)==EvidenceSourceKind.Test).ToArray();
        }
        else return new(CoverageState.Unavailable,[]); // business/memory adapters return versioned typed knowledge through their own service.
        var evidence=new List<EvidenceChunk>();var bytes=0;
        foreach(var chunk in chunks)
        {
            var cost=Encoding.UTF8.GetByteCount(chunk.Text)+Encoding.UTF8.GetByteCount(chunk.Path)+256;
            if(bytes+cost>Math.Min(call.MaxBytes,policy.Policy.MaxTokens)) {coverage=CoverageState.Partial;continue;}
            ct.ThrowIfCancellationRequested();Guard(user,policy,run,lease);
            evidence.Add(cache.LinkEvidence(user,policy,snapshot,chunk.Id,run,lease.TaskId));bytes+=cost;
        }
        Guard(user,policy,run,lease);policies.Revalidate(user,policy);var output=new RetrievalResult(coverage,evidence,Adapters:diagnostics);output.Validate();return output;
    }
}
public sealed class BoundReviewTools : IBoundReviewTools
{
    private readonly ReviewToolGateway gateway;private readonly ClaimsPrincipal user;private readonly AuthorizedRetrievalPolicy policy;
    private readonly Guid run;private readonly ReviewStepLease lease;private readonly int maxCalls;private int calls;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,(ArtifactReference Reference,RepositoryToolArguments Arguments)> arguments=new();
    internal BoundReviewTools(ReviewToolGateway gateway,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,ReviewStepLease lease,int maxCalls)
    {
        if(maxCalls is <1 or >64) throw new ArgumentException("سقف ابزار معتبر نیست.");
        this.gateway=gateway;this.user=user;this.policy=policy;this.run=run;this.lease=lease;this.maxCalls=maxCalls;gateway.Guard(user,policy,run,lease);
    }
    public ArtifactReference RegisterArguments(RepositoryToolArguments input)
    {
        gateway.Guard(user,policy,run,lease);var json=JsonSerializer.Serialize(input);
        if(json.Length>16000 || !RepositoryContentSafety.AllowsContent(json)) throw new ArgumentException("آرگومان ابزار معتبر نیست.");
        var copy=JsonSerializer.Deserialize<RepositoryToolArguments>(json)!;LexicalEvidence.Validate(new(copy.Paths,copy.Symbols,copy.Keywords,copy.MaxFiles,copy.MaxTokens,copy.MaxFileReads));
        var reference=new ArtifactReference(Guid.NewGuid().ToString("N"),ReviewStepStore.Hash(json));arguments[reference.Id]=(reference,copy);return reference;
    }
    public Task<RetrievalResult> InvokeAsync(AuthorizedToolCall call,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();call.Validate();
        if(Interlocked.Increment(ref calls)>maxCalls) throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        if(call.Scope!=policy.Scope || call.TaskId!=lease.TaskId || call.ActorReference!=policy.Actor
            || !arguments.TryGetValue(call.Arguments.Id,out var input) || input.Reference!=call.Arguments)
            throw new UnauthorizedAccessException("درخواست ابزار به invocation مجاز تعلق ندارد.");
        return gateway.Execute(user,policy,run,lease,call,input.Arguments,ct);
    }
}
