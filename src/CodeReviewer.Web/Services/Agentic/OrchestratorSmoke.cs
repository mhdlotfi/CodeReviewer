using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public static class OrchestratorSmoke
{
    public static async Task RunAsync(IServiceProvider services,IConfiguration config,ReviewRun original,CancellationToken ct)
    {
        var db=services.GetRequiredService<SqlDataStore>();var originalJson=JsonSerializer.Serialize(original);
        var user=EngineeringKnowledgeSetup.LocalOwner(config);var catalog=services.GetRequiredService<ConnectionCatalogStore>().Snapshot();
        var model=catalog.Models.Single(m=>m.Id==catalog.DefaultModelId && m.Enabled);
        // این smoke توان اندازه‌گیری‌شده را دور نمی‌زند و خودش probe تازه نمی‌فرستد.
        if(services.GetRequiredService<ModelCapabilityStore>().Read(ModelCapabilityStore.Identity(model)) is not {} capability || ReviewModelProtocol.Select(capability,true) is null)
        {Console.WriteLine(JsonSerializer.Serialize(new{Diagnostic="OrchestratorLiveSynthetic",Passed=false,Reason="PlanningCapabilityUnavailable",ModelCalls=0}));Environment.ExitCode=2;return;}
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,new(original.MergeRequest.ConnectionId,original.MergeRequest.RepositoryId,original.MergeRequest.Sha),
            new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test},[],20,12000));
        var profile=new ReviewProfile{EngineMode=ReviewEngineMode.Agentic,MaxOutputTokens=1024,ModelRetryCount=0,ModelTimeoutSeconds=40,TimeoutSeconds=120};
        var temporary=db.StartReview(original.MergeRequest with{Title="synthetic orchestration diagnostic"},model.Name,"Stage6PlannerDiagnostic",profile);
        var root=new ReviewLease(temporary,Guid.NewGuid(),1);var store=services.GetRequiredService<OrchestratorSchedulerStore>();
        using var connection=new SqlConnection(SqlConnections.ConnectionString(config));connection.Open();
        try
        {
            using(var command=connection.CreateCommand())
            {
                command.CommandText="INSERT dbo.ReviewJobs(RunId,Payload,State,LeaseOwner,LeaseFence,LeaseExpiresUtc) VALUES(@run,'{}','Running',@owner,1,DATEADD(minute,3,SYSUTCDATETIME()))";
                command.Parameters.AddWithValue("@run",temporary);command.Parameters.AddWithValue("@owner",root.Owner);command.ExecuteNonQuery();
            }
            using var lease=ReviewLeaseContext.Push(root);
            store.Initialize(user,policy,temporary,new("Synthetic review of File.cs. First inspect the changed method. If the child reports CallerContractMissing, create a NEW task to investigate the caller contract before completing. Use ContextScout or DomainReviewer correctness. Do not create task goals already investigated.",["File.cs"],["correctness"]),
                new(MaxRequests:4,MaxToolCalls:0,MaxTasks:4,MaxDepth:0,MaxTokens:30000,TimeoutSeconds:120),new(Enabled:true));
            var orchestrator=new ReviewOrchestrator(store,services.GetRequiredService<IReviewPlanner>());var first=await orchestrator.AdvanceAsync(user,policy,temporary,model,profile,ct);
            var firstIds=first.Tasks.Select(t=>t.Action.Id).ToHashSet();
            var checkpoint=store.Read(user,policy,temporary);
            // پاسخ فرزند fixture مصنوعی میزبان است؛ فقط تصمیم‌های planner از LLM واقعی می‌آیند.
            while(checkpoint.State.Tasks.Any(t=>t.State==AgentTaskState.Ready))
            {
                var task=checkpoint.State.Tasks.First(t=>t.State==AgentTaskState.Ready);
                checkpoint=store.RecordResult(user,policy,temporary,new(task.Action.Id,AgentTaskState.Succeeded,CoverageState.Partial,[],[],
                    [new("File.cs","correctness",CoverageState.Partial,"CallerContractMissing")],["CallerContractMissing: changed method inspected, caller contract is not yet available"],new(null,null,0,0)));
            }
            var second=await orchestrator.AdvanceAsync(user,policy,temporary,model,profile,ct);
            var replan=second.Tasks.Any(t=>!firstIds.Contains(t.Action.Id));var unchanged=originalJson==JsonSerializer.Serialize(db.History(id:original.Id).Single());
            using var count=connection.CreateCommand();count.CommandText="SELECT COUNT(*) FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run";count.Parameters.AddWithValue("@run",temporary);
            var calls=Convert.ToInt32(count.ExecuteScalar());
            if(!(replan && unchanged))Environment.ExitCode=2;
            Console.WriteLine(JsonSerializer.Serialize(new{Diagnostic="OrchestratorLiveSynthetic",Passed=replan && unchanged,ModelCalls=calls,ReplanFromLiveModel=replan,
                FirstTasks=first.Tasks.Count,NewTasks=second.Tasks.Count-first.Tasks.Count,second.Status,Reason=store.Read(user,policy,temporary).State.StopReason,
                Attempts=store.Read(user,policy,temporary).State.Report?.ModelAttempts,ChildResponseSource="HostSyntheticFixture",OriginalReviewUnchanged=unchanged,SourceControlCalls=0,PublicationCalls=0}));
        }
        catch(Exception error) when(!ct.IsCancellationRequested && error is ModelRequestFailure or ModelRepackRequiredException or ArgumentException or InvalidOperationException or PlannerProtocolUnavailableException)
        {
            Environment.ExitCode=2;
            using var counts=connection.CreateCommand();counts.CommandText="SELECT a.Protocol,a.ErrorKind,a.ReservedTokens,a.InputTokens,a.OutputTokens FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run ORDER BY a.StartedUtc";counts.Parameters.AddWithValue("@run",temporary);
            var attempts=new List<object>();using(var r=counts.ExecuteReader())while(r.Read())attempts.Add(new{Protocol=r.IsDBNull(0)?null:r.GetString(0),Error=r.IsDBNull(1)?null:r.GetString(1),Reserved=r.GetInt64(2),Input=r.IsDBNull(3)?(long?)null:r.GetInt64(3),Output=r.IsDBNull(4)?(long?)null:r.GetInt64(4)});
            Console.WriteLine(JsonSerializer.Serialize(new{Diagnostic="OrchestratorLiveSynthetic",Passed=false,Reason=error is PlannerProtocolUnavailableException?"PlannerProtocolUnsupported":ModelFailureClassifier.From(error,DateTimeOffset.UtcNow).Kind.ToString(),Attempts=attempts,SourceControlCalls=0,PublicationCalls=0}));
        }
        finally
        {
            // مالک diagnostic خاموش می‌شود؛ کار مصنوعی در صف worker باقی نمی‌ماند.
            using(var command=connection.CreateCommand())
            {
                command.CommandText="UPDATE dbo.ReviewJobs SET State='Completed',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE RunId=@run AND LeaseOwner=@owner";
                command.Parameters.AddWithValue("@run",temporary);command.Parameters.AddWithValue("@owner",root.Owner);command.ExecuteNonQuery();
            }
            if(db.ReadReviewLog(temporary)?.Status=="Running")db.FinishReview(temporary,"DiagnosticCompleted",0,[]);
            if(db.DeleteReview(temporary)!=ReviewDeleteResult.Deleted)throw new InvalidOperationException("پاک‌سازی diagnostic کامل نشد.");
            Console.WriteLine(JsonSerializer.Serialize(new{TemporaryRunDeleted=true,OriginalReviewUnchanged=originalJson==JsonSerializer.Serialize(db.History(id:original.Id).Single())}));
        }
    }
}
