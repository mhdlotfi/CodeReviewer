using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeReviewer.Runner.Contracts;
using CodeReviewer.SandboxRunner;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticSandboxWorkflowTests
{
    private static SandboxResult Result(SandboxState state,Guid run,string preset="targeted",string hash="c")=>new(Guid.NewGuid(),run,new string('a',40),new string(hash[0],64),new string('b',64),preset,state,
        [new("restore",0,true),new("build",0,true),new("test",state==SandboxState.TestsFailed?1:0,true)],"",false,new string('e',64),10,"Fixture");

    [Fact]
    public void IndependentOracleIsRequiredAndBaselineEnvironmentAndRegressionAreChecked()
    {
        var run=Guid.NewGuid();var original=Result(SandboxState.TestsFailed,run);var patched=Result(SandboxState.Passed,run,hash:"d");var regression=Result(SandboxState.Passed,run,"regression","d");
        Assert.Equal(RepairStage.FullyValidated,PatchExecutionJudgment.Assess(original,patched,regression,true).Stage);
        Assert.Equal(RepairStage.TestsPassed,PatchExecutionJudgment.Assess(original,patched,regression,false).Stage);
        Assert.Equal(RepairStage.TestsPassed,PatchExecutionJudgment.Assess(original with{State=SandboxState.Passed},patched,regression,true).Stage);
        Assert.Equal("OriginalBaselineBuildFailure",PatchExecutionJudgment.Assess(original with{State=SandboxState.BuildFailed},patched,regression,true).Reason);
        Assert.Equal(RepairStage.TestsFailed,PatchExecutionJudgment.Assess(original,patched,regression with{State=SandboxState.TestsFailed},true).Stage);
        Assert.Equal(RepairStage.Rejected,PatchExecutionJudgment.Assess(original,patched with{EnvironmentHash=new string('f',64)},regression,true).Stage);
        Assert.Equal(RepairStage.InfrastructureUnavailable,PatchExecutionJudgment.Assess(original,patched with{State=SandboxState.InfrastructureUnavailable},regression,true).Stage);
        Assert.False(RemoteSandboxClient.SafeDiagnostics("password=synthetic-secret"));Assert.True(RemoteSandboxClient.SafeDiagnostics("build: exit=1; CS1002,CS1003"));
    }

    private sealed class Source(IReadOnlyDictionary<string,string> files):ISourceControlProvider
    {
        public string Kind=>"GitLab";
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)=>Task.FromResult(new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,files[r.Path],ReviewStepStore.Hash(files[r.Path])));
        public Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection c,RepositoryTreeRequest r,CancellationToken ct)=>Task.FromResult(new RepositoryTreeResult(r.Sha,CoverageState.Complete,files.Keys.Select(p=>new RepositoryTreeEntry(p,r.Sha,null)).ToArray()));
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>Task.FromResult<IReadOnlyList<MergeRequestItem>>([new(c.Id,repo,1,"synthetic",new string('a',40),"https://example.invalid","fixture")]);
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string r,int n,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class LocalRunnerClient:IHttpClientFactory
    {
        private readonly DockerSandboxExecutor executor=new("mcr.microsoft.com/dotnet/sdk:8.0.425-bookworm-slim",[new("fixture-contract","App.csproj",ConsoleContract:true)]);
        public int Calls;
        public HttpClient CreateClient(string name)=>new(new Handler(this));
        private sealed class Handler(LocalRunnerClient parent):HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                parent.Calls++;var input=await request.Content!.ReadFromJsonAsync<SandboxRequest>(ct);
                var result=await parent.executor.ExecuteAsync(input!,ct);return new(HttpStatusCode.OK){Content=JsonContent.Create(result)};
            }
        }
    }

    [SandboxFact]
    public async Task AuthorizedWorkflowPersistsRealIndependentResultsResumesWithoutRerunAndDeletesAtomically()
    {
        Assert.True(SqlTestServer.Available,SqlTestServer.SkipReason);
        using var f=new AgenticRepairArtifactTests.Fixture();
        const string before="public static class Subject { public static int Get(string value) => value.Length; }\n";
        const string after="public static class Subject { public static int Get(string value) => value?.Length ?? 0; }\n";
        var files=new Dictionary<string,string>
        {
            ["File.cs"]=before,["Program.cs"]="return Subject.Get(null)==0?0:1;",
            ["App.csproj"]="<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>"
        };
        var artifact=f.Artifact();var diff=$"--- a/File.cs\n+++ b/File.cs\n@@ -1 +1 @@\n-{before}+{after}";
        artifact=artifact with{UnifiedDiff=diff,Proposal=artifact.Proposal with{Files=[new("File.cs",ReviewStepStore.Hash(before),ReviewStepStore.Hash(after))],Patch=new(artifact.Proposal.Id.ToString("N"),ReviewStepStore.Hash(diff))}};
        f.Store.Save(f.User,f.Policy,artifact);
        var oracle=new IndependentTestOracle("fixture","v1","fixture-contract","fixture-contract",["Program.cs","App.csproj"],SandboxRequest.HashFiles(files.Where(p=>p.Key!="File.cs").ToDictionary()));
        var settings=new Dictionary<string,string?>{{"Sandbox:Endpoint","http://localhost:5197"},{"Sandbox:Token",new string('t',40)},
            {"Sandbox:Oracles:0:Id",oracle.Id},{"Sandbox:Oracles:0:Version",oracle.Version},{"Sandbox:Oracles:0:TargetedPreset",oracle.TargetedPreset},
            {"Sandbox:Oracles:0:RegressionPreset",oracle.RegressionPreset},{"Sandbox:Oracles:0:ProtectedPaths:0","Program.cs"},{"Sandbox:Oracles:0:ProtectedPaths:1","App.csproj"},{"Sandbox:Oracles:0:ContentHash",oracle.ContentHash}};
        var config=new ConfigurationBuilder().AddConfiguration(f.Sql.Configuration).AddInMemoryCollection(settings).Build();
        var catalog=new ConnectionCatalogStore(f.Sql.Protection,config,f.Db);var source=new RepositorySourceReader(f.Policies,catalog,[new Source(files)]);
        var executions=new BuildExecutionStore(config,f.Sql.Protection,f.Store);var clients=new LocalRunnerClient();
        var workflow=new SandboxPatchValidation(f.Store,f.Policies,source,f.Db,executions,new(clients,config),config);
        var result=await workflow.ValidateAsync(f.User,f.Policy,f.Run,artifact.Proposal.Id,"fixture",default);
        Assert.Equal(RepairStage.FullyValidated,result.Stage);Assert.True(result.IndependentOracle);Assert.Equal(3,clients.Calls);
        Assert.Equal(RepairStage.FullyValidated,Assert.Single(f.Store.Validations(f.User,f.Policy,f.Run,artifact.Proposal.Id)).Stage);
        Assert.Equal(3,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BuildExecutions"));
        await workflow.ValidateAsync(f.User,f.Policy,f.Run,artifact.Proposal.Id,"fixture",default);Assert.Equal(3,clients.Calls);
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BuildExecutions"));
    }
}
