using System.Security.Claims;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.AspNetCore.Antiforgery;

namespace CodeReviewer.Web.Services;

public sealed record ReviewStartRequest(Guid ConnectionId,string RepositoryId,int Number,Guid? ModelId=null,Guid? ProfileId=null,
    bool PublishToMergeRequest=false,int? ModelRetryCount=null,string? ExpectedSha=null);

public sealed class ReviewStartService(ConnectionCatalogStore catalog,SqlDataStore database,SourceControlService source,ReviewJobQueue queue,RepositoryAccessStore access,RepositoryReviewDefaults? defaults=null)
{
    public async Task<Guid> StartAsync(ClaimsPrincipal user,ReviewStartRequest input,CancellationToken ct)
    {
        ContractGuard.Id(input.ConnectionId);ContractGuard.Require(ContractGuard.Text(input.RepositoryId,200) && input.Number>0,"درخواست معتبر نیست.");
        var profile=input.ProfileId is {} id?database.Profiles().Single(p=>p.Id==id):database.Profiles().First();
        var mode=input.ProfileId.HasValue?profile.EngineMode:defaults?.Resolve(input.ConnectionId,input.RepositoryId) ?? profile.EngineMode;
        if(mode==ReviewEngineMode.Agentic && access.Revision(user,input.ConnectionId,input.RepositoryId) is null)
            throw new UnauthorizedAccessException("دسترسی معتبر به مخزن لازم است.");
        var model=input.ModelId ?? profile.ModelId ?? catalog.Snapshot().DefaultModelId ?? throw new ArgumentException("مدل فعال را انتخاب کنید.");
        var request=(await source.GetOpenRequestsAsync(input.ConnectionId,input.RepositoryId,ct)).SingleOrDefault(r=>r.Number==input.Number)
            ?? throw new ArgumentException("درخواست باز پیدا نشد.");
        if(input.ExpectedSha is not null && request.Sha!=input.ExpectedSha)throw new ArgumentException("نسخهٔ درخواست تغییر کرده است؛ فهرست را تازه کنید.");
        ct.ThrowIfCancellationRequested();return queue.Enqueue(request,model,profile.Id,input.PublishToMergeRequest,input.ModelRetryCount,user,mode);
    }
}

public static class ReviewStartEndpoints
{
    public static void MapReviewStart(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/account/windows-login",()=>Results.LocalRedirect("/requests")).RequireAuthorization();
        endpoints.MapGet("/api/reviews/start-token",(HttpContext http,IAntiforgery antiforgery)=>
        {http.Response.Headers.CacheControl="no-store";return Results.Ok(new{RequestToken=antiforgery.GetAndStoreTokens(http).RequestToken});}).RequireAuthorization();
        endpoints.MapPost("/api/reviews",async (HttpContext http,ReviewStartRequest input,IAntiforgery antiforgery,ReviewStartService start)=>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
                var run=await start.StartAsync(http.User,input,http.RequestAborted);return Results.Accepted($"/reviews/{run}/log",new{RunId=run});
            }
            catch(AntiforgeryValidationException){return Results.BadRequest(new{Code="InvalidAntiforgeryToken"});}
            catch(UnauthorizedAccessException){return Results.StatusCode(StatusCodes.Status403Forbidden);}
            catch(ArgumentException){return Results.BadRequest(new{Code="InvalidReviewSelection"});}
        }).RequireAuthorization();
    }
}
