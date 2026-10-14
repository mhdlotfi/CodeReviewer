using System.Text.Json;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Services;

public sealed partial class GitLabProvider
{
    public async Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection connection,RepositoryFileRequest request,CancellationToken ct)
    {
        request.Validate();using var client=Client(connection);
        try
        {
            using var json=await RepositoryReadGuard.JsonAsync(client,$"api/v4/projects/{Uri.EscapeDataString(request.RepositoryId)}/repository/files/{Uri.EscapeDataString(request.Path)}?ref={request.Sha}",request.MaxBytes*2+16384,ct);
            var root=json.RootElement;
            if(root.GetProperty("commit_id").GetString()!=request.Sha || root.GetProperty("file_path").GetString()!=request.Path
                || root.GetProperty("encoding").GetString()!="base64") return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
            if(root.GetProperty("size").GetInt64()>request.MaxBytes) return new(request.Path,request.Sha,RepositoryReadState.TooLarge);
            var hash=root.GetProperty("content_sha256").GetString();
            if(!ContractGuard.Hash(hash)) return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
            return RepositoryReadGuard.Decode(request,root.GetProperty("content").GetString()!,hash);
        }
        catch(RepositoryReadFailure ex) {return new(request.Path,request.Sha,ex.State);}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) {return new(request.Path,request.Sha,RepositoryReadState.Unavailable);}
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException or HttpRequestException or ArgumentException)
        {return new(request.Path,request.Sha,RepositoryReadState.Unavailable);}
    }
    public async Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection connection,RepositoryTreeRequest request,CancellationToken ct)
    {
        request.Validate();using var client=Client(connection);var entries=new List<RepositoryTreeEntry>();
        try
        {
            var prefix=$"api/v4/projects/{Uri.EscapeDataString(request.RepositoryId)}/repository";
            using var commit=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/commits/{request.Sha}",65536,ct);
            if(commit.RootElement.GetProperty("id").GetString()!=request.Sha) return new(request.Sha,CoverageState.Unavailable,[]);
            for(var page=1;page<request.MaxRequests;page++)
            {
                var rootPath=request.RootPath is null?"":"&path="+Uri.EscapeDataString(request.RootPath);
                using var json=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/tree?ref={request.Sha}&recursive=true&per_page=100&page={page}{rootPath}",262144,ct);
                var items=json.RootElement.EnumerateArray().ToArray();
                foreach(var item in items.Where(i=>i.GetProperty("type").GetString()=="blob" && i.GetProperty("mode").GetString() is "100644" or "100755"))
                {
                    var path=item.GetProperty("path").GetString()!;RepositoryReadGuard.Path(path);
                    if(request.RootPath is not null && !path.StartsWith(request.RootPath+"/",StringComparison.Ordinal)) return new(request.Sha,CoverageState.Unavailable,[]);
                    if(entries.Count==request.MaxEntries) return new(request.Sha,CoverageState.Partial,entries);
                    var blobId=item.GetProperty("id").GetString()!;RepositoryReadGuard.Scope("blob",blobId);
                    entries.Add(new(path,blobId,null));
                }
                if(items.Length<100) return new(request.Sha,CoverageState.Complete,entries);
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw;}
        catch(OperationCanceledException) {return new(request.Sha,entries.Count>0?CoverageState.Partial:CoverageState.Unavailable,entries);}
        catch(Exception ex) when(ex is RepositoryReadFailure or JsonException or InvalidOperationException or KeyNotFoundException or HttpRequestException or ArgumentException)
        {return new(request.Sha,entries.Count>0?CoverageState.Partial:CoverageState.Unavailable,entries);}
        return new(request.Sha,CoverageState.Partial,entries);
    }
}

