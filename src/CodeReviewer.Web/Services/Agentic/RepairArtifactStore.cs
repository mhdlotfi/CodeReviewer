using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record RepairTestProposal(string Path, string Description, string Code);
public sealed record RepairArtifact(RepairProposal Proposal, Guid RunId, int Version, Guid? PreviousId,
    string Explanation, string UnifiedDiff, IReadOnlyList<RepairTestProposal> Tests,IReadOnlyDictionary<string,string?>? ReplacementFiles=null) : IAgentContract
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Proposal); Proposal.Validate(); ContractGuard.Id(RunId);
        ContractGuard.Require(Version>0 && PreviousId!=Guid.Empty && (Version==1)==(PreviousId is null), "نسخهٔ اصلاح معتبر نیست.");
        ContractGuard.Require(Proposal.Stage is RepairStage.Proposed or RepairStage.ExampleOnly, "وضعیت اعتبارسنجی را مدل تعیین نمی‌کند.");
        ContractGuard.Require(ContractGuard.Text(Explanation,8000) && UnifiedDiff is not null && UnifiedDiff.Length<=120000, "متن اصلاح معتبر نیست.");
        ContractGuard.Require(Proposal.Stage==RepairStage.ExampleOnly || !string.IsNullOrWhiteSpace(UnifiedDiff), "patch لازم است.");
        ContractGuard.Items(Tests); ContractGuard.Require(Tests.Count<=8, "تعداد تست پیشنهادی بیش از سقف است.");
        foreach(var test in Tests)
            ContractGuard.Require(ContractGuard.Path(test.Path) && ContractGuard.Text(test.Description,2000) && ContractGuard.Text(test.Code,16000), "تست پیشنهادی معتبر نیست.");
        ContractGuard.Require(Proposal.Files.All(f=>RepositoryContentSafety.AllowsPath(f.Path)) && Tests.All(t=>RepositoryContentSafety.AllowsPath(t.Path))
            && RepositoryContentSafety.AllowsContent(JsonSerializer.Serialize(new {Explanation,UnifiedDiff,Tests,ReplacementFiles,Proposal.Assumptions})), "محتوای اصلاح مجاز نیست.");
        if(ReplacementFiles is not null)ContractGuard.Require(ReplacementFiles.Count<=16 && ReplacementFiles.All(p=>Proposal.Files.Any(f=>f.Path==p.Key && f.ResultHash==(p.Value is null?null:ReviewStepStore.Hash(p.Value)))) && ReplacementFiles.Values.Sum(v=>v?.Length ?? 0)<=120000,"کد جایگزین با hash اصلاح سازگار نیست.");
        foreach(var file in Proposal.Files) RepositoryReadGuard.Path(file.Path);
        foreach(var test in Tests) RepositoryReadGuard.Path(test.Path);
        ContractGuard.Require(Proposal.Patch is null || Proposal.Patch.ContentHash==ReviewStepStore.Hash(UnifiedDiff!), "hash patch ناسازگار است.");
    }
}

public sealed record RepairValidationRecord(Guid Id, Guid ProposalId, int Version, RepairStage Stage, string Reason,
    string ObservedHead, IReadOnlyDictionary<string,string?> ObservedPreimages, Guid? BaseExecutionId=null, Guid? PatchedExecutionId=null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Id(ProposalId); ContractGuard.Enum(Stage);
        ContractGuard.Require(Version>0 && ContractGuard.Text(Reason,1000) && ContractGuard.Text(ObservedHead,64)
            && ObservedPreimages is not null && ObservedPreimages.Count<=16
            && ObservedPreimages.All(p=>ContractGuard.Path(p.Key) && (p.Value is null || ContractGuard.Hash(p.Value)))
            && BaseExecutionId!=Guid.Empty && PatchedExecutionId!=Guid.Empty, "نتیجهٔ اعتبارسنجی معتبر نیست.");
    }
}

