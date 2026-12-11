using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class BusinessRuleStore(IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies)
{
    private SqlConnection Open() {var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    private IDataProtector Protector(Guid connection,string repository,Guid id,int version)=>protection.CreateProtector("CodeReviewer.BusinessRules.v1",connection.ToString("N"),repository,id.ToString("N"),version.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static void Add(SqlCommand q,string name,object value)=>q.Parameters.AddWithValue(name,value);
    private void Authorize(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        policies.Revalidate(user,policy);
        if(!policy.Policy.Enabled || !policy.Policy.Sources.Contains(EvidenceSourceKind.BusinessRule)) throw new UnauthorizedAccessException("دانش بیزینس در سیاست مجاز نیست.");
    }
    private void Guard(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        Authorize(user,policy);ReviewLeaseContext.Guard(q);q.Parameters.Clear();
        Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@actor",policy.Actor);
        q.CommandText="SELECT Revision FROM dbo.RepositoryAccessGrants WITH(HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo AND Actor=@actor";
        if(q.ExecuteScalar() is not Guid revision || revision!=policy.GrantRevision) throw new UnauthorizedAccessException("مجوز دانش تغییر کرده است.");
        q.CommandText="SELECT Provider,Endpoint,CredentialRevision FROM dbo.Connections WITH(HOLDLOCK) WHERE Id=@connection AND Kind='Source' AND Enabled=1";
        using var reader=q.ExecuteReader();
        if(!reader.Read() || RepositoryPolicyResolver.SourceFingerprint(new() {Provider=reader.GetString(0),BaseUrl=reader.GetString(1),CredentialRevision=reader.GetString(2)})!=policy.SourceFingerprint)
            throw new UnauthorizedAccessException("اتصال دانش تغییر کرده است.");
    }
    public BusinessRuleVersion Save(ClaimsPrincipal owner,AuthorizedRetrievalPolicy policy,Guid ruleId,BusinessRuleDraft draft,bool approved,int expectedVersion)
    {
        Authorize(owner,policy);if(!owner.IsInRole("Admin")) throw new UnauthorizedAccessException("ثبت یا تأیید قاعده مجوز مالک لازم دارد.");
        ContractGuard.Id(ruleId);BusinessKnowledge.Validate(draft);if(expectedVersion<0) throw new ArgumentException("نسخهٔ پایه معتبر نیست.");
        draft=JsonSerializer.Deserialize<BusinessRuleDraft>(JsonSerializer.Serialize(draft))!;
        if(draft.Paths.Any(p=>!policy.AllowsPath(p.TrimEnd('/')+"/probe"))) throw new UnauthorizedAccessException("scope قاعده در سیاست مجاز نیست.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,owner,policy);
        q.Parameters.Clear();Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@id",ruleId);
        q.CommandText="SELECT COALESCE(MAX(Version),0) FROM dbo.BusinessRuleVersions WITH(UPDLOCK,HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo AND RuleId=@id";
        var previous=Convert.ToInt32(q.ExecuteScalar());if(previous!=expectedVersion) throw new InvalidOperationException("قاعده هم‌زمان تغییر کرده است؛ نسخهٔ جدید را بخوانید.");
        var version=new BusinessRuleVersion(ruleId,checked(previous+1),policy.Scope.ConnectionId,policy.Scope.RepositoryId,draft,
            approved?BusinessRuleAuthority.VerifiedRule:BusinessRuleAuthority.Hypothesis,RepositoryAccessStore.Actor(owner),DateTimeOffset.UtcNow,BusinessKnowledge.Hash(draft));
        q.CommandText="INSERT dbo.BusinessRuleVersions(ConnectionId,RepositoryId,RuleId,Version,ContentHash,ProtectedRule) VALUES(@connection,@repo,@id,@version,@hash,@protected)";
        Add(q,"@version",version.Version);Add(q,"@hash",version.ContentHash);Add(q,"@protected",Protector(version.ConnectionId,version.RepositoryId,ruleId,version.Version).Protect(JsonSerializer.Serialize(version)));q.ExecuteNonQuery();
        ReviewLeaseContext.Guard(q);tx.Commit();Authorize(owner,policy);return version;
    }
    public IReadOnlyList<BusinessRuleVersion> Read(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy);
        q.Parameters.Clear();Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT RuleId,Version,ContentHash,ProtectedRule FROM dbo.BusinessRuleVersions WHERE ConnectionId=@connection AND RepositoryId=@repo ORDER BY RuleId,Version";
        var rules=new List<BusinessRuleVersion>();using(var reader=q.ExecuteReader()) while(reader.Read())
        {
            var id=reader.GetGuid(0);var number=reader.GetInt32(1);
            var rule=JsonSerializer.Deserialize<BusinessRuleVersion>(Protector(policy.Scope.ConnectionId,policy.Scope.RepositoryId,id,number).Unprotect(reader.GetString(3)))!;
            BusinessKnowledge.Validate(rule.Rule);
            if(rule.Rule.Paths.Any(p=>!policy.AllowsPath(p.TrimEnd('/')+"/probe"))) continue;
            if(rule.RuleId!=id || rule.Version!=number || rule.ConnectionId!=policy.Scope.ConnectionId || rule.RepositoryId!=policy.Scope.RepositoryId
                || rule.ContentHash!=reader.GetString(2) || rule.ContentHash!=BusinessKnowledge.Hash(rule.Rule) || !Enum.IsDefined(rule.Authority))
                throw new InvalidOperationException("منشأ قاعده ناسازگار است.");
            rules.Add(rule);
        }
        ReviewLeaseContext.Guard(q);tx.Commit();Authorize(user,policy);return rules;
    }
    public IReadOnlyList<BusinessRuleVersion> Import(ClaimsPrincipal owner,AuthorizedRetrievalPolicy policy,ProjectContext context,ReviewProfile profile)
    {
        Authorize(owner,policy);if(!owner.IsInRole("Admin")) throw new UnauthorizedAccessException("ورود قواعد مجوز مالک لازم دارد.");
        var current=Read(owner,policy).GroupBy(r=>r.RuleId).ToDictionary(g=>g.Key,g=>g.OrderByDescending(r=>r.Version).First());
        var imported=new List<BusinessRuleVersion>();
        foreach(var draft in BusinessKnowledge.Import(context,profile))
        {
            var id=BusinessKnowledge.ImportedId(policy.Scope,draft.SourceReference);current.TryGetValue(id,out var previous);
            imported.Add(previous?.ContentHash==BusinessKnowledge.Hash(draft)?previous:Save(owner,policy,id,draft,false,previous?.Version ?? 0));
        }
        Authorize(owner,policy);return imported;
    }
}
