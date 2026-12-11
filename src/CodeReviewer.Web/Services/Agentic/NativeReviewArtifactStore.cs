using System.Security.Claims;
using System.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class NativeReviewArtifactStore(IConfiguration config, IDataProtectionProvider protection, RepositoryPolicyResolver policies)
{
    private IDataProtector Protector(Guid manifest, Guid artifact, string kind) => protection.CreateProtector(
        "CodeReviewer.NativeReviewArtifacts.v1", manifest.ToString("N"), artifact.ToString("N"), kind);
    private SqlConnection Open() { var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    private static void Add(SqlCommand q, string name, object? value) => q.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void SaveRule(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest, ReviewRuleSnapshotContract snapshot)
    {
        snapshot.Validate(); Authorize(user, policy, manifest);
        if (snapshot.Layer is ReviewRuleLayer.Organization or ReviewRuleLayer.Repository && !user.IsInRole("Admin"))
            throw new UnauthorizedAccessException("تأیید rule سازمان یا مخزن به نقش مدیر نیاز دارد.");
        var json = NativeReviewContractJson.Write(snapshot);
        using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx;
        Guard(q, user, policy, manifest);
        q.Parameters.Clear(); Add(q, "@manifest", manifest); Add(q, "@layer", snapshot.Layer.ToString());
        q.CommandText = "SELECT TOP(1) Id,Version FROM dbo.ReviewRuleSnapshots WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND Layer=@layer ORDER BY Version DESC,Id DESC";
        Guid? previous = null; var previousVersion = 0; using (var latest = q.ExecuteReader()) if (latest.Read()) { previous = latest.GetGuid(0); previousVersion = latest.GetInt32(1); }
        if (snapshot.Version != previousVersion + 1 || snapshot.SupersedesId != previous)
            throw new DBConcurrencyException("نسخه یا predecessor قاعده هم‌زمان تغییر کرده است.");
        q.Parameters.Clear(); Add(q, "@id", snapshot.Id); Add(q, "@manifest", manifest); Add(q, "@layer", snapshot.Layer.ToString());
        Add(q, "@authority", snapshot.Authority.ToString()); Add(q, "@merge", EffectiveMerge(snapshot).ToString()); Add(q, "@version", snapshot.Version);
        Add(q, "@fingerprint", ReviewInputIdentity.Hash(json)); Add(q, "@actor", ReviewInputIdentity.Hash(policy.Actor)); Add(q, "@supersedes", snapshot.SupersedesId);
        Add(q, "@payload", Protector(manifest, snapshot.Id, "rule").Protect(json)); Add(q, "@hash", ReviewInputIdentity.Hash(json));
        q.CommandText = "INSERT dbo.ReviewRuleSnapshots(Id,ManifestId,Layer,Authority,MergeMode,Version,Fingerprint,ApprovedByHash,SupersedesId,ProtectedPayload,PayloadHash) VALUES(@id,@manifest,@layer,@authority,@merge,@version,@fingerprint,@actor,@supersedes,@payload,@hash)";
        q.ExecuteNonQuery(); Guard(q, user, policy, manifest); tx.Commit(); policies.Revalidate(user, policy);
    }

    public IReadOnlyList<ReviewRuleSnapshotContract> ReadRules(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest)
    {
        Authorize(user, policy, manifest); using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx; Guard(q, user, policy, manifest);
        q.Parameters.Clear(); Add(q, "@manifest", manifest); q.CommandText = "SELECT Id,ProtectedPayload,PayloadHash FROM dbo.ReviewRuleSnapshots WHERE ManifestId=@manifest ORDER BY Layer,Version,Id";
        var result = new List<ReviewRuleSnapshotContract>(); using (var r = q.ExecuteReader()) while (r.Read())
        {
            var id = r.GetGuid(0); var json = Protector(manifest, id, "rule").Unprotect(r.GetString(1));
            if (ReviewInputIdentity.Hash(json) != r.GetString(2)) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "RuleTampered", "rule snapshot دست‌کاری شده است.");
            var snapshot = NativeReviewContractJson.Read<ReviewRuleSnapshotContract>(json);
            if (snapshot.Id != id) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "RuleSwapped", "rule snapshot جابه‌جا شده است.");
            result.Add(snapshot);
        }
        Guard(q, user, policy, manifest); tx.Commit(); policies.Revalidate(user, policy); return result;
    }

    public void AppendReflection(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest, Guid id,
        ReflectionDecisionContract decision, int version, Guid? supersedesId = null)
    {
        decision.Validate(); Authorize(user, policy, manifest); if (version <= 0) throw new ArgumentOutOfRangeException(nameof(version));
        var json = NativeReviewContractJson.Write(decision);
        using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx; Guard(q, user, policy, manifest);
        q.Parameters.Clear(); Add(q, "@manifest", manifest); Add(q, "@finding", decision.FindingId); Add(q, "@version", version);
        q.CommandText = "SELECT DecisionHash FROM dbo.FindingReflections WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND FindingUid=@finding AND Version=@version";
        var existingHash = q.ExecuteScalar() as string;
        if (existingHash is not null)
        {
            if (existingHash != ReviewInputIdentity.Hash(json)) throw new DBConcurrencyException("reflection همین نسخه با تصمیم متفاوت وجود دارد.");
            tx.Commit(); return;
        }
        q.Parameters.Clear(); Add(q, "@id", id); Add(q, "@manifest", manifest); Add(q, "@finding", decision.FindingId); Add(q, "@version", version);
        Add(q, "@disposition", decision.Disposition.ToString()); Add(q, "@evaluator", decision.EvaluatorVersion); Add(q, "@decision", ReviewInputIdentity.Hash(json));
        Add(q, "@payload", Protector(manifest, id, "reflection").Protect(json)); Add(q, "@hash", ReviewInputIdentity.Hash(json)); Add(q, "@supersedes", supersedesId);
        q.CommandText = "INSERT dbo.FindingReflections(Id,ManifestId,FindingUid,Version,Disposition,EvaluatorVersion,DecisionHash,ProtectedPayload,PayloadHash,SupersedesId) SELECT @id,@manifest,@finding,@version,@disposition,@evaluator,@decision,@payload,@hash,@supersedes WHERE EXISTS(SELECT 1 FROM dbo.FindingIdentities WHERE FindingUid=@finding AND ReviewId=(SELECT RunId FROM dbo.ReviewPipelineManifests WHERE Id=@manifest))";
        if (q.ExecuteNonQuery() != 1) throw new UnauthorizedAccessException("finding متعلق به manifest نیست.");
        Guard(q, user, policy, manifest); tx.Commit(); policies.Revalidate(user, policy);
    }

    public ReflectionDecisionContract ReadReflection(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest, Guid id)
    {
        Authorize(user, policy, manifest); using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx; Guard(q, user, policy, manifest);
        q.Parameters.Clear(); Add(q, "@manifest", manifest); Add(q, "@id", id); q.CommandText = "SELECT ProtectedPayload,PayloadHash,FindingUid FROM dbo.FindingReflections WHERE ManifestId=@manifest AND Id=@id";
        string payload; string hash; Guid finding; using (var r = q.ExecuteReader()) { if (!r.Read()) throw new KeyNotFoundException(); payload = r.GetString(0); hash = r.GetString(1); finding = r.GetGuid(2); }
        var json = Protector(manifest, id, "reflection").Unprotect(payload);
        if (ReviewInputIdentity.Hash(json) != hash) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "ReflectionTampered", "reflection دست‌کاری شده است.");
        var result = NativeReviewContractJson.Read<ReflectionDecisionContract>(json);
        if (result.FindingId != finding) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "ReflectionSwapped", "reflection جابه‌جا شده است.");
        Guard(q, user, policy, manifest); tx.Commit(); policies.Revalidate(user, policy); return result;
    }

    public Guid SaveAnchor(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest,
        FindingAnchorResolutionContract resolution, long expectedRevision)
    {
        resolution.Validate(); Authorize(user, policy, manifest);
        var material = NativeReviewContractJson.Write(resolution); var hash = ReviewInputIdentity.Hash(material);
        using var c = Open(); using var tx = c.BeginTransaction(); using var q = c.CreateCommand(); q.Transaction = tx; Guard(q, user, policy, manifest);
        q.Parameters.Clear(); Add(q, "@manifest", manifest); Add(q, "@finding", resolution.FindingId); Add(q, "@version", resolution.Version);
        q.CommandText = "SELECT Id,ResolutionHash,Revision FROM dbo.FindingAnchorResolutions WITH(UPDLOCK,HOLDLOCK) WHERE ManifestId=@manifest AND FindingUid=@finding AND Version=@version";
        Guid? priorId = null; string? priorHash = null;
        using (var existing = q.ExecuteReader()) if (existing.Read()) { priorId = existing.GetGuid(0); priorHash = existing.GetString(1); }
        if (priorId.HasValue)
        {
            if (priorHash != hash) throw new DBConcurrencyException("anchor همین نسخه با payload متفاوت وجود دارد.");
            tx.Commit(); return priorId.Value;
        }
        var id = Guid.NewGuid(); q.Parameters.Clear(); Add(q, "@id", id); Add(q, "@manifest", manifest); Add(q, "@finding", resolution.FindingId);
        Add(q, "@version", resolution.Version); Add(q, "@status", resolution.Status.ToString()); Add(q, "@method", resolution.Method);
        Add(q, "@path", resolution.Path is null ? null : ReviewInputIdentity.Hash(resolution.Path)); Add(q, "@start", resolution.StartLine); Add(q, "@end", resolution.EndLine);
        Add(q, "@quote", resolution.QuoteHash); Add(q, "@head", resolution.HeadSha); Add(q, "@hash", hash); Add(q, "@revision", expectedRevision);
        q.CommandText = """
            INSERT dbo.FindingAnchorResolutions(Id,ManifestId,FindingUid,Version,Status,Method,PathHash,StartLine,EndLine,QuoteHash,HeadSha,ResolutionHash,Revision)
            SELECT @id,@manifest,@finding,@version,@status,@method,@path,@start,@end,@quote,@head,@hash,@revision
            WHERE EXISTS(SELECT 1 FROM dbo.ReviewPipelineManifests m JOIN dbo.FindingIdentities f ON f.ReviewId=m.RunId
                WHERE m.Id=@manifest AND f.FindingUid=@finding AND m.Revision=@revision);
            """;
        if (q.ExecuteNonQuery() != 1) throw new DBConcurrencyException("manifest/finding/revision برای anchor تغییر کرده است.");
        Guard(q, user, policy, manifest); tx.Commit(); policies.Revalidate(user, policy); return id;
    }

    private void Authorize(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest)
    {
        policies.Revalidate(user, policy); using var c = Open(); using var q = c.CreateCommand(); Add(q, "@manifest", manifest); Add(q, "@connection", policy.Scope.ConnectionId); Add(q, "@repo", policy.Scope.RepositoryId);
        q.CommandText = "SELECT COUNT(*) FROM dbo.ReviewPipelineManifests m JOIN dbo.ReviewRuns r ON r.Id=m.RunId WHERE m.Id=@manifest AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
        if (Convert.ToInt32(q.ExecuteScalar()) != 1) throw new UnauthorizedAccessException("manifest خارج از محدودهٔ مجاز است.");
    }

    private static void Guard(SqlCommand q, ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid manifest)
    {
        q.Parameters.Clear(); Add(q, "@manifest", manifest); Add(q, "@connection", policy.Scope.ConnectionId); Add(q, "@repo", policy.Scope.RepositoryId); Add(q, "@actor", policy.Actor); Add(q, "@revision", policy.GrantRevision);
        q.CommandText = "SELECT COUNT(*) FROM dbo.ReviewPipelineManifests m WITH(HOLDLOCK) JOIN dbo.ReviewRuns r WITH(HOLDLOCK) ON r.Id=m.RunId JOIN dbo.RepositoryAccessGrants g WITH(HOLDLOCK) ON g.ConnectionId=@connection AND g.RepositoryId=@repo AND g.Actor=@actor AND g.Revision=@revision WHERE m.Id=@manifest AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
        if (Convert.ToInt32(q.ExecuteScalar()) != 1) throw new UnauthorizedAccessException("مجوز pipeline تغییر کرده است.");
    }

    private static ReviewRuleMergeMode EffectiveMerge(ReviewRuleSnapshotContract snapshot) => snapshot.Rules.Count == 0 ? ReviewRuleMergeMode.MergeWithLower : snapshot.Rules[0].MergeMode;
}
