using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class InvestigationLimitException(string reason):Exception("تحقیق در سقف مجاز متوقف شد.")
{public string Reason {get;}=reason;}

public static class InvestigationSafety
{
    public static SqlSchemaMigration Migration {get;}=new("agentic-investigation-limits-v1","""
        IF COL_LENGTH('dbo.AgentTasks','InvestigationBudget') IS NULL ALTER TABLE dbo.AgentTasks ADD InvestigationBudget nvarchar(max) NULL;
        IF COL_LENGTH('dbo.AgentSteps','ToolCalls') IS NULL ALTER TABLE dbo.AgentSteps ADD ToolCalls int NOT NULL CONSTRAINT DF_AgentSteps_ToolCalls DEFAULT 0;
        IF COL_LENGTH('dbo.AgentSteps','ToolRequestHash') IS NULL ALTER TABLE dbo.AgentSteps ADD ToolRequestHash varchar(64) NULL;
        """);
    private static string Goal(PlanAction a)=>Regex.Replace(a.Goal.Normalize().Trim().ToLowerInvariant(),@"\s+"," ")
        +"\n"+string.Join('\n',(a.Paths ?? []).Order(StringComparer.Ordinal));
    public static void Validate(OrchestratorState state,ReviewPlan plan,Func<Guid,string> witness)
    {
        var added=plan.Actions.Where(a=>a.CreatesTask).ToArray();
        if(state.Tasks.Count+added.Length>Math.Min(20,state.Budget.MaxTasks))throw new InvestigationLimitException("TaskBudgetExceeded");
        var known=state.Tasks.Select(t=>t.Action).ToList();
        foreach(var a in added)
        {
            var ancestors=new List<PlanAction>();var id=a.ParentTaskId;
            while(id is {} parent){var p=state.Tasks.Single(t=>t.Action.Id==parent).Action;ancestors.Add(p);id=p.ParentTaskId;}
            if(ancestors.Count>state.Budget.MaxDepth || ancestors.Select((p,i)=>ancestors.Count-i>p.Budget.MaxDepth).Any(x=>x))throw new InvestigationLimitException("DepthBudgetExceeded");
            foreach(var parent in ancestors)
            {
                if(a.Budget.MaxRequests>parent.Budget.MaxRequests || a.Budget.MaxToolCalls>parent.Budget.MaxToolCalls || a.Budget.MaxTokens>parent.Budget.MaxTokens
                    || a.Budget.TimeoutSeconds>parent.Budget.TimeoutSeconds || Descendants(known,parent.Id)+1>parent.Budget.MaxTasks)throw new InvestigationLimitException("ChildBudgetExceeded");
            }
            var fresh=a.EvidenceIds.Select(witness).ToHashSet(StringComparer.Ordinal);
            if(known.Any(p=>p.Role==a.Role && p.Domain==a.Domain && Goal(p)==Goal(a)
                && !fresh.Except(p.EvidenceIds.Select(witness),StringComparer.Ordinal).Any()))throw new InvestigationLimitException("NoveltyExhausted");
            known.Add(a);
        }
    }
    private static int Descendants(IReadOnlyList<PlanAction> tasks,Guid parent)=>tasks.Count(t=>t.ParentTaskId==parent)+tasks.Where(t=>t.ParentTaskId==parent).Sum(t=>Descendants(tasks,t.Id));

