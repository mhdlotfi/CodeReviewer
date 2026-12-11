using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
namespace CodeReviewer.Web.Services.Agentic;
public sealed record BehaviorObservation(int Attempts,int Failures,int Retries,int RateLimits,int InfrastructureFailures,long? UsedTokens,int Duplicates,long LatencyMilliseconds,string Coverage)
{public bool AttemptTelemetryAvailable=>Attempts>0;}
public sealed record ReflectionBehaviorObservation(int Produced,int Accepted,int Rejected,int Unknown,
    int TrustedFalsePositives,int TrustedValidityDenominator)
{
    public double? FalsePositiveRate => TrustedValidityDenominator == 0 ? null
        : (double)TrustedFalsePositives / TrustedValidityDenominator;
}
public sealed record ReflectionBehaviorJudgment(FindingFeedbackLabel Label,bool IndependentHuman);
public static class ReflectionBehaviorAssessment
{
    public static ReflectionBehaviorObservation Calculate(IEnumerable<ReflectionDisposition> dispositions,
        IEnumerable<ReflectionBehaviorJudgment> judgments,bool trustedLabelsAllowed)
    {
        var values=dispositions.ToArray();
        var trusted=trustedLabelsAllowed ? judgments.Where(x=>x.IndependentHuman
            && x.Label is FindingFeedbackLabel.Valid or FindingFeedbackLabel.FalsePositive).ToArray() : [];
        return new(values.Length,values.Count(x=>x==ReflectionDisposition.Accepted),values.Count(x=>x==ReflectionDisposition.Rejected),
            values.Count(x=>x==ReflectionDisposition.NeedsHumanReview),trusted.Count(x=>x.Label==FindingFeedbackLabel.FalsePositive),trusted.Length);
    }
}
public sealed record BehaviorCandidateHint(Guid AssessmentId,string Action,string Reason);
public sealed record BehaviorAssessment(Guid Id,Guid RunId,int Version,BehaviorObservation Metrics,string? ModelCritique,string CritiqueTrust,string Quality,
    bool IsEvaluation,IReadOnlyList<BehaviorCandidateHint> Candidates,ReflectionBehaviorObservation? Reflection=null);