public sealed partial class GitHubProvider
{
    private static string RepositoryPath(string repo)
    {
        var parts=repo.Split('/');if(parts.Length!=2 || parts.Any(p=>!System.Text.RegularExpressions.Regex.IsMatch(p,"^[A-Za-z0-9_.-]+$") || p is "." or "..")) throw new ArgumentException("شناسهٔ مخزن معتبر نیست.");
        return "repos/"+string.Join('/',parts.Select(Uri.EscapeDataString));
    }
    private static async Task<string> RootTree(HttpClient client,string prefix,string sha,CancellationToken ct)
    {
        using var json=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/git/commits/{sha}",65536,ct);
        if(json.RootElement.GetProperty("sha").GetString()!=sha) throw new RepositoryReadFailure(RepositoryReadState.Mismatch);
        var tree=json.RootElement.GetProperty("tree").GetProperty("sha").GetString()!;RepositoryReadGuard.Scope("tree",tree);return tree;
    }
    public async Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection connection,RepositoryFileRequest request,CancellationToken ct)
    {
        request.Validate();var prefix=RepositoryPath(request.RepositoryId);using var client=Client(connection);
        try
        {
            var tree=await RootTree(client,prefix,request.Sha,ct);var parts=request.Path.Split('/');
            if(parts.Length>16) return new(request.Path,request.Sha,RepositoryReadState.Unavailable);
            for(var i=0;i<parts.Length;i++)
            {
                using var json=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/git/trees/{tree}",1048576,ct);var root=json.RootElement;
                if(root.GetProperty("sha").GetString()!=tree || root.GetProperty("truncated").GetBoolean()) return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
                var found=root.GetProperty("tree").EnumerateArray().Where(e=>e.GetProperty("path").GetString()==parts[i]).ToArray();
                if(found.Length==0) return new(request.Path,request.Sha,RepositoryReadState.Missing);
                if(found.Length!=1) return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
                var entry=found[0];tree=entry.GetProperty("sha").GetString()!;RepositoryReadGuard.Scope("tree",tree);
                if(i<parts.Length-1) {if(entry.GetProperty("type").GetString()!="tree") return new(request.Path,request.Sha,RepositoryReadState.Missing);continue;}
                if(entry.GetProperty("type").GetString()!="blob" || entry.GetProperty("mode").GetString() is not ("100644" or "100755")) return new(request.Path,request.Sha,RepositoryReadState.Unavailable);
                if(entry.GetProperty("size").GetInt64()>request.MaxBytes) return new(request.Path,request.Sha,RepositoryReadState.TooLarge);
            }
            using var blob=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/git/blobs/{tree}",request.MaxBytes*2+16384,ct);
            var content=blob.RootElement;
            if(content.GetProperty("sha").GetString()!=tree || content.GetProperty("encoding").GetString()!="base64") return new(request.Path,request.Sha,RepositoryReadState.Mismatch);
            return RepositoryReadGuard.Decode(request,content.GetProperty("content").GetString()!,gitBlob:tree);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw;}
        catch(OperationCanceledException) {return new(request.Path,request.Sha,RepositoryReadState.Unavailable);}
        catch(RepositoryReadFailure ex) {return new(request.Path,request.Sha,ex.State);}
        catch(Exception ex) when(ex is JsonException or InvalidOperationException or KeyNotFoundException or HttpRequestException or ArgumentException)
        {return new(request.Path,request.Sha,RepositoryReadState.Unavailable);}
    }
    public async Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection connection,RepositoryTreeRequest request,CancellationToken ct)
    {
        request.Validate();var prefix=RepositoryPath(request.RepositoryId);using var client=Client(connection);var entries=new List<RepositoryTreeEntry>();
        try
        {
            var rootTree=await RootTree(client,prefix,request.Sha,ct);var used=1;
            if(request.RootPath is not null)
                foreach(var part in request.RootPath.Split('/'))
                {
                    if(used>=request.MaxRequests) return new(request.Sha,CoverageState.Partial,entries);
                    using var directory=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/git/trees/{rootTree}",1048576,ct);used++;
                    if(directory.RootElement.GetProperty("sha").GetString()!=rootTree || directory.RootElement.GetProperty("truncated").GetBoolean()) return new(request.Sha,CoverageState.Partial,entries);
                    var next=directory.RootElement.GetProperty("tree").EnumerateArray().Where(e=>e.GetProperty("path").GetString()==part && e.GetProperty("type").GetString()=="tree").ToArray();
                    if(next.Length!=1) return new(request.Sha,CoverageState.Unavailable,entries);
                    rootTree=next[0].GetProperty("sha").GetString()!;RepositoryReadGuard.Scope("tree",rootTree);
                }
            var queue=new Queue<(string Sha,string Path)>();queue.Enqueue((rootTree,request.RootPath is null?"":request.RootPath+"/"));
            for(var count=used;queue.Count>0 && count<request.MaxRequests;count++)
            {
                var current=queue.Dequeue();using var json=await RepositoryReadGuard.JsonAsync(client,$"{prefix}/git/trees/{current.Sha}",1048576,ct);var root=json.RootElement;
                if(root.GetProperty("sha").GetString()!=current.Sha || root.GetProperty("truncated").GetBoolean()) return new(request.Sha,CoverageState.Partial,entries);
                foreach(var entry in root.GetProperty("tree").EnumerateArray())
                {
                    var path=current.Path+entry.GetProperty("path").GetString()!;RepositoryReadGuard.Path(path);
                    var sha=entry.GetProperty("sha").GetString()!;RepositoryReadGuard.Scope("tree",sha);
                    if(entry.GetProperty("type").GetString()=="tree") {if(queue.Count>=request.MaxEntries) return new(request.Sha,CoverageState.Partial,entries);queue.Enqueue((sha,path+"/"));}
                    else if(entry.GetProperty("type").GetString()=="blob" && entry.GetProperty("mode").GetString() is "100644" or "100755")
                    {if(entries.Count==request.MaxEntries) return new(request.Sha,CoverageState.Partial,entries);entries.Add(new(path,sha,entry.GetProperty("size").GetInt32()));}
                }
            }
            return new(request.Sha,queue.Count==0?CoverageState.Complete:CoverageState.Partial,entries);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) {throw;}
        catch(OperationCanceledException) {return new(request.Sha,entries.Count>0?CoverageState.Partial:CoverageState.Unavailable,entries);}
        catch(Exception ex) when(ex is RepositoryReadFailure or JsonException or InvalidOperationException or KeyNotFoundException or HttpRequestException or ArgumentException)
        {return new(request.Sha,entries.Count>0?CoverageState.Partial:CoverageState.Unavailable,entries);}
    }
}
