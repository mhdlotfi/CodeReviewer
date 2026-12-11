using System.Security.Claims;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public interface IEvaluatedSemanticRepositoryAdapter:IOptionalRepositoryAdapter
{
    string VersionFingerprint {get;}
    bool UsesExternalEmbedding {get;}
}

public sealed class SemanticRetrievalAdmission(IndependentEvaluator evaluator,RepositoryPolicyResolver policies,IConfiguration config)
{
    public bool Requested=>config.GetValue<bool>("Retrieval:Semantic:Enabled");
    public static string ConfigurationHash(AuthorizedRetrievalPolicy policy,IEvaluatedSemanticRepositoryAdapter adapter)
        =>ReviewStepStore.Hash(JsonSerializer.Serialize(new{Mode="SemanticPathCandidatesWithLexicalWitnesses",policy.Scope.ConnectionId,policy.Scope.RepositoryId,
            Sources=policy.Policy.Sources.Order().ToArray(),policy.Policy.ExcludedPrefixes,policy.Policy.MaxFiles,policy.Policy.MaxTokens,adapter.VersionFingerprint,adapter.UsesExternalEmbedding}));
    public bool Allows(ClaimsPrincipal user,AuthorizedRetrievalPolicy policy,IEvaluatedSemanticRepositoryAdapter adapter)
    {
        policies.Revalidate(user,policy);
        if(adapter.Kind!=OptionalRepositoryAdapterKind.Semantic || !ContractGuard.Hash(adapter.VersionFingerprint)
            || !config.GetValue<bool>("Retrieval:Semantic:Enabled") || adapter.UsesExternalEmbedding && !config.GetValue<bool>("Retrieval:Semantic:ExternalEmbeddingOptIn")
            || !Guid.TryParse(config["Retrieval:Semantic:DatasetId"],out var dataset) || !Guid.TryParse(config["Retrieval:Semantic:EvaluationId"],out var evaluation))return false;
        try
        {
            var outcome=evaluator.Read(user,policy,evaluation,dataset);
            return outcome is not null && outcome.Gate.State==EvaluationGateState.Eligible && !outcome.PublicationAllowed && outcome.CandidateDefinition?.Semantic==true
                && outcome.Candidate.RetrievalPrecision.Value is { } precision && outcome.Baseline.RetrievalPrecision.Value is { } baselinePrecision && precision>=baselinePrecision
                && outcome.Candidate.RetrievalRecall.Value is { } recall && outcome.Baseline.RetrievalRecall.Value is { } baselineRecall && recall>=baselineRecall
                && outcome.CandidateDefinition.ConfigurationHash==ConfigurationHash(policy,adapter);
        }
        catch(UnauthorizedAccessException){return false;}
    }
}

public interface ISemanticRepositoryPathIndex
{
    Task<IReadOnlyList<string>> FindAsync(RepositoryScope scope,string sha,LexicalQuery query,CancellationToken ct);
}

// The optional index proposes paths. Actual snippets, hashes and citations still come through authorized lexical/source reads.
public sealed class EvaluatedSemanticRepositoryAdapter(ISemanticRepositoryPathIndex index,string versionFingerprint,bool usesExternalEmbedding=false):IEvaluatedSemanticRepositoryAdapter
{
    public OptionalRepositoryAdapterKind Kind=>OptionalRepositoryAdapterKind.Semantic;
    public string VersionFingerprint {get;}=versionFingerprint;
    public bool UsesExternalEmbedding {get;}=usesExternalEmbedding;
    public async Task<OptionalAdapterCandidates> FindAsync(RepositoryScope scope,string sha,LexicalQuery query,CancellationToken ct)
    {
        if(!ContractGuard.Hash(VersionFingerprint))throw new InvalidOperationException("نسخهٔ semantic index معتبر نیست.");
        var paths=await index.FindAsync(scope,sha,query,ct);ct.ThrowIfCancellationRequested();return new(scope,sha,paths);
    }
}
