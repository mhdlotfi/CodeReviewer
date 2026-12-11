using System.Security.Claims;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class ReviewSelectionWaiverService(IConfiguration config, RepositoryPolicyResolver policies)
{
    public void Waive(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest, int itemIndex, string reason)
    {
        policies.Revalidate(user, policy);
        if (!user.IsInRole("Admin")) throw new UnauthorizedAccessException("waiver به نقش مدیر نیاز دارد.");
        if (!ContractGuard.Text(reason, 500)) throw new ArgumentException("دلیل waiver لازم است.");
        using var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("@manifest", manifest); q.Parameters.AddWithValue("@index", itemIndex);
        q.Parameters.AddWithValue("@actor", ReviewInputIdentity.Hash(policy.Actor)); q.Parameters.AddWithValue("@reason", ReviewInputIdentity.Hash(reason));
        q.Parameters.AddWithValue("@connection", policy.Scope.ConnectionId); q.Parameters.AddWithValue("@repo", policy.Scope.RepositoryId);
        q.Parameters.AddWithValue("@grantActor", policy.Actor); q.Parameters.AddWithValue("@grantRevision", policy.GrantRevision);
        q.CommandText = """
            UPDATE i SET State='Waived',WaiverActorHash=@actor,WaiverReasonHash=@reason,Revision=i.Revision+1
            FROM dbo.ReviewPipelineItems i JOIN dbo.ReviewPipelineManifests m ON m.Id=i.ManifestId
            JOIN dbo.ReviewRuns r ON r.Id=m.RunId
            JOIN dbo.RepositoryAccessGrants g ON g.ConnectionId=@connection AND g.RepositoryId=@repo AND g.Actor=@grantActor AND g.Revision=@grantRevision
            WHERE i.ManifestId=@manifest AND i.ItemIndex=@index AND i.SelectionState IN ('Excluded','TooLarge')
              AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection
              AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo;
            """;
        if (q.ExecuteNonQuery() != 1) throw new UnauthorizedAccessException("item قابل waiver نیست یا مجوز تغییر کرده است.");
        tx.Commit(); policies.Revalidate(user, policy);
    }
}
