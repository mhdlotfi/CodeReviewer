using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

/// <summary>Explicit Development diagnostic: real provider reads and lexical packing, metadata output only.
/// No production grants, cached source, model dispatch, review jobs or publication are created.</summary>
public static class RepositoryRetrievalSmoke
{
    public static async Task<bool> RunAsync(IServiceProvider services,ReviewRun run,string? expectedPath,string? symbols,CancellationToken ct)
    {
        var connection=services.GetRequiredService<ConnectionCatalogStore>().Snapshot().Sources.Single(c=>c.Id==run.MergeRequest.ConnectionId && c.Enabled);
        if(connection.Provider!="GitLab") throw new NotSupportedException("این smoke برای GitLab است.");
        var provider=services.GetServices<ISourceControlProvider>().Single(p=>p.Kind==connection.Provider);
        using var client=services.GetRequiredService<IHttpClientFactory>().CreateClient(ServiceHttp.SourceControlClientName);
        client.BaseAddress=new Uri(connection.BaseUrl.TrimEnd('/')+"/");client.DefaultRequestHeaders.Add("PRIVATE-TOKEN",connection.Token);
        var mrPath=$"api/v4/projects/{Uri.EscapeDataString(run.MergeRequest.RepositoryId)}/merge_requests/{run.MergeRequest.Number}";
        using var mr=await GitLabProvider.Get(client,mrPath,ct);
        var sha=mr.RootElement.GetProperty("sha").GetString()!;RepositoryReadGuard.Scope(run.MergeRequest.RepositoryId,sha);
        var pathsList=new List<string>();var diffComplete=false;
        for(var page=1;page<=5;page++)
        {
            using var diff=await RepositoryReadGuard.JsonAsync(client,$"{mrPath}/diffs?per_page=20&page={page}",4194304,ct);
            var items=diff.RootElement.EnumerateArray().ToArray();
            pathsList.AddRange(items.Select(d=>d.GetProperty("new_path").GetString()!).Where(p=>p.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)));
            if(items.Length<20) {diffComplete=true;break;}
        }
        var paths=pathsList.Distinct(StringComparer.Ordinal).Take(100).ToArray();
        var terms=(symbols ?? string.Join(',',paths.Select(System.IO.Path.GetFileNameWithoutExtension))).Split(',',StringSplitOptions.RemoveEmptyEntries).Take(100).ToArray();
        var query=new LexicalQuery(paths,terms,[],10,6000,12);LexicalEvidence.Validate(query);
        if(expectedPath is not null) RepositoryReadGuard.Path(expectedPath);
        var tree=await provider.ReadTreeAtShaAsync(connection,new(run.MergeRequest.RepositoryId,sha,1000,16),ct);
        var focusedInventories=new List<object>();
        if(tree.Coverage!=CoverageState.Complete)
            foreach(var directory in LexicalEvidence.FocusedDirectories(query))
            {
                var focused=await provider.ReadTreeAtShaAsync(connection,new(run.MergeRequest.RepositoryId,sha,1000,8,directory),ct);
                focusedInventories.Add(new {Path=directory,Coverage=focused.Coverage.ToString(),Files=focused.Entries.Count});
                tree=tree with {Coverage=CoverageState.Partial,Entries=tree.Entries.Concat(focused.Entries).DistinctBy(e=>e.Path).ToArray()};
            }
        var candidates=LexicalEvidence.OrderPaths(tree.Entries.Where(e=>e.Path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)).Select(e=>e.Path).Concat(paths)
            .Where(RepositoryContentSafety.AllowsPath),query);
        var chunks=new List<CachedContextChunk>();var failures=0;var reads=0;var failedReads=new List<object>();
        foreach(var path in candidates.Take(query.MaxFileReads))
        {
            var file=await provider.ReadFileAtShaAsync(connection,new(run.MergeRequest.RepositoryId,sha,path,65536),ct);reads++;
            file=RepositoryContentSafety.Filter(file);
            if(file.State!=RepositoryReadState.Found) {failures++;failedReads.Add(new {Path=path,State=file.State.ToString()});continue;}
            var kind=LexicalEvidence.Kind(path,sha,new(connection.Id,run.MergeRequest.RepositoryId,sha));
            var lines=file.Text!.Split('\n').ToList();if(lines[^1].Length==0) lines.RemoveAt(lines.Count-1);
            foreach(var draft in LexicalEvidence.Chunk(path,file.Text,kind))
            {
                var text=string.Join('\n',lines.Skip(draft.StartLine-1).Take(draft.EndLine-draft.StartLine+1))
                    +(draft.EndLine<lines.Count || file.Text.EndsWith('\n')?"\n":"");
                chunks.Add(new(Guid.NewGuid(),path,sha,draft.StartLine,draft.EndLine,kind,ReviewStepStore.Hash(text),file.ContentHash!,text));
            }
        }
        var result=LexicalEvidence.Pack(Guid.Empty,chunks,query,
            diffComplete && tree.Coverage==CoverageState.Complete && candidates.Count<=query.MaxFileReads && failures==0?CoverageState.Complete:CoverageState.Partial,reads);
        using var latest=await GitLabProvider.Get(client,mrPath,ct);var stable=latest.RootElement.GetProperty("sha").GetString()==sha;
        var oracle=expectedPath is null?(bool?)null:result.Chunks.Any(c=>c.Chunk.Path==expectedPath && !paths.Contains(expectedPath,StringComparer.Ordinal));
        Console.WriteLine(JsonSerializer.Serialize(new {Diagnostic="ProviderAndLexicalOnly",run.MergeRequest.RepositoryId,run.MergeRequest.Number,Sha=sha,
            StableHead=stable,DiffInventoryComplete=diffComplete,ChangedPaths=paths,TreeCoverage=tree.Coverage.ToString(),TreeFiles=tree.Entries.Count,FocusedInventories=focusedInventories,result.FileReads,ReadFailures=failures,FailedReads=failedReads,
            Coverage=result.Coverage.ToString(),result.Tokens,ExpectedOutsideDiffFound=oracle,
            Evidence=result.Chunks.Select(c=>new {c.Chunk.Path,c.Chunk.StartLine,c.Chunk.EndLine,c.Chunk.ContentHash,Kind=c.Chunk.Kind.ToString(),c.Score,c.Reasons}),
            result.Limitations,ProductionAclAndCacheTested=false}));
        return stable && failures==0 && result.Chunks.Count>0 && oracle!=false;
    }
}
