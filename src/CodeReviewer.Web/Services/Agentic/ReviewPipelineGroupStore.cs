using System.Data;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewGroupLease(Guid GroupId, long Fence, bool ShouldRun, ReviewPipelineGroupState State, long UsageTokens);

public sealed class ReviewPipelineGroupStore(IConfiguration config)
{
    private SqlConnection Open() { var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    public ReviewGroupLease Claim(Guid manifest, string fingerprint, Guid owner, TimeSpan duration)
    {
        if (!ContractGuard.Hash(fingerprint) || owner == Guid.Empty || duration <= TimeSpan.Zero) throw new ArgumentException("lease گروه معتبر نیست.");
        using var c = Open(); using var tx = c.BeginTransaction(IsolationLevel.Serializable); using var q = c.CreateCommand(); q.Transaction = tx;
        q.Parameters.AddWithValue("@manifest", manifest); q.Parameters.AddWithValue("@fingerprint", fingerprint);
        q.CommandText = "SELECT Id,State,LeaseFence,LeaseOwner,LeaseExpiresUtc,UsageTokens FROM dbo.ReviewPipelineGroups WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Fingerprint=@fingerprint";
        Guid id; string state; long fence; Guid? currentOwner; DateTime? expiry; long usage;
        using (var r = q.ExecuteReader()) { if (!r.Read()) throw new KeyNotFoundException("گروه یافت نشد."); id = r.GetGuid(0); state = r.GetString(1); fence = r.GetInt64(2); currentOwner = r.IsDBNull(3) ? null : r.GetGuid(3); expiry = r.IsDBNull(4) ? null : r.GetDateTime(4); usage = r.GetInt64(5); }
        if (state is "Completed" or "Reused") { tx.Commit(); return new(id, fence, false, ReviewPipelineGroupState.Reused, usage); }
        if (state == "Running" && expiry > DateTime.UtcNow && currentOwner != owner) throw new DBConcurrencyException("گروه در اختیار worker دیگری است.");
        q.Parameters.Clear(); q.Parameters.AddWithValue("@id", id); q.Parameters.AddWithValue("@owner", owner); q.Parameters.AddWithValue("@seconds", Math.Clamp((int)Math.Ceiling(duration.TotalSeconds), 1, 1800));
        q.CommandText = "UPDATE dbo.ReviewPipelineGroups SET State='Running',LeaseOwner=@owner,LeaseFence=LeaseFence+1,LeaseExpiresUtc=DATEADD(second,@seconds,SYSUTCDATETIME()),Revision=Revision+1 WHERE Id=@id"; q.ExecuteNonQuery(); tx.Commit();
        return new(id, fence + 1, true, ReviewPipelineGroupState.Running, usage);
    }

    public void Complete(ReviewGroupLease lease, long usageTokens)
    {
        if (!lease.ShouldRun || usageTokens < 0) throw new ArgumentException("نتیجهٔ گروه معتبر نیست.");
        using var c = Open(); using var q = c.CreateCommand(); q.Parameters.AddWithValue("@id", lease.GroupId); q.Parameters.AddWithValue("@fence", lease.Fence); q.Parameters.AddWithValue("@usage", usageTokens);
        q.CommandText = "UPDATE dbo.ReviewPipelineGroups SET State='Completed',UsageTokens=@usage,CompletedUtc=SYSUTCDATETIME(),Revision=Revision+1,LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE Id=@id AND State='Running' AND LeaseFence=@fence AND LeaseExpiresUtc>SYSUTCDATETIME()";
        if (q.ExecuteNonQuery() == 1) return;
        q.CommandText = "SELECT COUNT(*) FROM dbo.ReviewPipelineGroups WHERE Id=@id AND State='Completed' AND UsageTokens=@usage";
        if (Convert.ToInt32(q.ExecuteScalar()) != 1) throw new DBConcurrencyException("نتیجهٔ دیررس گروه رد شد.");
    }

    public void Fail(ReviewGroupLease lease, ReviewPipelineFailureClass failure)
    {
        if (!lease.ShouldRun) throw new ArgumentException("lease گروه قابل شکست نیست.");
        using var c = Open(); using var q = c.CreateCommand(); q.Parameters.AddWithValue("@id", lease.GroupId);
        q.Parameters.AddWithValue("@fence", lease.Fence); q.Parameters.AddWithValue("@failure", failure.ToString());
        q.CommandText = "UPDATE dbo.ReviewPipelineGroups SET State='Failed',FailureClass=@failure,CompletedUtc=SYSUTCDATETIME(),Revision=Revision+1,LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE Id=@id AND State='Running' AND LeaseFence=@fence AND LeaseExpiresUtc>SYSUTCDATETIME()";
        if (q.ExecuteNonQuery() != 1) throw new DBConcurrencyException("ثبت شکست دیررس گروه رد شد.");
    }
}
