using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace CodeReviewer.Web.Tests;

public class AgenticStartHttpTests
{
    private sealed class Source:ISourceControlProvider
    {
        public string Kind=>"GitLab";
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>Task.FromResult<IReadOnlyList<MergeRequestItem>>([new(c.Id,repo,1,"synthetic",new string('a',40),"https://example.invalid","fixture")]);
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    [SqlServerFact]
    public async Task RegisteredConnectionStartsAgenticOverHttpWithNoModelSizingFieldsAndRequiresCsrfAndGrant()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var catalog=new ConnectionCatalogStore(f.Sql.Protection,f.Sql.Configuration,f.Db);
        var model=new AiConnection{Name="synthetic",Endpoint="https://model.invalid",Model="synthetic",ApiKey="fixture"};catalog.Upsert(model);
        var profile=new ReviewProfile{EngineMode=ReviewEngineMode.Agentic};f.Db.SaveProfile(profile);
        var queue=new ReviewJobQueue(f.Sql.Configuration,f.Db,catalog,new(f.Sql.Protection));
        var start=new ReviewStartService(catalog,f.Db,new(catalog,[new Source()],f.Db),queue,f.Access);
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthorization();builder.Services.AddAntiforgery();builder.Services.AddSingleton(start);
        await using var app=builder.Build();app.Use(async (http,next)=>{http.User=f.User;await next();});app.UseAuthorization();app.UseAntiforgery();app.MapReviewStart();
        await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{CookieContainer=new(),AllowAutoRedirect=false}){BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            var signIn=await client.GetAsync("/account/windows-login?returnUrl=https://example.invalid");
            Assert.Equal(HttpStatusCode.Redirect,signIn.StatusCode);
            Assert.Equal("/requests",signIn.Headers.Location?.OriginalString);
            var input=new ReviewStartRequest(f.Policy.Scope.ConnectionId,"repo",1,model.Id,profile.Id);
            var bad=await client.PostAsJsonAsync("/api/reviews",input);Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
            var token=await client.GetFromJsonAsync<JsonElement>("/api/reviews/start-token");client.DefaultRequestHeaders.Add("RequestVerificationToken",token.GetProperty("requestToken").GetString());
            var result=await client.PostAsJsonAsync("/api/reviews",input);Assert.Equal(HttpStatusCode.Accepted,result.StatusCode);
            var body=await result.Content.ReadFromJsonAsync<JsonElement>();var run=body.GetProperty("runId").GetGuid();
            Assert.Equal(ReviewEngineMode.Agentic,f.Db.History(id:run).Single().Profile!.EngineMode);
            Assert.NotNull(queue.Claim()!.ProtectedActor);
            f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,"repo",f.Policy.Actor,false);
            var forbidden=await client.PostAsJsonAsync("/api/reviews",input);Assert.Equal(HttpStatusCode.Forbidden,forbidden.StatusCode);
            Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewJobs"));
        }
        finally{await app.StopAsync();}
    }
}
