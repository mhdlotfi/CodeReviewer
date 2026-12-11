using System.Text;
using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class PlannerProtocolSmoke
{
    public static void Run(IServiceProvider services, IConfiguration config, ReviewRun original)
    {
        var database = services.GetRequiredService<SqlDataStore>();
        var before = JsonSerializer.Serialize(original);
        var user = EngineeringKnowledgeSetup.LocalOwner(config);
        var policy = services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,
            new(original.MergeRequest.ConnectionId, original.MergeRequest.RepositoryId, original.MergeRequest.Sha),
            new(true, new HashSet<EvidenceSourceKind> { EvidenceSourceKind.ReviewMemory }, [], 20, 24000));
        var hit = services.GetRequiredService<ReviewMemorySearch>().Search(user, policy,
            new([original.Findings.First().File], [], [], [], [], [], 1, 4000)).Hits.First();
        var task = Guid.NewGuid();
        // متن و سابقهٔ واقعی در خروجی diagnostic چاپ نمی‌شود؛ historical به شاهد Head ارتقا نمی‌یابد.
        var result = new CompactAgentResult(task, AgentTaskState.Succeeded, CoverageState.Partial,
            [new(hit.FindingUid, AgentClaimKind.Hypothesis, "ادعای تاریخی به بازاعتبارسنجی در Head نیاز دارد", [hit.Entry.Id])],
            [hit.Entry.Id], [new(hit.Claim.File, "correctness", CoverageState.Partial, "فقط سابقه خوانده شده")],
            ["کد فعلی و precondition هنوز بررسی نشده‌اند"], new(null, null, 0, 0));
        var catalog = new PlannerReferenceCatalog(original.Id, policy.Scope, [new(task, [])],
            new HashSet<Guid> { hit.Entry.Id }, new HashSet<Guid> { hit.FindingUid }, new Dictionary<string, ArtifactReference>());
        var input = PlannerProtocol.Pack(original.Id, policy.Scope, [result], 4096);
        PlannerProtocol.ValidateInput(PlannerProtocol.ReadInput(PlannerProtocol.WriteInput(input)), catalog);
        var action = new PlanAction(Guid.NewGuid(), AgentActionKind.RequestVerification, "بررسی ادعای تاریخی در کد فعلی",
            AgentRole.FindingVerifier, null, [task], [hit.Entry.Id], new(), "پس از خواندن شاهد فعلی یا اعلام کمبود دانش", "سابقه اثبات ایراد فعلی نیست",
            FindingIds: [hit.FindingUid]);
        var plan = new ReviewPlan(original.Id, policy.Scope, [action]);
        PlannerProtocol.ValidatePlan(PlannerProtocol.ReadPlan(PlannerProtocol.WritePlan(plan)), catalog);
        var missingRefRejected = Reject(() => PlannerProtocol.ValidatePlan(plan with { Actions = [action with { EvidenceIds = [Guid.NewGuid()] }] }, catalog));
        var unchanged = before == JsonSerializer.Serialize(database.History(id:original.Id).Single());
        var passed = unchanged && missingRefRejected && input.Coverage == CoverageState.Partial && result.Usage.UsedTokens is null;
        Console.WriteLine(JsonSerializer.Serialize(new { Diagnostic = "PlannerProtocolRealDmpSql", original.MergeRequest.RepositoryId,
            Passed = passed, InputBytes = Encoding.UTF8.GetByteCount(PlannerProtocol.WriteInput(input)), MissingRefRejected = missingRefRejected,
            HistoricalStillUnverified = hit.EffectiveTrust == MemoryTrust.UnverifiedHistorical,
            ClaimsRemainHypotheses = result.Claims.All(c => c.Kind == AgentClaimKind.Hypothesis), UsageUnknown = result.Usage.UsedTokens is null, OriginalReviewUnchanged = unchanged,
            ModelCalls = 0, PublicationCalls = 0, PlannerDecisionSource = "HostDiagnosticNotModel" }));
        if (!passed) throw new InvalidOperationException("آزمون قرارداد planner موفق نشد.");
    }

    private static bool Reject(Action test)
    {
        try { test(); return false; } catch (ArgumentException) { return true; }
    }
}
