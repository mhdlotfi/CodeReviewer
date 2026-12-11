using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodeReviewer.Web.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodeReviewer.Web.Tests;

public class LocalDevelopmentAuthenticationTests
{
    private sealed class Operator:ILocalDevelopmentOperator
    {
        public string Sid="test-operator";
        public ClaimsPrincipal Read()=>new(new ClaimsIdentity([new Claim(ClaimTypes.PrimarySid,Sid)],"LocalDbOwner"));
    }
    [Fact]
    public void ProductionRejectsLocalLoginAndTheFeatureIsOptIn()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production"});
        Assert.False(LocalDevelopmentAuthentication.Add(builder.Services,builder.Configuration,builder.Environment));
        builder.Configuration["DevelopmentAuthentication:Enabled"]="true";
        Assert.Throws<InvalidOperationException>(()=>LocalDevelopmentAuthentication.Add(builder.Services,builder.Configuration,builder.Environment));
    }
    [Fact]
    public async Task LocalSessionRequiresCsrfKeepsExistingIdentityAndRejectsRemoteForwardedAndChangedOperator()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
        builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Configuration["DevelopmentAuthentication:Enabled"]="true";
        LocalDevelopmentAuthentication.Add(builder.Services,builder.Configuration,builder.Environment);
        var identity=new Operator();builder.Services.AddSingleton<ILocalDevelopmentOperator>(identity);
        builder.Services.AddAuthorization();builder.Services.AddAntiforgery();
        await using var app=builder.Build();
        app.Use(async (http,next)=>{if(http.Request.Headers.ContainsKey("Test-Remote"))http.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2.1");await next();});
        app.UseAuthentication();app.UseAuthorization();app.UseAntiforgery();LocalDevelopmentAuthentication.Map(app);
        app.MapGet("/api/who",(Microsoft.AspNetCore.Http.HttpContext http)=>new{Actor=CodeReviewer.Web.Services.Agentic.RepositoryAccessStore.Actor(http.User),Admin=http.User.IsInRole("Admin")}).RequireAuthorization();
        await app.StartAsync();
        try
        {
            using var client=new HttpClient(new HttpClientHandler{CookieContainer=new(),AllowAutoRedirect=false})
                {BaseAddress=new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single())};
            Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/who")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,(await client.PostAsync("/account/development-login",new FormUrlEncodedContent([]))).StatusCode);
            var html=await client.GetStringAsync("/account/development-login");
            Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/who")).StatusCode);
            var token=Regex.Match(html,"name=\"([^\"]+)\" value=\"([^\"]+)\"");Assert.True(token.Success);
            var form=new Dictionary<string,string>{{WebUtility.HtmlDecode(token.Groups[1].Value),WebUtility.HtmlDecode(token.Groups[2].Value)}};
            client.DefaultRequestHeaders.Add("Test-Remote","true");
            Assert.Equal(HttpStatusCode.Forbidden,(await client.PostAsync("/account/development-login",new FormUrlEncodedContent(form))).StatusCode);
            client.DefaultRequestHeaders.Remove("Test-Remote");client.DefaultRequestHeaders.Add("X-Forwarded-For","127.0.0.1");
            Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync("/account/development-login")).StatusCode);
            client.DefaultRequestHeaders.Remove("X-Forwarded-For");client.DefaultRequestHeaders.Host="attacker.invalid";
            Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync("/account/development-login")).StatusCode);
            client.DefaultRequestHeaders.Host=null;
            var login=await client.PostAsync("/account/development-login?returnUrl=https://attacker.invalid",new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.Redirect,login.StatusCode);Assert.Equal("/requests",login.Headers.Location?.OriginalString);
            Assert.Contains(login.Headers.GetValues("Set-Cookie"),h=>h.StartsWith("CodeReviewer.Development=") && h.Contains("httponly",StringComparison.OrdinalIgnoreCase) && h.Contains("samesite=strict",StringComparison.OrdinalIgnoreCase));
            var who=await client.GetFromJsonAsync<JsonElement>("/api/who");Assert.Equal("LocalDbOwner:test-operator",who.GetProperty("actor").GetString());Assert.False(who.GetProperty("admin").GetBoolean());
            client.DefaultRequestHeaders.Add("Test-Remote","true");
            Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/who")).StatusCode);
            client.DefaultRequestHeaders.Remove("Test-Remote");identity.Sid="different-operator";
            Assert.Equal(HttpStatusCode.Unauthorized,(await client.GetAsync("/api/who")).StatusCode);
        }
        finally{await app.StopAsync();}
    }
}
