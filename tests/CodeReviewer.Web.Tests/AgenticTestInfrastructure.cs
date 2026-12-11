using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

internal sealed class AgenticSqlDatabase : IDisposable
{
    private readonly string name = "CodeReviewerTest_" + Guid.NewGuid().ToString("N");
    private readonly DirectoryInfo dataDirectory = Directory.CreateTempSubdirectory("CodeReviewerAgenticTest_");
    private bool created;
    public string ConnectionString => SqlTestServer.WithDatabase(name);
    public IConfiguration Configuration => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    { ["ConnectionStrings:CodeReviewer"] = ConnectionString, ["Storage:DataDirectory"] = dataDirectory.FullName }).Build();
    public IDataProtectionProvider Protection { get; } = new EphemeralDataProtectionProvider();

    public SqlDataStore CreateStore()
    {
        if (!created)
        {
            using var master = new SqlConnection(SqlTestServer.WithDatabase("master")); master.Open();
            using var command = master.CreateCommand(); command.CommandText = $"CREATE DATABASE [{name}]";
            command.ExecuteNonQuery(); created = true;
        }
        var store = new SqlDataStore(Configuration, Protection); store.Initialize(); return store;
    }

    public int Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqlConnection(ConnectionString); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = new SqlConnection(ConnectionString); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        command.ExecuteNonQuery();
    }

    public (Guid Run, Guid Task, Guid Step, Guid Attempt) AddGraph(SqlDataStore store)
    {
        var request = new MergeRequestItem(Guid.NewGuid(), "fixture", 1, "fixture", "head", "https://example.invalid", "fixture");
        var run = store.StartReview(request, "scripted", profile: new()); store.FinishReview(run, "Completed", 0, []);
        var task = Guid.NewGuid(); var step = Guid.NewGuid(); var attempt = Guid.NewGuid();
        var protectedSnapshot = Protection.CreateProtector("Agentic.TestFixture").Protect("synthetic fixture");
        Execute("""
            INSERT dbo.AgentRuns(Id,HeadSha,EngineVersion,ActorReference,State,Budgets,SnapshotReferences,ProtectedSnapshot)
                VALUES(@run,'head','v1','fixture','Completed','{}','[]',@protected);
            INSERT dbo.AgentTasks(Id,RunId,Role,LogicalKey,Sequence,State,Dependencies,InputReferences,ModelSnapshotReference,ReservedTokens)
                VALUES(@task,@run,'ContextScout','task',0,'Succeeded','[]','[]','model-fixture',10);
            INSERT dbo.AgentSteps(Id,TaskId,LogicalKey,State,SchemaVersion,InputHash,ProtectedCheckpoint,OutputReference)
                VALUES(@step,@task,'step','Succeeded',1,REPLICATE('a',64),@protected,'fixture-output');
            INSERT dbo.ModelAttempts(Id,StepId,Attempt,InputHash,ReservedTokens,OutputReference)
                VALUES(@attempt,@step,1,REPLICATE('a',64),10,'fixture-output');
            """, ("@run", run), ("@task", task), ("@step", step), ("@attempt", attempt), ("@protected", protectedSnapshot));
        return (run, task, step, attempt);
    }

    public void Dispose()
    {
        if (!created || !System.Text.RegularExpressions.Regex.IsMatch(name, "^CodeReviewerTest_[0-9a-f]{32}$")) return;
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection(SqlTestServer.WithDatabase("master")); master.Open();
        using var command = master.CreateCommand();
        command.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]";
        command.ExecuteNonQuery();
        var resolved = Path.GetFullPath(dataDirectory.FullName);
        var intendedParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(Path.GetDirectoryName(resolved), intendedParent, StringComparison.OrdinalIgnoreCase)
            && Path.GetFileName(resolved).StartsWith("CodeReviewerAgenticTest_", StringComparison.Ordinal))
            Directory.Delete(resolved, recursive: true);
    }
}

internal sealed class ManualAgenticTimeProvider : TimeProvider
{
    private DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => now;
    public List<TimeSpan> Delays { get; } = [];
    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (delay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delay));
        Delays.Add(delay); now += delay; return Task.CompletedTask;
    }
}

internal sealed class ScriptedModelExecutor : IModelRequestExecutor
{
    private readonly Queue<Func<ModelRequestEnvelope, CancellationToken, Task<ModelResponseEnvelope>>> scripts = new();
    public List<ModelRequestEnvelope> Requests { get; } = [];
    public void Add(Func<ModelRequestEnvelope, CancellationToken, Task<ModelResponseEnvelope>> script) => scripts.Enqueue(script);
    public async Task<ModelResponseEnvelope> ExecuteAsync(ModelRequestEnvelope request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested(); request.Validate(); Requests.Add(request);
        if (!scripts.TryDequeue(out var script)) throw new InvalidOperationException("پاسخ scripted تعریف نشده است.");
        var result = await script(request, ct); result.Validate();
        if (result.RequestId != request.RequestId) throw new InvalidOperationException("پاسخ متعلق به درخواست نیست.");
        return result;
    }
}

internal sealed class ScriptedProviderFactory : IHttpClientFactory
{
    public Action? BeforeResponse {get;set;}
    private readonly Queue<(System.Net.HttpStatusCode Status, string Body,IReadOnlyDictionary<string,string>? Headers)> replies = new();
    public List<string> RequestBodies { get; } = [];
    public void Add(System.Net.HttpStatusCode status, string body,IReadOnlyDictionary<string,string>? headers=null) => replies.Enqueue((status, body,headers));
    public HttpClient CreateClient(string name) => new(new Handler(this));
    private sealed class Handler(ScriptedProviderFactory owner) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            owner.RequestBodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            if (!owner.replies.TryDequeue(out var reply)) throw new InvalidOperationException("پاسخ provider fixture تعریف نشده است.");
            owner.BeforeResponse?.Invoke();
            var response=new HttpResponseMessage(reply.Status) { Content = new StringContent(reply.Body, System.Text.Encoding.UTF8, "application/json") };
            foreach(var header in reply.Headers ?? new Dictionary<string,string>()) response.Headers.TryAddWithoutValidation(header.Key,header.Value);
            return response;
        }
    }
}
