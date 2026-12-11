using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record LexicalQuery(IReadOnlyList<string> Paths,IReadOnlyList<string> Symbols,IReadOnlyList<string> Keywords,
    int MaxFiles=10,int MaxTokens=4000,int MaxFileReads=40);
public sealed record RankedContextChunk(CachedContextChunk Chunk,int Score,IReadOnlyList<string> Reasons,int Tokens);
public sealed record LexicalRetrievalResult(Guid SnapshotId,CoverageState Coverage,IReadOnlyList<RankedContextChunk> Chunks,
    int Tokens,int FileReads,IReadOnlyList<string> Limitations);

/// <summary>Lexical candidates are hypotheses, never a semantic call graph or a finding verification.</summary>
public static class LexicalEvidence
{
    private static readonly TimeSpan MatchTimeout=TimeSpan.FromMilliseconds(100);
    private static MatchCollection Matches(string text,string pattern)=>Regex.Matches(text,pattern,RegexOptions.CultureInvariant,MatchTimeout);
    private static string Stem(string path)=>System.IO.Path.GetFileNameWithoutExtension(path);
    private static string Core(string name)=>name.EndsWith("Tests",StringComparison.Ordinal)?name[..^5]:name.EndsWith("Test",StringComparison.Ordinal)?name[..^4]:name;
    public static EvidenceSourceKind Kind(string path,string sha,RepositoryScope scope)
    {
        if(sha!=scope.HeadSha) return EvidenceSourceKind.BaseCode;
        var parts=path.Split('/');
        if(parts.Any(p=>p.Equals("tests",StringComparison.OrdinalIgnoreCase)) || Stem(path).EndsWith("Tests",StringComparison.Ordinal)) return EvidenceSourceKind.Test;
        if(path.EndsWith(".md",StringComparison.OrdinalIgnoreCase) || path.EndsWith(".rst",StringComparison.OrdinalIgnoreCase)) return EvidenceSourceKind.Documentation;
        return EvidenceSourceKind.HeadCode;
    }
    public static void Validate(LexicalQuery query)
    {
        if(query.MaxFiles is <1 or >1000 || query.MaxTokens is <1 or >120000 || query.MaxFileReads is <1 or >1000
            || query.Paths.Count>100 || query.Symbols.Count>100 || query.Keywords.Count>100)
            throw new ArgumentException("سقف جست‌وجو معتبر نیست.");
        foreach(var path in query.Paths) RepositoryReadGuard.Path(path);
        foreach(var term in query.Symbols.Concat(query.Keywords))
            if(!ContractGuard.Text(term,100) || term.Any(char.IsControl)) throw new ArgumentException("عبارت جست‌وجو معتبر نیست.");
    }
    public static IReadOnlyList<string> FocusedDirectories(LexicalQuery query)
    {
        var ancestors=new List<string>();
        foreach(var path in query.Paths.Distinct(StringComparer.Ordinal))
        {
            var parts=path.Split('/');
            for(var up=1;up<=3 && parts.Length-up>=3;up++) ancestors.Add(string.Join('/',parts.Take(parts.Length-up)));
        }
        var chosen=new List<string>();
        foreach(var group in ancestors.GroupBy(p=>p,StringComparer.Ordinal).OrderByDescending(g=>g.Count()*g.Key.Split('/').Length).ThenBy(g=>g.Key,StringComparer.Ordinal))
        {
            if(chosen.Any(p=>group.Key.StartsWith(p+"/",StringComparison.Ordinal) || p.StartsWith(group.Key+"/",StringComparison.Ordinal))) continue;
            chosen.Add(group.Key);if(chosen.Count==2) break;
        }
        return chosen;
    }
    public static IReadOnlyList<string> OrderPaths(IEnumerable<string> paths,LexicalQuery query)
    {
        var ranked=paths.Distinct(StringComparer.Ordinal).OrderByDescending(p=>Rank(p,"",query).Score).ThenBy(p=>p,StringComparer.Ordinal).ToArray();
        var changed=new Queue<string>(ranked.Where(p=>query.Paths.Contains(p,StringComparer.Ordinal)));
        var related=new Queue<string>(ranked.Where(p=>!query.Paths.Contains(p,StringComparer.Ordinal)));var output=new List<string>();
        while(changed.Count+related.Count>0) {if(changed.Count>0) output.Add(changed.Dequeue());if(related.Count>0) output.Add(related.Dequeue());}
        return output;
    }
    public static (int Score,IReadOnlyList<string> Reasons) Rank(string path,string text,LexicalQuery query)
    {
        if(text.Length>0 && !text.Any(char.IsLetterOrDigit)) return(0,[]);
        var reasons=new List<string>();var score=0;
        if(query.Paths.Contains(path,StringComparer.Ordinal)) {score+=100;reasons.Add("changed-path");}
        var stem=Core(Stem(path));
        if(query.Paths.Any(p=>Core(Stem(p))==stem || "I"+Core(Stem(p))==stem || Core(Stem(p))=="I"+stem))
        {score+=50;reasons.Add("related-path");}
        var identifiers=Matches(text,@"[\p{L}_][\p{L}\p{N}_]*").Select(m=>m.Value).ToHashSet(StringComparer.Ordinal);
        foreach(var symbol in query.Symbols.Distinct(StringComparer.Ordinal))
        {
            if(identifiers.Contains(symbol)) {score+=40;reasons.Add("symbol-reference");}
            if(Stem(path).Contains(symbol,StringComparison.Ordinal)) {score+=20;reasons.Add("symbol-path");}
        }
        foreach(var keyword in query.Keywords.Distinct(StringComparer.OrdinalIgnoreCase))
            if(path.Contains(keyword,StringComparison.OrdinalIgnoreCase) || text.Contains(keyword,StringComparison.OrdinalIgnoreCase)) {score+=5;reasons.Add("keyword");}
        return(score,reasons.Distinct(StringComparer.Ordinal).ToArray());
    }
    // Balanced declaration blocks and Markdown sections. Strings/comments are masked before brace matching.
    // Oversized complete blocks are omitted by packing, not silently cut into a false complete symbol.
    public static IReadOnlyList<ContextChunkDraft> Chunk(string path,string text,EvidenceSourceKind kind)
    {
        if(text.Length==0) return [];
        var lines=text.Split('\n').ToList();if(lines[^1].Length==0) lines.RemoveAt(lines.Count-1);
        var ranges=new HashSet<(int Start,int End)>();
        if(kind==EvidenceSourceKind.Documentation)
        {
            var starts=lines.Select((line,i)=>(line,i)).Where(x=>Regex.IsMatch(x.line,@"^#{1,6}\s",RegexOptions.None,MatchTimeout)).Select(x=>x.i).ToList();
            if(starts.Count==0 || starts[0]!=0) starts.Insert(0,0);
            for(var i=0;i<starts.Count;i++) ranges.Add((starts[i]+1,i+1<starts.Count?starts[i+1]:lines.Count));
        }
        else if(path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase))
        {
            // Raw literals need a compiler lexer; use a whole-file block rather than guess their braces.
            if(text.Contains("\"\"\"",StringComparison.Ordinal)) return [new(1,lines.Count,kind)];
            var masked=text.ToCharArray();
            foreach(Match m in Matches(text,"//[^\\n]*|/\\*[\\s\\S]*?\\*/|@\"(?:\"\"|[^\"])*\"|\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'"))
                for(var i=m.Index;i<m.Index+m.Length;i++) if(masked[i]!='\n') masked[i]=' ';
            var clean=new string(masked);var stack=new Stack<(int Offset,int Line)>();var line=1;
            for(var i=0;i<clean.Length;i++)
            {
                if(clean[i]=='\n') line++;
                if(clean[i]=='{') stack.Push((i,line));
                if(clean[i]!='}' || stack.Count==0) continue;
                var open=stack.Pop();var start=open.Offset-1;
                while(start>=0 && clean[start] is not (';' or '{' or '}')) start--;
                start++;while(start<open.Offset && char.IsWhiteSpace(clean[start])) start++;
                var declaration=clean[start..open.Offset].Trim();var startLine=1+clean[..start].Count(c=>c=='\n');
                if(Regex.IsMatch(declaration,@"\b(class|interface|struct|record|enum)\s+|\b(public|private|internal|protected)\b.*\(|\b[A-Za-z_]\w*\s+\w+\s*\(",RegexOptions.Singleline,MatchTimeout))
                    ranges.Add((Math.Max(1,startLine),line));
            }
        }
        if(ranges.Count==0 || ranges.Count>256) return [new(1,lines.Count,kind)];
        // Retain complete leaf symbols and the gaps between them, without storing overlapping class copies.
        var leaves=ranges.Where(r=>!ranges.Any(other=>other!=r && other.Start>=r.Start && other.End<=r.End))
            .OrderBy(r=>r.Start).ThenBy(r=>r.End).ToArray();
        var sections=new List<ContextChunkDraft>();var next=1;
        foreach(var leaf in leaves)
        {
            if(leaf.Start<next) continue;
            if(leaf.Start>next) sections.Add(new(next,leaf.Start-1,kind));
            sections.Add(new(leaf.Start,leaf.End,kind));next=leaf.End+1;
        }
        if(next<=lines.Count) sections.Add(new(next,lines.Count,kind));
        return sections.Count>256 ? [new(1,lines.Count,kind)] : sections;
    }
    public static LexicalRetrievalResult Pack(Guid snapshot,IEnumerable<CachedContextChunk> chunks,LexicalQuery query,CoverageState coverage,int reads)
    {
        Validate(query);var candidates=chunks.DistinctBy(c=>(c.Sha,c.Path,c.StartLine,c.EndLine,c.ContentHash))
            .Select(c=>{var rank=Rank(c.Path,c.Text,query);return new RankedContextChunk(c,rank.Score,rank.Reasons,Encoding.UTF8.GetByteCount(c.Text)+Encoding.UTF8.GetByteCount(c.Path)+128);})
            .Where(c=>c.Score>0).OrderByDescending(c=>c.Score).ThenBy(c=>c.Tokens).ThenBy(c=>c.Chunk.Path,StringComparer.Ordinal).ThenBy(c=>c.Chunk.StartLine).ThenBy(c=>c.Chunk.EndLine).ToArray();
        var changed=new Queue<RankedContextChunk>(candidates.Where(c=>query.Paths.Contains(c.Chunk.Path,StringComparer.Ordinal)));
        var related=new Queue<RankedContextChunk>(candidates.Where(c=>!query.Paths.Contains(c.Chunk.Path,StringComparer.Ordinal)));
        var diversified=new List<RankedContextChunk>();
        while(changed.Count+related.Count>0) {if(changed.Count>0) diversified.Add(changed.Dequeue());if(related.Count>0) diversified.Add(related.Dequeue());}
        var chosen=new List<RankedContextChunk>();var files=new HashSet<string>(StringComparer.Ordinal);var tokens=0;var omitted=false;
        foreach(var candidate in diversified)
        {
            if(chosen.Any(c=>c.Chunk.Path==candidate.Chunk.Path && c.Chunk.Sha==candidate.Chunk.Sha && c.Chunk.StartLine<=candidate.Chunk.EndLine && candidate.Chunk.StartLine<=c.Chunk.EndLine)) continue;
            if(candidate.Tokens>(AdaptiveExecutionContext.Current?.ChunkSize ?? int.MaxValue) || tokens+candidate.Tokens>query.MaxTokens || !files.Contains(candidate.Chunk.Path) && files.Count>=query.MaxFiles) {omitted=true;continue;}
            chosen.Add(candidate);files.Add(candidate.Chunk.Path);tokens+=candidate.Tokens;
        }
        var limitations=new List<string>{"LexicalCandidatesNotSemanticProof"};
        if(coverage!=CoverageState.Complete) limitations.Add("IncompleteSearch");
        if(omitted) {coverage=CoverageState.Partial;limitations.Add("EvidenceBudget");}
        return new(snapshot,coverage,chosen,tokens,reads,limitations);
    }
}

