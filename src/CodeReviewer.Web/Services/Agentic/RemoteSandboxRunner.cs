using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Runner.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class RemoteSandboxClient(IHttpClientFactory clients,IConfiguration config)
{
    public async Task<SandboxResult> ExecuteAsync(SandboxRequest request,Action authorize,CancellationToken ct)
    {
        request.Validate();authorize();
        var endpoint=config["Sandbox:Endpoint"];var token=config["Sandbox:Token"];
        SandboxResult Unavailable(string reason)=>new(request.ExecutionId,request.RunId,request.SnapshotSha,request.SnapshotHash,request.PatchHash,request.PresetId,
            SandboxState.InfrastructureUnavailable,[],"",false,"",0,reason);
        if(!Uri.TryCreate(endpoint,UriKind.Absolute,out var uri) || uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback)
            || uri.UserInfo.Length>0 || uri.Query.Length>0 || uri.Fragment.Length>0 || string.IsNullOrWhiteSpace(token) || token.Length<32)return Unavailable("RunnerNotConfigured");
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(ct);cancellation.CancelAfter(TimeSpan.FromSeconds(request.Limits.TimeoutSeconds+30));
        using var client=clients.CreateClient("SandboxRunner");client.Timeout=Timeout.InfiniteTimeSpan;
        using var message=new HttpRequestMessage(HttpMethod.Post,new Uri(uri.AbsoluteUri.TrimEnd('/')+"/execute"));
        message.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);message.Content=JsonContent.Create(request);
        Task<HttpResponseMessage>? pending=null;
        try
        {
            pending=client.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,cancellation.Token);
            while(!pending.IsCompleted){await Task.WhenAny(pending,Task.Delay(1000,ct));ct.ThrowIfCancellationRequested();authorize();}
            using var response=await pending;authorize();
            if(!response.IsSuccessStatusCode)return Unavailable("RunnerRejectedRequest");
            if(response.Content.Headers.ContentLength>2*1024*1024)return Unavailable("RunnerResponseTooLarge");
            using var stream=await response.Content.ReadAsStreamAsync(cancellation.Token);using var buffer=new MemoryStream();var chunk=new byte[8192];int read;
            while((read=await stream.ReadAsync(chunk,cancellation.Token))>0){if(buffer.Length+read>2*1024*1024)return Unavailable("RunnerResponseTooLarge");buffer.Write(chunk,0,read);authorize();}
            var result=JsonSerializer.Deserialize<SandboxResult>(buffer.ToArray(),new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if(result is null || result.ExecutionId!=request.ExecutionId || result.RunId!=request.RunId || result.SnapshotSha!=request.SnapshotSha
                || result.SnapshotHash!=request.SnapshotHash || result.PatchHash!=request.PatchHash || result.PresetId!=request.PresetId || !Enum.IsDefined(result.State)
                || result.RedactedOutput is null || !SafeDiagnostics(result.RedactedOutput) || result.RedactedOutput.Length>request.Limits.MaxOutputBytes
                || result.Stages is null || result.Stages.Count>3 || result.Stages.Any(s=>s.Name is not("restore" or "build" or "test"))
                || result.State==SandboxState.Passed && (!SandboxRequest.IsHash(result.EnvironmentHash) || result.Stages.Count!=3 || result.Stages.Select(s=>s.Name).Distinct().Count()!=3 || result.Stages.Any(s=>!s.Executed || s.ExitCode!=0)))
                return Unavailable("RunnerResultMismatch");
            authorize();return result;
        }
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){return Unavailable("RunnerTimeout");}
        catch(Exception ex)when(ex is HttpRequestException or JsonException or IOException){return Unavailable("RunnerUnavailable");}
        finally
        {
            cancellation.Cancel();if(pending is not null && !pending.IsCompleted)_=pending.ContinueWith(t=>{if(t.Status==TaskStatus.RanToCompletion)t.Result.Dispose();else _=t.Exception;},TaskScheduler.Default);
        }
    }
    public static bool SafeDiagnostics(string text)=>System.Text.RegularExpressions.Regex.IsMatch(text,@"\A(?:(?:restore|build|test): exit=-?[0-9]+(?:; [A-Z]{2,8}[0-9]{3,6}(?:,[A-Z]{2,8}[0-9]{3,6})*)?\n?)*\z",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.NonBacktracking);
}

public sealed record StoredBuildExecution(Guid Id,Guid RunId,Guid ProposalId,string Phase,string SnapshotSha,string SnapshotHash,string PatchHash,string PresetId,string State,SandboxResult? Result);

