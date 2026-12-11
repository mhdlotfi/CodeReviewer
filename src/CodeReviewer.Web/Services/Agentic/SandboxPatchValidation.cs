using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Runner.Contracts;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class AuthorizedBuildTestRunner(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid proposal,string phase,
    IReadOnlyDictionary<string,string> files,RepairArtifactStore repairs,RepositoryPolicyResolver policies,
    BuildExecutionStore executions,RemoteSandboxClient remote):IBuildTestRunner
{
    public async Task<BuildTestResult> SubmitAsync(BuildTestRequest request,CancellationToken ct)
    {
        request.Validate();
        void Guard(){ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);repairs.Read(user,policy,request.RunId,proposal);}
        Guard();var artifact=repairs.Read(user,policy,request.RunId,proposal);
        if(request.Scope!=artifact.Proposal.Scope || request.Scope!=policy.Scope || request.Patch!=artifact.Proposal.Patch)throw new UnauthorizedAccessException("درخواست runner خارج از اصلاح مجاز است.");
        var wire=new SandboxRequest(Guid.NewGuid(),request.RunId,request.Scope.HeadSha,SandboxRequest.HashFiles(files),request.Patch.ContentHash,request.PresetId,files,
            new(request.TimeoutSeconds,request.MemoryMegabytes,MaxOutputBytes:request.MaxOutputBytes));
        var stored=executions.Start(user,policy,proposal,phase,wire);wire=wire with{ExecutionId=stored.Id};
        var result=stored.Result;
        if(result is null)
        {
            result=await remote.ExecuteAsync(wire,Guard,ct);Guard();executions.Finish(user,policy,result);
        }
        var state=result.State switch{SandboxState.Passed=>BuildExecutionState.Passed,SandboxState.BuildFailed or SandboxState.TestsFailed or SandboxState.Rejected=>BuildExecutionState.Failed,
            SandboxState.Cancelled=>BuildExecutionState.Cancelled,SandboxState.TimedOut=>BuildExecutionState.TimedOut,_=>BuildExecutionState.InfrastructureError};
        var exit=result.Stages.LastOrDefault()?.ExitCode;
        return new(stored.Id,state,exit,new(stored.Id.ToString("N"),ReviewStepStore.Hash(JsonSerializer.Serialize(result))));
    }
}

public sealed record IndependentTestOracle(string Id,string Version,string TargetedPreset,string RegressionPreset,
    IReadOnlyList<string> ProtectedPaths,string ContentHash);
public sealed record PatchExecutionAssessment(RepairStage Stage,string Reason,Guid? OriginalExecution,Guid? PatchedExecution,Guid? RegressionExecution,bool IndependentOracle);

public static class PatchExecutionJudgment
{
    public static PatchExecutionAssessment Assess(SandboxResult original,SandboxResult patched,SandboxResult regression,bool independent)
    {
        PatchExecutionAssessment Result(RepairStage stage,string reason)=>new(stage,reason,original.ExecutionId,patched.ExecutionId,regression.ExecutionId,independent);
        if(new[]{original,patched,regression}.Any(r=>r.State==SandboxState.Cancelled))return Result(RepairStage.InfrastructureUnavailable,"ValidationCancelled");
        if(new[]{original,patched,regression}.Any(r=>r.State is SandboxState.InfrastructureUnavailable or SandboxState.TimedOut))return Result(RepairStage.InfrastructureUnavailable,"ValidationInfrastructureUnavailable");
        if(new[]{original,patched,regression}.Any(r=>r.State==SandboxState.UnsupportedValidation))return Result(RepairStage.UnsupportedValidation,"UnsupportedValidation");
        if(original.RunId!=patched.RunId || original.RunId!=regression.RunId || original.SnapshotSha!=patched.SnapshotSha || original.SnapshotSha!=regression.SnapshotSha
            || original.PatchHash!=patched.PatchHash || original.PatchHash!=regression.PatchHash || original.PresetId!=patched.PresetId
            || original.EnvironmentHash!=patched.EnvironmentHash || original.EnvironmentHash!=regression.EnvironmentHash || !SandboxRequest.IsHash(original.EnvironmentHash)
            || patched.SnapshotHash!=regression.SnapshotHash)return Result(RepairStage.Rejected,"ValidationEnvironmentMismatch");
        if(original.State==SandboxState.BuildFailed)return Result(RepairStage.BuildFailed,"OriginalBaselineBuildFailure");
        if(patched.State==SandboxState.BuildFailed || regression.State==SandboxState.BuildFailed)return Result(RepairStage.BuildFailed,"PatchedBuildFailure");
        if(patched.State!=SandboxState.Passed || regression.State!=SandboxState.Passed)return Result(RepairStage.TestsFailed,"PatchedTestsOrRegressionFailed");
        if(!independent)return Result(RepairStage.TestsPassed,"GeneratedTestsOnlyNoIndependentOracle");
        if(original.State!=SandboxState.TestsFailed || !original.Stages.Any(s=>s.Name=="test" && s.Executed && s.ExitCode is not null and not 0)
            || original.Stages.Any(s=>s.Name!="test" && (!s.Executed || s.ExitCode!=0)))return Result(RepairStage.TestsPassed,"DefectNotIndependentlyReproduced");
        return Result(RepairStage.FullyValidated,"IndependentOriginalFailPatchedPassAndRegressionPass");
    }
}