    // همان قفل run برای رزرو مدل و ابزار: رقابت فرزندان از سقف مشترک عبور نمی‌کند.
    internal static void LockRun(SqlCommand q,Guid run)
    {
        q.CommandText="SELECT Id FROM dbo.AgentRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@safetyRun";q.Parameters.AddWithValue("@safetyRun",run);q.ExecuteScalar();q.Parameters.Clear();
    }
    internal static void GuardAncestors(SqlCommand q,Guid run,Guid task,long tokens=0,bool tool=false,bool timeOnly=false)
    {
        q.CommandText="""
            WITH ancestors AS (SELECT Id,ParentId,InvestigationBudget FROM dbo.AgentTasks WHERE Id=@safetyTask AND RunId=@safetyRun
                UNION ALL SELECT p.Id,p.ParentId,p.InvestigationBudget FROM dbo.AgentTasks p JOIN ancestors a ON p.Id=a.ParentId WHERE p.RunId=@safetyRun),
            descendants AS (SELECT Id AS Ancestor,Id FROM ancestors UNION ALL SELECT d.Ancestor,t.Id FROM descendants d JOIN dbo.AgentTasks t ON t.ParentId=d.Id WHERE t.RunId=@safetyRun)
            SELECT a.InvestigationBudget,
                COALESCE((SELECT SUM(b.Requests) FROM descendants d JOIN dbo.ModelTaskBudgets b ON b.TaskId=d.Id WHERE d.Ancestor=a.Id),0),
                COALESCE((SELECT SUM(b.ChargedTokens) FROM descendants d JOIN dbo.ModelTaskBudgets b ON b.TaskId=d.Id WHERE d.Ancestor=a.Id),0),
                COALESCE((SELECT SUM(s.ToolCalls) FROM descendants d JOIN dbo.AgentSteps s ON s.TaskId=d.Id WHERE d.Ancestor=a.Id),0),
                DATEDIFF(second,(SELECT CreatedUtc FROM dbo.AgentTasks WHERE Id=a.Id),SYSUTCDATETIME())
            FROM ancestors a WHERE a.InvestigationBudget IS NOT NULL OPTION(MAXRECURSION 32);
            """;
        q.Parameters.AddWithValue("@safetyRun",run);q.Parameters.AddWithValue("@safetyTask",task);
        using(var r=q.ExecuteReader())while(r.Read())
        {
            var b=JsonSerializer.Deserialize<AgentBudget>(r.GetString(0))!;
            if(r.GetInt32(4)>=b.TimeoutSeconds || !timeOnly && (tool && r.GetInt32(3)>=b.MaxToolCalls || !tool && (r.GetInt32(1)>=b.MaxRequests || r.GetInt64(2)>b.MaxTokens-tokens)))
                throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        }
        q.Parameters.Clear();
    }
    public static void ReserveTool(IConfiguration config,Guid run,ReviewStepLease lease,string hash)
    {
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        ReviewLeaseContext.Guard(q,run);LockRun(q,run);
        q.CommandText="SELECT Budgets,DATEDIFF(second,r.StartedUtc,SYSUTCDATETIME()) FROM dbo.AgentRuns a JOIN dbo.ReviewRuns r ON r.Id=a.Id WHERE a.Id=@run AND a.EngineVersion='orchestrator-v1'";q.Parameters.AddWithValue("@run",run);
        AgentBudget? budget=null;var elapsed=0;using(var r=q.ExecuteReader())if(r.Read()){budget=JsonSerializer.Deserialize<AgentBudget>(r.GetString(0));elapsed=r.GetInt32(1);}q.Parameters.Clear();
        if(budget is null){tx.Commit();return;}
        GuardAncestors(q,run,lease.TaskId,tool:true);
        q.CommandText="SELECT COALESCE(SUM(s.ToolCalls),0) FROM dbo.AgentSteps s JOIN dbo.AgentTasks t ON t.Id=s.TaskId WHERE t.RunId=@run";q.Parameters.AddWithValue("@run",run);
        if(elapsed>=budget.TimeoutSeconds || Convert.ToInt32(q.ExecuteScalar())>=budget.MaxToolCalls)throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);q.Parameters.Clear();
        q.CommandText="SELECT COUNT(*) FROM dbo.AgentSteps WHERE TaskId=@task AND Id<>@step AND ToolRequestHash=@hash AND ToolCalls>0";
        q.Parameters.AddWithValue("@task",lease.TaskId);q.Parameters.AddWithValue("@step",lease.StepId);q.Parameters.AddWithValue("@hash",hash);
        if(Convert.ToInt32(q.ExecuteScalar())>0)throw new InvestigationLimitException("ToolNoveltyExhausted");q.Parameters.Clear();
        q.CommandText="UPDATE dbo.AgentSteps SET ToolCalls=ToolCalls+1,ToolRequestHash=@hash WHERE Id=@step AND TaskId=@task AND EXISTS(SELECT 1 FROM dbo.AgentTasks WHERE Id=@task AND LeaseOwner=@owner AND LeaseFence=@fence AND LeaseExpiresUtc>SYSUTCDATETIME() AND State='Running')";
        q.Parameters.AddWithValue("@hash",hash);q.Parameters.AddWithValue("@step",lease.StepId);q.Parameters.AddWithValue("@task",lease.TaskId);q.Parameters.AddWithValue("@owner",lease.Owner);q.Parameters.AddWithValue("@fence",lease.Fence);
        if(q.ExecuteNonQuery()!=1)throw new ReviewLeaseLostException();tx.Commit();
    }
}
