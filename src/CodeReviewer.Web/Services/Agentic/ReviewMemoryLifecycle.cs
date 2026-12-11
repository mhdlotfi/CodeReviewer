using System.Security.Claims;
using Microsoft.Data.SqlClient;
namespace CodeReviewer.Web.Services.Agentic;
public sealed class ReviewMemoryLifecycle(IConfiguration config,RepositoryPolicyResolver policies)
{
    public int RevokeRun(ClaimsPrincipal owner,AuthorizedRetrievalPolicy policy,Guid run)
    {
        policies.Revalidate(owner,policy);if(!owner.IsInRole("Admin") || !policy.Policy.Sources.Contains(EvidenceSourceKind.ReviewMemory))throw new UnauthorizedAccessException("مجوز revoke لازم است.");
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);q.Parameters.AddWithValue("@actor",policy.Actor);q.Parameters.AddWithValue("@revision",policy.GrantRevision);
        q.CommandText="SELECT COUNT(*) FROM dbo.ReviewRuns r WITH(UPDLOCK,HOLDLOCK) JOIN dbo.RepositoryAccessGrants g WITH(HOLDLOCK) ON g.ConnectionId=@connection AND g.RepositoryId=@repo AND g.Actor COLLATE Latin1_General_100_BIN2=@actor AND g.Revision=@revision WHERE r.Id=@run AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
        if(Convert.ToInt32(q.ExecuteScalar())!=1)throw new UnauthorizedAccessException("سابقه یا مجوز نامعتبر است.");
        q.CommandText="WITH roots AS(SELECT Id FROM dbo.ReviewMemoryEntries WHERE SourceRunId=@run UNION ALL SELECT child.Id FROM dbo.ReviewMemoryEntries child JOIN roots parent ON child.SupersedesId=parent.Id WHERE child.SourceRunId<>@run) UPDATE m SET Status='Revoked' FROM dbo.ReviewMemoryEntries m JOIN roots x ON x.Id=m.Id WHERE m.Status='Active' OPTION(MAXRECURSION 100);";
        var count=q.ExecuteNonQuery();policies.Revalidate(owner,policy);tx.Commit();policies.Revalidate(owner,policy);return count;
    }
}
