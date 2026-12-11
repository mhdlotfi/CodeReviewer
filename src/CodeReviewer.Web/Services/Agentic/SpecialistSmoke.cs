using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public static class SpecialistSmoke
{
    public static async Task RunAsync(IServiceProvider services,IConfiguration config,ReviewRun original,CancellationToken ct)
    {
        var db=services.GetRequiredService<SqlDataStore>();var before=JsonSerializer.Serialize(original);var user=EngineeringKnowledgeSetup.LocalOwner(config);
        var catalog=services.GetRequiredService<ConnectionCatalogStore>().Snapshot();var model=catalog.Models.Single(m=>m.Id==catalog.DefaultModelId && m.Enabled);
        if(services.GetRequiredService<ModelCapabilityStore>().Read(ModelCapabilityStore.Identity(model)) is not {ProbeState:ProbeState.Ready})
        {Console.WriteLine(JsonSerializer.Serialize(new{Diagnostic="SpecialistLiveDmp",Passed=false,Reason="CapabilityUnavailable",ModelCalls=0}));Environment.ExitCode=2;return;}
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,new(original.MergeRequest.ConnectionId,original.MergeRequest.RepositoryId,original.MergeRequest.Sha),
            new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.Documentation,EvidenceSourceKind.BusinessRule},[],20,12000));
        var profile=new ReviewProfile{EngineMode=ReviewEngineMode.Agentic,MaxOutputTokens=1024,ModelTimeoutSeconds=35,ModelRetryCount=0,TimeoutSeconds=120};
        var temporary=db.StartReview(original.MergeRequest,model.Name,"Stage6SpecialistDiagnostic",profile);var root=new ReviewLease(temporary,Guid.NewGuid(),1);
        using var connection=new SqlConnection(SqlConnections.ConnectionString(config));connection.Open();
        try
        {
            using(var q=connection.CreateCommand())
            {
                q.CommandText="INSERT dbo.ReviewJobs(RunId,Payload,State,LeaseOwner,LeaseFence,LeaseExpiresUtc) VALUES(@run,'{}','Running',@owner,1,DATEADD(minute,3,SYSUTCDATETIME()))";
                q.Parameters.AddWithValue("@run",temporary);q.Parameters.AddWithValue("@owner",root.Owner);q.ExecuteNonQuery();
            }
            using var lease=ReviewLeaseContext.Push(root);var store=services.GetRequiredService<OrchestratorSchedulerStore>();
            var path=original.Findings.First().File;
            var budget=new AgentBudget(MaxRequests:4,MaxToolCalls:8,MaxTasks:4,MaxDepth:0,MaxTokens:30000,TimeoutSeconds:120);
            store.Initialize(user,policy,temporary,new("یافتن قرارداد و تست مرتبط با تغییر",[path],["correctness"]),budget,new(Enabled:true,Retrieval:true));
            var action=new PlanAction(Guid.NewGuid(),AgentActionKind.CreateTask,"یافتن قرارداد و callerهای مرتبط",AgentRole.ContextScout,null,[],[],
                budget with{MaxRequests=2,MaxToolCalls=3,MaxTokens=20000},"پس از بررسی شاهد یا اتمام بودجه","زمینهٔ مرتبط لازم است");
            store.AcceptPlan(user,policy,temporary,0,new(temporary,policy.Scope,[action]));
            var result=await services.GetRequiredService<SpecialistAgentRunner>().RunAsync(user,policy,temporary,action.Id,model.Id,new HashSet<Guid>{model.Id},profile,ct);
            var unchanged=before==JsonSerializer.Serialize(db.History(id:original.Id).Single());
            var passed=result.State==AgentTaskState.Succeeded && result.EvidenceIds.Count>0 && unchanged;
            Console.WriteLine(JsonSerializer.Serialize(new{Diagnostic="SpecialistLiveDmp",Passed=passed,State=result.State.ToString(),Coverage=result.Coverage.ToString(),
                EvidenceCount=result.EvidenceIds.Count,Claims=result.Claims.Count,ModelCalls=result.Usage.Requests,ToolCalls=result.Usage.ToolCalls,UnknownCount=result.Unknowns.Count,
                Failure=result.Unknowns.FirstOrDefault(s=>Enum.GetValues<ModelErrorKind>().Any(k=>s=="SpecialistFailure:"+k)),
                OriginalReviewUnchanged=unchanged,PublicationCalls=0,PlanSource="HostDiagnostic",ChildModelSource="LiveConfiguredLlm"}));
            if(!passed)Environment.ExitCode=2;
        }
        catch(Exception error) when(error is ModelRequestFailure or ModelRepackRequiredException or HttpRequestException or ArgumentException or InvalidOperationException)
        {Environment.ExitCode=2;Console.WriteLine(JsonSerializer.Serialize(new{Diagnostic="SpecialistLiveDmp",Passed=false,Reason=ModelFailureClassifier.From(error,DateTimeOffset.UtcNow).Kind.ToString(),PublicationCalls=0}));}
        finally
        {
            using(var q=connection.CreateCommand())
            {q.CommandText="UPDATE dbo.ReviewJobs SET State='Completed',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE RunId=@run AND LeaseOwner=@owner";q.Parameters.AddWithValue("@run",temporary);q.Parameters.AddWithValue("@owner",root.Owner);q.ExecuteNonQuery();}
            if(db.ReadReviewLog(temporary)?.Status=="Running")db.FinishReview(temporary,"DiagnosticCompleted",0,[]);
            if(db.DeleteReview(temporary)!=ReviewDeleteResult.Deleted)throw new InvalidOperationException("پاک‌سازی diagnostic کامل نشد.");
            Console.WriteLine(JsonSerializer.Serialize(new{TemporaryRunDeleted=true,OriginalReviewUnchanged=before==JsonSerializer.Serialize(db.History(id:original.Id).Single())}));
        }
    }
}