public sealed class BuildExecutionStore(IConfiguration config,IDataProtectionProvider protection,RepairArtifactStore repairs)
{
    private SqlConnection Open(){var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    private static void Add(SqlCommand q,string name,object? value)=>q.Parameters.AddWithValue(name,value ?? DBNull.Value);
    private IDataProtector Protector(Guid run,Guid id)=>protection.CreateProtector("CodeReviewer.BuildExecution.v1",run.ToString("N"),id.ToString("N"));
    public StoredBuildExecution Start(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid proposal,string phase,SandboxRequest request)
    {
        request.Validate();if(phase is not("Original" or "Patched" or "Regression"))throw new ArgumentException("مرحلهٔ runner معتبر نیست.");
        var artifact=repairs.Read(user,policy,request.RunId,proposal);
        if(request.SnapshotSha!=artifact.Proposal.Scope.HeadSha || request.PatchHash!=artifact.Proposal.Patch?.ContentHash || request.Files.Keys.Any(p=>!policy.AllowsPath(p)))throw new UnauthorizedAccessException("snapshot runner مجاز نیست.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;repairs.Guard(q,user,policy,request.RunId,true);
        Add(q,"@proposal",proposal);Add(q,"@phase",phase);
        q.CommandText="SELECT Id,SnapshotHash,PatchHash,PresetId FROM dbo.BuildExecutions WITH(UPDLOCK,HOLDLOCK) WHERE ProposalId=@proposal AND Phase=@phase";
        Guid? existing=null;using(var r=q.ExecuteReader())if(r.Read())
        {if(r.GetString(1)!=request.SnapshotHash || r.GetString(2)!=request.PatchHash || r.GetString(3)!=request.PresetId)throw new InvalidOperationException("اجرای runner تغییرناپذیر است.");existing=r.GetGuid(0);}
        if(existing is not null){tx.Commit();return Read(user,policy,request.RunId,existing.Value);}
        q.Parameters.Clear();Add(q,"@id",request.ExecutionId);Add(q,"@run",request.RunId);Add(q,"@proposal",proposal);Add(q,"@sha",request.SnapshotSha);
        Add(q,"@snapshot",request.SnapshotHash);Add(q,"@patch",request.PatchHash);Add(q,"@preset",request.PresetId);Add(q,"@phase",phase);
        q.CommandText="INSERT dbo.BuildExecutions(Id,RunId,ProposalId,SnapshotSha,SnapshotHash,PatchHash,PresetId,Phase,State) VALUES(@id,@run,@proposal,@sha,@snapshot,@patch,@preset,@phase,'Running')";q.ExecuteNonQuery();tx.Commit();
        return new(request.ExecutionId,request.RunId,proposal,phase,request.SnapshotSha,request.SnapshotHash,request.PatchHash,request.PresetId,"Running",null);
    }
    public StoredBuildExecution Read(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;repairs.Guard(q,user,policy,run,false);Add(q,"@run",run);Add(q,"@id",id);
        q.CommandText="SELECT ProposalId,Phase,SnapshotSha,SnapshotHash,PatchHash,PresetId,State,ProtectedResult,ResultHash FROM dbo.BuildExecutions WHERE RunId=@run AND Id=@id";
        StoredBuildExecution result;
        using(var r=q.ExecuteReader())
        {
            if(!r.Read())throw new UnauthorizedAccessException("اجرای runner موجود نیست.");
            SandboxResult? output=null;
            if(!r.IsDBNull(7))
            {
                var json=Protector(run,id).Unprotect(r.GetString(7));if(ReviewStepStore.Hash(json)!=r.GetString(8))throw new InvalidOperationException("نتیجهٔ runner ناسازگار است.");
                output=JsonSerializer.Deserialize<SandboxResult>(json)!;
                if(output.ExecutionId!=id || output.RunId!=run || output.SnapshotSha!=r.GetString(2) || output.SnapshotHash!=r.GetString(3) || output.PatchHash!=r.GetString(4)
                    || output.PresetId!=r.GetString(5) || output.State.ToString()!=r.GetString(6))throw new InvalidOperationException("منشأ runner ناسازگار است.");
            }
            result=new(id,run,r.GetGuid(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6),output);
        }
        q.Parameters.Clear();repairs.Guard(q,user,policy,run,false);tx.Commit();repairs.Read(user,policy,run,result.ProposalId);return result;
    }
    public void Finish(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,SandboxResult result)
    {
        var previous=Read(user,policy,result.RunId,result.ExecutionId);
        if(previous.Result is not null){if(JsonSerializer.Serialize(previous.Result)!=JsonSerializer.Serialize(result))throw new InvalidOperationException("نتیجهٔ runner تغییرناپذیر است.");return;}
        if(previous.SnapshotHash!=result.SnapshotHash || previous.PatchHash!=result.PatchHash || previous.SnapshotSha!=result.SnapshotSha || previous.PresetId!=result.PresetId
            || !RemoteSandboxClient.SafeDiagnostics(result.RedactedOutput))throw new ArgumentException("نتیجهٔ runner معتبر نیست.");
        var json=JsonSerializer.Serialize(result);
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;repairs.Guard(q,user,policy,result.RunId,true);
        Add(q,"@run",result.RunId);Add(q,"@id",result.ExecutionId);Add(q,"@state",result.State.ToString());Add(q,"@hash",ReviewStepStore.Hash(json));Add(q,"@protected",Protector(result.RunId,result.ExecutionId).Protect(json));
        q.CommandText="UPDATE dbo.BuildExecutions SET State=@state,ProtectedResult=@protected,ResultHash=@hash,FinishedUtc=SYSUTCDATETIME() WHERE Id=@id AND RunId=@run AND State='Running'";
        if(q.ExecuteNonQuery()!=1)throw new InvalidOperationException("نتیجهٔ هم‌زمان runner تغییر کرده است.");tx.Commit();
    }
}
