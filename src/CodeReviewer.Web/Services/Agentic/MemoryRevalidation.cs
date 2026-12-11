using System.Security.Claims;
namespace CodeReviewer.Web.Services.Agentic;
public enum MemoryPreconditionState { Unknown, StillApplies, Resolved }
public sealed record MemoryPreconditionProof(MemoryPreconditionState State,string HeadSha,string FileHash,string RuleSnapshotHash,string Witness);
public interface IMemoryPreconditionVerifier {Task<MemoryPreconditionProof?> CheckAsync(MemorySearchHit historical,RepositoryFileResult current,string ruleSnapshotHash,CancellationToken ct);}
public sealed record MemoryRevalidationResult(Guid MemoryId,string HeadSha,string? FileHash,string RuleSnapshotHash,string Status)
{public bool VerifiedFinding=>false;public bool CanRepeatFinding=>false;public bool CanSuppressInvestigation=>false;}
public sealed class MemoryRevalidator(ReviewMemorySearch search,RepositorySourceReader reader,RepositoryPolicyResolver policies,BusinessRuleStore rules,IEnumerable<IMemoryPreconditionVerifier> verifiers)
{
    public async Task<MemoryRevalidationResult> RevalidateAsync(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,Guid memoryId,string path,Func<CancellationToken,Task<string?>> observeHead,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);
        async Task<string?> Observe(){try{return await observeHead(ct);}catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or InvalidOperationException or OperationCanceledException){return null;}}
        var head=await Observe();if(head!=policy.Scope.HeadSha)return new(memoryId,policy.Scope.HeadSha,null,"Unknown",head is null?"HeadUnavailable":"StaleHead");
        MemorySearchHit? Resolve()=>search.Search(user,policy,new([path],[],[],[],[],[],100,policy.Policy.MaxTokens)).Hits.SingleOrDefault(h=>h.Entry.Id==memoryId);
        var hit=Resolve();if(hit is null)return new(memoryId,policy.Scope.HeadSha,null,"Unknown","MemoryUnavailableOrSuperseded");
        string RuleHash()=>policy.Policy.Sources.Contains(EvidenceSourceKind.BusinessRule)?ReviewStepStore.Hash(System.Text.Json.JsonSerializer.Serialize(rules.Read(user,policy).GroupBy(r=>r.RuleId).Select(g=>g.MaxBy(r=>r.Version)!).OrderBy(r=>r.RuleId).Select(r=>new{r.RuleId,r.Version,r.ContentHash,r.Authority}))):"Unknown";
        var ruleHash=RuleHash();
        var file=await reader.ReadFileAsync(user,policy,policy.Scope.HeadSha,path,65536,ct,LexicalEvidence.Kind(path,policy.Scope.HeadSha,policy.Scope));
        if(file.State!=RepositoryReadState.Found)return new(memoryId,policy.Scope.HeadSha,null,ruleHash,"CurrentWitnessUnavailable");
        var validators=verifiers.ToArray();MemoryPreconditionProof? proof=null;
        if(validators.Length==1){using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(5));try{proof=await validators[0].CheckAsync(hit,file,ruleHash,timeout.Token).WaitAsync(timeout.Token);}catch(Exception ex) when(!ct.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or InvalidOperationException){}}
        ct.ThrowIfCancellationRequested();policies.Revalidate(user,policy);head=await Observe();if(head!=policy.Scope.HeadSha)return new(memoryId,policy.Scope.HeadSha,null,ruleHash,head is null?"HeadUnavailable":"StaleHead");
        if(Resolve() is null)return new(memoryId,policy.Scope.HeadSha,file.ContentHash,ruleHash,"MemoryChanged");
        if(RuleHash()!=ruleHash)return new(memoryId,policy.Scope.HeadSha,file.ContentHash,ruleHash,"RuleChangedNeedsInvestigation");
        var valid=proof is not null && Enum.IsDefined(proof.State) && proof.HeadSha==policy.Scope.HeadSha && proof.FileHash==file.ContentHash && ruleHash!="Unknown" && proof.RuleSnapshotHash==ruleHash && !string.IsNullOrWhiteSpace(proof.Witness) && file.Text!.Contains(proof.Witness,StringComparison.Ordinal);
        return new(memoryId,policy.Scope.HeadSha,file.ContentHash,ruleHash,valid?proof!.State switch {MemoryPreconditionState.Resolved=>"ResolvedDoNotRepeat",MemoryPreconditionState.StillApplies=>"NeedsCurrentFindingVerification",_=>"NeedsInvestigation"}:"NeedsInvestigation");
    }
}
