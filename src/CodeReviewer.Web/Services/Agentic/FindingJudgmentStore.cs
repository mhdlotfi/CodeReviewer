using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public enum FindingDecisionKind { AcceptSuggestion, RejectSuggestion, Defer }
public enum FindingOutcomeKind { Unknown, FixAccepted, FixRejected, RegressionObserved }
public sealed record FindingDecisionRecord(Guid Id,Guid FindingUid,string Actor,FindingDecisionKind Kind,FindingFeedbackAuthority Authority,string Reason,DateTimeOffset CreatedUtc,Guid? SupersedesId);
public sealed record FindingOutcomeRecord(Guid Id,Guid FindingUid,string Actor,FindingOutcomeKind Kind,FindingFeedbackAuthority Authority,string Reason,string? CommitSha,DateTimeOffset CreatedUtc,Guid? SupersedesId);
public sealed record JudgedMemoryRecord(MemoryEntry Entry,Guid FindingUid,ReviewFinding Claim,string Actor,FindingFeedbackAuthority Authority,
    FindingFeedbackRecord? Judgment=null,FindingDecisionRecord? Decision=null,FindingOutcomeRecord? Outcome=null);
public sealed record ActorFindingJudgment(string Actor,FindingFeedbackRecord? Validity,FindingFeedbackRecord? Usefulness,FindingFeedbackRecord? Awareness);

public static class MemoryJudgmentTrust
{
    public static bool ExcludedOrigin(string origin)=>new[]{"evaluation","comparison","calibration","probe","smoke","diagnostic","canary","tuning"}.Any(p=>origin.Contains(p,StringComparison.OrdinalIgnoreCase));
    public static MemoryTrust From(FindingFeedbackLabel? label,FindingFeedbackAuthority authority,string origin)
        =>authority!=FindingFeedbackAuthority.Human || ExcludedOrigin(origin)?MemoryTrust.Hypothesis:label switch
        {FindingFeedbackLabel.Valid=>MemoryTrust.VerifiedFinding,FindingFeedbackLabel.FalsePositive=>MemoryTrust.RejectedFinding,_=>MemoryTrust.Hypothesis};
    public static string Dimension(FindingFeedbackLabel label)=>label switch
    {FindingFeedbackLabel.Valid or FindingFeedbackLabel.FalsePositive=>"Validity",FindingFeedbackLabel.Useful or FindingFeedbackLabel.NotUseful=>"Usefulness",FindingFeedbackLabel.AlreadyKnown=>"Awareness",_=>throw new ArgumentException("label معتبر نیست.")};
}

