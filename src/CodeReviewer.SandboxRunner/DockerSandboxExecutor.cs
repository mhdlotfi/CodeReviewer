using System.Diagnostics;
using System.Formats.Tar;
using System.Text;
using System.Text.RegularExpressions;
using CodeReviewer.Runner.Contracts;

namespace CodeReviewer.SandboxRunner;

public sealed record SandboxPreset(string Id,string ProjectPath,string TestFilter="",bool ConsoleContract=false,string ConsoleAssemblyPath="bin/Debug/net8.0/App.dll")
{
    public void Validate()
    {
        if(!Regex.IsMatch(Id,@"^[a-z0-9-]{1,80}$") || !SandboxRequest.SafePath(ProjectPath)
            || !(ProjectPath.EndsWith(".csproj",StringComparison.Ordinal) || ProjectPath.EndsWith(".slnx",StringComparison.Ordinal) || ProjectPath.EndsWith(".sln",StringComparison.Ordinal))
            || TestFilter.Length>300 || TestFilter.Any(c=>char.IsControl(c)) || ConsoleContract && (!SandboxRequest.SafePath(ConsoleAssemblyPath) || !ConsoleAssemblyPath.EndsWith(".dll",StringComparison.Ordinal)))throw new ArgumentException("InvalidServerPreset");
    }
}

