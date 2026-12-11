using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public interface IDevelopmentDatasetReader
{IReadOnlyList<DevelopmentEvaluationItem> Development(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid dataset);}

public sealed class EvaluationDatasetStore(IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies):IDevelopmentDatasetReader
{
    internal long DailyTuningCeiling=>Math.Max(1,config.GetValue<long?>("Tuning:DailyModelTokenCeiling") ?? 1200000);
    internal SqlConnection Open(){var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    internal static void Add(SqlCommand q,string name,object? value)=>q.Parameters.AddWithValue(name,value ?? DBNull.Value);
    internal IDataProtector Protector(Guid dataset,Guid id,string kind)=>protection.CreateProtector("CodeReviewer.Evaluation.v1",dataset.ToString("N"),id.ToString("N"),kind);
    internal void Guard(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,bool write)
    {
        policies.Revalidate(user,policy);
        if(!policy.Policy.Enabled || write && !user.IsInRole("Admin") && !user.IsInRole("Reviewer"))throw new UnauthorizedAccessException("مجوز ارزیابی لازم است.");
        ReviewLeaseContext.Guard(q);q.Parameters.Clear();Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@actor",policy.Actor);Add(q,"@revision",policy.GrantRevision);
        q.CommandText="SELECT COUNT(*) FROM dbo.RepositoryAccessGrants WITH(HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo AND Actor COLLATE Latin1_General_100_BIN2=@actor AND Revision=@revision";
        if(Convert.ToInt32(q.ExecuteScalar())!=1)throw new UnauthorizedAccessException("مجوز Dataset تغییر کرده است.");q.Parameters.Clear();
    }
    private static string DefinitionHash(IEnumerable<EvaluationDatasetItem> items)=>ReviewStepStore.Hash(JsonSerializer.Serialize(items.OrderBy(i=>i.Id).Select(i=>new{i.Id,i.Split,i.Input.InputHash,LabelsHash=ReviewStepStore.Hash(JsonSerializer.Serialize(i.Labels)),i.SourceRunId})));
    public EvaluationDatasetManifest Create(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,int version,IReadOnlyList<EvaluationDatasetItem> items)
    {
        ContractGuard.Id(id);ContractGuard.Require(version>0 && items.Count is >0 and <=200 && items.Select(i=>i.Id).Distinct().Count()==items.Count,"Dataset معتبر نیست.");
        foreach(var item in items)
        {
            item.Validate();if(item.Input.Scope.ConnectionId!=policy.Scope.ConnectionId || item.Input.Scope.RepositoryId!=policy.Scope.RepositoryId || item.Input.Files.Keys.Any(p=>!policy.AllowsPath(p)))throw new UnauthorizedAccessException("Dataset خارج از مخزن مجاز است.");
        }
        ContractGuard.Require(System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(items))<=8*1024*1024,"Dataset از سقف بیشتر است.");
        var hash=DefinitionHash(items);
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,true);
        Add(q,"@id",id);q.CommandText="SELECT COUNT(*) FROM dbo.EvaluationDatasets WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id";
        if(Convert.ToInt32(q.ExecuteScalar())!=0)throw new InvalidOperationException("نسخهٔ Dataset تغییرناپذیر است؛ نسخهٔ تازه بسازید.");
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@version",version);Add(q,"@hash",hash);Add(q,"@actor",policy.Actor);
        q.CommandText="INSERT dbo.EvaluationDatasets(Id,ConnectionId,RepositoryId,Version,ContentHash,CreatedBy) VALUES(@id,@connection,@repo,@version,@hash,@actor)";q.ExecuteNonQuery();
        foreach(var item in items)
        {
            if(item.SourceRunId is { } source)
            {
                q.Parameters.Clear();Add(q,"@source",source);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
                Add(q,"@sha",item.Input.Scope.HeadSha);
                q.CommandText="SELECT COUNT(*) FROM dbo.ReviewRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@source AND Status<>'Running' AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo AND JSON_VALUE(MergeRequest,'$.Sha') COLLATE Latin1_General_100_BIN2=@sha";
                if(Convert.ToInt32(q.ExecuteScalar())!=1)throw new UnauthorizedAccessException("منبع Dataset مجاز نیست.");
            }
            var input=AgentContractJson.Write(item.Input);var labels=AgentContractJson.Write(item.Labels);
            q.Parameters.Clear();Add(q,"@id",item.Id);Add(q,"@dataset",id);Add(q,"@split",item.Split.ToString());Add(q,"@inputHash",item.Input.InputHash);Add(q,"@labelsHash",ReviewStepStore.Hash(JsonSerializer.Serialize(item.Labels)));
            Add(q,"@input",Protector(id,item.Id,"input").Protect(input));Add(q,"@labels",Protector(id,item.Id,"labels").Protect(labels));Add(q,"@source",item.SourceRunId);
            q.CommandText="INSERT dbo.EvaluationDatasetItems(Id,DatasetId,Split,InputHash,LabelsHash,ProtectedInput,ProtectedLabels,SourceRunId) VALUES(@id,@dataset,@split,@inputHash,@labelsHash,@input,@labels,@source)";q.ExecuteNonQuery();
        }
        Guard(q,user,policy,true);tx.Commit();return new(id,version,hash,false,false,items.Count);
    }
    public EvaluationDatasetManifest Manifest(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,false);var manifest=Manifest(q,policy,id);tx.Commit();return manifest;
    }
    internal EvaluationDatasetManifest Manifest(SqlCommand q,AuthorizedRetrievalPolicy policy,Guid id)
    {
        q.Parameters.Clear();Add(q,"@id",id);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        q.CommandText="SELECT Version,ContentHash,Frozen,Revoked,(SELECT COUNT(*) FROM dbo.EvaluationDatasetItems WHERE DatasetId=@id) FROM dbo.EvaluationDatasets WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id AND ConnectionId=@connection AND RepositoryId=@repo";
        using var r=q.ExecuteReader();if(!r.Read())throw new UnauthorizedAccessException("Dataset مجاز نیست.");return new(id,r.GetInt32(0),r.GetString(1),r.GetBoolean(2),r.GetBoolean(3),r.GetInt32(4));
    }
    internal IReadOnlyList<EvaluationDatasetItem> EvaluationItems(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid dataset,EvaluationSplit? split=null)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,false);var manifest=Manifest(q,policy,dataset);
        if(manifest.Revoked)throw new UnauthorizedAccessException("منبع Dataset لغو شده است.");
        q.Parameters.Clear();Add(q,"@dataset",dataset);q.CommandText="SELECT Id,Split,InputHash,LabelsHash,ProtectedInput,ProtectedLabels,SourceRunId,Revoked FROM dbo.EvaluationDatasetItems WHERE DatasetId=@dataset ORDER BY Id";
        var result=new List<EvaluationDatasetItem>();
        using(var r=q.ExecuteReader())while(r.Read())
        {
            if(r.GetBoolean(7) || r.IsDBNull(4) || r.IsDBNull(5))throw new UnauthorizedAccessException("منبع Dataset حذف شده است.");
            var id=r.GetGuid(0);var input=AgentContractJson.Read<FrozenEvaluationInput>(Protector(dataset,id,"input").Unprotect(r.GetString(4)));
            var labels=AgentContractJson.Read<EvaluationLabels>(Protector(dataset,id,"labels").Unprotect(r.GetString(5)));
            if(input.InputHash!=r.GetString(2) || ReviewStepStore.Hash(JsonSerializer.Serialize(labels))!=r.GetString(3) || input.Scope.ConnectionId!=policy.Scope.ConnectionId || input.Scope.RepositoryId!=policy.Scope.RepositoryId
                || input.Files.Keys.Any(p=>!policy.AllowsPath(p)))throw new UnauthorizedAccessException("منشأ یا مسیر Dataset ناسازگار است.");
            var item=new EvaluationDatasetItem(id,Enum.Parse<EvaluationSplit>(r.GetString(1)),input,labels,r.IsDBNull(6)?null:r.GetGuid(6));item.Validate();result.Add(item);
        }
        if(DefinitionHash(result)!=manifest.Hash)throw new InvalidOperationException("نسخهٔ frozen Dataset ناسازگار است.");
        q.Parameters.Clear();Guard(q,user,policy,false);tx.Commit();return result.Where(i=>split is null || i.Split==split).ToArray();
    }
    public IReadOnlyList<DevelopmentEvaluationItem> Development(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid dataset)
        =>EvaluationItems(user,policy,dataset,EvaluationSplit.Development).Select(i=>new DevelopmentEvaluationItem(i.Id,i.Input,i.Labels)).ToArray();
}