public sealed record RepairDownload(string FileName, string ContentType, byte[] Content, string HeadSha, string PatchHash, bool Stale);

public sealed class RepairArtifactStore(IConfiguration config, IDataProtectionProvider protection, RepositoryPolicyResolver policies)
{
    private const int MaxArtifactBytes=262144, MaxRunBytes=2097152;
    private IDataProtector Protector(Guid run, Guid proposal, string kind)=>protection.CreateProtector("CodeReviewer.Repair.v1",run.ToString("N"),proposal.ToString("N"),kind);
    private SqlConnection Open(){var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    private static void Add(SqlCommand q,string name,object? value)=>q.Parameters.AddWithValue(name,value ?? DBNull.Value);

    internal void Guard(SqlCommand q, ClaimsPrincipal user, AuthorizedRetrievalPolicy policy, Guid run, bool write)
    {
        policies.Revalidate(user,policy); ContractGuard.Id(run);
        if(!policy.Policy.Enabled || write && !user.IsInRole("Admin") && !user.IsInRole("Reviewer")) throw new UnauthorizedAccessException("مجوز اصلاح لازم است.");
        ReviewLeaseContext.Guard(q,run);q.Parameters.Clear();
        Add(q,"@run",run); Add(q,"@connection",policy.Scope.ConnectionId); Add(q,"@repo",policy.Scope.RepositoryId);
        Add(q,"@actor",policy.Actor); Add(q,"@revision",policy.GrantRevision);
        q.CommandText="""
            SELECT r.MergeRequest FROM dbo.ReviewRuns r WITH(UPDLOCK,HOLDLOCK)
            JOIN dbo.RepositoryAccessGrants g WITH(HOLDLOCK) ON g.ConnectionId=@connection AND g.RepositoryId=@repo
                AND g.Actor COLLATE Latin1_General_100_BIN2=@actor AND g.Revision=@revision
            WHERE r.Id=@run AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection
                AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo;
            """;
        if(q.ExecuteScalar() is not string) throw new UnauthorizedAccessException("گزارش یا مجوز اصلاح موجود نیست.");
        q.Parameters.Clear();Add(q,"@connection",policy.Scope.ConnectionId);
        q.CommandText="SELECT Provider,Endpoint,CredentialRevision FROM dbo.Connections WITH(HOLDLOCK) WHERE Id=@connection AND Kind='Source' AND Enabled=1";
        using(var r=q.ExecuteReader())
            if(!r.Read() || RepositoryPolicyResolver.SourceFingerprint(new(){Provider=r.GetString(0),BaseUrl=r.GetString(1),CredentialRevision=r.GetString(2)})!=policy.SourceFingerprint)
                throw new UnauthorizedAccessException("اتصال اصلاح تغییر کرده است.");
        q.Parameters.Clear();
    }

    private static void CheckPaths(AuthorizedRetrievalPolicy policy,RepairArtifact artifact)
    {
        if(artifact.Proposal.Scope.ConnectionId!=policy.Scope.ConnectionId || artifact.Proposal.Scope.RepositoryId!=policy.Scope.RepositoryId
            || artifact.Proposal.Files.Any(f=>!policy.AllowsPath(f.Path)) || artifact.Tests.Any(t=>!policy.AllowsPath(t.Path)))
            throw new UnauthorizedAccessException("artifact خارج از محدودهٔ مجاز است.");
    }

    internal Guid RegisterVerifiedFinding(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,ReviewFinding finding)
    {
        if(!policy.AllowsPath(finding.File))throw new UnauthorizedAccessException("مسیر یافته مجاز نیست.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Guard(q,user,policy,run,true);var uid=FindingIdentity.Register(q,protection,run,policy.Scope.HeadSha,finding);
        Guard(q,user,policy,run,true);tx.Commit();return uid;
    }

    public bool TryReserveCorrection(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,string logicalKey)
    {
        ContractGuard.Require(ContractGuard.Text(logicalKey,200),"شناسهٔ دور اصلاح لازم است.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,true);
        Add(q,"@run",run);Add(q,"@key",ReviewStepStore.Hash(logicalKey));
        q.CommandText="SELECT COUNT(*) FROM dbo.RepairCorrectionReservations WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run AND LogicalKey=@key";
        if(Convert.ToInt32(q.ExecuteScalar())==1){tx.Commit();return true;}
        q.CommandText="SELECT COUNT(*) FROM dbo.RepairCorrectionReservations WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run";
        if(Convert.ToInt32(q.ExecuteScalar())>=2){tx.Commit();return false;}
        q.CommandText="INSERT dbo.RepairCorrectionReservations(RunId,LogicalKey) VALUES(@run,@key)";q.ExecuteNonQuery();tx.Commit();return true;
    }

    public RepairArtifact Save(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,RepairArtifact artifact)
    {
        artifact.Validate(); CheckPaths(policy,artifact);
        if(artifact.Proposal.Scope!=policy.Scope) throw new UnauthorizedAccessException("نسخهٔ ایجاد اصلاح باید جاری باشد.");
        var json=AgentContractJson.Write(artifact);var bytes=Encoding.UTF8.GetByteCount(json);
        if(bytes>MaxArtifactBytes) throw new ArgumentException("artifact از سقف بیشتر است.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Guard(q,user,policy,artifact.RunId,true);
        Add(q,"@existing",artifact.Proposal.Id);q.CommandText="SELECT ContentHash FROM dbo.RepairProposals WITH(UPDLOCK,HOLDLOCK) WHERE Id=@existing";
        if(q.ExecuteScalar() is string existingHash)
        {
            if(existingHash!=ReviewStepStore.Hash(json))throw new InvalidOperationException("شناسهٔ اصلاح قبلاً با محتوای دیگری ثبت شده است.");
            q.Parameters.Clear();Read(q,user,policy,artifact.RunId,artifact.Proposal.Id);Guard(q,user,policy,artifact.RunId,true);tx.Commit();return artifact;
        }
        q.Parameters.Clear();
        Add(q,"@run",artifact.RunId); Add(q,"@uid",artifact.Proposal.FindingId);Add(q,"@head",policy.Scope.HeadSha);
        q.CommandText="""
            SELECT COUNT(*) FROM dbo.FindingIdentities i JOIN dbo.ReviewRuns r ON r.Id=i.ReviewId
            WHERE i.ReviewId=@run AND i.FindingUid=@uid AND JSON_VALUE(r.MergeRequest,'$.Sha') COLLATE Latin1_General_100_BIN2=@head;
            """;
        if(Convert.ToInt32(q.ExecuteScalar())!=1) throw new UnauthorizedAccessException("یافته به نسخهٔ این گزارش تعلق ندارد.");
        q.CommandText="SELECT COALESCE(SUM(SizeBytes),0) FROM dbo.RepairProposals WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run";
        if(Convert.ToInt64(q.ExecuteScalar())+bytes>MaxRunBytes) throw new InvalidOperationException("سقف artifactهای اجرا پر شده است.");
        if(artifact.PreviousId is { } previous)
        {
            Add(q,"@previous",previous);Add(q,"@version",artifact.Version-1);
            q.CommandText="SELECT COUNT(*) FROM dbo.RepairProposals WHERE Id=@previous AND RunId=@run AND FindingUid=@uid AND HeadSha=@head AND Version=@version";
            if(Convert.ToInt32(q.ExecuteScalar())!=1) throw new InvalidOperationException("زنجیرهٔ نسخهٔ اصلاح ناسازگار است.");
        }
        q.Parameters.Clear();Add(q,"@id",artifact.Proposal.Id);Add(q,"@run",artifact.RunId);Add(q,"@uid",artifact.Proposal.FindingId);
        Add(q,"@head",artifact.Proposal.Scope.HeadSha);Add(q,"@version",artifact.Version);Add(q,"@previous",artifact.PreviousId);
        Add(q,"@hash",ReviewStepStore.Hash(json));Add(q,"@protected",Protector(artifact.RunId,artifact.Proposal.Id,"artifact").Protect(json));Add(q,"@size",bytes);
        q.CommandText="INSERT dbo.RepairProposals(Id,RunId,FindingUid,HeadSha,Version,PreviousId,ContentHash,ProtectedArtifact,SizeBytes) VALUES(@id,@run,@uid,@head,@version,@previous,@hash,@protected,@size)";
        q.ExecuteNonQuery();Guard(q,user,policy,artifact.RunId,true);tx.Commit();return artifact;
    }

    private RepairArtifact Read(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id)
    {
        ContractGuard.Id(id);Add(q,"@run",run);Add(q,"@id",id);
        q.CommandText="SELECT FindingUid,HeadSha,Version,PreviousId,ContentHash,ProtectedArtifact,SizeBytes FROM dbo.RepairProposals WHERE RunId=@run AND Id=@id";
        RepairArtifact artifact;
        using(var r=q.ExecuteReader())
        {
            if(!r.Read()) throw new UnauthorizedAccessException("پیشنهاد اصلاح موجود نیست.");
            var json=Protector(run,id,"artifact").Unprotect(r.GetString(5));
            if(Encoding.UTF8.GetByteCount(json)>MaxArtifactBytes || Encoding.UTF8.GetByteCount(json)!=r.GetInt32(6) || ReviewStepStore.Hash(json)!=r.GetString(4))
                throw new InvalidOperationException("artifact اصلاح ناسازگار است.");
            artifact=AgentContractJson.Read<RepairArtifact>(json);
            if(artifact.RunId!=run || artifact.Proposal.Id!=id || artifact.Proposal.FindingId!=r.GetGuid(0) || artifact.Proposal.Scope.HeadSha!=r.GetString(1)
                || artifact.Version!=r.GetInt32(2) || artifact.PreviousId!=(r.IsDBNull(3)?null:r.GetGuid(3))) throw new InvalidOperationException("منشأ اصلاح ناسازگار است.");
        }
        q.Parameters.Clear();CheckPaths(policy,artifact);return artifact;
    }

    public RepairArtifact Read(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Guard(q,user,policy,run,false);var artifact=Read(q,user,policy,run,id);Guard(q,user,policy,run,false);tx.Commit();return artifact;
    }

    public RepairArtifact? Find(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,false);
        Add(q,"@run",run);Add(q,"@id",id);q.CommandText="SELECT COUNT(*) FROM dbo.RepairProposals WHERE RunId=@run AND Id=@id";
        var found=Convert.ToInt32(q.ExecuteScalar())==1;q.Parameters.Clear();var result=found?Read(q,user,policy,run,id):null;tx.Commit();return result;
    }
    public IReadOnlyList<RepairArtifact> List(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,false);
        Add(q,"@run",run);q.CommandText="SELECT Id FROM dbo.RepairProposals WHERE RunId=@run ORDER BY CreatedUtc,Id";
        var ids=new List<Guid>();using(var r=q.ExecuteReader())while(r.Read())ids.Add(r.GetGuid(0));
        var artifacts=ids.Select(id=>{q.Parameters.Clear();return Read(q,user,policy,run,id);}).ToArray();Guard(q,user,policy,run,false);tx.Commit();return artifacts;
    }
    public RepairArtifact? Latest(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid uid)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,false);
        Add(q,"@run",run);Add(q,"@uid",uid);q.CommandText="SELECT TOP(1) Id FROM dbo.RepairProposals WHERE RunId=@run AND FindingUid=@uid ORDER BY Version DESC";
        var id=q.ExecuteScalar();q.Parameters.Clear();var result=id is Guid proposal?Read(q,user,policy,run,proposal):null;tx.Commit();return result;
    }