public sealed class SandboxPatchValidation(RepairArtifactStore repairs,RepositoryPolicyResolver policies,RepositorySourceReader source,
    SqlDataStore database,BuildExecutionStore executions,RemoteSandboxClient remote,IConfiguration config)
{
    internal string Diagnostics(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,PatchExecutionAssessment assessment)
        =>assessment.PatchedExecution is { } id?executions.Read(user,policy,run,id).Result?.RedactedOutput ?? "":"";
    public async Task<PatchExecutionAssessment> ValidateAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid proposal,
        string? oracleId,CancellationToken ct)
    {
        var artifact=repairs.Read(user,policy,run,proposal);
        if(artifact.Proposal.Stage==RepairStage.ExampleOnly)return new(RepairStage.ExampleOnly,"MissingRepairKnowledge",null,null,null,false);
        var tree=await source.ReadTreeAsync(user,policy,policy.Scope.HeadSha,ct);
        if(tree.Coverage!=CoverageState.Complete)return new(RepairStage.InfrastructureUnavailable,"IncompleteBuildSnapshot",null,null,null,false);
        var files=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var entry in tree.Entries)
        {
            var kind=LexicalEvidence.Kind(entry.Path,policy.Scope.HeadSha,policy.Scope);
            var file=await source.ReadFileAsync(user,policy,policy.Scope.HeadSha,entry.Path,65536,ct,kind);
            if(file.State!=RepositoryReadState.Found || file.Text is null)return new(RepairStage.InfrastructureUnavailable,"BuildFileUnavailable",null,null,null,false);
            files.Add(entry.Path,file.Text);
            if(files.Sum(p=>(long)System.Text.Encoding.UTF8.GetByteCount(p.Value))>8*1024*1024)return new(RepairStage.InfrastructureUnavailable,"BuildSnapshotQuota",null,null,null,false);
        }
        var number=database.History(id:run,includeDetails:false).Single().MergeRequest.Number;
        var head=await source.ObserveRequestHeadAsync(user,policy,number,ct);
        var context=new PatchValidationContext(policy.Scope,head ?? "Unavailable",files.ToDictionary(p=>p.Key,p=>(string?)p.Value),artifact.Proposal.Files.ToDictionary(f=>f.Path,_=>new RepairPathPermission()));
        var application=PatchApplicationValidator.Validate(artifact,context);
        if(application.Stage!=RepairStage.ApplyValidated)return new(application.Stage,application.Reason,null,null,null,false);
        var patched=new Dictionary<string,string>(files);foreach(var pair in application.Results)if(pair.Value is null)patched.Remove(pair.Key);else patched[pair.Key]=pair.Value;
        // Only server-owned oracle configuration can confer independent authority. A generated test proposal cannot set this flag.
        oracleId ??=config["Sandbox:DefaultOracleId"];
        var oracle=config.GetSection("Sandbox:Oracles").Get<IndependentTestOracle[]>()?.SingleOrDefault(o=>o.Id==oracleId);
        var independent=oracle is not null && !string.IsNullOrWhiteSpace(oracle.Version) && oracle.ProtectedPaths.Count>0
            && oracle.ProtectedPaths.All(p=>files.ContainsKey(p) && patched.TryGetValue(p,out var after) && after==files[p])
            && SandboxRequest.HashFiles(oracle.ProtectedPaths.Distinct(StringComparer.Ordinal).ToDictionary(p=>p,p=>files[p]))==oracle.ContentHash;
        var targeted=oracle?.TargetedPreset ?? config["Sandbox:DefaultPreset"] ?? "dotnet-tests";
        var regression=oracle?.RegressionPreset ?? targeted;
        async Task<SandboxResult> Execute(string phase,IReadOnlyDictionary<string,string> snapshot,string preset)
        {
            policies.Revalidate(user,policy);var observed=await source.ObserveRequestHeadAsync(user,policy,number,ct);
            if(observed!=policy.Scope.HeadSha)throw new SandboxSnapshotChangedException(observed);
            var runner=new AuthorizedBuildTestRunner(user,policy,proposal,phase,snapshot,repairs,policies,executions,remote);
            var result=await runner.SubmitAsync(new(run,policy.Scope,artifact.Proposal.Patch!,preset,120,512,65536),ct);
            return executions.Read(user,policy,run,result.ExecutionId).Result!;
        }
        SandboxResult original,changed,regressions;
        try{original=await Execute("Original",files,targeted);changed=await Execute("Patched",patched,targeted);regressions=await Execute("Regression",patched,regression);}
        catch(SandboxSnapshotChangedException drift)
        {
            if(drift.Head is not null)repairs.RecordApplicationValidation(user,policy,run,proposal,RepairStage.Stale,"HeadChangedDuringValidation",drift.Head,artifact.Proposal.Files.ToDictionary(f=>f.Path,f=>f.PreimageHash));
            return new(drift.Head is null?RepairStage.InfrastructureUnavailable:RepairStage.Stale,drift.Head is null?"HeadUnavailable":"HeadChangedDuringValidation",null,null,null,false);
        }
        var assessment=PatchExecutionJudgment.Assess(original,changed,regressions,independent);
        policies.Revalidate(user,policy);var finalHead=await source.ObserveRequestHeadAsync(user,policy,number,ct);
        if(finalHead!=policy.Scope.HeadSha)assessment=assessment with{Stage=RepairStage.Stale,Reason="HeadChangedDuringValidation"};
        repairs.RecordExecutionValidation(user,policy,run,proposal,assessment,executions);return assessment;
    }
}

internal sealed class SandboxSnapshotChangedException(string? head):Exception("Snapshot changed.")
{public string? Head {get;}=head;}