// Only this separately hosted assembly invokes Docker. Repository code never executes in the web process or on the runner host.
public sealed class DockerSandboxExecutor(string image,IReadOnlyList<SandboxPreset> presets,string dockerExecutable="docker")
{
    private readonly SemaphoreSlim slot=new(1,1);
    private static readonly Regex Diagnostic=new(@"\b(?:error|warning)\s+([A-Z]{2,8}[0-9]{3,6})\b",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private string EnvironmentHash=>SandboxRequest.Hash(image+"|sandbox-v1|linux-unprivileged-network-none-readonly-tmpfs|"+System.Text.Json.JsonSerializer.Serialize(presets));
    private sealed record CommandResult(int ExitCode,string Diagnostics,bool Truncated);

    public async Task<SandboxCapabilities> CapabilitiesAsync(CancellationToken ct)
    {
        try
        {
            foreach(var p in presets)p.Validate();
            if(!Regex.IsMatch(image,@"^[a-zA-Z0-9./:_@-]{1,300}$") || presets.Count==0 || presets.Select(p=>p.Id).Distinct().Count()!=presets.Count)
                return new(false,"InvalidRunnerConfiguration",EnvironmentHash,[]);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var info=await Command(["info","--format","{{.OSType}}"],null,128,deadline.Token,capture:true);
            if(info.ExitCode!=0 || info.Diagnostics.Trim()!="linux")return new(false,"LinuxDockerUnavailable",EnvironmentHash,[]);
            var inspect=await Command(["image","inspect",image,"--format","{{.Id}}"],null,300,deadline.Token,capture:true);
            if(inspect.ExitCode!=0 || !inspect.Diagnostics.StartsWith("sha256:",StringComparison.Ordinal))return new(false,"RunnerImageUnavailable",EnvironmentHash,[]);
            return new(true,"IsolationCapabilityPresent",SandboxRequest.Hash(EnvironmentHash+inspect.Diagnostics.Trim()),presets.Select(p=>p.Id).ToArray(),inspect.Diagnostics.Trim());
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return new(false,"CapabilityTimeout",EnvironmentHash,[]);}
        catch(Exception ex)when(ex is System.ComponentModel.Win32Exception or IOException or ArgumentException){return new(false,"RunnerUnavailable",EnvironmentHash,[]);}
    }

    public async Task<SandboxResult> ExecuteAsync(SandboxRequest request,CancellationToken ct)
    {
        request.Validate();var watch=Stopwatch.StartNew();var stages=new List<SandboxStage>();var diagnostics=new List<string>();var truncated=false;
        var environment=EnvironmentHash;
        SandboxResult Result(SandboxState state,string reason)=>new(request.ExecutionId,request.RunId,request.SnapshotSha,request.SnapshotHash,request.PatchHash,request.PresetId,
            state,stages,Bound(string.Join('\n',diagnostics),request.Limits.MaxOutputBytes),truncated,environment,watch.ElapsedMilliseconds,reason);
        var preset=presets.SingleOrDefault(p=>p.Id==request.PresetId);
        if(preset is null)return Result(SandboxState.UnsupportedValidation,"UnknownServerPreset");
        if(!request.Files.ContainsKey(preset.ProjectPath))return Result(SandboxState.UnsupportedValidation,"PresetProjectNotInSnapshot");
        var capabilities=await CapabilitiesAsync(ct);environment=capabilities.EnvironmentHash;
        if(!capabilities.Available)return Result(SandboxState.InfrastructureUnavailable,capabilities.Reason);
        await slot.WaitAsync(ct);var name="codereviewer-sandbox-"+request.ExecutionId.ToString("N");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);deadline.CancelAfter(TimeSpan.FromSeconds(request.Limits.TimeoutSeconds));
        var created=false;
        try
        {
            // Resource and security arguments are entirely server-owned. No volumes, host sockets or host credentials are mounted.
            var limits=request.Limits;
            var create=await Command(["create","--name",name,"--network","none","--read-only","--cap-drop","ALL","--security-opt","no-new-privileges",
                "--user","10001:10001","--memory",limits.MemoryMegabytes+"m","--memory-swap",limits.MemoryMegabytes+"m","--cpus","1","--pids-limit",limits.ProcessLimit.ToString(),
                "--tmpfs","/work:rw,nosuid,nodev,size="+limits.WorkspaceMegabytes+"m,mode=1777","--tmpfs","/tmp:rw,nosuid,nodev,size=16m,mode=1777",
                "--env","HOME=/work/home","--env","DOTNET_CLI_HOME=/work/home","--env","DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1","--env","DOTNET_CLI_TELEMETRY_OPTOUT=1",
                "--env","DOTNET_NOLOGO=1","--env","NUGET_PACKAGES=/work/nuget","--env","DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true",
                "--workdir","/work","--entrypoint","/bin/sleep",capabilities.ImageId,"infinity"],null,1024,deadline.Token);
            if(create.ExitCode!=0)return Result(SandboxState.InfrastructureUnavailable,"ContainerCreateFailed");created=true;
            if((await Command(["start",name],null,1024,deadline.Token)).ExitCode!=0)return Result(SandboxState.InfrastructureUnavailable,"ContainerStartFailed");
            // Verify the running container's isolation rather than treating a separate process as a sandbox.
            var inspect=await Command(["inspect",name,"--format","{{.Config.User}}|{{.HostConfig.NetworkMode}}|{{.HostConfig.ReadonlyRootfs}}|{{.HostConfig.Privileged}}|{{len .HostConfig.Binds}}|{{.HostConfig.Memory}}|{{.HostConfig.PidsLimit}}"],null,512,deadline.Token,capture:true);
            var fields=inspect.Diagnostics.Trim().Split('|');
            if(inspect.ExitCode!=0 || fields.Length!=7 || fields[0]!="10001:10001" || fields[1]!="none" || fields[2]!="true" || fields[3]!="false" || fields[4]!="0"
                || fields[5]!=(limits.MemoryMegabytes*1024L*1024).ToString() || fields[6]!=limits.ProcessLimit.ToString())return Result(SandboxState.InfrastructureUnavailable,"IsolationNotEnforced");
            await using var archive=Archive(request.Files);
            if((await Command(["exec","-i",name,"tar","-xf","-","-C","/work"],archive,1024,deadline.Token)).ExitCode!=0)return Result(SandboxState.InfrastructureUnavailable,"SnapshotMaterializationFailed");
            // Trust no repository NuGet config for destinations. This server-owned config has no external feeds.
            var config=Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><packageSources><clear /></packageSources></configuration>");
            await using(var configuration=new MemoryStream(config))
                if((await Command(["exec","-i",name,"/bin/sh","-c","cat > /work/runner-offline-nuget.config"],configuration,512,deadline.Token)).ExitCode!=0)
                    return Result(SandboxState.InfrastructureUnavailable,"PresetSetupFailed");
            var steps=new List<(string Name,string[] Args)>
            {
                ("restore",["dotnet","restore",preset.ProjectPath,"--configfile","/work/runner-offline-nuget.config","--disable-parallel","--verbosity","quiet"]),
                ("build",["dotnet","build",preset.ProjectPath,"--no-restore","--verbosity","quiet","-m:1"]),
                ("test",preset.ConsoleContract?["dotnet","exec",preset.ConsoleAssemblyPath]:
                    preset.TestFilter.Length==0?["dotnet","test",preset.ProjectPath,"--no-build","--no-restore","--verbosity","quiet"]:
                    ["dotnet","test",preset.ProjectPath,"--no-build","--no-restore","--filter",preset.TestFilter,"--verbosity","quiet"])
            };
            foreach(var step in steps)
            {
                var result=await Command(["exec",name,..step.Args],null,limits.MaxOutputBytes,deadline.Token);
                stages.Add(new(step.Name,result.ExitCode,true));diagnostics.Add(step.Name+": exit="+result.ExitCode+(result.Diagnostics.Length==0?"":"; "+result.Diagnostics));truncated|=result.Truncated;
                if(result.ExitCode!=0)return Result(step.Name=="restore"?SandboxState.InfrastructureUnavailable:step.Name=="test"?SandboxState.TestsFailed:SandboxState.BuildFailed,step.Name=="restore"?"RestoreFailedOfflineFeed":step.Name=="build"?"BuildFailed":"TestsFailed");
            }
            return Result(SandboxState.Passed,"PresetPassed");
        }
        catch(OperationCanceledException){return Result(ct.IsCancellationRequested?SandboxState.Cancelled:SandboxState.TimedOut,ct.IsCancellationRequested?"Cancelled":"DeadlineExceeded");}
        catch(Exception ex)when(ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException){return Result(SandboxState.InfrastructureUnavailable,"RunnerOperationFailed");}
        finally
        {
            try
            {
                if(created)
                {
                    using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var removed=await Command(["rm","--force",name],null,512,cleanup.Token);
                    if(removed.ExitCode!=0)throw new InvalidOperationException("SandboxCleanupFailed");
                }
            }
            finally{slot.Release();}
        }
    }

