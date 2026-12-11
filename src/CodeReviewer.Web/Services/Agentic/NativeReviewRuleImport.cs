using System.Security.Claims;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewRuleImportCandidate(string Path, string HeadSha, string ContentHash, int SizeBytes, bool Approved = false);

public sealed class RepositoryRuleCandidateImporter(RepositoryPolicyResolver policies)
{
    public async Task<ReviewRuleImportCandidate> ImportAsync(ClaimsPrincipal user, AuthorizedRetrievalPolicy policy,
        string path, string headSha, bool isSymlink, Func<CancellationToken, Task<string>> readApprovedFile, CancellationToken ct)
    {
        policies.Revalidate(user, policy); var suppliedPath = path; path = ReviewInputIdentity.NormalizePath(path);
        if (Path.IsPathRooted(suppliedPath) || suppliedPath.Contains('\\') || !ContractGuard.Path(path) || path.Contains("..", StringComparison.Ordinal) || isSymlink
            || headSha != policy.Scope.HeadSha || !policy.AllowsPath(path) || !RepositoryContentSafety.AllowsPath(path))
            throw new UnauthorizedAccessException("rule candidate خارج از snapshot مجاز است.");
        ct.ThrowIfCancellationRequested(); policies.Revalidate(user, policy);
        var content = await readApprovedFile(ct);
        ct.ThrowIfCancellationRequested(); policies.Revalidate(user, policy);
        if (!RepositoryContentSafety.AllowsContent(content) || content.Length > 64 * 1024) throw new UnauthorizedAccessException("محتوای rule candidate مجاز نیست.");
        return new(path, headSha, ReviewInputIdentity.Hash(content), System.Text.Encoding.UTF8.GetByteCount(content), false);
    }
}

public sealed record ReviewRulePromptContext(IReadOnlyList<ReviewRuleDefinition> GeneralRules,
    IReadOnlyList<BusinessRuleVersion> BusinessRules, IReadOnlyList<string> Limitations);

public static class ReviewRuleContextComposer
{
    public static ReviewRulePromptContext Compose(ResolvedReviewRules general, BusinessKnowledgeResult business)
    {
        general.Validate(); ArgumentNullException.ThrowIfNull(business);
        ContractGuard.Require(business.Rules is not null && business.Questions is not null, "دانش بیزینس معتبر نیست.");
        var limitations = new HashSet<string>(business.Questions!.Select(x => x.Code), StringComparer.Ordinal);
        var verified = business.Rules!.Where(x => x.Authority == BusinessRuleAuthority.VerifiedRule).ToArray();
        foreach (var rule in general.Rules)
            if (verified.Any(x => x.Rule.Acceptance.Contains(rule.Text, StringComparison.OrdinalIgnoreCase) == false
                && rule.Text.Contains(x.Rule.Acceptance, StringComparison.OrdinalIgnoreCase) == false)) limitations.Add("NeedKnowledge");
        return new(general.Rules, verified, limitations.Order().ToArray());
    }
}
