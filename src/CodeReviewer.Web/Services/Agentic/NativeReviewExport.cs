using System.Text;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record AuthorizedReviewFinding(string Id, string Category, string Severity, string Title, string Description,
    string? Path, int? StartLine, int? EndLine, FindingAnchorStatus AnchorStatus, ReflectionDisposition Disposition);
public sealed record AuthorizedReviewProjection(Guid RunId, string PipelineVersion, ReviewPipelineManifestState Status,
    string HeadSha, int Selected, int Completed, int Failed, IReadOnlyList<string> Warnings,
    IReadOnlyList<AuthorizedReviewFinding> Findings, long? UsedTokens = null);
public sealed record ReviewProjectionCandidate(Guid RunId,Guid FindingId,ReviewFinding Finding,
    FindingAnchorResolutionContract Anchor,ReflectionDecisionContract Reflection,bool Visible,bool Verified);
public sealed record ReviewExportDocument(string ContentType, string FileName, byte[] Content);

public static class AuthorizedReviewProjectionBuilder
{
    private static readonly HashSet<string> WarningCodes=new(StringComparer.Ordinal)
    {
        "PipelineOff","PreviewOnlyNoModelCalls","ShadowPlanningOnly","ReflectionUnavailable","ReflectionDisagreement",
        "AnchorOrImpactNeedsHumanReview","Cancelled","PipelineTimedOut","AuthorizationRevoked","SelectionDrift",
        "BudgetExceeded","ProviderFailure","PartialCoverage"
    };

