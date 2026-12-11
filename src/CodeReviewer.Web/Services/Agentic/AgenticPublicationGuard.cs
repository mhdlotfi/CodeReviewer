using System.Security.Claims;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class AgenticPublicationGuard(SqlDataStore database,AgenticRunContextStore contexts,OrchestratorSchedulerStore scheduler,
    RepositoryEvidenceStore evidence,RepositorySourceReader source,ReviewPipelineManifestStore? manifests=null,IConfiguration? config=null)
{
    public async Task<ReviewRun> ValidateAsync(ReviewRun supplied,CancellationToken ct)
    {
        var run=database.History(id:supplied.Id).Single();
        EnsureProductionOrigin(run.Origin);
        if(run.Profile?.EngineMode!=ReviewEngineMode.Agentic)return run;
        if(database.ReadSnapshot<ReviewEngineSelection>(run.MergeRequest.ConnectionId,$"engine:{run.Id}")?.Selected==ReviewEngineMode.Legacy)return run;
        var user=ReviewActorContext.Current ?? throw new UnauthorizedAccessException("هویت انتشار لازم است.");
        var context=contexts.Read(user,run.Id) ?? throw new UnauthorizedAccessException("اختیار frozen انتشار ثبت نشده است.");
        if(!context.PublishAllowed)throw new UnauthorizedAccessException("انتشار هنگام آغاز این بازبینی فعال نشده بود.");
        var policy=context.Policy();
        var native=manifests?.ReadByRun(run.Id);
        if(native is not null)
        {
            if(!native.PublishAllowed || native.State!=ReviewPipelineManifestState.Completed || native.HeadSha!=policy.Scope.HeadSha)
                throw new InvalidOperationException("manifest native برای انتشار کامل و current نیست.");
            if(await source.ObserveRequestHeadAsync(user,policy,run.MergeRequest.Number,ct)!=policy.Scope.HeadSha)
                throw new InvalidOperationException("نسخهٔ درخواست تغییر کرده یا قابل تأیید نیست؛ انتشار متوقف شد.");
            EnsureNativeFindings(run,native);contexts.Read(user,run.Id);return run;
        }
        var state=scheduler.ReadReport(user,policy,run.Id).State;
        if(state.Report is null)throw new InvalidOperationException("گزارش Agentic هنوز نهایی نشده است.");
        if(await source.ObserveRequestHeadAsync(user,policy,run.MergeRequest.Number,ct)!=policy.Scope.HeadSha)
            throw new InvalidOperationException("نسخهٔ درخواست تغییر کرده یا قابل تأیید نیست؛ انتشار متوقف شد.");
        var verified=AgenticFindingProjection.Verified(state,id=>evidence.ResolveEvidence(user,policy,run.Id,id).Evidence);
        if(run.Findings.Any(f=>!verified.Contains(f with{FindingUid=null})))throw new UnauthorizedAccessException("یافتهٔ تأییدنشده قابل انتشار نیست.");
        contexts.Read(user,run.Id);return run;
    }
    private void EnsureNativeFindings(ReviewRun run,ReviewPipelineManifestRecord manifest)
    {
        if(config is null)throw new InvalidOperationException("اعتبارسنج publication native در دسترس نیست.");
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var q=c.CreateCommand();
        foreach(var finding in run.Findings)
        {
            if(finding.FindingUid is not{} uid)throw new UnauthorizedAccessException("یافتهٔ native بدون identity قابل انتشار نیست.");
            q.Parameters.Clear();q.Parameters.AddWithValue("@manifest",manifest.Id);q.Parameters.AddWithValue("@finding",uid);
            q.CommandText="""
                SELECT COUNT(*) FROM dbo.FindingAnchorResolutions a
                WHERE a.ManifestId=@manifest AND a.FindingUid=@finding AND a.Status IN ('ExactHunk','ExactHead','UniqueCrossFile')
                  AND a.Version=(SELECT MAX(x.Version) FROM dbo.FindingAnchorResolutions x WHERE x.ManifestId=@manifest AND x.FindingUid=@finding)
                  AND EXISTS(SELECT 1 FROM dbo.FindingReflections r WHERE r.ManifestId=@manifest AND r.FindingUid=@finding
                    AND r.Disposition='Accepted' AND r.Version=(SELECT MAX(y.Version) FROM dbo.FindingReflections y WHERE y.ManifestId=@manifest AND y.FindingUid=@finding));
                """;
            if(Convert.ToInt32(q.ExecuteScalar())!=1)throw new UnauthorizedAccessException("یافتهٔ native بدون anchor/reflection معتبر قابل انتشار نیست.");
        }
    }
    public static void EnsureProductionOrigin(string origin)
    {
        if(MemoryJudgmentTrust.ExcludedOrigin(origin))throw new UnauthorizedAccessException("انتشار اجرای ارزیابی، آزمایشی یا tuning مجاز نیست.");
    }
}
