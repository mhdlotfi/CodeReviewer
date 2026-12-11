namespace CodeReviewer.Web.Services.Agentic;

public static class AgenticFindingProjection
{
    public static IReadOnlyList<ReviewFinding> Verified(OrchestratorState state,Func<Guid,EvidenceChunk> resolve)
    {
        var verified=state.Report?.Findings.Where(f=>f.Decision==FindingDecision.Verified).SelectMany(f=>f.ClaimIds).ToHashSet() ?? [];
        return state.Tasks.Where(t=>t.Action.Role==AgentRole.DomainReviewer).SelectMany(t=>(t.Result?.Claims ?? [])
            .Where(c=>verified.Contains(c.Id) && c.Finding is { } finding && finding.Category==t.Action.Domain)
            .Where(c=>c.EvidenceIds.Any(id=>{var e=resolve(id);return e.Kind is EvidenceSourceKind.HeadCode or EvidenceSourceKind.Test
                && e.SourceVersion==state.Scope.HeadSha && e.Path==c.Finding!.File && e.StartLine<=c.Finding.Line && e.EndLine>=c.Finding.Line;}))
            .Select(c=>c.Finding!)).Distinct().ToArray();
    }
}
