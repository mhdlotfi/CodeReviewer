using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewSelectionInput(int Index, string Path, string Diff, bool Generated, bool TooLarge,
    bool Binary = false, bool Deleted = false, bool CapabilitySupported = true, long EstimatedTokens = 0);

public sealed record ReviewSelectionPolicy(IReadOnlyList<string> IncludeGlobs, IReadOnlyList<string> ExcludeGlobs,
    IReadOnlyList<string> DeniedGlobs, long MaxItemTokens = 32000, bool ExcludeGenerated = true)
{
    public static ReviewSelectionPolicy Default { get; } = new([], [],
        ["**/.env", "**/.env.*", "**/secrets/**", "**/*.pfx", "**/*.pem", "**/id_rsa"], 32000, true);
}

public static class ReviewInputIdentity
{
    public static string Create(NativeReviewPipelineRequest request, IEnumerable<ReviewSelectionDecision> selection,
        string ruleFingerprint)
    {
        request.Validate();
        ContractGuard.Require(ContractGuard.Hash(ruleFingerprint), "اثر انگشت قواعد معتبر نیست.");
        var rows = selection.OrderBy(x => x.Index).ThenBy(x => x.Path, StringComparer.Ordinal).Select(x => new
        {
            x.Index, Path = NormalizePath(x.Path), x.DiffHash, State = x.State.ToString(), x.ReasonCode, x.Required
        });
        var material = JsonSerializer.Serialize(new
        {
            Scope = new { request.Scope.ConnectionId, request.Scope.RepositoryId, request.Scope.BaseSha, request.Scope.HeadSha },
            request.DiffFingerprint, request.PolicyFingerprint, request.ProfileFingerprint,
            request.CapabilityFingerprint, request.BudgetFingerprint, request.PipelineVersion,
            Mode = request.Mode.ToString(), RuleFingerprint = ruleFingerprint, Selection = rows
        });
        return Hash(material);
    }

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    public static string NormalizePath(string path) => path.Replace('\\', '/').Normalize(NormalizationForm.FormC).TrimStart('/');
}

public static class ReviewSelector
{
    public static ReviewSelectionDecision Decide(ReviewSelectionInput input, ReviewSelectionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(input); ArgumentNullException.ThrowIfNull(policy);
        var path = ReviewInputIdentity.NormalizePath(input.Path);
        if (!ContractGuard.Path(path)) throw new ArgumentException("مسیر changed item معتبر نیست.");
        var hash = ReviewInputIdentity.Hash(NormalizeDiff(input.Diff));

        // Security gates always precede user includes.
        if (MatchesAny(path, policy.DeniedGlobs)) return Decision(ReviewSelectionState.Denied, "SecurityDenied", true);
        if (input.Binary) return Decision(ReviewSelectionState.Excluded, "Binary", false);
        if (input.TooLarge) return Decision(ReviewSelectionState.TooLarge, "ProviderTooLarge", true);
        if (input.EstimatedTokens > policy.MaxItemTokens) return Decision(ReviewSelectionState.TooLarge, "TokenCeiling", true);
        if (input.Deleted) return Decision(ReviewSelectionState.Deleted, "Deleted", false);

        var explicitlyIncluded = MatchesAny(path, policy.IncludeGlobs);
        if (!explicitlyIncluded && MatchesAny(path, policy.ExcludeGlobs)) return Decision(ReviewSelectionState.Excluded, "ApprovedExclude", false);
        if (!explicitlyIncluded && policy.ExcludeGenerated && input.Generated) return Decision(ReviewSelectionState.Excluded, "Generated", false);
        if (!input.CapabilitySupported) return Decision(ReviewSelectionState.Excluded, "CapabilityUnsupported", true);
        return Decision(ReviewSelectionState.Selected, explicitlyIncluded ? "ApprovedInclude" : "Selected", true);

        ReviewSelectionDecision Decision(ReviewSelectionState state, string reason, bool required)
            => new(input.Index, path, hash, state, reason, required);
    }

    public static IReadOnlyList<ReviewSelectionDecision> Build(IEnumerable<ReviewSelectionInput> inputs, ReviewSelectionPolicy policy)
    {
        var result = inputs.Select(x => Decide(x, policy)).OrderBy(x => x.Index).ThenBy(x => x.Path, StringComparer.Ordinal).ToArray();
        if (result.Select(x => x.Index).Distinct().Count() != result.Length || result.Select(x => x.Path).Distinct(StringComparer.Ordinal).Count() != result.Length)
            throw new InvalidOperationException("changed item تکراری است.");
        foreach (var item in result) item.Validate();
        return result;
    }

    public static string Fingerprint(IEnumerable<ReviewSelectionDecision> decisions) => ReviewInputIdentity.Hash(
        string.Join('\n', decisions.OrderBy(x => x.Index).Select(x => $"{x.Index}|{x.Path}|{x.DiffHash}|{x.State}|{x.ReasonCode}|{x.Required}")));

    public static void EnsureSealed(IReadOnlyList<ReviewSelectionDecision> sealedSelection, IEnumerable<ReviewSelectionInput> current, ReviewSelectionPolicy policy)
    {
        if (!string.Equals(Fingerprint(sealedSelection), Fingerprint(Build(current, policy)), StringComparison.Ordinal))
            throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "SelectionDrift", "ورودی selection پس از seal تغییر کرده است.");
    }

    private static string NormalizeDiff(string diff) => diff.Replace("\r\n", "\n", StringComparison.Ordinal).Normalize(NormalizationForm.FormC);

    private static bool MatchesAny(string path, IReadOnlyList<string> patterns) => patterns.Any(pattern => Glob(pattern, path));

    internal static bool Glob(string pattern, string path)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Contains("..", StringComparison.Ordinal) || pattern.StartsWith('/')) return false;
        pattern = ReviewInputIdentity.NormalizePath(pattern);
        var p = 0; var s = 0; var star = -1; var match = 0;
        while (s < path.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == path[s])) { p++; s++; continue; }
            if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++; match = s;
                if (p < pattern.Length && pattern[p] == '*') p++;
                continue;
            }
            if (star >= 0) { p = star + 1; s = ++match; continue; }
            return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}

public sealed class ReviewPipelineException(ReviewPipelineFailureClass failureClass, string code, string message) : Exception(message)
{
    public ReviewPipelineFailureClass FailureClass { get; } = failureClass;
    public string Code { get; } = code;
}
