using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewGroupingLimits(int MaxFiles = 8, long MaxTokens = 48000, int MaxGroups = 128)
{
    public void Validate()
    {
        if (MaxFiles is < 1 or > 64 || MaxTokens is < 1000 or > 1_000_000 || MaxGroups is < 1 or > 256)
            throw new ArgumentException("محدودهٔ grouping معتبر نیست.");
    }
}

public sealed record ReviewGroupingItem(int Index, string Path, long EstimatedTokens, string? PreviousPath = null);
public sealed record ReviewGroupingSuggestion(string Label, IReadOnlyList<int> ItemIndexes);
public sealed record ReviewGroupingModelItem(int Index, string PathClass, int ChurnBucket) : IAgentContract
{
    public void Validate() => ContractGuard.Require(Index >= 0 && ContractGuard.Text(PathClass, 50) && ChurnBucket is >= 0 and <= 10, "item قرارداد grouping معتبر نیست.");
}
public sealed record ReviewGroupingModelRequest(IReadOnlyList<ReviewGroupingModelItem> Items, int MaxGroups, int MaxFilesPerGroup) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Items(Items); ContractGuard.Require(Items.Count > 0 && Items.Count <= 256 && Items.Select(x => x.Index).Distinct().Count() == Items.Count
            && MaxGroups is >= 1 and <= 256 && MaxFilesPerGroup is >= 1 and <= 64, "درخواست grouping معتبر نیست.");
        foreach (var item in Items) item.Validate();
    }
}

public static class ReviewGroupPlanner
{
    public static IReadOnlyList<ReviewGroupContract> Plan(IReadOnlyList<ReviewGroupingItem> items, ReviewGroupingLimits? limits = null)
    {
        limits ??= new(); limits.Validate();
        if (items.Count == 0) return [];
        if (items.Select(x => x.Index).Distinct().Count() != items.Count) throw new ArgumentException("index grouping تکراری است.");
        foreach (var item in items)
            if (!ContractGuard.Path(ReviewInputIdentity.NormalizePath(item.Path)) || item.EstimatedTokens < 0) throw new ArgumentException("item grouping معتبر نیست.");

        var buckets = items.OrderBy(x => x.Index).GroupBy(x => StrategyKey(x, items), StringComparer.Ordinal).OrderBy(x => x.Key, StringComparer.Ordinal);
        var planned = new List<ReviewGroupContract>();
        foreach (var bucket in buckets)
        {
            var chunk = new List<ReviewGroupingItem>(); long tokens = 0;
            foreach (var item in bucket)
            {
                if (chunk.Count > 0 && (chunk.Count >= limits.MaxFiles || tokens + item.EstimatedTokens > limits.MaxTokens)) Flush();
                chunk.Add(item); tokens += item.EstimatedTokens;
            }
            Flush();

            void Flush()
            {
                if (chunk.Count == 0) return;
                if (planned.Count >= limits.MaxGroups) throw new ReviewPipelineException(ReviewPipelineFailureClass.Budget, "GroupLimit", "تعداد گروه‌ها بیش از سقف است.");
                var indexes = chunk.Select(x => x.Index).Order().ToArray();
                var fingerprint = ReviewInputIdentity.Hash(bucket.Key + "|" + string.Join(',', chunk.OrderBy(x => x.Index).Select(x => $"{x.Index}:{ReviewInputIdentity.NormalizePath(x.Path)}:{x.EstimatedTokens}")));
                var id = DeterministicGuid(fingerprint);
                planned.Add(new(id, planned.Count, SafeLabel(bucket.Key.Split(':')[0]), bucket.Key.Split(':')[0], fingerprint, indexes));
                chunk.Clear(); tokens = 0;
            }
        }
        ValidateCoverage(items.Select(x => x.Index), planned);
        return planned;
    }

    public static IReadOnlyList<ReviewGroupContract> AcceptSuggestion(IReadOnlyList<ReviewGroupingItem> items,
        IReadOnlyList<ReviewGroupingSuggestion> suggestions, ReviewGroupingLimits? limits = null)
    {
        limits ??= new(); limits.Validate();
        if (suggestions.Count == 0 || suggestions.Any(x => string.IsNullOrWhiteSpace(x.Label) || x.Label.Length > 120 || x.ItemIndexes.Count == 0))
            throw new ReviewPipelineException(ReviewPipelineFailureClass.Schema, "InvalidGrouping", "پیشنهاد grouping معتبر نیست.");
        var known = items.ToDictionary(x => x.Index);
        var groups = suggestions.SelectMany((suggestion, ordinal) => Split(suggestion, ordinal)).ToArray();
        ValidateCoverage(known.Keys, groups);
        return groups;

        IEnumerable<ReviewGroupContract> Split(ReviewGroupingSuggestion suggestion, int ordinal)
        {
            var chunk = new List<int>(); long tokens = 0; var part = 0;
            foreach (var index in suggestion.ItemIndexes)
            {
                if (!known.TryGetValue(index, out var item)) throw new ReviewPipelineException(ReviewPipelineFailureClass.Schema, "UnknownGroupItem", "index ناشناخته در grouping وجود دارد.");
                if (chunk.Count > 0 && (chunk.Count >= limits.MaxFiles || tokens + item.EstimatedTokens > limits.MaxTokens)) yield return Create();
                chunk.Add(index); tokens += item.EstimatedTokens;
            }
            if (chunk.Count > 0) yield return Create();

            ReviewGroupContract Create()
            {
                var ordered = chunk.Order().ToArray();
                var fp = ReviewInputIdentity.Hash($"model|{ordinal}|{part}|{string.Join(',', ordered)}");
                var result = new ReviewGroupContract(DeterministicGuid(fp), ordinal * 1000 + part++, SafeLabel(suggestion.Label), "Model", fp, ordered);
                chunk.Clear(); tokens = 0; return result;
            }
        }
    }

