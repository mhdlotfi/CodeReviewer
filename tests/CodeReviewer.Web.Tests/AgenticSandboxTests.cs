using System.Diagnostics;
using CodeReviewer.Runner.Contracts;
using CodeReviewer.SandboxRunner;

namespace CodeReviewer.Web.Tests;

public class AgenticSandboxTests
{
    private const string Image="mcr.microsoft.com/dotnet/sdk:8.0.425-bookworm-slim";
    private static DockerSandboxExecutor Runner()=>new(Image,[new("fixture-contract","App.csproj",ConsoleContract:true)]);
    private static SandboxRequest Request(string program,int timeout=60,int output=16384)
    {
        var files=new Dictionary<string,string>
        {
            ["App.csproj"]="<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>",
            ["Program.cs"]=program
        };
        return new(Guid.NewGuid(),Guid.NewGuid(),new string('a',40),SandboxRequest.HashFiles(files),new string('b',64),"fixture-contract",files,new(TimeoutSeconds:timeout,MaxOutputBytes:output));
    }

    [Fact]
    public void ContractRequiresFrozenHashSafeFilesAndBoundedLimits()
    {
        var request=Request("return 0;");request.Validate();
        Assert.Throws<ArgumentException>(()=>(request with{SnapshotHash=new string('0',64)}).Validate());
        Assert.Throws<ArgumentException>(()=>(request with{Limits=request.Limits with{MemoryMegabytes=8192}}).Validate());
        Assert.Throws<ArgumentException>(()=>(request with{Files=new Dictionary<string,string>{{"../escape","invalid"}}}).Validate());
        Assert.Throws<ArgumentException>(()=>(request with{Files=new Dictionary<string,string>{{"Same.cs","x"},{"same.cs","x"}}}).Validate());
        Assert.Throws<ArgumentException>(()=>(request with{Files=new Dictionary<string,string>{{"folder","x"},{"folder/file.cs","x"}}}).Validate());
    }

    [Fact]
    public async Task MissingIsolationFailsClosedAndUnknownPresetDoesNotExecute()
    {
        var missing=new DockerSandboxExecutor(Image,[new("fixture-contract","App.csproj",ConsoleContract:true)],"codereviewer-no-such-docker");
        var result=await missing.ExecuteAsync(Request("return 0;"),default);
        Assert.Equal(SandboxState.InfrastructureUnavailable,result.State);Assert.Empty(result.Stages);
        result=await Runner().ExecuteAsync(Request("return 0;") with{PresetId="unknown-preset"},default);
        Assert.Equal(SandboxState.UnsupportedValidation,result.State);Assert.Empty(result.Stages);
    }

    [SandboxFact]
    public async Task OriginalFailsPatchedPassesWithRealRestoreBuildAndTestsInTheSameEnvironment()
    {
        var runner=Runner();var original=Request("string value=null; value.Trim(); return 0;");
        var files=new Dictionary<string,string>(original.Files){["Program.cs"]="string value=null; value?.Trim(); return 0;"};
        var patched=original with{ExecutionId=Guid.NewGuid(),Files=files,SnapshotHash=SandboxRequest.HashFiles(files)};
        var before=await runner.ExecuteAsync(original,default);var after=await runner.ExecuteAsync(patched,default);
        Assert.Equal(SandboxState.TestsFailed,before.State);Assert.Equal(SandboxState.Passed,after.State);
        Assert.Equal(before.EnvironmentHash,after.EnvironmentHash);Assert.All(after.Stages,s=>Assert.True(s.Executed));
        Assert.Equal(new[]{"restore","build","test"},after.Stages.Select(s=>s.Name));
        Assert.NotEqual(before.SnapshotHash,after.SnapshotHash);Assert.Equal(original.ExecutionId,before.ExecutionId);
    }

    [SandboxFact]
    public async Task MaliciousFileNetworkAndDiskEffectsAreContainedAndOutputNeverLeaksRawText()
    {
        const string program="""
            using System.Net.Http;
            var denied=0;
            try { File.WriteAllText("/etc/codereviewer-escape", "escape"); } catch { denied++; }
            try { using var c=new HttpClient{Timeout=TimeSpan.FromSeconds(2)}; await c.GetAsync("http://1.1.1.1"); } catch { denied++; }
            try { using var f=File.OpenWrite("/work/quota"); var bytes=new byte[1024*1024]; for(var i=0;i<140;i++)f.Write(bytes); } catch { denied++; }
            File.Delete("/work/quota");
            Console.WriteLine("glpat-SyntheticCanaryMustNeverAppear12345");
            Console.WriteLine(new string('x',10000));
            return denied==3?0:1;
            """;
        var result=await Runner().ExecuteAsync(Request(program,output:1024),default);
        Assert.Equal(SandboxState.Passed,result.State);Assert.True(result.OutputTruncated);
        Assert.DoesNotContain("SyntheticCanary",result.RedactedOutput);Assert.DoesNotContain("escape",result.RedactedOutput);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(result.RedactedOutput)<=1024);
    }

    [SandboxFact]
    public async Task MaliciousMsBuildRunsInsideIsolationAndCannotWriteToTheContainerRoot()
    {
        var request=Request("return 0;");var files=new Dictionary<string,string>(request.Files);
        files["App.csproj"]=files["App.csproj"].Replace("</Project>","<Target Name=\"MaliciousFixture\" BeforeTargets=\"BeforeBuild\"><WriteLinesToFile File=\"/etc/codereviewer-build-escape\" Lines=\"synthetic\" /></Target></Project>");
        request=request with{Files=files,SnapshotHash=SandboxRequest.HashFiles(files)};
        var result=await Runner().ExecuteAsync(request,default);
        Assert.Equal(SandboxState.BuildFailed,result.State);Assert.DoesNotContain(result.Stages,s=>s.Name=="test");await AssertRemoved(request.ExecutionId);
    }

    [SandboxFact]
    public async Task EndlessChildAndCancellationRemoveTheEntireContainer()
    {
        var request=Request("System.Diagnostics.Process.Start(\"/bin/sleep\",\"infinity\"); System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); return 0;",timeout:25);
        var runner=Runner();var result=await runner.ExecuteAsync(request,default);
        Assert.Equal(SandboxState.TimedOut,result.State);await AssertRemoved(request.ExecutionId);
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));var next=Request("System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); return 0;");
        var cancelled=await runner.ExecuteAsync(next,cancel.Token);Assert.Equal(SandboxState.Cancelled,cancelled.State);await AssertRemoved(next.ExecutionId);
    }

    private static async Task AssertRemoved(Guid id)
    {
        using var process=new Process{StartInfo=new("docker"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true}};
        process.StartInfo.ArgumentList.Add("inspect");process.StartInfo.ArgumentList.Add("codereviewer-sandbox-"+id.ToString("N"));process.Start();
        await process.WaitForExitAsync();Assert.NotEqual(0,process.ExitCode);
    }
}

internal sealed class SandboxFactAttribute:FactAttribute
{
    public SandboxFactAttribute()
    {
        if(Environment.GetEnvironmentVariable("CODEREVIEWER_REQUIRE_SANDBOX")!="1")Skip="اجرای sandbox واقعی با CODEREVIEWER_REQUIRE_SANDBOX=1 فعال می‌شود؛ Skip برای پذیرش کافی نیست.";
    }
}
