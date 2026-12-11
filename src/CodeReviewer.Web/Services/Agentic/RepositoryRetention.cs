using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class RepositoryRetentionSchema
{
    public static SqlSchemaMigration Migration{get;}=new("agentic-repository-retention-v1","""
        CREATE TABLE dbo.RepositoryRetention(
            ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            RetentionDays int NOT NULL CHECK(RetentionDays BETWEEN 1 AND 3650),LegalHold bit NOT NULL,ProtectedAuthority nvarchar(max) NULL,
            UpdatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),PRIMARY KEY(ConnectionId,RepositoryId));
        CREATE TABLE dbo.RepositoryPurgeEvents(
            Id uniqueidentifier NOT NULL PRIMARY KEY,ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) NOT NULL,
            Reason varchar(50) NOT NULL,DeletedRuns int NOT NULL,DeletedSnapshots int NOT NULL,CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
        """);
}
public sealed record RepositoryPurgeResult(string Reason,int DeletedRuns,int DeletedSnapshots);

public sealed class RepositoryRetentionStore(IConfiguration config,RepositoryPolicyResolver policies,SqlDataStore database,TimeProvider? timeProvider=null,
    IDataProtectionProvider? protection=null,ReviewActor? actors=null)
{
    private sealed record Authority(string Actor,AgenticRunContext Context);
    private IDataProtector Protector(Guid connection,string repo)=>(protection ?? throw new InvalidOperationException("حفاظت سیاست نگهداری در دسترس نیست.")).CreateProtector("CodeReviewer.RetentionAuthority.v1",connection.ToString("N"),repo);
    private readonly TimeProvider clock=timeProvider ?? TimeProvider.System;
    private SqlConnection Open(){var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    private static void Add(SqlCommand q,string name,object value)=>q.Parameters.AddWithValue(name,value);
    private void Guard(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {policies.Revalidate(user,policy);if(!user.IsInRole("Admin"))throw new UnauthorizedAccessException("مجوز مدیر برای سیاست نگهداری لازم است.");}
    public void Configure(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,int days,bool legalHold)
    {
        Guard(user,policy);if(days is <1 or >3650)throw new ArgumentException("مدت نگهداری معتبر نیست.");
        using var c=Open();using var q=c.CreateCommand();Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@days",days);Add(q,"@hold",legalHold);
        Add(q,"@authority",protection is null || actors is null?DBNull.Value:Protector(policy.Scope.ConnectionId,policy.Scope.RepositoryId).Protect(JsonSerializer.Serialize(new Authority(actors.Freeze(policy.Scope.ConnectionId,user),AgenticRunContext.Freeze(policy,false)))));
        q.CommandText="MERGE dbo.RepositoryRetention WITH(HOLDLOCK) t USING(SELECT @connection ConnectionId,@repo RepositoryId) s ON t.ConnectionId=s.ConnectionId AND t.RepositoryId=s.RepositoryId WHEN MATCHED THEN UPDATE SET RetentionDays=@days,LegalHold=@hold,ProtectedAuthority=@authority,UpdatedUtc=SYSUTCDATETIME() WHEN NOT MATCHED THEN INSERT(ConnectionId,RepositoryId,RetentionDays,LegalHold,ProtectedAuthority) VALUES(@connection,@repo,@days,@hold,@authority);";q.ExecuteNonQuery();
    }
    public IReadOnlyList<RepositoryPurgeResult> PurgeConfigured()
    {
        using var c=Open();using var q=c.CreateCommand();q.CommandText="SELECT ConnectionId,RepositoryId,ProtectedAuthority FROM dbo.RepositoryRetention WHERE ProtectedAuthority IS NOT NULL";
        var items=new List<(Guid Connection,string Repository,string Protected)>();using(var r=q.ExecuteReader())while(r.Read())items.Add((r.GetGuid(0),r.GetString(1),r.GetString(2)));
        var results=new List<RepositoryPurgeResult>();
        foreach(var item in items)
        {
            try
            {
                var authority=JsonSerializer.Deserialize<Authority>(Protector(item.Connection,item.Repository).Unprotect(item.Protected)) ?? throw new UnauthorizedAccessException();
                var user=(actors ?? throw new UnauthorizedAccessException()).Read(item.Connection,authority.Actor);
                if(authority.Context.Scope.ConnectionId!=item.Connection || authority.Context.Scope.RepositoryId!=item.Repository)throw new UnauthorizedAccessException();
                results.Add(Purge(user,authority.Context.Policy()));
            }
            catch(UnauthorizedAccessException){results.Add(new("AuthorityRevoked",0,0));}
        }
        return results;
    }
    // A repository purge is explicit; automatic expiry always observes Legal Hold.
    public RepositoryPurgeResult Purge(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,bool automatic=true)
    {
        Guard(user,policy);using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT RetentionDays,LegalHold FROM dbo.RepositoryRetention WITH(UPDLOCK,HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo";
        int days=0;bool hold=false;using(var r=q.ExecuteReader())if(r.Read()){days=r.GetInt32(0);hold=r.GetBoolean(1);}
        if(automatic && (days==0 || hold))return Finish(days==0?"RetentionNotConfigured":"LegalHold",0,0);
        var cutoff=automatic?clock.GetUtcNow().AddDays(-days).UtcDateTime:DateTime.MaxValue;q.Parameters.Add("@cutoff",System.Data.SqlDbType.DateTime2).Value=cutoff;
        q.CommandText="SELECT Id FROM dbo.ReviewRuns WHERE TRY_CONVERT(uniqueidentifier,JSON_VALUE(MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo AND Status<>'Running' AND FinishedUtc<=@cutoff ORDER BY Id";
        var runs=new List<Guid>();using(var r=q.ExecuteReader())while(r.Read())runs.Add(r.GetGuid(0));
        var removed=0;foreach(var run in runs)if(database.DeleteReview(c,tx,run)==ReviewDeleteResult.Deleted)removed++;
        // Shared snapshots survive while any retained/active review still references them.
        q.CommandText="""
            DECLARE @snapshots TABLE(Id uniqueidentifier PRIMARY KEY);
            INSERT @snapshots SELECT s.Id FROM dbo.RepositorySnapshots s WITH(UPDLOCK,HOLDLOCK)
                WHERE s.ConnectionId=@connection AND s.RepositoryId=@repo AND s.RefreshedUtc<=@cutoff
                AND NOT EXISTS(SELECT 1 FROM dbo.ContextChunks c JOIN dbo.ReviewEvidence e ON e.ChunkId=c.Id WHERE c.SnapshotId=s.Id);
            DELETE c FROM dbo.ContextChunks c JOIN @snapshots s ON s.Id=c.SnapshotId;
            DELETE f FROM dbo.RepositorySnapshotFiles f JOIN @snapshots s ON s.Id=f.SnapshotId;
            DELETE s FROM dbo.RepositorySnapshots s JOIN @snapshots p ON p.Id=s.Id;
            SELECT COUNT(*) FROM @snapshots;
            """;
        var snapshots=Convert.ToInt32(q.ExecuteScalar());return Finish("Purged",removed,snapshots);
        RepositoryPurgeResult Finish(string reason,int deleted,int snapshots)
        {
            Guard(user,policy);q.Parameters.Clear();Add(q,"@id",Guid.NewGuid());Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@reason",reason);Add(q,"@runs",deleted);Add(q,"@snapshots",snapshots);
            q.CommandText="INSERT dbo.RepositoryPurgeEvents(Id,ConnectionId,RepositoryId,Reason,DeletedRuns,DeletedSnapshots) VALUES(@id,@connection,@repo,@reason,@runs,@snapshots)";q.ExecuteNonQuery();tx.Commit();return new(reason,deleted,snapshots);
        }
    }
}

public sealed class RepositoryRetentionWorker(IServiceScopeFactory scopes,ILogger<RepositoryRetentionWorker> logger):BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try{using var scope=scopes.CreateScope();scope.ServiceProvider.GetRequiredService<RepositoryRetentionStore>().PurgeConfigured();}
            catch(Exception e){logger.LogWarning("Retention pass deferred: {Type}",e.GetType().Name);}
        }while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
