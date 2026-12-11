using System.Security.Claims;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public static class RepositoryReviewDefaultsSchema
{
    public static SqlSchemaMigration Migration{get;}=new("agentic-repository-review-defaults-v1","""
        CREATE TABLE dbo.RepositoryReviewDefaults(ConnectionId uniqueidentifier NOT NULL,RepositoryId nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
            EngineMode varchar(20) NOT NULL CHECK(EngineMode IN ('Legacy','Agentic')),CreatedUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),PRIMARY KEY(ConnectionId,RepositoryId));
        """);
}
public sealed class RepositoryReviewDefaults(IConfiguration config,RepositoryPolicyResolver policies)
{
    public ReviewEngineMode Resolve(Guid connection,string repository)
    {
        ContractGuard.Id(connection);ContractGuard.Require(ContractGuard.Text(repository,200),"مخزن معتبر نیست.");
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        q.Parameters.AddWithValue("@connection",connection);q.Parameters.AddWithValue("@repo",repository);
        q.Parameters.AddWithValue("@configured",config.GetValue<bool>("ReviewEngine:Agentic:DefaultForNewRepositories")?"Agentic":"Legacy");
        q.CommandText="""
            IF NOT EXISTS(SELECT 1 FROM dbo.RepositoryReviewDefaults WITH(UPDLOCK,HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo)
                INSERT dbo.RepositoryReviewDefaults(ConnectionId,RepositoryId,EngineMode)
                SELECT @connection,@repo,CASE WHEN EXISTS(SELECT 1 FROM dbo.ReviewRuns WHERE TRY_CONVERT(uniqueidentifier,JSON_VALUE(MergeRequest,'$.ConnectionId'))=@connection
                    AND JSON_VALUE(MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo) THEN 'Legacy' ELSE @configured END;
            SELECT EngineMode FROM dbo.RepositoryReviewDefaults WHERE ConnectionId=@connection AND RepositoryId=@repo;
            """;
        var mode=Enum.Parse<ReviewEngineMode>((string)q.ExecuteScalar()!);tx.Commit();return mode;
    }
    public void ResetToLegacy(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        policies.Revalidate(user,policy);if(!user.IsInRole("Admin"))throw new UnauthorizedAccessException("مجوز مدیر لازم است.");
        Resolve(policy.Scope.ConnectionId,policy.Scope.RepositoryId);
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var q=c.CreateCommand();
        q.CommandText="UPDATE dbo.RepositoryReviewDefaults SET EngineMode='Legacy' WHERE ConnectionId=@connection AND RepositoryId=@repo";
        q.Parameters.AddWithValue("@connection",policy.Scope.ConnectionId);q.Parameters.AddWithValue("@repo",policy.Scope.RepositoryId);q.ExecuteNonQuery();
    }
}
