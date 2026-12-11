using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record MemorySearchQuery(IReadOnlyList<string> Paths,IReadOnlyList<string> Features,IReadOnlyList<string> Symbols,
    IReadOnlyList<string> Keywords,IReadOnlyList<string> RuleVersions,IReadOnlyList<string> ErrorFingerprints,int MaxResults=10,int MaxTokens=4000,
    int MaxCandidates=100,int MaxRuns=10,bool IncludeSuperseded=false);
public sealed record MemorySearchHit(MemoryEntry Entry,Guid FindingUid,ReviewFinding Claim,string Origin,string? Actor,MemoryTrust EffectiveTrust,
    string? RuleVersion,string ErrorFingerprint,bool Current,bool Disagreement,int Score,IReadOnlyList<string> Reasons)
{
    public EvidenceSourceKind SourceKind=>EvidenceSourceKind.ReviewMemory;
    public bool NeedsHeadRevalidation=>true;
}
public sealed record MemorySearchResult(CoverageState Coverage,IReadOnlyList<MemorySearchHit> Hits,IReadOnlyList<string> Limitations,int ScannedCandidates)
{
    public void Validate() {ContractGuard.Enum(Coverage);if(Hits.Count>100 || ScannedCandidates<0) throw new ArgumentException("نتیجهٔ حافظه معتبر نیست.");foreach(var hit in Hits) {hit.Entry.Validate();ContractGuard.Id(hit.FindingUid);ContractGuard.Enum(hit.EffectiveTrust);}}
}
public static class MemorySearchRanking
{
    public static void Validate(MemorySearchQuery q)
    {
        LexicalEvidence.Validate(new(q.Paths,q.Symbols,q.Keywords,q.MaxResults,q.MaxTokens,1));
        if(q.MaxResults>100 || q.MaxCandidates is <1 or >100 || q.MaxRuns is <1 or >10 || q.Features.Count>20 || q.RuleVersions.Count>20 || q.ErrorFingerprints.Count>20
            || q.Features.Concat(q.RuleVersions).Any(t=>!ContractGuard.Text(t,100) || t.Any(char.IsControl)) || q.ErrorFingerprints.Any(h=>!ContractGuard.Hash(h))) throw new ArgumentException("جست‌وجوی حافظه معتبر نیست.");
        if(!RepositoryContentSafety.AllowsContent(string.Join('\n',q.Paths.Concat(q.Features).Concat(q.Symbols).Concat(q.Keywords).Concat(q.RuleVersions)))) throw new ArgumentException("عبارت حساس مجاز نیست.");
    }
    public static string ErrorFingerprint(ReviewFinding f)=>ReviewStepStore.Hash(JsonSerializer.Serialize(new[]{f.Category,f.Title,f.Description}.Select(v=>string.Join(' ',v.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries))).ToArray()));
    public static MemorySearchHit Rank(MemorySearchHit hit,MemorySearchQuery query)
    {
        var text=string.Join('\n',new[]{hit.Claim.Title,hit.Claim.Description,hit.Claim.Evidence,hit.Claim.Suggestion});
        var rank=LexicalEvidence.Rank(hit.Claim.File,text,new(query.Paths,query.Symbols,query.Keywords));var score=rank.Score;var reasons=rank.Reasons.ToList();
        foreach(var feature in query.Features) if(text.Contains(feature,StringComparison.OrdinalIgnoreCase)) {score+=15;reasons.Add("FeatureTextMatch");}
        if(hit.RuleVersion is not null && query.RuleVersions.Contains(hit.RuleVersion,StringComparer.Ordinal)) {score+=60;reasons.Add("RuleVersionMatch");}
        foreach(var rule in query.RuleVersions) if(text.Contains(rule,StringComparison.OrdinalIgnoreCase)) {score+=10;reasons.Add("RuleReferenceTextMatch");}
        if(query.ErrorFingerprints.Contains(hit.ErrorFingerprint,StringComparer.Ordinal)) {score+=80;reasons.Add("ErrorFingerprintMatch");}
        if(score>0) {score+=hit.EffectiveTrust switch {MemoryTrust.VerifiedFinding=>30,MemoryTrust.RejectedFinding=>25,MemoryTrust.UnverifiedHistorical=>5,_=>0};reasons.Add("Trust:"+hit.EffectiveTrust);}
        return hit with {Score=score,Reasons=reasons.Distinct(StringComparer.Ordinal).ToArray()};
    }
}

