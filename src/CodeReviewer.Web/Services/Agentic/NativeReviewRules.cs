using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewRuleDefinition(string Id, string Text, IReadOnlyList<string> PathGlobs, ReviewRuleMergeMode MergeMode) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Enum(MergeMode); ContractGuard.Items(PathGlobs);
        ContractGuard.Require(ContractGuard.Text(Id, 100) && ContractGuard.Text(Text, 8000) && PathGlobs.Count <= 64
            && PathGlobs.All(ValidGlob), "قاعدهٔ review معتبر نیست.");
    }

    public static bool ValidGlob(string value) => ContractGuard.Text(value, 300) && !value.StartsWith('/')
        && !value.Contains("..", StringComparison.Ordinal) && !value.Contains('\\') && !Path.IsPathRooted(value);
}

public sealed record ReviewRuleSnapshotContract(Guid Id, ReviewRuleLayer Layer, ReviewRuleAuthority Authority,
    int Version, IReadOnlyList<ReviewRuleDefinition> Rules, string SourceVersion, Guid? SupersedesId = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Enum(Layer); ContractGuard.Enum(Authority); ContractGuard.Items(Rules);
        ContractGuard.Require(Version > 0 && Rules.Count <= 128 && ContractGuard.Text(SourceVersion, 200)
            && Rules.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == Rules.Count
            && (SupersedesId is null || SupersedesId != Id), "snapshot قواعد معتبر نیست.");
        foreach (var rule in Rules) rule.Validate();
    }
}

public sealed record ResolvedReviewRules(string Fingerprint, IReadOnlyList<ReviewRuleDefinition> Rules,
    IReadOnlyList<string> Trace) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Require(ContractGuard.Hash(Fingerprint), "اثر انگشت قواعد معتبر نیست.");
        ContractGuard.Items(Rules); ContractGuard.Items(Trace);
        foreach (var rule in Rules) rule.Validate();
    }
}

public static class ReviewRuleResolver
{
    public static ResolvedReviewRules Resolve(IEnumerable<ReviewRuleSnapshotContract> snapshots)
    {
        var ordered = snapshots.OrderBy(x => x.Layer).ThenBy(x => x.Version).ThenBy(x => x.Id).ToArray();
        foreach (var snapshot in ordered) snapshot.Validate();
        var effective = new Dictionary<string, ReviewRuleDefinition>(StringComparer.Ordinal);
        var trace = new List<string>();
        foreach (var snapshot in ordered)
        {
            foreach (var rule in snapshot.Rules.OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                if (rule.MergeMode == ReviewRuleMergeMode.Replace || !effective.TryGetValue(rule.Id, out var lower))
                    effective[rule.Id] = Canonical(rule);
                else
                    effective[rule.Id] = Canonical(rule with
                    {
                        Text = lower.Text + "\n" + rule.Text,
                        PathGlobs = lower.PathGlobs.Concat(rule.PathGlobs).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
                    });
                trace.Add($"{snapshot.Layer}:{snapshot.Version}:{rule.Id}:{rule.MergeMode}");
            }
        }
        var rules = effective.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
        var material = JsonSerializer.Serialize(rules.Select(x => new { x.Id, x.Text, Globs = x.PathGlobs, Mode = x.MergeMode.ToString() }));
        return new(ReviewInputIdentity.Hash(material), rules, trace);
    }

    public static IReadOnlySet<int> AffectedItems(ResolvedReviewRules previous, ResolvedReviewRules current,
        IEnumerable<ReviewSelectionDecision> items)
    {
        if (previous.Fingerprint == current.Fingerprint) return new HashSet<int>();
        var old = previous.Rules.ToDictionary(x => x.Id); var now = current.Rules.ToDictionary(x => x.Id);
        var changed = old.Keys.Union(now.Keys).Where(id => !old.TryGetValue(id, out var a) || !now.TryGetValue(id, out var b) || a != b)
            .SelectMany(id => old.GetValueOrDefault(id)?.PathGlobs ?? []).Concat(
                old.Keys.Union(now.Keys).Where(id => !old.TryGetValue(id, out var a) || !now.TryGetValue(id, out var b) || a != b)
                    .SelectMany(id => now.GetValueOrDefault(id)?.PathGlobs ?? [])).Distinct(StringComparer.Ordinal).ToArray();
        return items.Where(item => changed.Length == 0 || changed.Any(glob => ReviewSelector.Glob(glob, item.Path))).Select(x => x.Index).ToHashSet();
    }

    private static ReviewRuleDefinition Canonical(ReviewRuleDefinition rule) => rule with
    {
        Id = rule.Id.Trim().Normalize(), Text = rule.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Normalize(),
        PathGlobs = rule.PathGlobs.Select(ReviewInputIdentity.NormalizePath).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
    };
}
