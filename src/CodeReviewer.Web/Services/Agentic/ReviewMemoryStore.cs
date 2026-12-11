using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public enum FindingFeedbackLabel { Valid, FalsePositive, Useful, NotUseful, AlreadyKnown }
public enum FindingFeedbackAuthority { Human, Tool, Model }
public sealed record FindingFeedbackRecord(Guid Id,Guid FindingUid,string Actor,FindingFeedbackLabel Label,FindingFeedbackAuthority Authority,
    string Comment,DateTimeOffset CreatedUtc,Guid? SupersedesId=null);
public sealed record HistoricalMemoryRecord(MemoryEntry Entry,Guid FindingUid,ReviewFinding Claim,string Origin);
public sealed record HistoricalMemoryImportResult(int Imported,int Existing,int Filtered,bool ExcludedOrigin);
public sealed record BehavioralMetrics(int Attempts,int Failures,long LatencyMilliseconds,long ReservedTokens,long? UsedTokens,int Duplicates,CoverageState Coverage);

// Stage 5.1: import only. Human judgments, search/revalidation and assessment writes have separate gates.
public sealed class ReviewMemoryStore(IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies,SqlDataStore database)
{
    private static bool SafeClaim(ReviewFinding f)=>RepositoryContentSafety.AllowsContent(string.Join('\n',new[]{f.Category,f.Severity,f.File,f.Title,f.Description,f.Suggestion,f.Evidence,f.Impact,f.ChangeReason}));
    private IDataProtector Protector(Guid run,Guid id)=>protection.CreateProtector("CodeReviewer.ReviewMemory.v1",run.ToString("N"),id.ToString("N"));
    private void Authorize(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        policies.Revalidate(user,policy);
        if(!policy.Policy.Enabled || !policy.Policy.Sources.Contains(EvidenceSourceKind.ReviewMemory)) throw new UnauthorizedAccessException("حافظه در سیاست مجاز نیست.");
    }
    private ReviewRun Source(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,bool includeFindings=true)
    {
        Authorize(user,policy);var source=database.History(id:run,includeDetails:false).Single();
        if(source.MergeRequest.ConnectionId!=policy.Scope.ConnectionId || source.MergeRequest.RepositoryId!=policy.Scope.RepositoryId)
            throw new UnauthorizedAccessException("سابقه از مخزن مجاز نیست.");
        if(source.Status=="Running") throw new InvalidOperationException("ورود حافظه از اجرای فعال مجاز نیست.");
        return includeFindings?database.History(id:run).Single():source;
    }
    private void Guard(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        Authorize(user,policy);ReviewLeaseContext.Guard(q);q.Parameters.Clear();
        q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);
        q.Parameters.AddWithValue("@actor",policy.Actor);q.Parameters.AddWithValue("@revision",policy.GrantRevision);
        q.CommandText="SELECT COUNT(*) FROM dbo.ReviewRuns r WITH(HOLDLOCK) JOIN dbo.RepositoryAccessGrants g WITH(HOLDLOCK) ON g.ConnectionId=@connection AND g.RepositoryId=@repo AND g.Actor=@actor AND g.Revision=@revision WHERE r.Id=@run AND r.Status<>'Running' AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
        if(Convert.ToInt32(q.ExecuteScalar())!=1) throw new UnauthorizedAccessException("سابقه یا مجوز تغییر کرده است.");
        q.CommandText="SELECT Provider,Endpoint,CredentialRevision FROM dbo.Connections WITH(HOLDLOCK) WHERE Id=@connection AND Kind='Source' AND Enabled=1";
        using var reader=q.ExecuteReader();
        if(!reader.Read() || RepositoryPolicyResolver.SourceFingerprint(new() {Provider=reader.GetString(0),BaseUrl=reader.GetString(1),CredentialRevision=reader.GetString(2)})!=policy.SourceFingerprint)
            throw new UnauthorizedAccessException("اتصال حافظه تغییر کرده است.");
    }
    public HistoricalMemoryImportResult ImportHistorical(ClaimsPrincipal owner,AuthorizedRetrievalPolicy policy,Guid run)
    {
        if(!owner.IsInRole("Admin")) throw new UnauthorizedAccessException("ورود سوابق به مجوز مالک نیاز دارد.");
        var source=Source(owner,policy,run);
        if(MemoryJudgmentTrust.ExcludedOrigin(source.Origin)) return new(0,0,0,true);
        RepositoryReadGuard.Scope(source.MergeRequest.RepositoryId,source.MergeRequest.Sha);
        if(source.Findings.Count>1000) throw new ArgumentException("تعداد یافته‌های سابقه بیش از سقف است.");
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Guard(q,owner,policy,run);var imported=0;var existing=0;var filtered=0;
        foreach(var finding in source.Findings)
        {
            var json=JsonSerializer.Serialize(finding);
            if(!policy.AllowsPath(finding.File) || json.Length>65536 || !SafeClaim(finding)) {filtered++;continue;}
            var uid=finding.FindingUid ?? throw new InvalidOperationException("هویت یافته backfill نشده است.");
            var id=FindingIdentity.DeriveUid(run,ReviewStepStore.Hash("HistoricalReview"),uid.ToString("N"));
            q.Parameters.Clear();q.Parameters.AddWithValue("@id",id);q.CommandText="SELECT COUNT(*) FROM dbo.ReviewMemoryEntries WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id";
            if(Convert.ToInt32(q.ExecuteScalar())!=0) {existing++;continue;}
            var scope=new RepositoryScope(source.MergeRequest.ConnectionId,source.MergeRequest.RepositoryId,source.MergeRequest.Sha);
            var hash=ReviewStepStore.Hash(json);var entry=new MemoryEntry(id,scope,run,MemoryTrust.UnverifiedHistorical,scope.HeadSha,new(id.ToString("N"),hash));entry.Validate();
            var record=new HistoricalMemoryRecord(entry,uid,finding,"HistoricalReview");
            q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@uid",uid);q.Parameters.AddWithValue("@connection",scope.ConnectionId);q.Parameters.AddWithValue("@repo",scope.RepositoryId);q.Parameters.AddWithValue("@sha",scope.HeadSha);q.Parameters.AddWithValue("@hash",hash);q.Parameters.AddWithValue("@claim",Protector(run,id).Protect(JsonSerializer.Serialize(record)));
            q.CommandText="INSERT dbo.ReviewMemoryEntries(Id,SourceRunId,FindingUid,ConnectionId,RepositoryId,HeadSha,Trust,Origin,SourceVersion,ContentHash,ProtectedClaim) VALUES(@id,@run,@uid,@connection,@repo,@sha,'UnverifiedHistorical','HistoricalReview',@sha,@hash,@claim)";q.ExecuteNonQuery();imported++;
        }
        Guard(q,owner,policy,run);tx.Commit();Authorize(owner,policy);return new(imported,existing,filtered,false);
    }
    public IReadOnlyList<HistoricalMemoryRecord> ReadHistorical(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid? findingUid=null)
    {
        var source=Source(user,policy,run,false);using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);
        q.Parameters.Clear();q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);
        q.Parameters.Add("@finding",System.Data.SqlDbType.UniqueIdentifier).Value=(object?)findingUid ?? DBNull.Value;
        q.CommandText="SELECT Id,FindingUid,ContentHash,ProtectedClaim,HeadSha,SourceVersion FROM dbo.ReviewMemoryEntries WHERE SourceRunId=@run AND ConnectionId=@connection AND RepositoryId=@repo AND (@finding IS NULL OR FindingUid=@finding) AND Status='Active' AND Trust='UnverifiedHistorical' AND Origin='HistoricalReview' ORDER BY Id";
        var records=new List<HistoricalMemoryRecord>();using(var reader=q.ExecuteReader()) while(reader.Read())
        {
            var id=reader.GetGuid(0);var record=JsonSerializer.Deserialize<HistoricalMemoryRecord>(Protector(run,id).Unprotect(reader.GetString(3)))!;record.Entry.Validate();
            if(record.Entry.Id!=id || record.Entry.SourceRunId!=run || record.FindingUid!=reader.GetGuid(1) || record.Entry.Trust!=MemoryTrust.UnverifiedHistorical
                || record.Entry.Scope.ConnectionId!=policy.Scope.ConnectionId || record.Entry.Scope.RepositoryId!=policy.Scope.RepositoryId || record.Origin!="HistoricalReview"
                || record.Entry.Scope.HeadSha!=source.MergeRequest.Sha || record.Entry.Scope.HeadSha!=reader.GetString(4) || record.Entry.SourceVersion!=reader.GetString(5)
                || record.Entry.Content.Id!=id.ToString("N") || record.Entry.Content.ContentHash!=reader.GetString(2) || ReviewStepStore.Hash(JsonSerializer.Serialize(record.Claim))!=reader.GetString(2)) throw new InvalidOperationException("منشأ حافظه ناسازگار است.");
            if(policy.AllowsPath(record.Claim.File) && SafeClaim(record.Claim)) records.Add(record);
        }
        Guard(q,user,policy,run);tx.Commit();Authorize(user,policy);return records;
    }
}
