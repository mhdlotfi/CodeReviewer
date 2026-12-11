using System.Text.Json;
namespace CodeReviewer.Web.Services.Agentic;
public static class MemoryStageSmoke
{
    public static async Task RunAsync(IServiceProvider services,IConfiguration config,ReviewRun original,CancellationToken ct)
    {
        var user=EngineeringKnowledgeSetup.LocalOwner(config);var db=services.GetRequiredService<SqlDataStore>();var originalJson=JsonSerializer.Serialize(original);
        var connection=services.GetRequiredService<ConnectionCatalogStore>().Snapshot().Sources.Single(s=>s.Id==original.MergeRequest.ConnectionId);
        using var client=services.GetRequiredService<IHttpClientFactory>().CreateClient(ServiceHttp.SourceControlClientName);client.BaseAddress=new Uri(connection.BaseUrl.TrimEnd('/')+"/");client.Timeout=TimeSpan.FromSeconds(8);client.DefaultRequestHeaders.Add("PRIVATE-TOKEN",connection.Token);
        async Task<string?> Observe(CancellationToken token){using var json=await GitLabProvider.Get(client,$"api/v4/projects/{Uri.EscapeDataString(original.MergeRequest.RepositoryId)}/merge_requests/{original.MergeRequest.Number}",token);return json.RootElement.GetProperty("sha").GetString();}
        string? liveHead=null;try{liveHead=await Observe(ct);}catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or OperationCanceledException){}
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,new(original.MergeRequest.ConnectionId,original.MergeRequest.RepositoryId,liveHead ?? original.MergeRequest.Sha),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.ReviewMemory,EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.Documentation,EvidenceSourceKind.BusinessRule},[],20,24000));
        var memory=services.GetRequiredService<ReviewMemorySearch>().Search(user,policy,new([original.Findings.First().File],[],[],[],[],[],10,12000)).Hits.First();
        var revalidation=await services.GetRequiredService<MemoryRevalidator>().RevalidateAsync(user,policy,memory.Entry.Id,memory.Claim.File,Observe,ct);
        var temporary=db.StartReview(original.MergeRequest,"diagnostic","Stage5Diagnostic",new());
        try
        {
            db.FinishReview(temporary,"DiagnosticCompleted",1,[original.Findings.First()]);var uid=db.History(id:temporary).Single().Findings.Single().FindingUid!.Value;
            var judgments=services.GetRequiredService<FindingJudgmentStore>();judgments.RecordJudgment(user,policy,temporary,uid,FindingFeedbackLabel.Useful,"synthetic lifecycle check");
            var before=judgments.ReadMemory(user,policy,temporary,uid).Count;
            var revoked=services.GetRequiredService<ReviewMemoryLifecycle>().RevokeRun(user,policy,temporary);
            var after=judgments.ReadMemory(user,policy,temporary,uid).Count;
            var assessment=BehaviorAssessmentStore.Read(config,services.GetRequiredService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),services.GetRequiredService<RepositoryPolicyResolver>(),user,policy,temporary).Single();
            var passed=before==1 && revoked==1 && after==0 && assessment.Quality=="Unknown" && assessment.IsEvaluation && !revalidation.CanRepeatFinding && !revalidation.CanSuppressInvestigation && originalJson==JsonSerializer.Serialize(db.History(id:original.Id).Single());
            Console.WriteLine(JsonSerializer.Serialize(new {Diagnostic="MemoryStageRealSql",original.MergeRequest.RepositoryId,Passed=passed,Revalidation=revalidation.Status,RevalidationLivePassed=revalidation.Status is not("HeadUnavailable" or "StaleHead" or "CurrentWitnessUnavailable"),assessment.Quality,assessment.IsEvaluation,Revoked=revoked,OriginalReviewUnchanged=originalJson==JsonSerializer.Serialize(db.History(id:original.Id).Single()),ModelCalls=0,PublicationCalls=0}));if(!passed)throw new InvalidOperationException("آزمون مرحلهٔ حافظه موفق نشد.");
        }
        finally{if(db.ReadReviewLog(temporary)?.Status=="Running")db.FinishReview(temporary,"Failed",0,[]);if(db.DeleteReview(temporary)!=ReviewDeleteResult.Deleted)throw new InvalidOperationException("پاک‌سازی diagnostic کامل نشد.");Console.WriteLine(JsonSerializer.Serialize(new{TemporaryRunDeleted=true}));}
    }
}
