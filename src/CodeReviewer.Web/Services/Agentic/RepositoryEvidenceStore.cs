using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public enum RepositorySnapshotState { Incomplete, Complete, Invalidated }
public sealed record RepositorySnapshotRecord(Guid Id,string CacheKey,string Sha,int IndexVersion,RepositorySnapshotState State,int ExpectedFiles,int CachedFiles);
public sealed record ContextChunkDraft(int StartLine,int EndLine,EvidenceSourceKind Kind);
public sealed record CachedContextChunk(Guid Id,string Path,string Sha,int StartLine,int EndLine,EvidenceSourceKind Kind,string ContentHash,string FileHash,string Text);

public sealed class RepositoryEvidenceStore(IConfiguration config,IDataProtectionProvider protection,RepositoryPolicyResolver policies)
{
    public const int CurrentIndexVersion=1;
    public const int MaxSnapshotBytes=2097152;
    private SqlConnection Open() {var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();return c;}
    private static void Add(SqlCommand q,string name,object? value)=>q.Parameters.AddWithValue(name,value ?? DBNull.Value);
    public static string CacheKey(AuthorizedRetrievalPolicy policy,string sha,int indexVersion=CurrentIndexVersion)
    {
        policy.Scope.Validate();RepositoryReadGuard.Scope(policy.Scope.RepositoryId,sha);
        if(sha!=policy.Scope.HeadSha && sha!=policy.Scope.BaseSha || indexVersion is <1 or >1000 || !ContractGuard.Hash(policy.Hash))
            throw new ArgumentException("کلید snapshot معتبر نیست.");
        return ReviewStepStore.Hash(JsonSerializer.Serialize(new {policy.Scope.ConnectionId,policy.Scope.RepositoryId,Sha=sha,policy.Hash,policy.SourceFingerprint,indexVersion}));
    }
    private void Authorize(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy)
    {
        policies.Revalidate(user,policy);
        if(!policy.Policy.Enabled) throw new UnauthorizedAccessException("بازیابی غیرفعال است.");
    }
    // grant و اتصال در transaction قفل مشترک دارند؛ revoke بعد از commit همچنان پیش از تحویل بررسی می‌شود.
    private void Guard(SqlCommand q,ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid? run=null)
    {
        Authorize(user,policy);ReviewLeaseContext.Guard(q,run);q.Parameters.Clear();
        q.CommandText="SELECT Revision FROM dbo.RepositoryAccessGrants WITH(HOLDLOCK) WHERE ConnectionId=@connection AND RepositoryId=@repo AND Actor=@actor";
        Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@actor",policy.Actor);
        if(q.ExecuteScalar() is not Guid revision || revision!=policy.GrantRevision) throw new UnauthorizedAccessException("مجوز index تغییر کرده است.");
        q.CommandText="SELECT Provider,Endpoint,CredentialRevision FROM dbo.Connections WITH(HOLDLOCK) WHERE Id=@connection AND Kind='Source' AND Enabled=1";
        using var reader=q.ExecuteReader();
        if(!reader.Read() || RepositoryPolicyResolver.SourceFingerprint(new() {Provider=reader.GetString(0),BaseUrl=reader.GetString(1),CredentialRevision=reader.GetString(2)})!=policy.SourceFingerprint)
            throw new UnauthorizedAccessException("اتصال index تغییر کرده است.");
    }
    private static RepositorySnapshotRecord Header(SqlCommand q,AuthorizedRetrievalPolicy policy,Guid id,bool update=false)
    {
        q.Parameters.Clear();Add(q,"@id",id);
        q.CommandText=$"SELECT CacheKey,Sha,IndexVersion,State FROM dbo.RepositorySnapshots {(update ? "WITH(UPDLOCK,HOLDLOCK)" : "")} WHERE Id=@id";
        RepositorySnapshotRecord record;
        using(var reader=q.ExecuteReader())
        {
            if(!reader.Read()) throw new UnauthorizedAccessException("snapshot در دسترس نیست.");
            record=new(id,reader.GetString(0),reader.GetString(1),reader.GetInt32(2),Enum.Parse<RepositorySnapshotState>(reader.GetString(3)),0,0);
        }
        if(record.Sha!=policy.Scope.HeadSha && record.Sha!=policy.Scope.BaseSha) throw new UnauthorizedAccessException("snapshot خارج از محدوده است.");
        if(record.CacheKey!=CacheKey(policy,record.Sha,record.IndexVersion)) throw new UnauthorizedAccessException("snapshot خارج از محدوده است.");
        q.CommandText="SELECT COUNT(*),COALESCE(SUM(CASE WHEN State='Found' THEN 1 ELSE 0 END),0) FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@id AND IsExpected=1";
        using var counts=q.ExecuteReader();counts.Read();return record with {ExpectedFiles=counts.GetInt32(0),CachedFiles=counts.GetInt32(1)};
    }
    private static void Status(SqlCommand q,Guid snapshot)
    {
        q.Parameters.Clear();Add(q,"@snapshot",snapshot);
        q.CommandText="""
            UPDATE dbo.RepositorySnapshots SET State=CASE WHEN ManifestComplete=1 AND NOT EXISTS(
                SELECT 1 FROM dbo.RepositorySnapshotFiles f WHERE f.SnapshotId=@snapshot AND f.IsExpected=1
                AND (f.State NOT IN ('Found','Missing') OR f.State='Found' AND f.SizeBytes>0 AND NOT EXISTS(
                    SELECT 1 FROM dbo.ContextChunks c WHERE c.SnapshotId=f.SnapshotId AND c.PathHash=f.PathHash AND c.Tombstoned=0)))
                THEN 'Complete' ELSE 'Incomplete' END,RefreshedUtc=SYSUTCDATETIME() WHERE Id=@snapshot AND State<>'Invalidated';
            """;q.ExecuteNonQuery();
    }
    public RepositorySnapshotRecord Begin(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,RepositoryTreeResult manifest,int indexVersion=CurrentIndexVersion)
    {
        Authorize(user,policy);var key=CacheKey(policy,manifest.Sha,indexVersion);
        if(!Enum.IsDefined(manifest.Coverage) || manifest.Entries.Count>policy.Policy.MaxFiles || manifest.Entries.Select(e=>e.Path).Distinct(StringComparer.Ordinal).Count()!=manifest.Entries.Count)
            throw new ArgumentException("manifest معتبر نیست.");
        foreach(var entry in manifest.Entries) RepositoryReadGuard.Path(entry.Path);
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy);
        q.Parameters.Clear();Add(q,"@key",key);Add(q,"@id",Guid.NewGuid());Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);
        Add(q,"@sha",manifest.Sha);Add(q,"@policy",policy.Hash);Add(q,"@source",policy.SourceFingerprint);Add(q,"@version",indexVersion);
        q.CommandText="""
            DECLARE @snapshot uniqueidentifier=(SELECT Id FROM dbo.RepositorySnapshots WITH(UPDLOCK,HOLDLOCK) WHERE CacheKey=@key);
            IF @snapshot IS NULL BEGIN SET @snapshot=@id;
                INSERT dbo.RepositorySnapshots(Id,CacheKey,ConnectionId,RepositoryId,Sha,PolicyHash,SourceFingerprint,IndexVersion,State)
                    VALUES(@id,@key,@connection,@repo,@sha,@policy,@source,@version,'Incomplete'); END;
            SELECT @snapshot;
            """;
        var id=(Guid)q.ExecuteScalar()!;
        q.Parameters.Clear();Add(q,"@snapshot",id);Add(q,"@complete",manifest.Coverage==CoverageState.Complete);
        q.CommandText="UPDATE dbo.RepositorySnapshots SET ManifestComplete=@complete WHERE Id=@snapshot; IF @complete=1 UPDATE dbo.RepositorySnapshotFiles SET IsExpected=0 WHERE SnapshotId=@snapshot;";q.ExecuteNonQuery();
        foreach(var entry in manifest.Entries.Where(e=>policy.AllowsPath(e.Path)))
        {
            q.Parameters.Clear();Add(q,"@snapshot",id);Add(q,"@path",entry.Path);Add(q,"@hash",ReviewStepStore.Hash(entry.Path));
            q.CommandText="""
                IF EXISTS(SELECT 1 FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@snapshot AND PathHash=@hash)
                    UPDATE dbo.RepositorySnapshotFiles SET IsExpected=1 WHERE SnapshotId=@snapshot AND PathHash=@hash;
                ELSE INSERT dbo.RepositorySnapshotFiles(SnapshotId,PathHash,Path,State) VALUES(@snapshot,@hash,@path,'Pending');
                """;q.ExecuteNonQuery();
        }
        if(manifest.Coverage==CoverageState.Complete)
        {
            q.Parameters.Clear();Add(q,"@snapshot",id);
            q.CommandText="""
                UPDATE dbo.RepositorySnapshotFiles SET State='Missing',SizeBytes=NULL WHERE SnapshotId=@snapshot AND IsExpected=0;
                UPDATE c SET Tombstoned=1 FROM dbo.ContextChunks c JOIN dbo.RepositorySnapshotFiles f ON f.SnapshotId=c.SnapshotId AND f.PathHash=c.PathHash
                    WHERE f.SnapshotId=@snapshot AND f.IsExpected=0;
                """;q.ExecuteNonQuery();
        }
        q.Parameters.Clear();Add(q,"@snapshot",id);Add(q,"@max",policy.Policy.MaxFiles);
        q.CommandText="IF (SELECT COUNT(*) FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@snapshot AND IsExpected=1)>@max THROW 51041,N'Index file quota',1;";q.ExecuteNonQuery();
        Status(q,id);var result=Header(q,policy,id);ReviewLeaseContext.Guard(q);tx.Commit();Authorize(user,policy);return result;
    }
    private static IReadOnlyList<string> Lines(string text)
    {
        if(text.Length==0) return [];
        var lines=text.Split('\n').ToList();if(lines[^1].Length==0) lines.RemoveAt(lines.Count-1);return lines;
    }
    private static string Slice(string text,IReadOnlyList<string> lines,int start,int end)
        =>string.Join('\n',lines.Skip(start-1).Take(end-start+1))+(end<lines.Count || text.EndsWith('\n') ? "\n" : "");
    private IDataProtector Protector(Guid snapshot,Guid chunk)=>protection.CreateProtector("CodeReviewer.RepositoryEvidence.v1",snapshot.ToString("N"),chunk.ToString("N"));
    public void PutFile(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid snapshot,RepositoryFileResult file,IReadOnlyList<ContextChunkDraft>? drafts=null)
    {
        Authorize(user,policy);RepositoryReadGuard.Path(file.Path);
        if(!policy.AllowsPath(file.Path) || !Enum.IsDefined(file.State) || file.Sha!=policy.Scope.HeadSha && file.Sha!=policy.Scope.BaseSha)
            throw new UnauthorizedAccessException("فایل مجاز نیست.");
        var found=file.State==RepositoryReadState.Found;var text=file.Text ?? "";
        if(found && (file.Text is null || file.ContentHash!=ReviewStepStore.Hash(text) || text.Contains('\0'))
            || !found && (file.Text is not null || file.ContentHash is not null)) throw new ArgumentException("محتوای cache معتبر نیست.");
        if(found && !RepositoryContentSafety.AllowsContent(text))
        {file=new(file.Path,file.Sha,RepositoryReadState.Denied);found=false;text="";drafts=[];}
        var size=Encoding.UTF8.GetByteCount(text);if(size>1048576) throw new ArgumentException("فایل بیش از سقف cache است.");
        var lines=Lines(text);drafts ??=lines.Count==0 ? [] : [new(1,lines.Count,file.Sha==policy.Scope.HeadSha?EvidenceSourceKind.HeadCode:EvidenceSourceKind.BaseCode)];
        drafts=drafts.ToArray();
        if(drafts.Count>256 || !found && drafts.Count>0) throw new ArgumentException("بخش‌های فایل معتبر نیستند.");
        foreach(var draft in drafts)
            if(draft.StartLine<1 || draft.EndLine<draft.StartLine || draft.EndLine>lines.Count || !policy.Policy.Sources.Contains(draft.Kind)
                || draft.Kind is not (EvidenceSourceKind.HeadCode or EvidenceSourceKind.BaseCode or EvidenceSourceKind.Test or EvidenceSourceKind.Documentation)
                || draft.Kind==EvidenceSourceKind.BaseCode && file.Sha!=policy.Scope.BaseSha || draft.Kind!=EvidenceSourceKind.BaseCode && file.Sha!=policy.Scope.HeadSha)
                throw new ArgumentException("محدودهٔ بخش معتبر نیست.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy);
        var header=Header(q,policy,snapshot,true);
        if(header.Sha!=file.Sha || header.State==RepositorySnapshotState.Invalidated) throw new UnauthorizedAccessException("نسخهٔ cache معتبر نیست.");
        var pathHash=ReviewStepStore.Hash(file.Path);q.Parameters.Clear();Add(q,"@snapshot",snapshot);Add(q,"@path",pathHash);
        q.CommandText="SELECT ContentHash FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@snapshot AND PathHash=@path";
        var oldHash=q.ExecuteScalar() as string;
        if(found && oldHash is not null && oldHash!=file.ContentHash)
        {
            q.CommandText="UPDATE dbo.RepositorySnapshots SET State='Invalidated' WHERE Id=@snapshot";q.ExecuteNonQuery();ReviewLeaseContext.Guard(q);tx.Commit();
            throw new InvalidOperationException("محتوای commit ثابت تغییر کرده است؛ snapshot نامعتبر شد.");
        }
        q.CommandText="SELECT COALESCE(SUM(CONVERT(bigint,SizeBytes)),0) FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@snapshot AND State='Found' AND PathHash<>@path";
        if(Convert.ToInt64(q.ExecuteScalar())+size>MaxSnapshotBytes) throw new InvalidOperationException("سقف snapshot پر شده است.");
        q.Parameters.Clear();Add(q,"@snapshot",snapshot);Add(q,"@hash",pathHash);Add(q,"@path",file.Path);Add(q,"@state",file.State.ToString());Add(q,"@content",file.ContentHash);Add(q,"@size",found ? size : null);
        q.CommandText="""
            IF NOT EXISTS(SELECT 1 FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@snapshot AND PathHash=@hash)
                INSERT dbo.RepositorySnapshotFiles(SnapshotId,PathHash,Path,State) VALUES(@snapshot,@hash,@path,'Pending');
            IF (SELECT COUNT(*) FROM dbo.RepositorySnapshotFiles WHERE SnapshotId=@snapshot AND IsExpected=1)>@maxFiles THROW 51041,N'Index file quota',1;
            UPDATE dbo.RepositorySnapshotFiles SET State=@state,ContentHash=COALESCE(@content,ContentHash),SizeBytes=@size WHERE SnapshotId=@snapshot AND PathHash=@hash;
            UPDATE dbo.ContextChunks SET Tombstoned=1 WHERE SnapshotId=@snapshot AND PathHash=@hash;
            """;Add(q,"@maxFiles",policy.Policy.MaxFiles);q.ExecuteNonQuery();
        foreach(var draft in drafts)
        {
            var chunkText=Slice(text,lines,draft.StartLine,draft.EndLine);var hash=ReviewStepStore.Hash(chunkText);
            q.Parameters.Clear();Add(q,"@snapshot",snapshot);Add(q,"@path",pathHash);Add(q,"@start",draft.StartLine);Add(q,"@end",draft.EndLine);Add(q,"@kind",draft.Kind.ToString());Add(q,"@hash",hash);
            q.CommandText="SELECT Id FROM dbo.ContextChunks WHERE SnapshotId=@snapshot AND PathHash=@path AND StartLine=@start AND EndLine=@end AND SourceKind=@kind AND ContentHash=@hash";
            if(q.ExecuteScalar() is Guid existing)
            {q.Parameters.Clear();Add(q,"@id",existing);q.CommandText="UPDATE dbo.ContextChunks SET Tombstoned=0 WHERE Id=@id";q.ExecuteNonQuery();continue;}
            Add(q,"@size",Encoding.UTF8.GetByteCount(chunkText));Add(q,"@quota",MaxSnapshotBytes);
            q.CommandText="IF (SELECT COALESCE(SUM(CONVERT(bigint,SizeBytes)),0) FROM dbo.ContextChunks WHERE SnapshotId=@snapshot)>@quota-@size OR (SELECT COUNT(*) FROM dbo.ContextChunks WHERE SnapshotId=@snapshot)>=4096 THROW 51044,N'Context chunk quota',1;";q.ExecuteNonQuery();
            var chunk=Guid.NewGuid();Add(q,"@id",chunk);Add(q,"@protected",Protector(snapshot,chunk).Protect(chunkText));
            q.CommandText="INSERT dbo.ContextChunks(Id,SnapshotId,PathHash,StartLine,EndLine,SourceKind,ContentHash,ProtectedContent,SizeBytes) VALUES(@id,@snapshot,@path,@start,@end,@kind,@hash,@protected,@size)";q.ExecuteNonQuery();
        }
        Status(q,snapshot);ReviewLeaseContext.Guard(q);tx.Commit();Authorize(user,policy);
    }
    public RepositorySnapshotRecord? FindSnapshot(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha,int indexVersion=CurrentIndexVersion)
    {
        Authorize(user,policy);var key=CacheKey(policy,sha,indexVersion);
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy);
        q.Parameters.Clear();Add(q,"@key",key);q.CommandText="SELECT Id FROM dbo.RepositorySnapshots WHERE CacheKey=@key";
        var id=q.ExecuteScalar();var result=id is Guid snapshot ? Header(q,policy,snapshot) : null;
        tx.Commit();Authorize(user,policy);return result;
    }
    public RepositorySnapshotRecord ReadSnapshot(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid snapshot)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy);
        var result=Header(q,policy,snapshot);ReviewLeaseContext.Guard(q);tx.Commit();Authorize(user,policy);return result;
    }
    public IReadOnlyList<CachedContextChunk> ReadChunks(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid snapshot)
    {
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy);
        var header=Header(q,policy,snapshot);if(header.State==RepositorySnapshotState.Invalidated) throw new InvalidOperationException("snapshot نامعتبر است.");
        q.Parameters.Clear();Add(q,"@snapshot",snapshot);
        q.CommandText="""
            SELECT c.Id,f.Path,c.StartLine,c.EndLine,c.SourceKind,c.ContentHash,f.ContentHash,c.ProtectedContent FROM dbo.ContextChunks c
                JOIN dbo.RepositorySnapshotFiles f ON f.SnapshotId=c.SnapshotId AND f.PathHash=c.PathHash
                WHERE c.SnapshotId=@snapshot AND c.Tombstoned=0 AND f.IsExpected=1 AND f.State='Found' ORDER BY f.Path,c.StartLine,c.Id;
            """;
        var rows=new List<CachedContextChunk>();using(var reader=q.ExecuteReader()) while(reader.Read())
        {
            var id=reader.GetGuid(0);var path=reader.GetString(1);var kind=Enum.Parse<EvidenceSourceKind>(reader.GetString(4));
            if(!policy.AllowsPath(path) || !policy.Policy.Sources.Contains(kind)) continue;
            var text=Protector(snapshot,id).Unprotect(reader.GetString(7));var hash=reader.GetString(5);
            if(ReviewStepStore.Hash(text)!=hash) throw new InvalidOperationException("شاهد cache ناسازگار است.");
            rows.Add(new(id,path,header.Sha,reader.GetInt32(2),reader.GetInt32(3),kind,hash,reader.GetString(6),text));
        }
        var unsafePaths=rows.GroupBy(r=>r.Path,StringComparer.Ordinal).Where(g=>!RepositoryContentSafety.AllowsContent(string.Concat(g.OrderBy(c=>c.StartLine).Select(c=>c.Text))))
            .Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
        ReviewLeaseContext.Guard(q);tx.Commit();Authorize(user,policy);return rows.Where(r=>!unsafePaths.Contains(r.Path)).ToArray();
    }
    public (EvidenceChunk Evidence,CachedContextChunk Chunk) ResolveEvidence(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,Guid evidenceId)
    {
        Authorize(user,policy);using var c=Open();using var q=c.CreateCommand();
        q.CommandText="SELECT e.ChunkId,c.SnapshotId FROM dbo.ReviewEvidence e JOIN dbo.ContextChunks c ON c.Id=e.ChunkId JOIN dbo.ReviewRuns r ON r.Id=e.RunId WHERE e.RunId=@run AND e.Id=@id AND e.PolicyHash=@policy AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(r.MergeRequest,'$.ConnectionId'))=@connection AND JSON_VALUE(r.MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo AND JSON_VALUE(r.MergeRequest,'$.Sha')=@head";
        Add(q,"@run",run);Add(q,"@id",evidenceId);Add(q,"@policy",policy.Hash);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@head",policy.Scope.HeadSha);
        Guid chunkId,snapshot;using(var r=q.ExecuteReader()) {if(!r.Read()) throw new UnauthorizedAccessException("reference شاهد مجاز نیست.");chunkId=r.GetGuid(0);snapshot=r.GetGuid(1);}
        var chunk=ReadChunks(user,policy,snapshot).SingleOrDefault(r=>r.Id==chunkId) ?? throw new UnauthorizedAccessException("شاهد فعلی موجود نیست.");
        var evidence=new EvidenceChunk(evidenceId,policy.Scope,chunk.Kind,chunk.Path,chunk.StartLine,chunk.EndLine,chunk.Sha,new(chunk.Id.ToString("N"),chunk.ContentHash));
        evidence.Validate();Authorize(user,policy);return(evidence,chunk);
    }
    public EvidenceChunk LinkEvidence(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid snapshot,Guid chunkId,Guid run,Guid? task=null)
    {
        var chunk=ReadChunks(user,policy,snapshot).SingleOrDefault(c=>c.Id==chunkId) ?? throw new UnauthorizedAccessException("شاهد فعلی موجود نیست.");
        using var c=Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;Guard(q,user,policy,run);
        if(Header(q,policy,snapshot,true).State==RepositorySnapshotState.Invalidated) throw new InvalidOperationException("snapshot نامعتبر است.");
        q.Parameters.Clear();Add(q,"@run",run);Add(q,"@connection",policy.Scope.ConnectionId);Add(q,"@repo",policy.Scope.RepositoryId);Add(q,"@head",policy.Scope.HeadSha);
        q.CommandText="""
            IF NOT EXISTS(SELECT 1 FROM dbo.ReviewRuns WHERE Id=@run AND TRY_CONVERT(uniqueidentifier,JSON_VALUE(MergeRequest,'$.ConnectionId'))=@connection
                AND JSON_VALUE(MergeRequest,'$.RepositoryId') COLLATE Latin1_General_100_BIN2=@repo AND JSON_VALUE(MergeRequest,'$.Sha')=@head)
                THROW 51042,N'Evidence run scope mismatch',1;
            """;q.ExecuteNonQuery();
        Add(q,"@chunk",chunkId);Add(q,"@snapshot",snapshot);Add(q,"@policy",policy.Hash);Add(q,"@id",Guid.NewGuid());
        q.CommandText="""
            IF NOT EXISTS(SELECT 1 FROM dbo.ContextChunks c JOIN dbo.RepositorySnapshotFiles f ON f.SnapshotId=c.SnapshotId AND f.PathHash=c.PathHash
                WHERE c.Id=@chunk AND c.SnapshotId=@snapshot AND c.Tombstoned=0 AND f.IsExpected=1 AND f.State='Found') THROW 51043,N'Evidence tombstoned',1;
            DECLARE @evidence uniqueidentifier=(SELECT Id FROM dbo.ReviewEvidence WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@run AND ChunkId=@chunk);
            IF @evidence IS NULL BEGIN SET @evidence=@id;INSERT dbo.ReviewEvidence(Id,RunId,ChunkId,PolicyHash) VALUES(@id,@run,@chunk,@policy);END;
            SELECT @evidence;
            """;var id=(Guid)q.ExecuteScalar()!;
        if(task is { } taskId)
        {
            q.Parameters.Clear();Add(q,"@run",run);Add(q,"@task",taskId);Add(q,"@evidence",id);
            q.CommandText="IF NOT EXISTS(SELECT 1 FROM dbo.EvidenceLinks WHERE RunId=@run AND TaskId=@task AND EvidenceId=@evidence) INSERT dbo.EvidenceLinks(RunId,TaskId,EvidenceId) VALUES(@run,@task,@evidence)";q.ExecuteNonQuery();
        }
        ReviewLeaseContext.Guard(q,run);tx.Commit();Authorize(user,policy);
        var result=new EvidenceChunk(id,policy.Scope,chunk.Kind,chunk.Path,chunk.StartLine,chunk.EndLine,chunk.Sha,new(chunk.Id.ToString("N"),chunk.ContentHash));result.Validate();return result;
    }
}
