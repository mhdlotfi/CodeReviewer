using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record AgenticRunContext(RepositoryScope Scope,string Actor,Guid GrantRevision,string PolicyHash,string SourceFingerprint,
    EvidenceSourceKind[] Sources,string[] ExcludedPrefixes,int MaxFiles,int MaxTokens,bool PublishAllowed)
{
    public AuthorizedRetrievalPolicy Policy()=>new(Scope,Actor,GrantRevision,new(true,Sources.ToHashSet(),ExcludedPrefixes,MaxFiles,MaxTokens),PolicyHash,SourceFingerprint);
    public static AgenticRunContext Freeze(AuthorizedRetrievalPolicy policy,bool publish)=>new(policy.Scope,policy.Actor,policy.GrantRevision,policy.Hash,policy.SourceFingerprint,
        policy.Policy.Sources.Order().ToArray(),policy.Policy.ExcludedPrefixes.ToArray(),policy.Policy.MaxFiles,policy.Policy.MaxTokens,publish);
}

public sealed class AgenticRunContextStore(SqlDataStore database,IDataProtectionProvider protection,RepositoryPolicyResolver policies)
{
    private sealed record ProtectedContext(string Ciphertext);
    private IDataProtector Protector(Guid run)=>protection.CreateProtector("CodeReviewer.AgenticRunContext.v1",run.ToString("N"));
    public AgenticRunContext? Read(ClaimsPrincipal user,Guid run)
    {
        var review=database.History(id:run,includeDetails:false).Single();
        var value=database.ReadSnapshot<ProtectedContext>(review.MergeRequest.ConnectionId,$"agentic-context:{run}");
        if(value is null)return null;
        var context=JsonSerializer.Deserialize<AgenticRunContext>(Protector(run).Unprotect(value.Ciphertext)) ?? throw new UnauthorizedAccessException();
        if(context.Scope.ConnectionId!=review.MergeRequest.ConnectionId || context.Scope.RepositoryId!=review.MergeRequest.RepositoryId || context.Scope.HeadSha!=review.MergeRequest.Sha)
            throw new UnauthorizedAccessException("محدودهٔ گزارش ناسازگار است.");
        policies.Revalidate(user,context.Policy());return context;
    }
    public AgenticRunContext Create(ClaimsPrincipal user,Guid run,AuthorizedRetrievalPolicy policy,bool publish)
    {
        var existing=Read(user,run);if(existing is not null)return existing;
        policies.Revalidate(user,policy);database.AssertReviewOwnership();
        var context=AgenticRunContext.Freeze(policy,publish);
        database.SaveSnapshot(policy.Scope.ConnectionId,$"agentic-context:{run}",new ProtectedContext(Protector(run).Protect(JsonSerializer.Serialize(context))));return context;
    }
}