public sealed class FindingJudgmentStore(IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies,SqlDataStore database)
{
    private static void Add(SqlCommand q,string name,object? value)
    {
        if(value is DateTime time) q.Parameters.Add(name,System.Data.SqlDbType.DateTime2).Value=time;
        else q.Parameters.AddWithValue(name,value ?? DBNull.Value);
    }
    private IDataProtector Protector(string kind,Guid finding,Guid id)=>protection.CreateProtector("CodeReviewer.FindingJudgment.v1",kind,finding.ToString("N"),id.ToString("N"));
    private IDataProtector MemoryProtector(Guid run,Guid id)=>protection.CreateProtector("CodeReviewer.ReviewMemory.v1",run.ToString("N"),id.ToString("N"));
    private void Authorize(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,bool write)
    {
        policies.Revalidate(user,policy);
        if(!policy.Policy.Enabled || !policy.Policy.Sources.Contains(EvidenceSourceKind.ReviewMemory) || write && !user.IsInRole("Admin") && !user.IsInRole("Reviewer"))
            throw new UnauthorizedAccessException("مجوز قضاوت یافته لازم است.");
    }
    private (ReviewRun Run,ReviewFinding Finding) Source(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid,bool write)
    {
        Authorize(user,policy,write);ContractGuard.Id(uid);var source=database.History(id:run,includeDetails:false).Single();
        if(source.MergeRequest.ConnectionId!=policy.Scope.ConnectionId || source.MergeRequest.RepositoryId!=policy.Scope.RepositoryId) throw new UnauthorizedAccessException("یافته از مخزن مجاز نیست.");
        if(source.Status=="Running") throw new InvalidOperationException("قضاوت به گزارش پایان‌یافته نیاز دارد.");
        var finding=database.ReadFinding(run,uid) ?? throw new UnauthorizedAccessException("یافته به این گزارش تعلق ندارد یا از سقف خواندن بیشتر است.");
        if(!policy.AllowsPath(finding.File) || !SafeClaim(finding)) throw new UnauthorizedAccessException("محتوای یافته مجاز نیست.");
        RepositoryReadGuard.Scope(source.MergeRequest.RepositoryId,source.MergeRequest.Sha);return(source,finding);
    }
    private static bool SafeClaim(ReviewFinding f)=>RepositoryContentSafety.AllowsContent(string.Join('\n',new[]{f.Category,f.File,f.Title,f.Description,f.Suggestion,f.Evidence,f.Impact,f.ChangeReason}));
    private static void ValidateReason(string reason,bool required=false)
    {if(reason.Length>2000 || required && string.IsNullOrWhiteSpace(reason) || !RepositoryContentSafety.AllowsContent(reason)) throw new ArgumentException("دلیل قضاوت معتبر نیست.");}
    private void Guard(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid,bool write)
    {
        Authorize(user,policy,write);ReviewLeaseContext.Guard(q);q.Parameters.Clear();
        Add(q,"@run",run);Add(q,"@uid",uid);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@actor",policy.Actor);Add(q,"@revision",policy.GrantRevision);
        q.CommandText="SELECT COUNT(*) FROM dbo.ReviewRuns r WITH(UPDLOCK,HOLDLOCK) JOIN dbo.Findings f ON f.ReviewId=r.Id AND f.FindingUid=@uid JOIN dbo.RepositoryAccessGrants g WITH(HOLDLOCK) ON g.ConnectionId=@connection AND g.RepositoryId=@repo AND g.Actor COLLATE Latin1_General_100_BIN2=@actor AND g.Revision=@revision WHERE r.Id=@run AND r.Status<>'Running' AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo";
        if(Convert.ToInt32(q.ExecuteScalar())!=1) throw new UnauthorizedAccessException("یافته یا مجوز تغییر کرده است.");
        q.CommandText="SELECT Provider,Endpoint,CredentialRevision FROM dbo.Connections WITH(HOLDLOCK) WHERE Id=@connection AND Kind='Source' AND Enabled=1";
        using var reader=q.ExecuteReader();if(!reader.Read() || RepositoryPolicyResolver.SourceFingerprint(new() {Provider=reader.GetString(0),BaseUrl=reader.GetString(1),CredentialRevision=reader.GetString(2)})!=policy.SourceFingerprint)
            throw new UnauthorizedAccessException("اتصال قضاوت تغییر کرده است.");
    }
    private static Guid? Previous(SqlCommand q,string table,Guid uid,string actor,string? dimension=null)
    {
        q.Parameters.Clear();Add(q,"@uid",uid);Add(q,"@actor",actor);
        var filter=dimension switch {"Validity"=>" AND p.Label IN ('Valid','FalsePositive')","Usefulness"=>" AND p.Label IN ('Useful','NotUseful')","Awareness"=>" AND p.Label='AlreadyKnown'",_=>""};
        q.CommandText=$"SELECT p.Id FROM dbo.{table} p WHERE p.FindingUid=@uid AND p.Actor COLLATE Latin1_General_100_BIN2=@actor{filter} AND NOT EXISTS(SELECT 1 FROM dbo.{table} child WHERE child.SupersedesId=p.Id)";
        var previous=q.ExecuteScalar();return previous is Guid id?id:null;
    }
    private static void CheckPrevious(Guid? current,Guid? expected)
    {if(current!=expected || expected==Guid.Empty) throw new InvalidOperationException("قضاوت هم‌زمان تغییر کرده؛ نسخهٔ جاری را بخوانید.");}
    private void AppendMemory(SqlCommand q,ReviewRun run,ReviewFinding claim,Guid action,string actor,string origin,MemoryTrust trust,object record,Guid? previous)
    {
        var uid=claim.FindingUid!.Value;var id=Guid.NewGuid();Guid? supersedes=null;
        var column=origin=="HumanJudgment"?"DecisionId":origin=="HumanDecision"?"FindingDecisionId":"FindingOutcomeId";
        if(previous is not null) {q.Parameters.Clear();Add(q,"@previous",previous);q.CommandText=$"SELECT Id FROM dbo.ReviewMemoryEntries WHERE {column}=@previous AND Origin='{origin}'";supersedes=q.ExecuteScalar() is Guid old?old:null;}
        var scope=new RepositoryScope(run.MergeRequest.ConnectionId,run.MergeRequest.RepositoryId,run.MergeRequest.Sha);
        var hash=ReviewStepStore.Hash(JsonSerializer.Serialize(new{uid,claim,record}));var entry=new MemoryEntry(id,scope,run.Id,trust,scope.HeadSha,new(id.ToString("N"),hash),supersedes);entry.Validate();
        var payload=origin switch {"HumanJudgment"=>new JudgedMemoryRecord(entry,uid,claim,actor,FindingFeedbackAuthority.Human,Judgment:(FindingFeedbackRecord)record),"HumanDecision"=>new(entry,uid,claim,actor,FindingFeedbackAuthority.Human,Decision:(FindingDecisionRecord)record),_=>new(entry,uid,claim,actor,FindingFeedbackAuthority.Human,Outcome:(FindingOutcomeRecord)record)};
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@run",run.Id);Add(q,"@uid",uid);Add(q,"@action",action);Add(q,"@connection",scope.ConnectionId);Add(q,"@repo",scope.RepositoryId);Add(q,"@sha",scope.HeadSha);Add(q,"@trust",trust.ToString());Add(q,"@origin",origin);Add(q,"@hash",hash);Add(q,"@protected",MemoryProtector(run.Id,id).Protect(JsonSerializer.Serialize(payload)));Add(q,"@supersedes",supersedes);
        q.CommandText=$"INSERT dbo.ReviewMemoryEntries(Id,SourceRunId,FindingUid,{column},ConnectionId,RepositoryId,HeadSha,Trust,Origin,SourceVersion,ContentHash,ProtectedClaim,SupersedesId) VALUES(@id,@run,@uid,@action,@connection,@repo,@sha,@trust,@origin,@sha,@hash,@protected,@supersedes)";q.ExecuteNonQuery();
    }
    public FindingFeedbackRecord RecordJudgment(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid,FindingFeedbackLabel label,string comment="",Guid? expectedPrevious=null)
    {
        var dimension=MemoryJudgmentTrust.Dimension(label);ValidateReason(comment,expectedPrevious is not null);var source=Source(user,policy,run,uid,true);
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,uid,true);
        CheckPrevious(Previous(q,"FindingFeedback",uid,policy.Actor,dimension),expectedPrevious);
        var record=new FindingFeedbackRecord(Guid.NewGuid(),uid,policy.Actor,label,FindingFeedbackAuthority.Human,comment,DateTimeOffset.UtcNow,expectedPrevious);
        q.Parameters.Clear();Add(q,"@id",record.Id);Add(q,"@uid",uid);Add(q,"@actor",policy.Actor);Add(q,"@label",label.ToString());Add(q,"@created",record.CreatedUtc.UtcDateTime);Add(q,"@previous",expectedPrevious);Add(q,"@protected",Protector("Feedback",uid,record.Id).Protect(JsonSerializer.Serialize(record)));
        q.CommandText="INSERT dbo.FindingFeedback(Id,FindingUid,Actor,Label,Authority,ProtectedComment,CreatedUtc,SupersedesId) VALUES(@id,@uid,@actor,@label,'Human',@protected,@created,@previous)";q.ExecuteNonQuery();
        AppendMemory(q,source.Run,source.Finding,record.Id,policy.Actor,"HumanJudgment",MemoryJudgmentTrust.From(label,record.Authority,source.Run.Origin),record,expectedPrevious);
        Guard(q,user,policy,run,uid,true);tx.Commit();Authorize(user,policy,true);return record;
    }
    public FindingDecisionRecord RecordDecision(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid,FindingDecisionKind kind,string reason,Guid? expectedPrevious=null)
    {
        ContractGuard.Enum(kind);ValidateReason(reason,true);var source=Source(user,policy,run,uid,true);
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,uid,true);
        CheckPrevious(Previous(q,"FindingDecisions",uid,policy.Actor),expectedPrevious);var record=new FindingDecisionRecord(Guid.NewGuid(),uid,policy.Actor,kind,FindingFeedbackAuthority.Human,reason,DateTimeOffset.UtcNow,expectedPrevious);
        q.Parameters.Clear();Add(q,"@id",record.Id);Add(q,"@uid",uid);Add(q,"@actor",policy.Actor);Add(q,"@kind",kind.ToString());Add(q,"@created",record.CreatedUtc.UtcDateTime);Add(q,"@previous",expectedPrevious);Add(q,"@protected",Protector("Decision",uid,record.Id).Protect(JsonSerializer.Serialize(record)));
        q.CommandText="INSERT dbo.FindingDecisions(Id,FindingUid,Actor,Kind,Authority,ProtectedRecord,CreatedUtc,SupersedesId) VALUES(@id,@uid,@actor,@kind,'Human',@protected,@created,@previous)";q.ExecuteNonQuery();
        AppendMemory(q,source.Run,source.Finding,record.Id,policy.Actor,"HumanDecision",MemoryTrust.Hypothesis,record,expectedPrevious);Guard(q,user,policy,run,uid,true);tx.Commit();Authorize(user,policy,true);return record;
    }
    public FindingOutcomeRecord RecordOutcome(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid,FindingOutcomeKind kind,string reason,string? commitSha=null,Guid? expectedPrevious=null)
    {
        ContractGuard.Enum(kind);ValidateReason(reason,true);
        if(commitSha is not null) RepositoryReadGuard.Scope("commit",commitSha);
        if(kind==FindingOutcomeKind.FixAccepted && commitSha is null) throw new ArgumentException("نتیجهٔ اصلاح پذیرفته‌شده به commit provenance نیاز دارد.");
        var source=Source(user,policy,run,uid,true);using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,uid,true);
        CheckPrevious(Previous(q,"FindingOutcomes",uid,policy.Actor),expectedPrevious);var record=new FindingOutcomeRecord(Guid.NewGuid(),uid,policy.Actor,kind,FindingFeedbackAuthority.Human,reason,commitSha,DateTimeOffset.UtcNow,expectedPrevious);
        q.Parameters.Clear();Add(q,"@id",record.Id);Add(q,"@uid",uid);Add(q,"@actor",policy.Actor);Add(q,"@kind",kind.ToString());Add(q,"@sha",commitSha);Add(q,"@created",record.CreatedUtc.UtcDateTime);Add(q,"@previous",expectedPrevious);Add(q,"@protected",Protector("Outcome",uid,record.Id).Protect(JsonSerializer.Serialize(record)));
        q.CommandText="INSERT dbo.FindingOutcomes(Id,FindingUid,Actor,Kind,Authority,CommitSha,ProtectedRecord,CreatedUtc,SupersedesId) VALUES(@id,@uid,@actor,@kind,'Human',@sha,@protected,@created,@previous)";q.ExecuteNonQuery();
        AppendMemory(q,source.Run,source.Finding,record.Id,policy.Actor,"HumanOutcome",MemoryTrust.Hypothesis,record,expectedPrevious);Guard(q,user,policy,run,uid,true);tx.Commit();Authorize(user,policy,true);return record;
    }
    public IReadOnlyList<FindingFeedbackRecord> ReadFeedback(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid)
    {
        Source(user,policy,run,uid,false);using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,uid,false);
        q.Parameters.Clear();Add(q,"@uid",uid);q.CommandText="SELECT Id,Actor,Label,Authority,ProtectedComment,CreatedUtc,SupersedesId FROM dbo.FindingFeedback WHERE FindingUid=@uid ORDER BY CreatedUtc,Id";
        var records=new List<FindingFeedbackRecord>();using(var reader=q.ExecuteReader()) while(reader.Read())
        {
            var id=reader.GetGuid(0);var record=JsonSerializer.Deserialize<FindingFeedbackRecord>(Protector("Feedback",uid,id).Unprotect(reader.GetString(4)))!;
            if(record.Id!=id || record.FindingUid!=uid || record.Actor!=reader.GetString(1) || record.Label.ToString()!=reader.GetString(2) || record.Authority.ToString()!=reader.GetString(3) || record.CreatedUtc.UtcDateTime!=reader.GetDateTime(5) || record.SupersedesId!=(reader.IsDBNull(6)?null:reader.GetGuid(6))) throw new InvalidOperationException("منشأ feedback ناسازگار است.");
            ValidateReason(record.Comment);records.Add(record);
        }
        Guard(q,user,policy,run,uid,false);tx.Commit();Authorize(user,policy,false);return records;
    }
    public IReadOnlyList<ActorFindingJudgment> Current(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid)
    {
        var records=ReadFeedback(user,policy,run,uid).Where(r=>r.Authority==FindingFeedbackAuthority.Human).ToArray();var superseded=records.Where(r=>r.SupersedesId is not null).Select(r=>r.SupersedesId!.Value).ToHashSet();
        return records.GroupBy(r=>r.Actor).Select(g=>new ActorFindingJudgment(g.Key,
            g.SingleOrDefault(r=>!superseded.Contains(r.Id) && MemoryJudgmentTrust.Dimension(r.Label)=="Validity"),
            g.SingleOrDefault(r=>!superseded.Contains(r.Id) && MemoryJudgmentTrust.Dimension(r.Label)=="Usefulness"),
            g.SingleOrDefault(r=>!superseded.Contains(r.Id) && MemoryJudgmentTrust.Dimension(r.Label)=="Awareness"))).ToArray();
    }
    private IReadOnlyList<object> ReadActions(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid,bool outcomes)
    {
        Source(user,policy,run,uid,false);using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,uid,false);
        var table=outcomes?"FindingOutcomes":"FindingDecisions";q.Parameters.Clear();Add(q,"@uid",uid);
        q.CommandText=$"SELECT Id,Actor,Kind,Authority,ProtectedRecord,CreatedUtc,SupersedesId,{(outcomes?"CommitSha":"CAST(NULL AS varchar(64))")} FROM dbo.{table} WHERE FindingUid=@uid ORDER BY CreatedUtc,Id";
        var result=new List<object>();using(var reader=q.ExecuteReader()) while(reader.Read())
        {
            var id=reader.GetGuid(0);var json=Protector(outcomes?"Outcome":"Decision",uid,id).Unprotect(reader.GetString(4));
            object record=outcomes?JsonSerializer.Deserialize<FindingOutcomeRecord>(json)!:JsonSerializer.Deserialize<FindingDecisionRecord>(json)!;
            var values=record switch {FindingOutcomeRecord o=>(o.Id,o.FindingUid,o.Actor,o.Kind.ToString(),o.Authority,o.Reason,o.CreatedUtc,o.SupersedesId,o.CommitSha),FindingDecisionRecord d=>(d.Id,d.FindingUid,d.Actor,d.Kind.ToString(),d.Authority,d.Reason,d.CreatedUtc,d.SupersedesId,(string?)null),_=>throw new InvalidOperationException()};
            if(values.Item1!=id || values.Item2!=uid || values.Item3!=reader.GetString(1) || values.Item4!=reader.GetString(2) || values.Item5!=FindingFeedbackAuthority.Human || values.Item5.ToString()!=reader.GetString(3)
                || values.Item7.UtcDateTime!=reader.GetDateTime(5) || values.Item8!=(reader.IsDBNull(6)?null:reader.GetGuid(6)) || values.Item9!=(reader.IsDBNull(7)?null:reader.GetString(7))) throw new InvalidOperationException("منشأ تصمیم یا نتیجه ناسازگار است.");
            ValidateReason(values.Item6,true);result.Add(record);
        }
        Guard(q,user,policy,run,uid,false);tx.Commit();Authorize(user,policy,false);return result;
    }
    public IReadOnlyList<FindingDecisionRecord> ReadDecisions(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid)=>ReadActions(user,policy,run,uid,false).Cast<FindingDecisionRecord>().ToArray();
    public IReadOnlyList<FindingOutcomeRecord> ReadOutcomes(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid)=>ReadActions(user,policy,run,uid,true).Cast<FindingOutcomeRecord>().ToArray();
    public IReadOnlyList<JudgedMemoryRecord> ReadMemory(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid)
    {
        var source=Source(user,policy,run,uid,false);
        var feedback=ReadFeedback(user,policy,run,uid).ToDictionary(f=>f.Id);var decisions=ReadDecisions(user,policy,run,uid).ToDictionary(d=>d.Id);var outcomes=ReadOutcomes(user,policy,run,uid).ToDictionary(o=>o.Id);
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,uid,false);
        q.Parameters.Clear();Add(q,"@run",run);Add(q,"@uid",uid);
        q.CommandText="SELECT Id,Trust,Origin,SourceVersion,ContentHash,ProtectedClaim,SupersedesId,DecisionId,FindingDecisionId,FindingOutcomeId FROM dbo.ReviewMemoryEntries WHERE SourceRunId=@run AND FindingUid=@uid AND Status='Active' AND Origin IN ('HumanJudgment','HumanDecision','HumanOutcome') ORDER BY CreatedUtc,Id";
        var result=new List<JudgedMemoryRecord>();using(var reader=q.ExecuteReader()) while(reader.Read())
        {
            var id=reader.GetGuid(0);var record=JsonSerializer.Deserialize<JudgedMemoryRecord>(MemoryProtector(run,id).Unprotect(reader.GetString(5)))!;record.Entry.Validate();
            var origin=reader.GetString(2);object? action=origin switch {"HumanJudgment" when record.Judgment is not null && reader.GetGuid(7)==record.Judgment.Id && feedback.TryGetValue(record.Judgment.Id,out var f) && f==record.Judgment=>f,
                "HumanDecision" when record.Decision is not null && reader.GetGuid(8)==record.Decision.Id && decisions.TryGetValue(record.Decision.Id,out var d) && d==record.Decision=>d,
                "HumanOutcome" when record.Outcome is not null && reader.GetGuid(9)==record.Outcome.Id && outcomes.TryGetValue(record.Outcome.Id,out var o) && o==record.Outcome=>o,_=>null};
            var actor=action switch {FindingFeedbackRecord f=>f.Actor,FindingDecisionRecord d=>d.Actor,FindingOutcomeRecord o=>o.Actor,_=>null};
            var expectedTrust=origin=="HumanJudgment"?MemoryJudgmentTrust.From(record.Judgment?.Label,record.Authority,source.Run.Origin):MemoryTrust.Hypothesis;
            if(action is null || record.Actor!=actor || record.Authority!=FindingFeedbackAuthority.Human || record.FindingUid!=uid || record.Entry.Id!=id || record.Entry.SourceRunId!=run
                || record.Entry.Scope.ConnectionId!=policy.Scope.ConnectionId || record.Entry.Scope.RepositoryId!=policy.Scope.RepositoryId || record.Entry.Scope.HeadSha!=source.Run.MergeRequest.Sha
                || record.Entry.SourceVersion!=source.Run.MergeRequest.Sha || record.Entry.SourceVersion!=reader.GetString(3) || record.Entry.Trust!=expectedTrust || record.Entry.Trust.ToString()!=reader.GetString(1)
                || record.Entry.Content.Id!=id.ToString("N") || record.Entry.Content.ContentHash!=reader.GetString(4) || ReviewStepStore.Hash(JsonSerializer.Serialize(new{uid,claim=record.Claim,record=action}))!=reader.GetString(4)
                || record.Entry.SupersedesId!=(reader.IsDBNull(6)?null:reader.GetGuid(6))) throw new InvalidOperationException("منشأ حافظهٔ قضاوت ناسازگار است.");
            if(!policy.AllowsPath(record.Claim.File) || !SafeClaim(record.Claim)) throw new UnauthorizedAccessException("محتوای حافظه مجاز نیست.");result.Add(record);
        }
        Guard(q,user,policy,run,uid,false);tx.Commit();Authorize(user,policy,false);return result;
    }
}