public sealed class LexicalRepositoryRetriever(RepositorySourceReader source,RepositoryEvidenceStore cache,RepositoryPolicyResolver policies)
{
    public const int IndexVersion=2;
    public async Task<LexicalRetrievalResult> RetrieveAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha,LexicalQuery query,CancellationToken ct)
    {
        LexicalEvidence.Validate(query);query=query with {Paths=query.Paths.ToArray(),Symbols=query.Symbols.ToArray(),Keywords=query.Keywords.ToArray()};
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        if(!policy.Policy.Enabled) throw new UnauthorizedAccessException("بازیابی غیرفعال است.");
        query=query with {MaxFiles=Math.Min(query.MaxFiles,policy.Policy.MaxFiles),MaxTokens=Math.Min(query.MaxTokens,policy.Policy.MaxTokens),MaxFileReads=Math.Min(query.MaxFileReads,policy.Policy.MaxFiles)};
        var snapshot=cache.FindSnapshot(user,policy,sha,IndexVersion);
        if(snapshot?.State==RepositorySnapshotState.Invalidated) throw new InvalidOperationException("snapshot نامعتبر است.");
        var reads=0;var coverage=CoverageState.Complete;
        if(snapshot?.State!=RepositorySnapshotState.Complete)
        {
            var tree=await source.ReadTreeAsync(user,policy,sha,ct);
            if(tree.Coverage!=CoverageState.Complete)
                foreach(var directory in LexicalEvidence.FocusedDirectories(query))
                {
                    var focused=await source.ReadTreeAsync(user,policy,sha,ct,directory);
                    var entries=tree.Entries.Concat(focused.Entries).DistinctBy(e=>e.Path).ToDictionary(e=>e.Path,StringComparer.Ordinal);
                    tree=tree with {Coverage=CoverageState.Partial,Entries=LexicalEvidence.OrderPaths(entries.Keys,query).Take(policy.Policy.MaxFiles).Select(p=>entries[p]).ToArray()};
                }
            // A truncated/unavailable inventory must not prevent bounded reads of explicit known paths.
            var knownPaths=query.Paths.Where(policy.AllowsPath).Where(p=>!tree.Entries.Any(e=>e.Path==p)).Distinct(StringComparer.Ordinal).ToArray();
            if(knownPaths.Length>0)
            {
                var entries=tree.Entries.Concat(knownPaths.Select(p=>new RepositoryTreeEntry(p,"",null))).ToDictionary(e=>e.Path,StringComparer.Ordinal);
                tree=tree with {Coverage=CoverageState.Partial,Entries=LexicalEvidence.OrderPaths(entries.Keys,query).Take(policy.Policy.MaxFiles).Select(p=>entries[p]).ToArray()};
            }
            try {snapshot=cache.Begin(user,policy,tree,IndexVersion);}
            catch(Microsoft.Data.SqlClient.SqlException ex) when(ex.Number==51041 && snapshot is not null)
            {
                var retained=LexicalEvidence.Pack(snapshot.Id,cache.ReadChunks(user,policy,snapshot.Id),query,CoverageState.Partial,0);
                ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
                return retained with {Limitations=retained.Limitations.Concat(["CacheCapacity"]).ToArray()};
            }
            coverage=tree.Coverage;
            var cached=cache.ReadChunks(user,policy,snapshot.Id).Select(c=>c.Path).ToHashSet(StringComparer.Ordinal);
            var candidates=LexicalEvidence.OrderPaths(tree.Entries.Where(e=>!cached.Contains(e.Path)).Select(e=>e.Path),query);
            foreach(var path in candidates.Take(query.MaxFileReads))
            {
                ct.ThrowIfCancellationRequested();var kind=LexicalEvidence.Kind(path,sha,policy.Scope);
                if(!policy.Policy.Sources.Contains(kind)) {coverage=CoverageState.Partial;continue;}
                var file=await source.ReadFileAsync(user,policy,sha,path,65536,ct,kind);reads++;
                cache.PutFile(user,policy,snapshot.Id,file,file.State==RepositoryReadState.Found?LexicalEvidence.Chunk(file.Path,file.Text!,kind):[]);
                if(file.State is not (RepositoryReadState.Found or RepositoryReadState.Missing)) coverage=CoverageState.Partial;
            }
            snapshot=cache.ReadSnapshot(user,policy,snapshot.Id);
            if(snapshot.State!=RepositorySnapshotState.Complete || candidates.Count>query.MaxFileReads) coverage=CoverageState.Partial;
        }
        var result=LexicalEvidence.Pack(snapshot.Id,cache.ReadChunks(user,policy,snapshot.Id),query,coverage,reads);
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);return result;
    }
}
