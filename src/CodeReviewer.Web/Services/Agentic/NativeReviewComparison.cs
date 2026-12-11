using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record FindingIdentityV1(string Scope, string Kind, string Category, string EvidenceKey,
    string PreconditionKey, string SymbolKey) : IAgentContract
{
    public void Validate() => ContractGuard.Require(ContractGuard.Text(Scope, 300) && ContractGuard.Text(Kind, 100)
        && ContractGuard.Text(Category, 100) && ContractGuard.Text(EvidenceKey, 1000)
        && ContractGuard.Text(PreconditionKey, 1000) && ContractGuard.Text(SymbolKey, 300), "هویت finding معتبر نیست.");
}

public static class NativeFindingIdentity
{
    public const int Version = 1;
    public static string Create(FindingIdentityV1 identity)
    {
        identity.Validate();
        var canonical = new FindingIdentityV1(N(identity.Scope), N(identity.Kind), N(identity.Category),
            N(identity.EvidenceKey), N(identity.PreconditionKey), N(identity.SymbolKey));
        return ReviewInputIdentity.Hash(JsonSerializer.Serialize(new { Version, canonical.Scope, canonical.Kind,
            canonical.Category, canonical.EvidenceKey, canonical.PreconditionKey, canonical.SymbolKey }));
    }
    private static string N(string value) => string.Join(' ', value.Replace("\r\n", "\n", StringComparison.Ordinal)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Normalize().ToUpperInvariant();
}

public sealed record ComparableFinding(string Identity, string Path, string Precondition, bool Visible = true);
public sealed record FindingComparison(string Identity, FindingComparisonState State, ComparableFinding? Before, ComparableFinding? After);
public sealed record RenameEvidence(string Provider, string OldPath, string NewPath, string OldContentHash, string NewContentHash);

public static class RenameIdentityMatcher
{
    public static IReadOnlyDictionary<string, string> ValidatedMap(IEnumerable<RenameEvidence> evidence)
    {
        var candidates = evidence.Where(x => x.Provider is "GitLab" or "GitHub" && ContractGuard.Path(x.OldPath) && ContractGuard.Path(x.NewPath)
            && ContractGuard.Hash(x.OldContentHash) && x.OldContentHash == x.NewContentHash).ToArray();
        var ambiguousOld = candidates.GroupBy(x => x.OldPath).Where(x => x.Select(y => y.NewPath).Distinct().Count() != 1).Select(x => x.Key).ToHashSet();
        var ambiguousNew = candidates.GroupBy(x => x.NewPath).Where(x => x.Select(y => y.OldPath).Distinct().Count() != 1).Select(x => x.Key).ToHashSet();
        return candidates.Where(x => !ambiguousOld.Contains(x.OldPath) && !ambiguousNew.Contains(x.NewPath))
            .GroupBy(x => x.OldPath).ToDictionary(x => x.Key, x => x.Single().NewPath, StringComparer.Ordinal);
    }
}

public static class FindingComparisonClassifier
{
    public static IReadOnlyList<FindingComparison> Compare(IEnumerable<ComparableFinding> before, IEnumerable<ComparableFinding> after,
        IReadOnlySet<string> reviewedPaths, IReadOnlyDictionary<string, string>? renameMap = null)
    {
        renameMap ??= new Dictionary<string, string>();
        var old = before.Where(x => x.Visible).GroupBy(x => x.Identity).ToDictionary(x => x.Key, x => x.Single());
        var current = after.Where(x => x.Visible).GroupBy(x => x.Identity).ToDictionary(x => x.Key, x => x.Single());
        var result = new List<FindingComparison>();
        foreach (var id in old.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
        {
            old.TryGetValue(id, out var a); current.TryGetValue(id, out var b);
            var state = a is null ? FindingComparisonState.New : b is not null ? FindingComparisonState.Persisting
                : reviewedPaths.Contains(renameMap.GetValueOrDefault(a.Path, a.Path)) ? FindingComparisonState.Resolved : FindingComparisonState.NotReviewed;
            result.Add(new(id, state, a, b));
        }
        return result;
    }
}