    public static AuthorizedReviewProjection Build(ReviewPipelineManifestRecord manifest,string pipelineVersion,
        int selected,int completed,int failed,IEnumerable<ReviewProjectionCandidate> candidates,IEnumerable<string> diagnostics,long? usedTokens=null)
    {
        manifest.Validate();
        if(!ContractGuard.Text(pipelineVersion,100) || selected<0 || completed<0 || failed<0 || usedTokens<0)
            throw new ArgumentException("ورودی projection معتبر نیست.");
        var findings=candidates.Where(x=>x.RunId==manifest.RunId && x.Visible && x.Verified
                && x.Reflection.FindingId==x.FindingId && x.Anchor.FindingId==x.FindingId
                && x.Reflection.Disposition==ReflectionDisposition.Accepted && Safe(x.Finding))
            .GroupBy(x=>x.FindingId).Select(x=>x.First()).Select(x=>Map(manifest,x))
            .OrderBy(x=>x.Path??"",StringComparer.Ordinal).ThenBy(x=>x.StartLine??int.MaxValue).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
        var warnings=diagnostics.Where(WarningCodes.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return new(manifest.RunId,pipelineVersion,manifest.State,manifest.HeadSha,selected,completed,failed,warnings,findings,usedTokens);
    }

    private static AuthorizedReviewFinding Map(ReviewPipelineManifestRecord manifest,ReviewProjectionCandidate input)
    {
        var valid=input.Anchor.HeadSha==manifest.HeadSha && input.Anchor.Path is not null && input.Anchor.StartLine>0
            && input.Anchor.EndLine>=input.Anchor.StartLine && input.Anchor.Status is FindingAnchorStatus.ExactHunk
                or FindingAnchorStatus.ExactHead or FindingAnchorStatus.UniqueCrossFile;
        return new(input.FindingId.ToString("N"),input.Finding.Category,input.Finding.Severity,input.Finding.Title,input.Finding.Description,
            valid?input.Anchor.Path:null,valid?input.Anchor.StartLine:null,valid?input.Anchor.EndLine:null,input.Anchor.Status,input.Reflection.Disposition);
    }

    private static bool Safe(ReviewFinding finding)=>ContractGuard.Text(finding.Category,100)&&ContractGuard.Text(finding.Severity,30)
        && ContractGuard.Text(finding.Title,1000)&&ContractGuard.Text(finding.Description,8000)
        && RepositoryContentSafety.AllowsContent(string.Join('\n',[finding.Category,finding.Severity,finding.Title,finding.Description]));
}

public static class NativeReviewExporter
{
    public const int Version = 1;
    public const int MaxExportBytes = 10 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static ReviewExportDocument Json(AuthorizedReviewProjection projection)
    {
        Validate(projection);
        var payload = new
        {
            schemaVersion = Version, runId = projection.RunId, pipelineVersion = projection.PipelineVersion,
            status = projection.Status.ToString(), projection.HeadSha,
            coverage = new { projection.Selected, projection.Completed, projection.Failed },
            warnings = projection.Warnings.Order(StringComparer.Ordinal), projection.UsedTokens,
            findings = Ordered(projection).Select(x => new { x.Id, x.Category, x.Severity, x.Title, x.Description,
                x.Path, x.StartLine, x.EndLine, anchorStatus = x.AnchorStatus.ToString(), disposition = x.Disposition.ToString() })
        };
        return Document("application/json; charset=utf-8", $"review-{projection.RunId:N}.json", JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
    }

    public static ReviewExportDocument Sarif(AuthorizedReviewProjection projection)
    {
        Validate(projection);
        var results = Ordered(projection).Where(x => x.Disposition != ReflectionDisposition.Rejected).Select(f => new
        {
            ruleId = f.Category,
            level = SarifLevel(f.Severity),
            message = new { text = f.Title + " — " + f.Description },
            locations = ValidAnchor(f) ? new object[] { new { physicalLocation = new { artifactLocation = new { uri = f.Path },
                region = new { startLine = f.StartLine, endLine = f.EndLine } } } } : Array.Empty<object>(),
            properties = new { findingId = f.Id, anchorStatus = f.AnchorStatus.ToString(), disposition = f.Disposition.ToString() }
        });
        var sarif = new
        {
            version = "2.1.0", schema = "https://json.schemastore.org/sarif-2.1.0.json",
            runs = new[] { new { tool = new { driver = new { name = "CodeReviewer Native Pipeline", version = projection.PipelineVersion } }, results } }
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(sarif, JsonOptions);
        // SARIF uses the reserved property name "$schema".
        var text = Encoding.UTF8.GetString(bytes).Replace("\"schema\":", "\"$schema\":", StringComparison.Ordinal);
        return Document("application/sarif+json; charset=utf-8", $"review-{projection.RunId:N}.sarif", Encoding.UTF8.GetBytes(text));
    }

    private static IEnumerable<AuthorizedReviewFinding> Ordered(AuthorizedReviewProjection p) => p.Findings
        .OrderBy(x => x.Path ?? "", StringComparer.Ordinal).ThenBy(x => x.StartLine ?? int.MaxValue).ThenBy(x => x.Id, StringComparer.Ordinal);
    private static bool ValidAnchor(AuthorizedReviewFinding f) => f.Path is not null && f.StartLine > 0 && f.EndLine >= f.StartLine
        && f.AnchorStatus is FindingAnchorStatus.ExactHunk or FindingAnchorStatus.ExactHead or FindingAnchorStatus.UniqueCrossFile;
    private static string SarifLevel(string severity) => severity.ToLowerInvariant() switch { "critical" or "high" => "error", "medium" => "warning", _ => "note" };
    private static ReviewExportDocument Document(string type, string name, byte[] content)
    {
        if (content.Length > MaxExportBytes) throw new ReviewPipelineException(ReviewPipelineFailureClass.Budget, "ExportSize", "حجم export بیش از سقف است.");
        return new(type, name, content);
    }
    private static void Validate(AuthorizedReviewProjection p)
    {
        ContractGuard.Id(p.RunId);
        if (!ContractGuard.Text(p.PipelineVersion, 100) || !ContractGuard.Text(p.HeadSha, 64) || p.Selected < 0 || p.Completed < 0 || p.Failed < 0)
            throw new ArgumentException("projection export معتبر نیست.");
        if (p.Findings.Any(x => !ContractGuard.Text(x.Id, 200) || !ContractGuard.Text(x.Category, 100)
            || !ContractGuard.Text(x.Severity, 30) || !ContractGuard.Text(x.Title, 1000) || !ContractGuard.Text(x.Description, 8000)
            || x.Path is not null && !ContractGuard.Path(x.Path))) throw new ArgumentException("finding export معتبر نیست.");
    }
}