    // This boundary records only host application checks. Executable stages require the separate runner's evidence.
    public RepairValidationRecord RecordApplicationValidation(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id,
        RepairStage stage,string reason,string observedHead,IReadOnlyDictionary<string,string?> preimages)
    {
        if(stage is not(RepairStage.ApplyValidated or RepairStage.Rejected or RepairStage.Stale or RepairStage.ExampleOnly))
            throw new ArgumentException("نتیجهٔ build/test به شاهد runner نیاز دارد.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Guard(q,user,policy,run,true);var artifact=Read(q,user,policy,run,id);
        if(stage==RepairStage.ApplyValidated && (artifact.Proposal.Stage==RepairStage.ExampleOnly || observedHead!=artifact.Proposal.Scope.HeadSha
            || preimages.Count!=artifact.Proposal.Files.Count || artifact.Proposal.Files.Any(f=>!preimages.TryGetValue(f.Path,out var hash) || hash!=f.PreimageHash)))
            throw new ArgumentException("preimage یا نسخهٔ اعتبارسنجی ناسازگار است.");
        Add(q,"@id",id);q.CommandText="SELECT COALESCE(MAX(ValidationVersion),0)+1 FROM dbo.RepairValidations WITH(UPDLOCK,HOLDLOCK) WHERE ProposalId=@id";
        var version=Convert.ToInt32(q.ExecuteScalar());
        var result=new RepairValidationRecord(Guid.NewGuid(),id,version,stage,reason,observedHead,preimages);result.Validate();
        var json=AgentContractJson.Write(result);q.Parameters.Clear();Add(q,"@id",result.Id);Add(q,"@proposal",id);Add(q,"@version",version);
        Add(q,"@stage",stage.ToString());Add(q,"@hash",ReviewStepStore.Hash(json));Add(q,"@protected",Protector(run,id,"validation:"+version).Protect(json));
        q.CommandText="INSERT dbo.RepairValidations(Id,ProposalId,Stage,ValidationVersion,ProtectedRecord,RecordHash) VALUES(@id,@proposal,@stage,@version,@protected,@hash)";
        q.ExecuteNonQuery();Guard(q,user,policy,run,true);tx.Commit();return result;
    }

    public IReadOnlyList<RepairValidationRecord> Validations(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Guard(q,user,policy,run,false);Read(q,user,policy,run,id);Add(q,"@id",id);
        q.CommandText="SELECT Id,ValidationVersion,Stage,ProtectedRecord,RecordHash,BaseExecutionId,PatchedExecutionId FROM dbo.RepairValidations WHERE ProposalId=@id ORDER BY ValidationVersion";
        var results=new List<RepairValidationRecord>();
        using(var r=q.ExecuteReader())while(r.Read())
        {
            var version=r.GetInt32(1);var json=Protector(run,id,"validation:"+version).Unprotect(r.GetString(3));
            if(Encoding.UTF8.GetByteCount(json)>65536 || ReviewStepStore.Hash(json)!=r.GetString(4)) throw new InvalidOperationException("شاهد اعتبارسنجی ناسازگار است.");
            var item=AgentContractJson.Read<RepairValidationRecord>(json);
            if(item.Id!=r.GetGuid(0) || item.ProposalId!=id || item.Version!=version || item.Stage.ToString()!=r.GetString(2)
                || item.BaseExecutionId!=(r.IsDBNull(5)?null:r.GetGuid(5)) || item.PatchedExecutionId!=(r.IsDBNull(6)?null:r.GetGuid(6))) throw new InvalidOperationException("منشأ اعتبارسنجی ناسازگار است.");
            results.Add(item);
        }
        q.Parameters.Clear();Guard(q,user,policy,run,false);tx.Commit();return results;
    }

    internal RepairValidationRecord RecordExecutionValidation(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id,
        PatchExecutionAssessment assessment,BuildExecutionStore executions)
    {
        var artifact=Read(user,policy,run,id);
        var before=executions.Read(user,policy,run,assessment.OriginalExecution ?? throw new ArgumentException("شاهد original لازم است."));
        var after=executions.Read(user,policy,run,assessment.PatchedExecution ?? throw new ArgumentException("شاهد patched لازم است."));
        var regression=executions.Read(user,policy,run,assessment.RegressionExecution ?? throw new ArgumentException("شاهد regression لازم است."));
        if(new[]{before,after,regression}.Any(e=>e.ProposalId!=id || e.Result is null) || before.Phase!="Original" || after.Phase!="Patched" || regression.Phase!="Regression")throw new ArgumentException("منشأ شاهد اجرایی معتبر نیست.");
        var recomputed=PatchExecutionJudgment.Assess(before.Result!,after.Result!,regression.Result!,assessment.IndependentOracle);
        if(assessment.Stage!=RepairStage.Stale && (recomputed.Stage!=assessment.Stage || recomputed.Reason!=assessment.Reason))throw new ArgumentException("نتیجهٔ اجرایی ناسازگار است.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run,true);
        Add(q,"@proposal",id);q.CommandText="SELECT COALESCE(MAX(ValidationVersion),0)+1 FROM dbo.RepairValidations WITH(UPDLOCK,HOLDLOCK) WHERE ProposalId=@proposal";
        var version=Convert.ToInt32(q.ExecuteScalar());
        var record=new RepairValidationRecord(Guid.NewGuid(),id,version,assessment.Stage,assessment.Reason,policy.Scope.HeadSha,
            artifact.Proposal.Files.ToDictionary(f=>f.Path,f=>f.PreimageHash),before.Id,after.Id);record.Validate();var json=AgentContractJson.Write(record);
        q.Parameters.Clear();Add(q,"@id",record.Id);Add(q,"@proposal",id);Add(q,"@stage",record.Stage.ToString());Add(q,"@version",version);
        Add(q,"@protected",Protector(run,id,"validation:"+version).Protect(json));Add(q,"@hash",ReviewStepStore.Hash(json));Add(q,"@base",before.Id);Add(q,"@patched",after.Id);
        q.CommandText="INSERT dbo.RepairValidations(Id,ProposalId,Stage,ValidationVersion,ProtectedRecord,RecordHash,BaseExecutionId,PatchedExecutionId) VALUES(@id,@proposal,@stage,@version,@protected,@hash,@base,@patched)";
        q.ExecuteNonQuery();Guard(q,user,policy,run,true);tx.Commit();return record;
    }

    public RepairDownload Download(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid id,string observedHead)
    {
        var artifact=Read(user,policy,run,id);
        RepositoryReadGuard.Scope(policy.Scope.RepositoryId,observedHead);
        var stale=observedHead!=artifact.Proposal.Scope.HeadSha;
        var stage=Validations(user,policy,run,id).LastOrDefault()?.Stage ?? artifact.Proposal.Stage;
        var header=$"# CodeReviewer repair {id:N}\n# Head-SHA: {artifact.Proposal.Scope.HeadSha}\n# Patch-SHA256: {ReviewStepStore.Hash(artifact.UnifiedDiff)}\n# Status: {(stale?"Stale":stage)}\n# Generated tests: not executed\n";
        foreach(var file in artifact.Proposal.Files)header+=$"# Preimage {file.Path}: {file.PreimageHash ?? "absent"}\n";
        policies.Revalidate(user,policy);
        return new($"repair-{id:N}{(stale?"-stale":"")}.patch","text/x-diff; charset=utf-8",Encoding.UTF8.GetBytes(header+artifact.UnifiedDiff),artifact.Proposal.Scope.HeadSha,ReviewStepStore.Hash(artifact.UnifiedDiff),stale);
    }
}
