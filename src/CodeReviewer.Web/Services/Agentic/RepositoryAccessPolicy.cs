using System.Security.Claims;
using System.Collections.Frozen;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class RepositoryAccessStore(IConfiguration config)
{
    private SqlConnection Open() {var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    public static string Actor(ClaimsPrincipal user)
    {
        if(user.Identity?.IsAuthenticated!=true) throw new UnauthorizedAccessException("هویت معتبر لازم است.");
        var name=user.FindFirst(ClaimTypes.PrimarySid)?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? user.Identity.Name;
        if(string.IsNullOrWhiteSpace(name)) throw new UnauthorizedAccessException("شناسهٔ هویت لازم است.");
        var actor=user.Identity.AuthenticationType+":"+name;
        if(!ContractGuard.Text(actor,300)) throw new UnauthorizedAccessException("شناسهٔ هویت معتبر نیست.");
        return actor;
    }
    private static void Scope(Guid connection,string repository)
    {ContractGuard.Id(connection);ContractGuard.Require(ContractGuard.Text(repository,200),"محدودهٔ مخزن معتبر نیست.");}
    public void SetGrant(ClaimsPrincipal administrator,Guid connection,string repository,string actor,bool granted)
    {
        var admin=Actor(administrator); if(!administrator.IsInRole("Admin")) throw new UnauthorizedAccessException("مجوز مدیر لازم است.");
        Scope(connection,repository);ContractGuard.Require(ContractGuard.Text(actor,300),"شناسهٔ هویت معتبر نیست.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        q.CommandText="""
            DELETE FROM dbo.RepositoryAccessGrants WITH(UPDLOCK,HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo AND Actor=@actor;
            IF @granted=1 INSERT dbo.RepositoryAccessGrants(ConnectionId,RepositoryId,Actor,GrantedBy,Revision)
                VALUES(@connection,@repo,@actor,@admin,NEWID());
            """;
        q.Parameters.AddWithValue("@connection",connection);q.Parameters.AddWithValue("@repo",repository);q.Parameters.AddWithValue("@actor",actor);
        q.Parameters.AddWithValue("@admin",admin);q.Parameters.AddWithValue("@granted",granted);q.ExecuteNonQuery();tx.Commit();
    }
    public Guid? Revision(ClaimsPrincipal user,Guid connection,string repository)
    {
        Scope(connection,repository);var actor=Actor(user);using var c=Open();using var q=c.CreateCommand();
        q.CommandText="SELECT Revision FROM dbo.RepositoryAccessGrants WHERE ConnectionId=@connection AND RepositoryId=@repo AND Actor=@actor";
        q.Parameters.AddWithValue("@connection",connection);q.Parameters.AddWithValue("@repo",repository);q.Parameters.AddWithValue("@actor",actor);
        return q.ExecuteScalar() is Guid revision ? revision : null;
    }
}

public sealed record RetrievalPolicy(bool Enabled,IReadOnlySet<EvidenceSourceKind> Sources,
    IReadOnlyList<string> ExcludedPrefixes,int MaxFiles,int MaxTokens);
public sealed record AuthorizedRetrievalPolicy(RepositoryScope Scope,string Actor,Guid GrantRevision,RetrievalPolicy Policy,string Hash,string SourceFingerprint)
{
    public bool AllowsPath(string path)=>Policy.Enabled && RepositoryContentSafety.AllowsPath(path)
        && !Policy.ExcludedPrefixes.Any(p=>path.StartsWith(p,StringComparison.OrdinalIgnoreCase));
}
public sealed class RepositoryPolicyResolver(RepositoryAccessStore access,ConnectionCatalogStore catalog)
{
    private static string PolicyHash(RepositoryScope scope,string actor,Guid revision,string sourceFingerprint,RetrievalPolicy policy)
        =>ReviewStepStore.Hash(System.Text.Json.JsonSerializer.Serialize(new {scope,Actor=actor,revision,sourceFingerprint,
            policy.Enabled,ContentSafetyVersion=RepositoryContentSafety.Version,Sources=policy.Sources.Order().ToArray(),policy.ExcludedPrefixes,policy.MaxFiles,policy.MaxTokens}));
    internal static string SourceFingerprint(SourceConnection connection)
    {
        if(!Uri.TryCreate(connection.BaseUrl.TrimEnd('/')+"/",UriKind.Absolute,out var uri) || uri.Scheme!="https"
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new UnauthorizedAccessException("نشانی امن سورس کنترل لازم است.");
        return ReviewStepStore.Hash(connection.Provider+":"+uri.AbsoluteUri+":"+connection.CredentialRevision);
    }
    public AuthorizedRetrievalPolicy Resolve(ClaimsPrincipal user,RepositoryScope scope,RetrievalPolicy organization,
        RetrievalPolicy? repository=null,RetrievalPolicy? profile=null)
    {
        scope.Validate();
        var connection=catalog.Snapshot().Sources.SingleOrDefault(c=>c.Enabled && c.Id==scope.ConnectionId)
            ?? throw new UnauthorizedAccessException("اتصال فعال و مجاز لازم است.");
        var sourceFingerprint=SourceFingerprint(connection);
        var revision=access.Revision(user,scope.ConnectionId,scope.RepositoryId) ?? throw new UnauthorizedAccessException("دسترسی به مخزن اعطا نشده است.");
        var policy=Combine(organization,repository,profile);
        var hash=PolicyHash(scope,RepositoryAccessStore.Actor(user),revision,sourceFingerprint,policy);
        return new(scope,RepositoryAccessStore.Actor(user),revision,policy,hash,sourceFingerprint);
    }
    public static RetrievalPolicy Combine(RetrievalPolicy organization,RetrievalPolicy? repository=null,RetrievalPolicy? profile=null)
    {
        ArgumentNullException.ThrowIfNull(organization);
        var layers=new[]{organization,repository,profile}.OfType<RetrievalPolicy>().ToArray();
        foreach(var layer in layers)
            if(layer.MaxFiles is <1 or >1000 || layer.MaxTokens is <1 or >120000 || layer.Sources is null
                || layer.Sources.Any(s=>!Enum.IsDefined(s)) || layer.ExcludedPrefixes is null
                || layer.ExcludedPrefixes.Any(p=>string.IsNullOrEmpty(p) || !ContractGuard.Path(p.EndsWith('/') ? p[..^1] : p)))
                throw new ArgumentException("سیاست بازیابی معتبر نیست.");
        var sources=organization.Sources.ToHashSet();foreach(var layer in layers.Skip(1)) sources.IntersectWith(layer.Sources);
        return new RetrievalPolicy(layers.All(l=>l.Enabled) && sources.Count>0,sources.ToFrozenSet(),
            Array.AsReadOnly(layers.SelectMany(l=>l.ExcludedPrefixes).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray()),
            layers.Min(l=>l.MaxFiles),layers.Min(l=>l.MaxTokens));
    }
    public void Revalidate(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        var connection=catalog.Snapshot().Sources.SingleOrDefault(c=>c.Enabled && c.Id==policy.Scope.ConnectionId);
        if(policy.Hash!=PolicyHash(policy.Scope,policy.Actor,policy.GrantRevision,policy.SourceFingerprint,policy.Policy)
            || RepositoryAccessStore.Actor(user)!=policy.Actor || connection is null || SourceFingerprint(connection)!=policy.SourceFingerprint
            || access.Revision(user,policy.Scope.ConnectionId,policy.Scope.RepositoryId)!=policy.GrantRevision)
            throw new UnauthorizedAccessException("مجوز بازیابی تغییر کرده است.");
    }
}
