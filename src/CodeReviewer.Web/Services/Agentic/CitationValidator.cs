using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record CitationClaim(Guid EvidenceId,EvidenceSourceKind Kind,string Path,int StartLine,int EndLine,string SourceVersion,string ContentHash,string Quote,bool Deletion=false);
public sealed record CitationValidation(bool ValidWitness,bool CanSupportVerification,bool CanInline,string Reason);
public sealed class CitationValidator(RepositoryEvidenceStore cache,RepositoryPolicyResolver policies)
{
    // The host supplies its current-head observer and frozen added-line map; neither comes from model output.
    public async Task<CitationValidation> ValidateAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid run,CitationClaim claim,
        Func<CancellationToken,Task<string?>> observeHead,IReadOnlyDictionary<string,IReadOnlySet<int>> addedLines,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        async Task<string?> Observe()
        {
            try {return await observeHead(ct);}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested) {return null;}
            catch(Exception ex) when(ex is HttpRequestException or InvalidOperationException) {return null;}
        }
        var current=await Observe();if(current!=policy.Scope.HeadSha) return new(false,false,false,current is null?"HeadUnavailable":"StaleHead");
        (EvidenceChunk Evidence,CachedContextChunk Chunk) resolved;
        try {resolved=cache.ResolveEvidence(user,policy,run,claim.EvidenceId);}catch(UnauthorizedAccessException) {return new(false,false,false,"MissingAuthorizedWitness");}
        var evidence=resolved.Evidence;var chunk=resolved.Chunk;
        if(claim.Kind!=evidence.Kind || claim.Path!=evidence.Path || claim.SourceVersion!=evidence.SourceVersion || claim.ContentHash!=evidence.Content.ContentHash)
            return new(false,false,false,"ProvenanceMismatch");
        if(claim.StartLine<chunk.StartLine || claim.EndLine>chunk.EndLine || claim.EndLine<claim.StartLine) return new(false,false,false,"InvalidLines");
        var lines=chunk.Text.Split('\n').ToList();if(lines[^1].Length==0) lines.RemoveAt(lines.Count-1);
        var offset=claim.StartLine-chunk.StartLine;var count=claim.EndLine-claim.StartLine+1;
        var quote=string.Join('\n',lines.Skip(offset).Take(count))+(offset+count<lines.Count || chunk.Text.EndsWith('\n')?"\n":"");
        if(string.IsNullOrWhiteSpace(claim.Quote) || claim.Quote!=quote) return new(false,false,false,"QuoteMismatch");
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        current=await Observe();if(current!=policy.Scope.HeadSha) return new(false,false,false,current is null?"HeadUnavailable":"StaleHead");
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        // The head observer awaits external I/O; the cached witness may have been invalidated meanwhile.
        try {cache.ResolveEvidence(user,policy,run,claim.EvidenceId);}catch(UnauthorizedAccessException) {return new(false,false,false,"MissingAuthorizedWitness");}
        var headCode=evidence.Kind is EvidenceSourceKind.HeadCode or EvidenceSourceKind.Test;
        var inline=!claim.Deletion && headCode && addedLines.TryGetValue(claim.Path,out var added) && added.Contains(claim.StartLine);
        // Existence of a quote is not a verified defect. Deletion additionally needs independent current-head/absence evidence.
        return new(true,!claim.Deletion && headCode,inline,claim.Deletion || evidence.Kind==EvidenceSourceKind.BaseCode?"DeletionNeedsCurrentWitness":"ValidQuoteNotVerifiedFinding");
    }
}
