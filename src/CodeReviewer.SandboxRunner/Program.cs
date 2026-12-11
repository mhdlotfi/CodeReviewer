using System.Security.Cryptography;
using System.Text;
using CodeReviewer.Runner.Contracts;
using CodeReviewer.SandboxRunner;

var builder=WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Runner:Urls"] ?? "http://127.0.0.1:5197");
builder.WebHost.ConfigureKestrel(options=>options.Limits.MaxRequestBodySize=12*1024*1024);
var token=builder.Configuration["Runner:Token"];
if(string.IsNullOrWhiteSpace(token) || token.Length<32)throw new InvalidOperationException("Runner:Token with at least 32 characters is required.");
var presets=builder.Configuration.GetSection("Runner:Presets").Get<SandboxPreset[]>() ?? [new("dotnet-tests","Review.slnx")];
foreach(var preset in presets)preset.Validate();
builder.Services.AddSingleton(new DockerSandboxExecutor(builder.Configuration["Runner:Image"] ?? "mcr.microsoft.com/dotnet/sdk:10.0",presets));
var app=builder.Build();
app.Use(async(context,next)=>
{
    var supplied=context.Request.Headers.Authorization.ToString();
    if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),SHA256.HashData(Encoding.UTF8.GetBytes("Bearer "+token))))
    {context.Response.StatusCode=401;return;}
    await next(context);
});
app.MapGet("/capabilities",(DockerSandboxExecutor runner,CancellationToken ct)=>runner.CapabilitiesAsync(ct));
app.MapPost("/execute",async(SandboxRequest request,DockerSandboxExecutor runner,CancellationToken ct)=>
{
    try{return Results.Ok(await runner.ExecuteAsync(request,ct));}
    catch(ArgumentException){return Results.BadRequest(new{Reason="InvalidSandboxRequest"});}
});
app.Run();
