using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class RepositorySnapshotRefresher(RepositorySourceReader source,RepositoryEvidenceStore cache)
{
    public async Task<RepositorySnapshotRecord> RefreshAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var manifest=await source.ReadTreeAsync(user,policy,sha,ct);
        var snapshot=cache.Begin(user,policy,manifest);
        foreach(var entry in manifest.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var file=await source.ReadFileAsync(user,policy,sha,entry.Path,65536,ct);
            ct.ThrowIfCancellationRequested();cache.PutFile(user,policy,snapshot.Id,file);
        }
        return cache.ReadSnapshot(user,policy,snapshot.Id);
    }
}
