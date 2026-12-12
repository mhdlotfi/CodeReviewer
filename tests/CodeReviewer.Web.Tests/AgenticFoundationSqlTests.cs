using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticFoundationSqlTests
{
    private sealed class EmptySource : ISourceControlProvider
    {
        public string Kind => "GitLab";
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection connection, CancellationToken ct) => Task.FromResult<IReadOnlyList<RepositoryItem>>([]);
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection connection, string repositoryId, CancellationToken ct) => Task.FromResult<IReadOnlyList<MergeRequestItem>>([new(connection.Id, repositoryId, 1, "fixture", "head", "https://example.invalid/mr/1", "fixture")]);
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection connection, string repositoryId, int number, CancellationToken ct) => Task.FromResult<IReadOnlyList<ChangedFile>>([]);
        public Task<string> TestAsync(SourceConnection connection, CancellationToken ct) => Task.FromResult("fixture");
    }
    private sealed class NoNetwork : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("این fixture نباید شبکه را فراخوانی کند.");
    }

    [SqlServerFact]
    public async Task QueueFreezesProfileAndEmptySourceIsNotReportedAsSuccessful()
    {
        using var fixture = new AgenticSqlDatabase(); var store = fixture.CreateStore();
        var config = fixture.Configuration;
        var catalog = new ConnectionCatalogStore(fixture.Protection,config,store);
        var connection = new SourceConnection { Name="fixture", BaseUrl="https://example.invalid", Token="fixture-token" };
        var model = new AiConnection { Name="fixture", Endpoint="https://example.invalid", Model="scripted", ApiKey="fixture-key" };
        catalog.Upsert(connection); catalog.Upsert(model);
        var profile = ReviewProfilePolicy.Create(); profile.Name="snapshot"; store.SaveProfile(profile);
        var request = new MergeRequestItem(connection.Id,"fixture",1,"fixture","head","https://example.invalid/mr/1","fixture");
        var queue = new ReviewJobQueue(config,store,catalog); queue.Initialize();
        var run = queue.Enqueue(request,model.Id,profile.Id);
        Assert.Equal(1,queue.WaitingPosition(run));
        profile.Name="changed"; store.SaveProfile(profile);
        var job=queue.Claim()!; Assert.Equal(run,job.RunId); Assert.Equal("snapshot",job.Profile.Name);
        var service = new AiReviewService(catalog,new SourceControlService(catalog,[new EmptySource()],store),store,new NoNetwork());
        await service.ReviewAsync(job.Request,job.ModelId,existingRunId:job.RunId,frozenProfile:job.Profile);
        Assert.Equal("Incomplete",store.ReadReviewLog(run)!.Status);
        Assert.Equal("ContextAware",store.History(id:run).Single().Origin);
        Assert.Equal("snapshot",store.History(id:run).Single().Profile!.Name);
    }
    [Fact]
    public void AcceptanceRequiresSqlWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("CODEREVIEWER_REQUIRE_SQL") == "1")
            Assert.True(SqlTestServer.Available, SqlTestServer.SkipReason);
    }

    [SqlServerFact]
    public void SchemaInventoryAndIdempotentMigrationPreserveHistoricalProfile()
    {
        using var fixture = new AgenticSqlDatabase(); var store = fixture.CreateStore();
        var profile = store.Profiles().First(); profile.Prompt = "fixture original"; store.SaveProfile(profile);
        var graph = fixture.AddGraph(store);
        // شبیه‌سازی schema پیش از این migration؛ فقط دیتابیس یک‌بارمصرف آزمون تغییر می‌کند.
        fixture.Execute("""
            DROP TABLE dbo.OrchestratorSessions;
            DROP TABLE dbo.ModelReservations; DROP TABLE dbo.ModelTaskBudgets; DROP TABLE dbo.ModelBudgetAccounts;
            DROP TABLE dbo.ModelCapabilitySnapshots;
            DROP TABLE dbo.EvidenceLinks; DROP TABLE dbo.ReviewEvidence;
            DROP TABLE dbo.ContextChunks; DROP TABLE dbo.RepositorySnapshotFiles; DROP TABLE dbo.RepositorySnapshots;
            DROP TABLE dbo.ModelAttempts; DROP TABLE dbo.AgentSteps; DROP TABLE dbo.AgentTasks; DROP TABLE dbo.AgentRuns;
            DROP TABLE dbo.ReviewJobs;
            DELETE dbo.AppMigrations WHERE Id IN ('agentic-foundation-v1','agentic-durability-v1','agentic-calibration-v1','agentic-repository-evidence-v1','agentic-orchestration-v1','agentic-model-protocol-v1','agentic-investigation-limits-v1');
            """);
        store.Initialize(); store.Initialize();
        Assert.Equal(4, fixture.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name IN ('AgentRuns','AgentTasks','AgentSteps','ModelAttempts')"));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-foundation-v1'"));
        Assert.Equal("fixture original", store.Profiles().Single(p => p.Id == profile.Id).Prompt);
        Assert.Equal("Completed", Assert.Single(store.History(id:graph.Run)).Status);
        Assert.NotNull(Assert.Single(store.History(id:graph.Run)).Profile);
    }

    [SqlServerFact]
    public void FailedMigrationRollsBackDdlAndLedger()
    {
        using var fixture = new AgenticSqlDatabase(); fixture.CreateStore();
        using var connection = new SqlConnection(fixture.ConnectionString); connection.Open();
        Assert.Throws<SqlException>(() => SqlSchemaMigrations.Apply(connection,
            new SqlSchemaMigration("fixture-bad-migration", "CREATE TABLE dbo.FixtureRollback(Id int); THROW 51001, N'fixture failure', 1;")));
        Assert.Equal(0, fixture.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name='FixtureRollback'"));
        Assert.Equal(0, fixture.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='fixture-bad-migration'"));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-foundation-v1'"));
    }

    [SqlServerFact]
    public async Task ConcurrentMigrationUsesOneLedgerEntry()
    {
        using var fixture = new AgenticSqlDatabase(); fixture.CreateStore();
        var migration = new SqlSchemaMigration("fixture-concurrent", "CREATE TABLE dbo.FixtureConcurrent(Id int PRIMARY KEY)");
        await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
        {
            using var connection = new SqlConnection(fixture.ConnectionString); connection.Open();
            SqlSchemaMigrations.Apply(connection, migration);
        })));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='fixture-concurrent'"));
    }

    [SqlServerFact]
    public void LogicalKeysAndParentScopeCannotCreateDuplicateOrCrossRunTasks()
    {
        using var fixture = new AgenticSqlDatabase(); var store = fixture.CreateStore();
        var first = fixture.AddGraph(store); var second = fixture.AddGraph(store);
        const string insert = """
            INSERT dbo.AgentTasks(Id,RunId,ParentId,Role,LogicalKey,Sequence,State,Dependencies,InputReferences,ModelSnapshotReference,ReservedTokens)
                VALUES(@id,@run,@parent,'ContextScout',@key,1,'Pending','[]','[]','fixture-model',1)
            """;
        Assert.Throws<SqlException>(() => fixture.Execute(insert, ("@id", Guid.NewGuid()), ("@run",first.Run),
            ("@parent",first.Task), ("@key","task")));
        Assert.Throws<SqlException>(() => fixture.Execute(insert, ("@id", Guid.NewGuid()), ("@run",second.Run),
            ("@parent",first.Task), ("@key","new-task")));
        Assert.Equal(2, fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks"));
    }

    [SqlServerFact]
    public void DeletionPurgesNewDependenciesAndRollsBackOnFailure()
    {
        using var fixture = new AgenticSqlDatabase(); var store = fixture.CreateStore();
        var graph = fixture.AddGraph(store); var other = fixture.AddGraph(store);
        fixture.Execute("CREATE TRIGGER dbo.FixturePreventDelete ON dbo.ReviewRuns AFTER DELETE AS BEGIN THROW 51002, N'fixture rollback', 1; END");
        Assert.Throws<SqlException>(() => store.DeleteReview(graph.Run));
        Assert.Equal(2, fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts"));
        Assert.Single(store.History(id:graph.Run));
        fixture.Execute("DROP TRIGGER dbo.FixturePreventDelete");
        Assert.Equal(ReviewDeleteResult.Deleted, store.DeleteReview(graph.Run));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentRuns"));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks"));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps"));
        Assert.Equal(1, fixture.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts"));
        Assert.Single(store.History(id:other.Run));
    }
}