    public static async Task<IReadOnlyList<ReviewGroupContract>> PlanWithFallbackAsync(IReadOnlyList<ReviewGroupingItem> items,
        Func<ReviewGroupingModelRequest, CancellationToken, Task<IReadOnlyList<ReviewGroupingSuggestion>>> provider,
        ReviewGroupingLimits? limits, CancellationToken ct)
    {
        limits ??= new(); limits.Validate();
        var request = new ReviewGroupingModelRequest(items.Select(x => new ReviewGroupingModelItem(x.Index, PathClass(x.Path),
            (int)Math.Min(10, x.EstimatedTokens / 1000))).ToArray(), limits.MaxGroups, limits.MaxFiles);
        request.Validate();
        try { return AcceptSuggestion(items, await provider(request, ct), limits); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Plan(items, limits); }
        catch (Exception e) when (e is JsonException or ArgumentException or ReviewPipelineException or HttpRequestException or TimeoutException) { return Plan(items, limits); }
    }

    public static void ValidateCoverage(IEnumerable<int> selectedIndexes, IEnumerable<ReviewGroupContract> groups)
    {
        var expected = selectedIndexes.Order().ToArray();
        var actual = groups.SelectMany(x => x.ItemIndexes).Order().ToArray();
        if (!expected.SequenceEqual(actual) || actual.Distinct().Count() != actual.Length)
            throw new ReviewPipelineException(ReviewPipelineFailureClass.Schema, "GroupingCoverage", "هر item انتخاب‌شده باید دقیقاً در یک گروه باشد.");
    }

    private static string Classify(ReviewGroupingItem item)
    {
        var path = ReviewInputIdentity.NormalizePath(item.Path);
        var name = Path.GetFileNameWithoutExtension(path);
        if (item.PreviousPath is not null) return "rename";
        if (path.Contains("test", StringComparison.OrdinalIgnoreCase) || path.Contains("spec", StringComparison.OrdinalIgnoreCase)) return "tests:" + name;
        if (path.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".po", StringComparison.OrdinalIgnoreCase) || path.Contains("local", StringComparison.OrdinalIgnoreCase)) return "localization";
        if (path.EndsWith(".proto", StringComparison.OrdinalIgnoreCase) || path.Contains("contract", StringComparison.OrdinalIgnoreCase) || path.Contains("interface", StringComparison.OrdinalIgnoreCase)) return "contract:" + name;
        return "area:" + PathClass(path);
    }

    private static string StrategyKey(ReviewGroupingItem item, IReadOnlyList<ReviewGroupingItem> all)
    {
        var path = ReviewInputIdentity.NormalizePath(item.Path); var file = Path.GetFileNameWithoutExtension(path);
        var opaque = ReviewInputIdentity.Hash(file.ToUpperInvariant())[..12];
        if (all.Count == 1) return "SingleFile:all";
        if (item.PreviousPath is not null) return "RenamePair:" + ReviewInputIdentity.Hash(item.PreviousPath + "->" + path)[..12];
        if (path.EndsWith(".resx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".po", StringComparison.OrdinalIgnoreCase) || path.Contains("local", StringComparison.OrdinalIgnoreCase)) return "LocalizationSibling:" + opaque;
        var isTest = path.Contains("test", StringComparison.OrdinalIgnoreCase) || path.Contains("spec", StringComparison.OrdinalIgnoreCase);
        if (all.Any(x => x.Index != item.Index && Path.GetFileNameWithoutExtension(x.Path).Equals(file, StringComparison.OrdinalIgnoreCase)
            && (x.Path.Contains("test", StringComparison.OrdinalIgnoreCase) || x.Path.Contains("spec", StringComparison.OrdinalIgnoreCase)) != isTest)) return "ProductionTest:" + opaque;
        var stem = file.TrimStart('I'); var contract = path.Contains("contract", StringComparison.OrdinalIgnoreCase) || path.Contains("interface", StringComparison.OrdinalIgnoreCase) || file.StartsWith('I');
        if (all.Any(x => x.Index != item.Index && Path.GetFileNameWithoutExtension(x.Path).TrimStart('I').Equals(stem, StringComparison.OrdinalIgnoreCase)
            && (x.Path.Contains("contract", StringComparison.OrdinalIgnoreCase) || x.Path.Contains("interface", StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(x.Path).StartsWith('I')) != contract)) return "ContractImplementation:" + ReviewInputIdentity.Hash(stem)[..12];
        if (all.Count <= 3) return "SmallChange:all";
        return Classify(item);
    }

    private static string PathClass(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch { ".cs" or ".java" or ".kt" or ".go" or ".rs" => "source", ".ts" or ".tsx" or ".js" or ".jsx" => "web-source",
            ".sql" => "database", ".json" or ".yaml" or ".yml" or ".toml" => "configuration", ".md" or ".txt" => "documentation", _ => "other" };
    }

    private static string SafeLabel(string label) => label.Length <= 120 ? label : label[..120];
    private static Guid DeterministicGuid(string hash)
    {
        Span<byte> bytes = stackalloc byte[16]; Convert.FromHexString(hash.AsSpan(0, 32), bytes, out _, out _); return new Guid(bytes);
    }
}
