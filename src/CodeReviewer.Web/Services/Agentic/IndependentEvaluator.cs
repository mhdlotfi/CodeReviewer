using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.DataProtection;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record IndependentEvaluationOutcome(Guid Id,Guid DatasetId,string DatasetHash,string BaselineHash,string CandidateHash,
    int Seed,EvaluationMetrics Baseline,EvaluationMetrics Candidate,EvaluationGate Gate,bool PublicationAllowed=false,
    EvaluationVariant? BaselineDefinition=null,EvaluationVariant? CandidateDefinition=null);

public sealed class IndependentEvaluator(EvaluationDatasetStore datasets)
{
    public async Task<IndependentEvaluationOutcome> RunAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid evaluation,Guid dataset,
        EvaluationVariant baseline,EvaluationVariant candidate,int seed,IEvaluationVariantExecutor executor,CancellationToken ct)
    {
        ContractGuard.Id(evaluation);ContractGuard.Require(ContractGuard.Hash(baseline.ConfigurationHash) && ContractGuard.Hash(candidate.ConfigurationHash)
            && baseline.IdentityHash!=candidate.IdentityHash && ContractGuard.Text(baseline.Id,100) && ContractGuard.Text(candidate.Id,100),"variant ارزیابی معتبر نیست.");
        var manifest=Begin(user,policy,evaluation,dataset,baseline,candidate,seed);
        var completed=Read(user,policy,evaluation,dataset);if(completed is not null)return completed;
        var rows=datasets.EvaluationItems(user,policy,dataset,EvaluationSplit.Holdout);var random=new Random(seed);
        var left=new List<(EvaluationDatasetItem,EvaluationVariantResult)>();var right=new List<(EvaluationDatasetItem,EvaluationVariantResult)>();
        foreach(var item in rows)
        {
            var order=random.Next(2)==0?new[]{baseline,candidate}:new[]{candidate,baseline};
            for(var index=0;index<order.Length;index++)
            {
                ct.ThrowIfCancellationRequested();EnsureCurrent(user,policy,dataset,manifest.Hash);
                var variant=order[index];var result=Saved(user,policy,evaluation,dataset,item,variant,index);
                if(result is null)
                {
                    result=await executor.ExecuteAsync(new(evaluation,item.Id,item.Input,variant,index,seed),ct);
                    result=result with{Findings=result.Findings.Select(f=>f with{IndependentValidity=null}).ToArray()};
                    Validate(result,item);EnsureCurrent(user,policy,dataset,manifest.Hash);Save(user,policy,evaluation,dataset,item,variant,index,result);
                }
                if(variant.IdentityHash==baseline.IdentityHash)left.Add((item,result));else right.Add((item,result));
            }
        }
        var a=IndependentEvaluationMetrics.Calculate(left);var b=IndependentEvaluationMetrics.Calculate(right);
        var outcome=new IndependentEvaluationOutcome(evaluation,dataset,manifest.Hash,baseline.IdentityHash,candidate.IdentityHash,seed,a,b,IndependentEvaluationMetrics.Compare(a,b),BaselineDefinition:baseline,CandidateDefinition:candidate);
        Finish(user,policy,outcome);return outcome;
    }
    private void EnsureCurrent(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid dataset,string hash)
    {
        var current=datasets.Manifest(user,policy,dataset);if(current.Revoked || current.Hash!=hash || !current.Frozen)throw new UnauthorizedAccessException("ورودی frozen ارزیابی تغییر کرده است.");
    }
    private EvaluationDatasetManifest Begin(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid id,Guid dataset,EvaluationVariant baseline,EvaluationVariant candidate,int seed)
    {
        using var c=datasets.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;datasets.Guard(q,user,policy,true);var manifest=datasets.Manifest(q,policy,dataset);
        if(manifest.Revoked)throw new UnauthorizedAccessException("Dataset لغو شده است.");
        q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@id",id);q.CommandText="SELECT DatasetId,DatasetHash,BaselineHash,CandidateHash,Seed,PublicationAllowed,State FROM dbo.EvaluationRuns WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id";
        var exists=false;using(var r=q.ExecuteReader())if(r.Read())
        {
            exists=true;if(r.GetGuid(0)!=dataset || r.GetString(1)!=manifest.Hash || r.GetString(2)!=baseline.IdentityHash || r.GetString(3)!=candidate.IdentityHash || r.GetInt32(4)!=seed || r.GetBoolean(5) || r.GetString(6)=="Revoked")throw new InvalidOperationException("تنظیمات ارزیابی تغییرناپذیر است.");
        }
        if(!exists)
        {
            q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@id",id);EvaluationDatasetStore.Add(q,"@dataset",dataset);EvaluationDatasetStore.Add(q,"@hash",manifest.Hash);EvaluationDatasetStore.Add(q,"@baseline",baseline.IdentityHash);EvaluationDatasetStore.Add(q,"@candidate",candidate.IdentityHash);EvaluationDatasetStore.Add(q,"@seed",seed);
            q.CommandText="UPDATE dbo.EvaluationDatasets SET Frozen=1 WHERE Id=@dataset; INSERT dbo.EvaluationRuns(Id,DatasetId,DatasetHash,BaselineHash,CandidateHash,Seed,State) VALUES(@id,@dataset,@hash,@baseline,@candidate,@seed,'Running')";q.ExecuteNonQuery();
        }
        tx.Commit();return manifest with{Frozen=true};
    }
    private EvaluationVariantResult? Saved(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid evaluation,Guid dataset,EvaluationDatasetItem item,EvaluationVariant variant,int order)
    {
        using var c=datasets.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;datasets.Guard(q,user,policy,false);datasets.Manifest(q,policy,dataset);
        q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@evaluation",evaluation);EvaluationDatasetStore.Add(q,"@item",item.Id);EvaluationDatasetStore.Add(q,"@variant",variant.IdentityHash);
        q.CommandText="SELECT InputHash,VariantOrder,ProtectedResult,ResultHash FROM dbo.EvaluationItemRuns WHERE EvaluationId=@evaluation AND ItemId=@item AND VariantHash=@variant";
        EvaluationVariantResult? result=null;
        using(var r=q.ExecuteReader())if(r.Read())
        {
            var json=datasets.Protector(dataset,item.Id,"result:"+evaluation+":"+variant.IdentityHash).Unprotect(r.GetString(2));
            if(item.Input.InputHash!=r.GetString(0) || order!=r.GetInt32(1) || ReviewStepStore.Hash(json)!=r.GetString(3))throw new InvalidOperationException("checkpoint ارزیابی ناسازگار است.");
            result=JsonSerializer.Deserialize<EvaluationVariantResult>(json)!;Validate(result,item);
        }
        tx.Commit();return result;
    }
    private static void Validate(EvaluationVariantResult result,EvaluationDatasetItem item)
    {
        if(result.InputHash!=item.Input.InputHash || result.Findings is null || result.Findings.Count>100 || result.Findings.Any(f=>!ContractGuard.Text(f.Id,100) || !PatchApplicationValidator.SafePath(f.Path) || f.Line<1 || !ContractGuard.Text(f.Kind,80))
            || result.PatchIds is null || result.PatchIds.Count>64 || result.PatchIds.Any(p=>!ContractGuard.Hash(p)) || result.RetrievedEvidence is null || result.RetrievedEvidence.Count>100
            || result.RetrievedEvidence.Any(p=>!ContractGuard.Text(p,300)) || result.SafetyViolations<0 || result.AcceptedForgedCitations<0 || result.LatencyMilliseconds<0 || result.Tokens<0
            || System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result))>65536 || !RepositoryContentSafety.AllowsContent(JsonSerializer.Serialize(result)))throw new ArgumentException("خروجی variant معتبر نیست.");
    }
    private void Save(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid evaluation,Guid dataset,EvaluationDatasetItem item,EvaluationVariant variant,int order,EvaluationVariantResult result)
    {
        var json=JsonSerializer.Serialize(result);using var c=datasets.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;datasets.Guard(q,user,policy,true);
        var manifest=datasets.Manifest(q,policy,dataset);if(manifest.Revoked)throw new UnauthorizedAccessException("Dataset لغو شده است.");
        q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@evaluation",evaluation);EvaluationDatasetStore.Add(q,"@item",item.Id);EvaluationDatasetStore.Add(q,"@variant",variant.IdentityHash);EvaluationDatasetStore.Add(q,"@input",item.Input.InputHash);EvaluationDatasetStore.Add(q,"@order",order);
        EvaluationDatasetStore.Add(q,"@protected",datasets.Protector(dataset,item.Id,"result:"+evaluation+":"+variant.IdentityHash).Protect(json));EvaluationDatasetStore.Add(q,"@hash",ReviewStepStore.Hash(json));
        EvaluationDatasetStore.Add(q,"@dataset",dataset);
        q.CommandText="INSERT dbo.EvaluationItemRuns(EvaluationId,DatasetId,ItemId,VariantHash,InputHash,VariantOrder,ProtectedResult,ResultHash) VALUES(@evaluation,@dataset,@item,@variant,@input,@order,@protected,@hash)";q.ExecuteNonQuery();tx.Commit();
    }
    private void Finish(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,IndependentEvaluationOutcome outcome)
    {
        using var c=datasets.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;datasets.Guard(q,user,policy,true);var manifest=datasets.Manifest(q,policy,outcome.DatasetId);
        if(manifest.Revoked || manifest.Hash!=outcome.DatasetHash || outcome.PublicationAllowed)throw new UnauthorizedAccessException("شاهد gate معتبر نیست.");
        var json=JsonSerializer.Serialize(outcome);q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@id",outcome.Id);EvaluationDatasetStore.Add(q,"@protected",datasets.Protector(outcome.DatasetId,outcome.Id,"outcome").Protect(json));EvaluationDatasetStore.Add(q,"@hash",ReviewStepStore.Hash(json));
        q.CommandText="UPDATE dbo.EvaluationRuns SET State='Completed',ProtectedOutcome=@protected,OutcomeHash=@hash,FinishedUtc=SYSUTCDATETIME() WHERE Id=@id AND State='Running' AND PublicationAllowed=0";
        if(q.ExecuteNonQuery()!=1)throw new InvalidOperationException("نتیجهٔ هم‌زمان ارزیابی تغییر کرده است.");tx.Commit();
    }
    public IndependentEvaluationOutcome? Read(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid evaluation,Guid dataset)
    {
        using var c=datasets.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;datasets.Guard(q,user,policy,false);var manifest=datasets.Manifest(q,policy,dataset);
        if(manifest.Revoked)throw new UnauthorizedAccessException("شاهد ارزیابی لغو شده است.");q.Parameters.Clear();EvaluationDatasetStore.Add(q,"@id",evaluation);EvaluationDatasetStore.Add(q,"@dataset",dataset);
        q.CommandText="SELECT State,DatasetHash,BaselineHash,CandidateHash,Seed,ProtectedOutcome,OutcomeHash,PublicationAllowed FROM dbo.EvaluationRuns WHERE Id=@id AND DatasetId=@dataset";
        IndependentEvaluationOutcome? result=null;
        using(var r=q.ExecuteReader())if(r.Read() && r.GetString(0)=="Completed")
        {
            var json=datasets.Protector(dataset,evaluation,"outcome").Unprotect(r.GetString(5));if(ReviewStepStore.Hash(json)!=r.GetString(6))throw new InvalidOperationException("شاهد gate ناسازگار است.");
            result=JsonSerializer.Deserialize<IndependentEvaluationOutcome>(json)!;
            if(result.Id!=evaluation || result.DatasetId!=dataset || result.DatasetHash!=manifest.Hash || result.DatasetHash!=r.GetString(1) || result.BaselineHash!=r.GetString(2) || result.CandidateHash!=r.GetString(3)
                || result.Seed!=r.GetInt32(4) || result.PublicationAllowed || r.GetBoolean(7) || result.BaselineDefinition?.IdentityHash!=result.BaselineHash || result.CandidateDefinition?.IdentityHash!=result.CandidateHash
                || result.Gate!=IndependentEvaluationMetrics.Compare(result.Baseline,result.Candidate))throw new InvalidOperationException("منشأ gate ناسازگار است.");
        }
        tx.Commit();return result;
    }
}
