using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace CodeReviewer.Web.Services.Agentic;

// This envelope is made by the authenticated host at enqueue, never by a model.
public sealed class ReviewActor(IDataProtectionProvider protection)
{
    private sealed record Snapshot(string AuthenticationType,string NameType,string RoleType,ClaimValue[] Claims);
    private sealed record ClaimValue(string Type,string Value);
    private IDataProtector Protector(Guid run)=>protection.CreateProtector("CodeReviewer.ReviewActor.v1",run.ToString("N"));
    public string Freeze(Guid run,ClaimsPrincipal user)
    {
        RepositoryAccessStore.Actor(user);
        var identity=user.Identities.First(i=>i.IsAuthenticated);
        var allowed=new[]{ClaimTypes.PrimarySid,ClaimTypes.NameIdentifier,identity.NameClaimType,identity.RoleClaimType};
        var claims=identity.Claims.Where(c=>allowed.Contains(c.Type)).Take(64).Select(c=>new ClaimValue(c.Type,c.Value)).ToArray();
        if(claims.Any(c=>c.Value.Length>300))throw new UnauthorizedAccessException("هویت صف معتبر نیست.");
        return Protector(run).Protect(JsonSerializer.Serialize(new Snapshot(identity.AuthenticationType!,identity.NameClaimType,identity.RoleClaimType,claims)));
    }
    public ClaimsPrincipal Read(Guid run,string value)
    {
        var snapshot=JsonSerializer.Deserialize<Snapshot>(Protector(run).Unprotect(value)) ?? throw new UnauthorizedAccessException();
        var user=new ClaimsPrincipal(new ClaimsIdentity(snapshot.Claims.Select(c=>new Claim(c.Type,c.Value)),snapshot.AuthenticationType,snapshot.NameType,snapshot.RoleType));
        RepositoryAccessStore.Actor(user);return user;
    }
}

public static class ReviewActorContext
{
    private static readonly AsyncLocal<ClaimsPrincipal?> current=new();
    public static ClaimsPrincipal? Current=>current.Value;
    public static IDisposable Push(ClaimsPrincipal user){var previous=current.Value;current.Value=user;return new Scope(previous);}
    private sealed class Scope(ClaimsPrincipal? previous):IDisposable{public void Dispose()=>current.Value=previous;}
}
