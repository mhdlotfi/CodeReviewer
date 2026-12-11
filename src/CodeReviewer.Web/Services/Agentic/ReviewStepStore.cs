using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewStepLease(Guid TaskId, Guid StepId, Guid Owner, long Fence);
public sealed record ReviewStepOutput(FocusedReviewOutput Result, long? InputTokens, long? OutputTokens, string FinishReason);

public sealed class ReviewStepStore(IConfiguration config,IDataProtectionProvider protection)
{
    private readonly IDataProtector protector=protection.CreateProtector("CodeReviewer.AgentCheckpoints.v1");
    private SqlConnection Open() { var c=new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    public static string Hash(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static void Parameter(SqlCommand q,string name,object? value)=>q.Parameters.AddWithValue(name,value ?? DBNull.Value);

    public ReviewStepLease? Begin(Guid run,string head,string logicalKey,string model,string input,Guid owner,IReadOnlyList<Guid>? dependencies=null,Guid? parentId=null,AgentRole role=AgentRole.DomainReviewer,bool isRequired=true)
    {
        ContractGuard.Enum(role);
        dependencies ??=[];
        if(dependencies.Any(id=>id==Guid.Empty) || dependencies.Distinct().Count()!=dependencies.Count) throw new ArgumentException("وابستگی معتبر نیست.");
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx;
        ReviewLeaseContext.Guard(q,run);
        q.CommandText="""
            IF NOT EXISTS(SELECT 1 FROM dbo.AgentRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@run)
                INSERT dbo.AgentRuns(Id,HeadSha,EngineVersion,ActorReference,State,Budgets,SnapshotReferences,ProtectedSnapshot)
                    VALUES(@run,@head,'durable-review-v1','review-service','Running','{}','[]',@input);
            IF EXISTS(SELECT 1 FROM dbo.AgentRuns WHERE Id=@run AND HeadSha<>@head) THROW 51004,N'Snapshot changed',1;
            UPDATE dbo.AgentRuns SET State='Running' WHERE Id=@run AND State<>'Stale';
            DECLARE @task uniqueidentifier;
            SELECT @task=Id FROM dbo.AgentTasks WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run AND LogicalKey=@key;
            IF EXISTS(SELECT 1 FROM OPENJSON(@deps) d WHERE NOT EXISTS(SELECT 1 FROM dbo.AgentTasks WHERE Id=TRY_CONVERT(uniqueidentifier,d.value) AND RunId=@run)) THROW 51005,N'Invalid dependency',1;
            IF @task IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.AgentTasks WHERE Id=@task AND Dependencies<>@deps) THROW 51005,N'Immutable dependencies',1;
            IF @task IS NULL BEGIN
                SET @task=NEWID();
                INSERT dbo.AgentTasks(Id,RunId,ParentId,Role,LogicalKey,Sequence,State,Dependencies,InputReferences,ModelSnapshotReference,ReservedTokens,IsRequired)
                    VALUES(@task,@run,@parent,@role,@key,0,CASE WHEN @deps='[]' THEN 'Ready' ELSE 'Pending' END,@deps,'[]',@model,0,@required);
                INSERT dbo.AgentSteps(Id,TaskId,LogicalKey,State,SchemaVersion,InputHash,ProtectedCheckpoint)
                    VALUES(NEWID(),@task,@key,'Pending',1,@hash,@input);
            END;
            IF EXISTS(SELECT 1 FROM dbo.AgentSteps WHERE TaskId=@task AND State='Succeeded')
            BEGIN
                UPDATE dbo.AgentTasks SET State='Succeeded',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE Id=@task;
                SELECT @task,Id,CAST(0 AS bigint) FROM dbo.AgentSteps WHERE TaskId=@task;
            END
            ELSE BEGIN
                UPDATE dbo.AgentTasks SET State='Running',LeaseOwner=@owner,LeaseFence=LeaseFence+1,
                    LeaseExpiresUtc=DATEADD(second,60,SYSUTCDATETIME()),HeartbeatUtc=SYSUTCDATETIME()
                    WHERE Id=@task AND (State IN ('Pending','Ready','RetryPending','Failed','Cancelled') OR LeaseOwner=@owner
                        OR LeaseExpiresUtc<=SYSUTCDATETIME() OR @rootOwned=1 AND LeaseOwner<>@owner)
                    AND NOT EXISTS(SELECT 1 FROM OPENJSON(Dependencies) d JOIN dbo.AgentTasks dependency ON dependency.Id=TRY_CONVERT(uniqueidentifier,d.value) WHERE dependency.State<>'Succeeded');
                IF @@ROWCOUNT=1 SELECT @task,s.Id,t.LeaseFence FROM dbo.AgentTasks t JOIN dbo.AgentSteps s ON s.TaskId=t.Id WHERE t.Id=@task;
            END;
            """;
        Parameter(q,"@run",run); Parameter(q,"@head",head); Parameter(q,"@key",Hash(logicalKey)); Parameter(q,"@model",model);
        Parameter(q,"@input",protector.Protect(input)); Parameter(q,"@hash",Hash(input)); Parameter(q,"@owner",owner); Parameter(q,"@rootOwned",ReviewLeaseContext.Current is not null);
        Parameter(q,"@deps",JsonSerializer.Serialize(dependencies.Order().ToArray()));
        Parameter(q,"@parent",parentId);
        Parameter(q,"@role",role.ToString());Parameter(q,"@required",isRequired);
        ReviewStepLease? lease=null;
        using(var r=q.ExecuteReader()) if(r.Read()) lease=new(r.GetGuid(0),r.GetGuid(1),owner,r.GetInt64(2));
        tx.Commit(); return lease;
    }

    public ReviewStepOutput? Read(Guid step)
    {
        using var c=Open(); using var q=c.CreateCommand(); q.CommandText="SELECT AcceptedOutput FROM dbo.AgentSteps WHERE Id=@step AND State='Succeeded'"; Parameter(q,"@step",step);
        return q.ExecuteScalar() is string payload ? JsonSerializer.Deserialize<ReviewStepOutput>(protector.Unprotect(payload)) : null;
    }
    public ReviewPlan? ReadPlan(Guid step)
    {
        using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT AcceptedOutput FROM dbo.AgentSteps WHERE Id=@step AND State='Succeeded'";Parameter(q,"@step",step);
        return q.ExecuteScalar() is string payload ? PlannerProtocol.ReadPlan(protector.Unprotect(payload)) : null;
    }
    public ReviewStepLease BeginScheduled(Guid run,Guid task,string logicalKey,string input,SpecialistBinding binding)
    {
        var root=ReviewLeaseContext.Current ?? throw new ReviewLeaseLostException();
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;ReviewLeaseContext.Guard(q,run);
        q.CommandText="""
            UPDATE t SET State='Running',LeaseOwner=@owner,LeaseFence=LeaseFence+1,LeaseExpiresUtc=DATEADD(second,60,SYSUTCDATETIME()),
                HeartbeatUtc=SYSUTCDATETIME(),ModelSnapshotReference=@model
            FROM dbo.AgentTasks t JOIN dbo.AgentRuns r ON r.Id=t.RunId
            WHERE t.Id=@task AND t.RunId=@run AND r.State='Running' AND t.Role IN ('ContextScout','DomainReviewer','FindingVerifier','RepairAgent')
                AND (t.State='Ready' OR t.State='Running' AND (t.LeaseOwner=@owner OR t.LeaseExpiresUtc<=SYSUTCDATETIME()))
                AND NOT EXISTS(SELECT 1 FROM OPENJSON(t.Dependencies) d JOIN dbo.AgentTasks p ON p.Id=TRY_CONVERT(uniqueidentifier,d.value) AND p.RunId=@run WHERE p.State<>'Succeeded');
            IF @@ROWCOUNT<>1 THROW 51041,N'Specialist lease unavailable',1;
            IF NOT EXISTS(SELECT 1 FROM dbo.AgentSteps WHERE TaskId=@task AND LogicalKey=@key)
                INSERT dbo.AgentSteps(Id,TaskId,LogicalKey,State,SchemaVersion,InputHash,ProtectedCheckpoint)
                    VALUES(NEWID(),@task,@key,'Pending',1,@hash,@input);
            SELECT s.Id,t.LeaseFence FROM dbo.AgentSteps s JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.Id=@task AND s.LogicalKey=@key;
            """;
        Parameter(q,"@owner",root.Owner);Parameter(q,"@task",task);Parameter(q,"@run",run);Parameter(q,"@key",Hash(logicalKey));Parameter(q,"@hash",Hash(input));
        Parameter(q,"@model",binding.Capability.Id.ToString());Parameter(q,"@input",protector.Protect(input));
        ReviewStepLease lease;using(var r=q.ExecuteReader()){r.Read();lease=new(task,r.GetGuid(0),root.Owner,r.GetInt64(1));}tx.Commit();return lease;
    }
    public T? ReadContract<T>(Guid step,int maxBytes=32768) where T:class,IAgentContract
    {
        using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT AcceptedOutput FROM dbo.AgentSteps WHERE Id=@step AND State='Succeeded'";Parameter(q,"@step",step);
        return q.ExecuteScalar() is string payload?PlannerProtocol.Read<T>(protector.Unprotect(payload),maxBytes):null;
    }
    public void CompleteContract<T>(ReviewStepLease lease,Guid attempt,T result,long? inputTokens=null,long? outputTokens=null,int maxBytes=32768) where T:IAgentContract
        =>CompletePayload(lease,attempt,PlannerProtocol.Write(result,maxBytes),inputTokens,outputTokens,false);
    public AgentActualUsage Usage(Guid task,int toolCalls)
    {
        using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT COUNT(*),CASE WHEN COUNT(*)>0 AND COUNT(InputTokens)=COUNT(*) THEN SUM(InputTokens) END,CASE WHEN COUNT(*)>0 AND COUNT(OutputTokens)=COUNT(*) THEN SUM(OutputTokens) END FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId WHERE s.TaskId=@task";Parameter(q,"@task",task);
        long? input,output;int requests;
        using(var r=q.ExecuteReader()){r.Read();input=r.IsDBNull(1)?null:r.GetInt64(1);output=r.IsDBNull(2)?null:r.GetInt64(2);requests=r.GetInt32(0);}
        q.Parameters.Clear();q.CommandText="SELECT CASE WHEN InvestigationBudget IS NOT NULL THEN (SELECT COALESCE(SUM(ToolCalls),0) FROM dbo.AgentSteps WHERE TaskId=@task) ELSE @fallback END FROM dbo.AgentTasks WHERE Id=@task";Parameter(q,"@task",task);Parameter(q,"@fallback",toolCalls);
        return new(input,output,requests,Convert.ToInt32(q.ExecuteScalar()));
    }
    private void Guard(SqlCommand q,ReviewStepLease lease)
    {
        ReviewLeaseContext.Guard(q);
        q.CommandText="SELECT COUNT(*) FROM dbo.AgentTasks WITH(UPDLOCK,HOLDLOCK) WHERE Id=@task AND State='Running' AND LeaseOwner=@owner AND LeaseFence=@fence AND LeaseExpiresUtc>SYSUTCDATETIME() AND (@run IS NULL OR RunId=@run)";
        Parameter(q,"@task",lease.TaskId); Parameter(q,"@owner",lease.Owner); Parameter(q,"@fence",lease.Fence);
        Parameter(q,"@run",ReviewLeaseContext.Current?.RunId);
        if((int)q.ExecuteScalar()! != 1) throw new ReviewLeaseLostException(); q.Parameters.Clear();
    }
    public void Heartbeat(ReviewStepLease lease)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; Guard(q,lease);
        q.CommandText="UPDATE dbo.AgentTasks SET HeartbeatUtc=SYSUTCDATETIME(),LeaseExpiresUtc=DATEADD(second,60,SYSUTCDATETIME()) WHERE Id=@task"; Parameter(q,"@task",lease.TaskId); q.ExecuteNonQuery(); tx.Commit();
    }
    public IReadOnlyList<ModelErrorKind> Errors(Guid step)
    {
        using var c=Open(); using var q=c.CreateCommand(); q.CommandText="SELECT ErrorKind FROM dbo.ModelAttempts WHERE StepId=@step AND ErrorKind IS NOT NULL ORDER BY Attempt"; Parameter(q,"@step",step);
        using var r=q.ExecuteReader(); var errors=new List<ModelErrorKind>(); while(r.Read()) errors.Add(Enum.Parse<ModelErrorKind>(r.GetString(0))); return errors;
    }
    public int AttemptCount(Guid step)
    {
        using var c=Open(); using var q=c.CreateCommand(); q.CommandText="SELECT COUNT(*) FROM dbo.ModelAttempts WHERE StepId=@step"; Parameter(q,"@step",step); return (int)q.ExecuteScalar()!;
    }
    public TimeSpan RemainingBackoff(Guid step)
    {
        using var c=Open(); using var q=c.CreateCommand();
        q.CommandText="SELECT COALESCE(DATEDIFF(millisecond,SYSUTCDATETIME(),MAX(RetryDueUtc)),0) FROM dbo.ModelAttempts WHERE StepId=@step";
        Parameter(q,"@step",step); return TimeSpan.FromMilliseconds(Math.Max(0,(int)q.ExecuteScalar()!));
    }
    public void ScheduleRetry(ReviewStepLease lease,Guid attempt,TimeSpan backoff)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; Guard(q,lease);
        q.CommandText="UPDATE dbo.ModelAttempts SET RetryDueUtc=DATEADD(millisecond,@delay,SYSUTCDATETIME()) WHERE Id=@attempt AND StepId=@step";
        Parameter(q,"@delay",(int)Math.Ceiling(backoff.TotalMilliseconds)); Parameter(q,"@attempt",attempt); Parameter(q,"@step",lease.StepId);
        q.ExecuteNonQuery(); tx.Commit();
    }
    public Guid StartAttempt(ReviewStepLease lease,long reservedTokens,Guid? modelId=null,ModelProtocol? protocol=null)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; Guard(q,lease);
        var id=Guid.NewGuid();
        q.CommandText="""
            INSERT dbo.ModelAttempts(Id,StepId,Attempt,InputHash,ReservedTokens,ModelConnectionId,Protocol)
                SELECT @id,s.Id,COALESCE((SELECT MAX(Attempt) FROM dbo.ModelAttempts WHERE StepId=s.Id),0)+1,s.InputHash,@tokens,@model,@protocol
                FROM dbo.AgentSteps s WHERE s.Id=@step;
            UPDATE dbo.AgentSteps SET State='Running' WHERE Id=@step;
            """;
        Parameter(q,"@id",id); Parameter(q,"@step",lease.StepId); Parameter(q,"@tokens",reservedTokens); Parameter(q,"@model",modelId);Parameter(q,"@protocol",protocol?.ToString()); q.ExecuteNonQuery(); tx.Commit(); return id;
    }
    public void Failed(ReviewStepLease lease,Guid attempt,ModelErrorKind error,bool terminal,long? inputTokens=null,long? outputTokens=null)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; Guard(q,lease);
        q.CommandText="""
            UPDATE dbo.ModelAttempts SET ErrorKind=@error,FinishedUtc=SYSUTCDATETIME(),InputTokens=COALESCE(@inputTokens,InputTokens),OutputTokens=COALESCE(@outputTokens,OutputTokens) WHERE Id=@attempt AND StepId=@step;
            UPDATE dbo.AgentSteps SET State=CASE WHEN @terminal=1 THEN 'Failed' ELSE 'RetryPending' END WHERE Id=@step;
            IF @terminal=1 UPDATE dbo.AgentTasks SET State='Failed',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE Id=@task;
            """;
        Parameter(q,"@attempt",attempt); Parameter(q,"@step",lease.StepId); Parameter(q,"@task",lease.TaskId); Parameter(q,"@error",error.ToString()); Parameter(q,"@terminal",terminal);
        Parameter(q,"@inputTokens",inputTokens);Parameter(q,"@outputTokens",outputTokens);
        q.ExecuteNonQuery(); tx.Commit();
    }
    public void Complete(ReviewStepLease lease,Guid attempt,ReviewStepOutput output)
    {
        CompletePayload(lease,attempt,JsonSerializer.Serialize(output),output.InputTokens,output.OutputTokens);
    }
    public void CompletePlan(ReviewStepLease lease,Guid attempt,ReviewPlan plan,long? inputTokens,long? outputTokens)
        =>CompletePayload(lease,attempt,PlannerProtocol.WritePlan(plan),inputTokens,outputTokens);
    private void CompletePayload(ReviewStepLease lease,Guid attempt,string payload,long? inputTokens,long? outputTokens,bool completeTask=true)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; Guard(q,lease);
        q.CommandText="""
            UPDATE dbo.AgentSteps SET State='Succeeded',AcceptedOutput=@output,OutputReference=@ref,CompletedUtc=SYSUTCDATETIME() WHERE Id=@step AND State<>'Succeeded';
            UPDATE dbo.ModelAttempts SET FinishedUtc=SYSUTCDATETIME(),InputTokens=@inputTokens,OutputTokens=@outputTokens,OutputReference=@ref WHERE Id=@attempt AND StepId=@step;
            IF @completeTask=1 UPDATE dbo.AgentTasks SET State='Succeeded',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE Id=@task;
            """;
        Parameter(q,"@step",lease.StepId); Parameter(q,"@task",lease.TaskId); Parameter(q,"@attempt",attempt); Parameter(q,"@output",protector.Protect(payload));
        Parameter(q,"@ref",lease.StepId.ToString()); Parameter(q,"@inputTokens",inputTokens); Parameter(q,"@outputTokens",outputTokens);Parameter(q,"@completeTask",completeTask); q.ExecuteNonQuery(); tx.Commit();
    }
    public void CancelRun(Guid run)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; ReviewLeaseContext.Guard(q,run);
        q.CommandText="""
            UPDATE a SET FinishedUtc=SYSUTCDATETIME() FROM dbo.ModelAttempts a JOIN dbo.AgentSteps s ON s.Id=a.StepId JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run AND a.FinishedUtc IS NULL;
            UPDATE s SET State='Cancelled' FROM dbo.AgentSteps s JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run AND s.State NOT IN ('Succeeded','Failed');
            UPDATE dbo.AgentTasks SET State='Cancelled',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE RunId=@run AND State NOT IN ('Succeeded','Failed');
            """;
        Parameter(q,"@run",run); q.ExecuteNonQuery(); tx.Commit();
    }
    public void ReplacedByChildren(Guid task)
    {
        using var c=Open(); using var tx=c.BeginTransaction(); using var q=c.CreateCommand(); q.Transaction=tx; ReviewLeaseContext.Guard(q);
        q.CommandText="UPDATE dbo.AgentTasks SET IsRequired=0,State='Failed',LeaseOwner=NULL,LeaseExpiresUtc=NULL WHERE Id=@task AND (@run IS NULL OR RunId=@run)";
        Parameter(q,"@task",task); Parameter(q,"@run",ReviewLeaseContext.Current?.RunId);
        if(q.ExecuteNonQuery()!=1) throw new ReviewLeaseLostException(); tx.Commit();
    }
}