public sealed class ReviewMemorySearch(IConfiguration config,RepositoryPolicyResolver policies,ReviewMemoryStore historical,FindingJudgmentStore judgments)
{
    private void Authorize(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {policies.Revalidate(user,policy);if(!policy.Policy.Enabled || !policy.Policy.Sources.Contains(EvidenceSourceKind.ReviewMemory)) throw new UnauthorizedAccessException("جست‌وجوی حافظه مجاز نیست.");}
    public MemorySearchResult Search(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,MemorySearchQuery query)
    {
        MemorySearchRanking.Validate(query);if(query.Paths.Any(p=>!policy.AllowsPath(p))) throw new UnauthorizedAccessException("مسیر حافظه مجاز نیست.");
        try {return SearchCore(user,policy,query);}
        catch(SqlException) {return new(CoverageState.Unavailable,[],["MemoryStorageUnavailable"],0);}
    }
    private MemorySearchResult SearchCore(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,MemorySearchQuery query)
    {
        Authorize(user,policy);
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var q=c.CreateCommand();
        q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);q.Parameters.AddWithValue("@limit",query.MaxCandidates+1);
        q.CommandText="""
            SELECT DISTINCT TOP(@limit) m.SourceRunId,m.FindingUid,f.FilePath,r.Origin,r.StartedUtc
            FROM dbo.ReviewMemoryEntries m JOIN dbo.ReviewRuns r ON r.Id=m.SourceRunId
            JOIN dbo.Findings f ON f.ReviewId=r.Id AND f.FindingUid=m.FindingUid
            WHERE m.ConnectionId=@connection AND m.RepositoryId COLLATE Latin1_General_100_BIN2=@repo AND m.Status='Active'
            AND r.Status<>'Running' AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection
            AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo
            ORDER BY r.StartedUtc DESC,m.SourceRunId,m.FindingUid
            """;
        var candidates=new List<(Guid Run,Guid Uid,string Path,string Origin)>();using(var reader=q.ExecuteReader()) while(reader.Read()) candidates.Add((reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),reader.GetString(3)));
        var limitations=new HashSet<string>(StringComparer.Ordinal){"HistoricalMemoryNeedsHeadRevalidation"};var coverage=CoverageState.Complete;
        if(candidates.Count>query.MaxCandidates) {coverage=CoverageState.Partial;limitations.Add("MemoryScanLimit");}
        var hits=new List<MemorySearchHit>();var runs=new HashSet<Guid>();var scanned=0;var scanBytes=0;
        foreach(var candidate in candidates.Take(query.MaxCandidates))
        {
            if(!policy.AllowsPath(candidate.Path) || MemoryJudgmentTrust.ExcludedOrigin(candidate.Origin)) continue;
            if(!runs.Contains(candidate.Run) && runs.Count>=query.MaxRuns) {coverage=CoverageState.Partial;limitations.Add("MemoryRunLimit");continue;}runs.Add(candidate.Run);scanned++;
            Authorize(user,policy);
            try
            {
                q.Parameters.Clear();q.Parameters.AddWithValue("@run",candidate.Run);q.Parameters.AddWithValue("@uid",candidate.Uid);
                q.CommandText="SELECT COUNT(*),COALESCE(SUM(CONVERT(bigint,DATALENGTH(ProtectedClaim))),0) FROM dbo.ReviewMemoryEntries WHERE SourceRunId=@run AND FindingUid=@uid";
                long protectedBytes;int entryCount;using(var reader=q.ExecuteReader()) {reader.Read();entryCount=reader.GetInt32(0);protectedBytes=reader.GetInt64(1);}
                if(entryCount>100) {coverage=CoverageState.Partial;limitations.Add("MemoryHistoryLimit");continue;}
                if(protectedBytes+scanBytes>1048576) {coverage=CoverageState.Partial;limitations.Add("MemoryScanByteLimit");continue;}
                scanBytes+=checked((int)protectedBytes);
                var old=historical.ReadHistorical(user,policy,candidate.Run,candidate.Uid);
                var judged=judgments.ReadMemory(user,policy,candidate.Run,candidate.Uid);
                var metadata=new Dictionary<Guid,(bool Superseded,string? RuleVersion)>();
                q.Parameters.Clear();q.Parameters.AddWithValue("@run",candidate.Run);q.Parameters.AddWithValue("@uid",candidate.Uid);
                q.CommandText="SELECT m.Id,m.RuleVersion,CASE WHEN EXISTS(SELECT 1 FROM dbo.ReviewMemoryEntries child WHERE child.SupersedesId=m.Id) THEN 1 ELSE 0 END FROM dbo.ReviewMemoryEntries m WHERE m.SourceRunId=@run AND m.FindingUid=@uid AND m.Status='Active'";
                using(var reader=q.ExecuteReader()) while(reader.Read()) metadata[reader.GetGuid(0)]=(reader.GetInt32(2)==1,reader.IsDBNull(1)?null:reader.GetString(1));
                foreach(var record in old.Select(o=>(o.Entry,o.Claim,o.Origin,(string?)null)).Concat(judged.Select(j=>(j.Entry,j.Claim,j.Judgment is not null?"HumanJudgment":j.Decision is not null?"HumanDecision":"HumanOutcome",(string?)j.Actor))))
                {
                    if(!metadata.TryGetValue(record.Entry.Id,out var state)) {coverage=CoverageState.Partial;limitations.Add("MemoryChangedDuringSearch");continue;}
                    if(state.Superseded && !query.IncludeSuperseded) continue;
                    // Existing historical/judgment payloads have no protected rule-version tag. A SQL-only tag is not authority.
                    if(state.RuleVersion is not null) {coverage=CoverageState.Partial;limitations.Add("RuleVersionMetadataUnverified");}
                    var hit=new MemorySearchHit(record.Entry,candidate.Uid,record.Claim,record.Item3,record.Item4,state.Superseded?MemoryTrust.Superseded:record.Entry.Trust,null,
                        MemorySearchRanking.ErrorFingerprint(record.Claim),!state.Superseded,false,0,[]);
                    hit=MemorySearchRanking.Rank(hit,query);if(hit.Score>0) hits.Add(hit);
                }
            }
            catch(Exception ex) when(ex is InvalidOperationException or System.Security.Cryptography.CryptographicException or JsonException)
            {coverage=CoverageState.Partial;limitations.Add("MemoryProvenanceUnavailable");}
            if(scanBytes>1048576) break;
        }
        if(query.Features.Count>0) limitations.Add("FeatureMatchingIsLexical");
        if(query.RuleVersions.Count>0 && hits.All(h=>h.RuleVersion is null)) {coverage=CoverageState.Partial;limitations.Add("RuleVersionMetadataUnavailable");}
        var conflicts=hits.Where(h=>h.Current && h.Origin=="HumanJudgment").GroupBy(h=>h.FindingUid)
            .Where(g=>g.Any(h=>h.EffectiveTrust==MemoryTrust.VerifiedFinding) && g.Any(h=>h.EffectiveTrust==MemoryTrust.RejectedFinding)).Select(g=>g.Key).ToHashSet();
        if(conflicts.Count>0) limitations.Add("ConflictingHumanJudgments");
        var packed=new List<MemorySearchHit>();var budget=Math.Min(query.MaxTokens,policy.Policy.MaxTokens);var bytes=256;
        foreach(var hit in hits.Select(h=>h with {Disagreement=conflicts.Contains(h.FindingUid)}).OrderByDescending(h=>h.Score).ThenBy(h=>h.Entry.SourceRunId).ThenBy(h=>h.Entry.Id))
        {
            var cost=Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(hit))+128;
            if(packed.Count>=query.MaxResults || bytes+cost>budget) {coverage=CoverageState.Partial;limitations.Add("MemoryEvidenceBudget");continue;}
            bytes+=cost;packed.Add(hit);
        }
        foreach(var hit in packed.ToArray())
        {
            q.Parameters.Clear();q.Parameters.AddWithValue("@id",hit.Entry.Id);q.Parameters.AddWithValue("@run",hit.Entry.SourceRunId);q.Parameters.AddWithValue("@uid",hit.FindingUid);
            q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);q.Parameters.AddWithValue("@hash",hit.Entry.Content.ContentHash);
            q.Parameters.AddWithValue("@superseded",hit.Current?0:1);q.Parameters.AddWithValue("@trust",hit.Entry.Trust.ToString());q.Parameters.AddWithValue("@sha",hit.Entry.SourceVersion);
            q.CommandText="SELECT COUNT(*) FROM dbo.ReviewMemoryEntries m JOIN dbo.ReviewRuns r ON r.Id=m.SourceRunId JOIN dbo.Findings f ON f.ReviewId=r.Id AND f.FindingUid=m.FindingUid WHERE m.Id=@id AND m.SourceRunId=@run AND m.FindingUid=@uid AND m.Status='Active' AND m.ContentHash=@hash AND m.Trust=@trust AND m.SourceVersion=@sha AND m.HeadSha=@sha AND m.ConnectionId=@connection AND m.RepositoryId COLLATE Latin1_General_100_BIN2=@repo AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo AND CASE WHEN EXISTS(SELECT 1 FROM dbo.ReviewMemoryEntries child WHERE child.SupersedesId=m.Id) THEN 1 ELSE 0 END=@superseded";
            if(Convert.ToInt32(q.ExecuteScalar())==0) {packed.Remove(hit);coverage=CoverageState.Partial;limitations.Add("MemoryChangedDuringSearch");}
        }
        Authorize(user,policy);var result=new MemorySearchResult(coverage,packed,limitations.Order(StringComparer.Ordinal).ToArray(),scanned);result.Validate();return result;
    }
}