public static class BehaviorAssessmentStore
{
    private static IDataProtector Protector(IDataProtectionProvider p,Guid run,int version)=>p.CreateProtector("CodeReviewer.BehaviorAssessment.v1",run.ToString("N"),version.ToString(System.Globalization.CultureInfo.InvariantCulture));
    public static void Capture(SqlCommand q,IDataProtectionProvider protection,Guid run,string? critique=null)
    {
        if(critique is not null && (critique.Length>2000 || !RepositoryContentSafety.AllowsContent(critique)))throw new ArgumentException("نقد معتبر نیست.");
        q.Parameters.Clear();q.Parameters.AddWithValue("@run",run);q.CommandText="SELECT Status,Origin,DATEDIFF_BIG(millisecond,StartedUtc,COALESCE(FinishedUtc,SYSUTCDATETIME())) FROM dbo.ReviewRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@run";
        string status,origin;long latency;using(var r=q.ExecuteReader()){if(!r.Read())throw new InvalidOperationException();status=r.GetString(0);origin=r.GetString(1);latency=Math.Max(0,r.GetInt64(2));}if(status=="Running")return;
        q.CommandText="SELECT COALESCE(MAX(Version),0) FROM dbo.BehavioralAssessments WHERE RunId=@run";var version=Convert.ToInt32(q.ExecuteScalar());if(version>0 && critique is null)return;version++;
        q.CommandText="SELECT COUNT(*),COALESCE(SUM(CASE WHEN a.ErrorKind IS NOT NULL THEN 1 ELSE 0 END),0),COALESCE(SUM(CASE WHEN a.Attempt>1 THEN 1 ELSE 0 END),0),COALESCE(SUM(CASE WHEN a.ErrorKind='RateLimited' THEN 1 ELSE 0 END),0),COALESCE(SUM(CASE WHEN a.ErrorKind IN ('ProviderTransient','AttemptTimeout','RateLimited','Authentication','Authorization','InvalidEndpoint') THEN 1 ELSE 0 END),0),CASE WHEN COUNT(*)=0 OR SUM(CASE WHEN a.InputTokens IS NULL OR a.OutputTokens IS NULL THEN 1 ELSE 0 END)>0 THEN NULL ELSE SUM(a.InputTokens+a.OutputTokens) END FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run";
        int attempts,failures,retries,rates,infra;long? usage;using(var r=q.ExecuteReader()){r.Read();attempts=r.GetInt32(0);failures=r.GetInt32(1);retries=r.GetInt32(2);rates=r.GetInt32(3);infra=r.GetInt32(4);usage=r.IsDBNull(5)?null:r.GetInt64(5);}
        q.CommandText="SELECT COALESCE(SUM(n-1),0) FROM(SELECT COUNT(*) n FROM dbo.Findings f JOIN dbo.FindingIdentities i ON i.FindingUid=f.FindingUid WHERE f.ReviewId=@run GROUP BY i.Fingerprint HAVING COUNT(*)>1) d";var duplicates=Convert.ToInt32(q.ExecuteScalar());
        q.CommandText="""
            SELECT fr.Disposition FROM dbo.FindingReflections fr
            JOIN dbo.ReviewPipelineManifests m ON m.Id=fr.ManifestId
            WHERE m.RunId=@run AND NOT EXISTS(SELECT 1 FROM dbo.FindingReflections child WHERE child.SupersedesId=fr.Id)
            """;
        var dispositions=new List<ReflectionDisposition>();using(var r=q.ExecuteReader())while(r.Read())
            dispositions.Add(Enum.Parse<ReflectionDisposition>(r.GetString(0)));
        q.CommandText="""
            SELECT feedback.Label,feedback.Authority FROM dbo.FindingFeedback feedback
            JOIN dbo.FindingIdentities fi ON fi.FindingUid=feedback.FindingUid
            WHERE fi.ReviewId=@run AND feedback.Label IN ('Valid','FalsePositive')
              AND NOT EXISTS(SELECT 1 FROM dbo.FindingFeedback child WHERE child.SupersedesId=feedback.Id)
            """;
        var judgments=new List<ReflectionBehaviorJudgment>();using(var r=q.ExecuteReader())while(r.Read())
            judgments.Add(new(Enum.Parse<FindingFeedbackLabel>(r.GetString(0)),r.GetString(1)=="Human"));
        q.CommandText="SELECT COUNT(*) FROM dbo.ReviewPipelineManifests WHERE RunId=@run AND Mode='Shadow'";
        var shadow=Convert.ToInt32(q.ExecuteScalar())>0;
        var reflection=ReflectionBehaviorAssessment.Calculate(dispositions,judgments,!shadow && !MemoryJudgmentTrust.ExcludedOrigin(origin));
        var id=Guid.NewGuid();var candidates=new List<BehaviorCandidateHint>();if(rates>0)candidates.Add(new(id,"ReduceConcurrency","ObservedRateLimits"));if(retries>0)candidates.Add(new(id,"InspectRecovery","ObservedRetries"));if(duplicates>0)candidates.Add(new(id,"InspectDeduplication","ObservedDuplicateFindings"));
        var metrics=new BehaviorObservation(attempts,failures,retries,rates,infra,usage,duplicates,latency,status=="Completed"?"RunCompleted;ScopeCoverageNotAssessed":"Partial");
        var item=new BehaviorAssessment(id,run,version,metrics,null,"Hypothesis","Unknown",MemoryJudgmentTrust.ExcludedOrigin(origin),candidates,reflection);var json=JsonSerializer.Serialize(item);
        q.Parameters.AddWithValue("@id",id);q.Parameters.AddWithValue("@version",version);q.Parameters.AddWithValue("@payload",Protector(protection,run,version).Protect(json));q.Parameters.AddWithValue("@hash",ReviewStepStore.Hash(json));q.Parameters.AddWithValue("@evaluation",item.IsEvaluation);
        q.Parameters.AddWithValue("@critique",(object?)(critique is null?null:Protector(protection,run,version).Protect(critique)) ?? DBNull.Value);q.Parameters.AddWithValue("@critiqueHash",(object?)(critique is null?null:ReviewStepStore.Hash(critique)) ?? DBNull.Value);
        q.CommandText="INSERT dbo.BehavioralAssessments(Id,RunId,Version,ProtectedMetrics,ProtectedCritique,MetricsHash,CritiqueHash,Quality,IsEvaluation) VALUES(@id,@run,@version,@payload,@critique,@hash,@critiqueHash,'Unknown',@evaluation)";q.ExecuteNonQuery();
    }
    public static IReadOnlyList<BehaviorAssessment> Read(IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        policies.Revalidate(user,policy);if(!policy.Policy.Enabled || !policy.Policy.Sources.Contains(EvidenceSourceKind.ReviewMemory))throw new UnauthorizedAccessException("assessment در سیاست مجاز نیست.");using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var q=c.CreateCommand();q.Parameters.AddWithValue("@run",run);q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT a.Id,a.Version,a.ProtectedMetrics,a.MetricsHash,a.ProtectedCritique,a.CritiqueHash FROM dbo.BehavioralAssessments a JOIN dbo.ReviewRuns r ON r.Id=a.RunId WHERE a.RunId=@run AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo ORDER BY a.Version";
        var result=new List<BehaviorAssessment>();using(var r=q.ExecuteReader())while(r.Read())
        {
            var json=Protector(protection,run,r.GetInt32(1)).Unprotect(r.GetString(2));var item=JsonSerializer.Deserialize<BehaviorAssessment>(json)!;
            if(item.Id!=r.GetGuid(0)||item.RunId!=run||item.Version!=r.GetInt32(1)||item.Quality!="Unknown"||item.CritiqueTrust!="Hypothesis"||item.ModelCritique is not null||ReviewStepStore.Hash(json)!=r.GetString(3))throw new InvalidOperationException("منشأ assessment ناسازگار است.");
            if(!r.IsDBNull(4)){var critique=Protector(protection,run,item.Version).Unprotect(r.GetString(4));if(r.IsDBNull(5)||ReviewStepStore.Hash(critique)!=r.GetString(5)||!RepositoryContentSafety.AllowsContent(critique))throw new InvalidOperationException("منشأ critique ناسازگار است.");item=item with{ModelCritique=critique};}result.Add(item);
        }
        policies.Revalidate(user,policy);return result;
    }
}
