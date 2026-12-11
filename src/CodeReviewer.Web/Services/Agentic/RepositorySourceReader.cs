using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class RepositorySourceReader(RepositoryPolicyResolver policies,ConnectionCatalogStore catalog,IEnumerable<ISourceControlProvider> providers)
{
    public async Task<string?> ObserveRequestHeadAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,int number,CancellationToken ct)
    {
        var (connection,provider)=Resolve(user,policy,policy.Scope.HeadSha);
        for(var attempt=0;attempt<2;attempt++)try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(15));
            var request=await provider.GetOpenRequestAsync(connection,policy.Scope.RepositoryId,number,deadline.Token).WaitAsync(deadline.Token);
            ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);return request?.Sha;
        }
        catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException){ }
        catch(Exception ex) when(!ct.IsCancellationRequested && ex is InvalidOperationException or NotSupportedException){return null;}
        return null;
    }
    private (SourceConnection Connection,ISourceControlProvider Provider) Resolve(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha)
    {
        policies.Revalidate(user,policy);
        if(sha!=policy.Scope.HeadSha && sha!=policy.Scope.BaseSha) throw new UnauthorizedAccessException("commit خارج از محدوده است.");
        var connection=catalog.Snapshot().Sources.Single(c=>c.Enabled && c.Id==policy.Scope.ConnectionId);
        return (connection,providers.Single(p=>p.Kind==connection.Provider));
    }
    public async Task<RepositoryFileResult> ReadFileAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha,string path,int maxBytes,CancellationToken ct,EvidenceSourceKind? sourceKind=null)
    {
        var (connection,provider)=Resolve(user,policy,sha);RepositoryReadGuard.Path(path);
        var kind=sourceKind ?? (sha==policy.Scope.HeadSha ? EvidenceSourceKind.HeadCode : EvidenceSourceKind.BaseCode);
        if(!policy.AllowsPath(path) || !policy.Policy.Sources.Contains(kind)
            || kind is not (EvidenceSourceKind.HeadCode or EvidenceSourceKind.BaseCode or EvidenceSourceKind.Test or EvidenceSourceKind.Documentation)
            || kind==EvidenceSourceKind.BaseCode && sha!=policy.Scope.BaseSha || kind!=EvidenceSourceKind.BaseCode && sha!=policy.Scope.HeadSha)
            return new(path,sha,RepositoryReadState.Denied);
        var request=new RepositoryFileRequest(policy.Scope.RepositoryId,sha,path,Math.Min(maxBytes,policy.Policy.MaxTokens));request.Validate();
        var result=await provider.ReadFileAtShaAsync(connection,request,ct);ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        if(result.Path!=path || result.Sha!=sha) return new(path,sha,RepositoryReadState.Mismatch);
        if(result.State!=RepositoryReadState.Found) return result with {Text=null,ContentHash=null};
        if(result.Text is null || result.ContentHash!=ReviewStepStore.Hash(result.Text)) return new(path,sha,RepositoryReadState.Mismatch);
        if(System.Text.Encoding.UTF8.GetByteCount(result.Text)>request.MaxBytes) return new(path,sha,RepositoryReadState.TooLarge);
        return RepositoryContentSafety.Filter(result);
    }
    public async Task<RepositoryTreeResult> ReadTreeAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha,CancellationToken ct,string? rootPath=null)
    {
        var (connection,provider)=Resolve(user,policy,sha);
        if(!policy.Policy.Enabled) return new(sha,CoverageState.Disabled,[]);
        if(rootPath is not null) {RepositoryReadGuard.Path(rootPath);if(!policy.AllowsPath(rootPath+"/probe")) return new(sha,CoverageState.Disabled,[]);}
        var result=await provider.ReadTreeAtShaAsync(connection,new(policy.Scope.RepositoryId,sha,Math.Min(policy.Policy.MaxFiles,1000),RootPath:rootPath),ct);
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        if(result.Sha!=sha) return new(sha,CoverageState.Unavailable,[]);
        var entries=result.Entries.Where(e=>policy.AllowsPath(e.Path) && (rootPath is null || e.Path.StartsWith(rootPath+"/",StringComparison.Ordinal))).Take(policy.Policy.MaxFiles).ToArray();
        return result with {Coverage=entries.Length!=result.Entries.Count?CoverageState.Partial:result.Coverage,Entries=entries};
    }
}
