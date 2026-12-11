using System.Text.Json;
using Microsoft.Data.SqlClient;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Services;

public sealed record ReviewJob(Guid RunId,MergeRequestItem Request,Guid ModelId,ReviewProfile Profile,bool PublishToMergeRequest=false,AgenticFeatureSnapshot? EngineFeatures=null,string? ProtectedActor=null);

public sealed class ReviewJobQueue(IConfiguration config,SqlDataStore database,ConnectionCatalogStore catalog,ReviewActor? actors=null)
{
    private SqlConnection Open() { var c=new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    private readonly Guid owner = Guid.NewGuid();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,long> fences = new();
    public void Initialize()
    {
        using var connection=Open();
        SqlSchemaMigrations.Apply(connection,AgenticSchema.Durability);
    }
    public Guid Enqueue(MergeRequestItem mr,Guid modelId,Guid profileId,bool publishToMergeRequest=false,int? modelRetryCount=null,System.Security.Claims.ClaimsPrincipal? user=null,ReviewEngineMode? engineOverride=null)
    {
        var profile=database.Profiles().Single(p=>p.Id==profileId);
        if(engineOverride.HasValue)profile.EngineMode=engineOverride.Value;
        if(modelRetryCount.HasValue) profile.ModelRetryCount=modelRetryCount.Value;
        profile.Validate(); profile.ModelId=modelId;
        if(profile.EngineMode==ReviewEngineMode.Agentic && (user?.Identity?.IsAuthenticated!=true || actors is null))
            throw new UnauthorizedAccessException("برای بازبینی Agentic با هویت معتبر وارد شوید.");
        var model=catalog.Snapshot().Models.Single(m=>m.Id==modelId && m.Enabled);
        foreach(var id in profile.Domains.Where(d=>d.ModelId.HasValue).Select(d=>d.ModelId!.Value))
            if(!catalog.Snapshot().Models.Any(m=>m.Id==id && m.Enabled)) throw new ArgumentException("مدل یکی از حوزه‌ها غیرفعال یا حذف شده است.");
        var run=database.StartReview(mr,model.Name+" / "+model.Model,profile:profile);
        try
        {
            using var c=Open(); using var q=c.CreateCommand();
            q.CommandText="INSERT dbo.ReviewJobs (RunId,Payload,State) VALUES (@id,@payload,'Queued')";
            q.Parameters.AddWithValue("@id",run); q.Parameters.AddWithValue("@payload",JsonSerializer.Serialize(new ReviewJob(run,mr,modelId,profile,publishToMergeRequest,AgenticFeatureSnapshot.Read(config),user?.Identity?.IsAuthenticated==true?actors?.Freeze(run,user):null))); q.ExecuteNonQuery();
            database.AppendReviewEvent(run,"در صف پردازش سرور؛ می‌توانید صفحه را ببندید. نتیجه و لاگ در سوابق در دسترس است."); return run;
        }
        catch { database.FinishReview(run,"Failed",0,[],"ثبت در صف SQL ناموفق بود."); throw; }
    }
    public ReviewJob? Claim()
    {
        using var c=Open(); using var transaction=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=transaction;
        q.CommandText="""
            UPDATE j SET State='Completed',LeaseOwner=NULL,LeaseExpiresUtc=NULL
                FROM dbo.ReviewJobs j JOIN dbo.ReviewRuns r ON r.Id=j.RunId
                WHERE r.Status='Completed' AND (j.State='Queued' OR j.State='Running' AND j.LeaseExpiresUtc<=SYSUTCDATETIME());
            ;WITH job AS (SELECT TOP(1) * FROM dbo.ReviewJobs WITH (UPDLOCK,READPAST,ROWLOCK)
                WHERE (State='Queued' OR State='Running' AND LeaseExpiresUtc<=SYSUTCDATETIME())
                    AND (@dispatchPaused=0 OR NOT EXISTS(SELECT 1 FROM dbo.OrchestratorSessions s WHERE s.RunId=ReviewJobs.RunId)) ORDER BY CreatedUtc)
            UPDATE job SET State='Running',LeaseOwner=@owner,LeaseExpiresUtc=DATEADD(second,60,SYSUTCDATETIME()),
                HeartbeatUtc=SYSUTCDATETIME(),LeaseFence=LeaseFence+1 OUTPUT inserted.Payload,inserted.RunId,inserted.LeaseFence;
            """;
        q.Parameters.AddWithValue("@owner",owner);
        q.Parameters.AddWithValue("@dispatchPaused",config.GetValue<bool>("ReviewEngine:Agentic:DispatchPaused"));
        ReviewJob? result=null; long fence=0;
        using(var reader=q.ExecuteReader()) if(reader.Read()) { result=JsonSerializer.Deserialize<ReviewJob>(reader.GetString(0)); fence=reader.GetInt64(2); }
        if(result is not null)
        {
            q.CommandText="UPDATE dbo.ReviewRuns SET Status='Running',FinishedUtc=NULL WHERE Id=@id AND Status<>'Completed'";
            q.Parameters.Clear(); q.Parameters.AddWithValue("@id",result.RunId); q.ExecuteNonQuery();
        }
        transaction.Commit();
        if(result is not null) fences[result.RunId]=fence;
        return result;
    }
    public ReviewLease Lease(Guid id) => fences.TryGetValue(id,out var fence) ? new(id,owner,fence) : throw new ReviewLeaseLostException();
    public int? WaitingPosition(Guid id)
    {
        using var c=Open();using var q=c.CreateCommand();
        q.CommandText="""
            SELECT 1+(SELECT COUNT(*) FROM dbo.ReviewJobs earlier WHERE earlier.State='Queued'
                AND (earlier.CreatedUtc<j.CreatedUtc OR earlier.CreatedUtc=j.CreatedUtc AND earlier.RunId<j.RunId))
            FROM dbo.ReviewJobs j WHERE j.RunId=@id AND j.State='Queued';
            """;
        q.Parameters.AddWithValue("@id",id);
        return q.ExecuteScalar() is int position?position:null;
    }
    public bool Heartbeat(Guid id)
    {
        var lease=Lease(id); using var c=Open(); using var q=c.CreateCommand();
        q.CommandText="UPDATE dbo.ReviewJobs SET HeartbeatUtc=SYSUTCDATETIME(),LeaseExpiresUtc=DATEADD(second,60,SYSUTCDATETIME()) WHERE RunId=@id AND State='Running' AND LeaseOwner=@owner AND LeaseFence=@fence AND LeaseExpiresUtc>SYSUTCDATETIME()";
        q.Parameters.AddWithValue("@id",id); q.Parameters.AddWithValue("@owner",lease.Owner); q.Parameters.AddWithValue("@fence",lease.Fence);
        return q.ExecuteNonQuery()==1;
    }
    public bool Owns(Guid id)
    {
        if(!fences.TryGetValue(id,out var fence)) return false;
        using var c=Open(); using var q=c.CreateCommand();
        q.CommandText="SELECT COUNT(*) FROM dbo.ReviewJobs WHERE RunId=@id AND State='Running' AND LeaseOwner=@owner AND LeaseFence=@fence AND LeaseExpiresUtc>SYSUTCDATETIME()";
        q.Parameters.AddWithValue("@id",id); q.Parameters.AddWithValue("@owner",owner); q.Parameters.AddWithValue("@fence",fence);
        return (int)q.ExecuteScalar()! == 1;
    }
    public void Cancel(Guid id) { using var c=Open(); using var q=c.CreateCommand(); q.CommandText="UPDATE dbo.ReviewJobs SET CancelRequested=1 WHERE RunId=@id AND State IN ('Queued','Running')"; q.Parameters.AddWithValue("@id",id); q.ExecuteNonQuery(); }
    public bool IsCancelled(Guid id) { using var c=Open(); using var q=c.CreateCommand(); q.CommandText="SELECT CancelRequested FROM dbo.ReviewJobs WHERE RunId=@id"; q.Parameters.AddWithValue("@id",id); return q.ExecuteScalar() is true; }
    public void Finish(Guid id,bool requeue)
    {
        var lease=Lease(id); using var c=Open(); using var transaction=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=transaction;
        q.CommandText="""
            UPDATE j SET State=CASE WHEN @requeue=1 AND r.Status<>'Completed' THEN 'Queued' ELSE 'Completed' END,
                LeaseOwner=NULL,LeaseExpiresUtc=NULL FROM dbo.ReviewJobs j JOIN dbo.ReviewRuns r ON r.Id=j.RunId
                WHERE j.RunId=@id AND j.LeaseOwner=@owner AND j.LeaseFence=@fence AND j.LeaseExpiresUtc>SYSUTCDATETIME();
            """;
        q.Parameters.AddWithValue("@id",id); q.Parameters.AddWithValue("@owner",lease.Owner); q.Parameters.AddWithValue("@fence",lease.Fence); q.Parameters.AddWithValue("@requeue",requeue);
        if(q.ExecuteNonQuery()!=1) throw new ReviewLeaseLostException();
        if(requeue) { q.CommandText="UPDATE dbo.ReviewRuns SET Status='Running',FinishedUtc=NULL WHERE Id=@id AND Status<>'Completed'"; q.ExecuteNonQuery(); }
        transaction.Commit(); fences.TryRemove(id,out _);
    }
}

public sealed class ReviewWorker(ReviewJobQueue queue,IServiceScopeFactory scopes,SqlDataStore database,ILogger<ReviewWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while(!stoppingToken.IsCancellationRequested)
        {
            ReviewJob? job=null;
            try
            {
                job=queue.Claim();
                if(job is null) { await Task.Delay(2000,stoppingToken); continue; }
                using var scope=scopes.CreateScope(); using var cancel=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                using var ownership=ReviewLeaseContext.Push(queue.Lease(job.RunId));
                using var actor=job.ProtectedActor is null?null:ReviewActorContext.Push(scope.ServiceProvider.GetRequiredService<ReviewActor>().Read(job.RunId,job.ProtectedActor));
                database.AppendReviewEvent(job.RunId,"پردازشگر بازبینی را از صف دریافت کرد؛ در حال آماده‌سازی اجرا و کنترل نسخهٔ درخواست است.");
                if(queue.IsCancelled(job.RunId)) cancel.Cancel();
                var operation=scope.ServiceProvider.GetRequiredService<AiReviewService>().ReviewAsync(job.Request,job.ModelId,cancel.Token,
                    existingRunId:job.RunId,frozenProfile:job.Profile,publishToMergeRequest:job.PublishToMergeRequest,frozenEngineFeatures:job.EngineFeatures ?? new());
                var heartbeat=System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    while(!operation.IsCompleted)
                    {
                        await Task.WhenAny(operation,Task.Delay(1000,stoppingToken));
                        if(stoppingToken.IsCancellationRequested || !queue.Owns(job.RunId) || queue.IsCancelled(job.RunId)) cancel.Cancel();
                        if(heartbeat.Elapsed.TotalSeconds>=20) { if(!queue.Heartbeat(job.RunId)) cancel.Cancel(); heartbeat.Restart(); }
                        if(cancel.IsCancellationRequested) break;
                    }
                    await operation;
                }
                finally
                {
                    // Scope زودتر از پایان عملیات dispose نمی‌شود؛ خروجی مالک منقضی با fence رد می‌شود.
                    cancel.Cancel(); try { await operation; } catch { }
                }
                queue.Finish(job.RunId,false);
            }
            catch(Exception ex)
            {
                logger.LogWarning("Review worker stopped an operation: {Type}",ex.GetType().Name);
                if(job is not null)
                {
                    try
                    {
                        if(queue.Owns(job.RunId))
                        {
                            if(!stoppingToken.IsCancellationRequested && database.ReadReviewLog(job.RunId)?.Status=="Running")
                            {
                                using var ownership=ReviewLeaseContext.Push(queue.Lease(job.RunId));
                                var previous=database.History(id:job.RunId).Single();
                                database.FinishReview(job.RunId,queue.IsCancelled(job.RunId)?"Cancelled":"Failed",previous.FilesReviewed,previous.Findings,"پردازش کامل نشد؛ نتایج مرحله‌ای برای ادامه ذخیره شده‌اند.");
                            }
                            queue.Finish(job.RunId,stoppingToken.IsCancellationRequested || ex is SqlException);
                        }
                    }
                    catch(Exception recoveryError) { logger.LogWarning("Queue recovery deferred: {Type}",recoveryError.GetType().Name); }
                }
                if(!stoppingToken.IsCancellationRequested) { try { await Task.Delay(2000,stoppingToken); } catch(OperationCanceledException) { } }
            }
        }
    }
}
