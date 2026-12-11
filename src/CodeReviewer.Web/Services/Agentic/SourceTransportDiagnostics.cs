using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class SourceTransportDiagnostics
{
    public static async Task RunAsync(IServiceProvider services,IConfiguration config,ReviewRun run,CancellationToken ct)
    {
        EngineeringKnowledgeSetup.LocalOwner(config);
        var connection=services.GetRequiredService<ConnectionCatalogStore>().Snapshot().Sources.Single(s=>s.Id==run.MergeRequest.ConnectionId && s.Enabled);
        if(connection.Provider!="GitLab") throw new NotSupportedException();
        using var client=services.GetRequiredService<IHttpClientFactory>().CreateClient(ServiceHttp.SourceControlClientName);
        client.BaseAddress=new Uri(connection.BaseUrl.TrimEnd('/')+"/");client.Timeout=TimeSpan.FromSeconds(12);
        Console.WriteLine(JsonSerializer.Serialize(new {Diagnostic="SourceTransport",BaseAddress=client.BaseAddress.GetLeftPart(UriPartial.Path),HasStoredCredential=!string.IsNullOrEmpty(connection.Token)}));
        var project=$"api/v4/projects/{Uri.EscapeDataString(run.MergeRequest.RepositoryId)}";
        foreach(var item in new[]{("UnauthenticatedUser","api/v4/user","none"),("InvalidCredential","api/v4/user","invalid"),("BearerUser","api/v4/user","bearer"),("AuthenticatedUser","api/v4/user","private"),("Version","api/v4/version","private"),("Project",project,"private"),("MergeRequest",$"{project}/merge_requests/{run.MergeRequest.Number}","private")})
        {
            if(config["SourceTransportProbe"] is { } selected && selected!=item.Item1) continue;
            using var request=new HttpRequestMessage(HttpMethod.Get,item.Item2);
            if(item.Item3=="private") request.Headers.Add("PRIVATE-TOKEN",connection.Token);
            if(item.Item3=="invalid") request.Headers.Add("PRIVATE-TOKEN","invalid-diagnostic-credential");
            if(item.Item3=="bearer") request.Headers.Authorization=new("Bearer",connection.Token);
            try
            {
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
                Console.WriteLine(JsonSerializer.Serialize(new {Probe=item.Item1,HttpStatus=(int)response.StatusCode,ContentType=response.Content.Headers.ContentType?.MediaType,Redirect=response.Headers.Location is not null,
                    RequestId=SourceControlHttpException.ReadRequestId(response),AtUtc=DateTimeOffset.UtcNow}));
            }
            catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException)
            {ct.ThrowIfCancellationRequested();Console.WriteLine(JsonSerializer.Serialize(new {Probe=item.Item1,Error=ex.GetType().Name}));}
        }
    }
}