    private static MemoryStream Archive(IReadOnlyDictionary<string,string> files)
    {
        var archive=new MemoryStream();
        using(var tar=new TarWriter(archive,TarEntryFormat.Pax,leaveOpen:true))foreach(var file in files.OrderBy(p=>p.Key,StringComparer.Ordinal))
        {
            using var content=new MemoryStream(Encoding.UTF8.GetBytes(file.Value));
            var entry=new PaxTarEntry(TarEntryType.RegularFile,file.Key){DataStream=content,Mode=UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.GroupRead|UnixFileMode.OtherRead};
            tar.WriteEntry(entry);
        }
        archive.Position=0;return archive;
    }

    private async Task<CommandResult> Command(IReadOnlyList<string> args,Stream? stdin,int maxBytes,CancellationToken ct,bool capture=false)
    {
        var start=new ProcessStartInfo(dockerExecutable){RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        using var process=new Process{StartInfo=start};process.Start();
        var truncated=false;var captured=new StringBuilder();var codes=new HashSet<string>(StringComparer.Ordinal);var bytes=0;
        async Task Drain(StreamReader reader)
        {
            var block=new char[2048];int count;
            while((count=await reader.ReadAsync(block.AsMemory(),ct))>0)
            {
                lock(captured)
                {
                    var text=new string(block,0,count);var cost=Encoding.UTF8.GetByteCount(text);
                    if(bytes+cost>maxBytes){truncated=true;continue;}bytes+=cost;
                    if(capture)captured.Append(text);else foreach(Match match in Diagnostic.Matches(text))codes.Add(match.Groups[1].Value);
                }
            }
        }
        var output=Drain(process.StandardOutput);var errors=Drain(process.StandardError);
        try
        {
            if(stdin is not null)await stdin.CopyToAsync(process.StandardInput.BaseStream,ct);
            process.StandardInput.Close();await process.WaitForExitAsync(ct);await Task.WhenAll(output,errors);
            return new(process.ExitCode,capture?captured.ToString():string.Join(',',codes.Order()),truncated);
        }
        finally
        {
            if(!process.HasExited)process.Kill(entireProcessTree:true);
            try{await Task.WhenAll(output,errors);}catch(OperationCanceledException){}
        }
    }
    private static string Bound(string text,int bytes)
    {
        while(Encoding.UTF8.GetByteCount(text)>bytes)text=text[..^1];return text;
    }
}
