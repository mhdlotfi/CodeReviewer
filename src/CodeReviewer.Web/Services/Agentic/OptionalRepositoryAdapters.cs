using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public enum OptionalRepositoryAdapterKind { Roslyn, WorkItem, Semantic }
public enum OptionalRepositoryAdapterState { Disabled, Unavailable, Available }
public sealed record OptionalAdapterDiagnostic(OptionalRepositoryAdapterKind Kind,OptionalRepositoryAdapterState State,string Reason);
// Adapters suggest paths, never trusted source text, business authority or verified findings.
public sealed record OptionalAdapterCandidates(RepositoryScope Scope,string Sha,IReadOnlyList<string> Paths);
public interface IOptionalRepositoryAdapter
{
    OptionalRepositoryAdapterKind Kind {get;}
    Task<OptionalAdapterCandidates> FindAsync(RepositoryScope scope,string sha,LexicalQuery query,CancellationToken ct);
}
public sealed record OptionalRetrievalResult(LexicalRetrievalResult Lexical,CoverageState Coverage,IReadOnlyList<OptionalAdapterDiagnostic> Adapters);

public static class OptionalRetrievalFallback
{
    public static async Task<OptionalRetrievalResult> RunAsync(RepositoryScope scope,string sha,LexicalQuery query,
        IReadOnlySet<OptionalRepositoryAdapterKind> requested,IEnumerable<IOptionalRepositoryAdapter> adapters,
        Func<string,bool> allowsPath,Func<LexicalQuery,CancellationToken,Task<LexicalRetrievalResult>> lexical,CancellationToken ct,bool semanticAdmitted=false)
    {
        ct.ThrowIfCancellationRequested();scope.Validate();LexicalEvidence.Validate(query);
        if(sha!=scope.HeadSha && sha!=scope.BaseSha) throw new UnauthorizedAccessException("SHA خارج از محدوده است.");
        if(requested.Any(k=>!Enum.IsDefined(k))) throw new ArgumentException("نوع adapter معتبر نیست.");
        var providers=adapters.ToArray();var diagnostics=new List<OptionalAdapterDiagnostic>();var paths=query.Paths.ToList();
        var partial=false;
        foreach(var kind in Enum.GetValues<OptionalRepositoryAdapterKind>())
        {
            ct.ThrowIfCancellationRequested();
            if(kind==OptionalRepositoryAdapterKind.Semantic && !semanticAdmitted || !requested.Contains(kind))
            {
                diagnostics.Add(new(kind,OptionalRepositoryAdapterState.Disabled,kind==OptionalRepositoryAdapterKind.Semantic?"EvaluationGateRequired":"NotRequested"));
                partial|=requested.Contains(kind);continue;
            }
            var matches=providers.Where(p=>p.Kind==kind).ToArray();
            if(matches.Length!=1) {diagnostics.Add(new(kind,OptionalRepositoryAdapterState.Unavailable,matches.Length==0?"NotInstalled":"AmbiguousRegistration"));partial=true;continue;}
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(2));
            OptionalAdapterCandidates candidates;
            try {candidates=await matches[0].FindAsync(scope,sha,query,timeout.Token).WaitAsync(timeout.Token);}
            catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or TimeoutException or OperationCanceledException)
            {diagnostics.Add(new(kind,OptionalRepositoryAdapterState.Unavailable,"LookupUnavailable"));partial=true;continue;}
            ct.ThrowIfCancellationRequested();
            if(candidates.Scope!=scope || candidates.Sha!=sha || candidates.Paths.Count>100)
                throw new UnauthorizedAccessException("نتیجهٔ adapter خارج از محدوده است.");
            foreach(var path in candidates.Paths)
            {
                RepositoryReadGuard.Path(path);
                if(!allowsPath(path)) throw new UnauthorizedAccessException("مسیر adapter مجاز نیست.");
                if(!paths.Contains(path,StringComparer.Ordinal)) {if(paths.Count<100) paths.Add(path);else partial=true;}
            }
            diagnostics.Add(new(kind,OptionalRepositoryAdapterState.Available,"PathCandidatesOnly"));
        }
        var result=await lexical(query with {Paths=paths.ToArray()},ct);ct.ThrowIfCancellationRequested();
        // Preserve an unavailable lexical source; optional absence cannot invent a successful review.
        var coverage=partial && result.Coverage==CoverageState.Complete?CoverageState.Partial:result.Coverage;
        return new(result,coverage,diagnostics);
    }
}

public sealed class OptionalRepositoryRetriever(LexicalRepositoryRetriever lexical,RepositoryPolicyResolver policies,IEnumerable<IOptionalRepositoryAdapter> adapters,SemanticRetrievalAdmission? semantic=null)
{
    public async Task<OptionalRetrievalResult> RetrieveAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,string sha,LexicalQuery query,
        CancellationToken ct,IReadOnlySet<OptionalRepositoryAdapterKind>? requested=null)
    {
        policies.Revalidate(user,policy);
        requested ??= semantic?.Requested==true?new HashSet<OptionalRepositoryAdapterKind>{OptionalRepositoryAdapterKind.Semantic}:new HashSet<OptionalRepositoryAdapterKind>();
        var installed=adapters.ToArray();var evaluated=installed.OfType<IEvaluatedSemanticRepositoryAdapter>().Where(a=>a.Kind==OptionalRepositoryAdapterKind.Semantic).ToArray();
        var admitted=requested?.Contains(OptionalRepositoryAdapterKind.Semantic)==true && evaluated.Length==1 && semantic?.Allows(user,policy,evaluated[0])==true;
        var result=await OptionalRetrievalFallback.RunAsync(policy.Scope,sha,query,requested ?? new HashSet<OptionalRepositoryAdapterKind>(),installed,
            policy.AllowsPath,(q,token)=>{policies.Revalidate(user,policy);return lexical.RetrieveAsync(user,policy,sha,q,token);},ct,admitted);
        if(admitted && semantic?.Allows(user,policy,evaluated[0])!=true)throw new UnauthorizedAccessException("شاهد gate semantic لغو شده است.");
        policies.Revalidate(user,policy);return result;
    }
}
