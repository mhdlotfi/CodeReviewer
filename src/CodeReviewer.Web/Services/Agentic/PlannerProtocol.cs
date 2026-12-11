using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;

namespace CodeReviewer.Web.Services.Agentic;

// قرارداد مدل اختیار dispatch، انتشار یا تأیید یافته ایجاد نمی‌کند.
public sealed record PlanAction(
    [property: JsonRequired] Guid Id,
    [property: JsonRequired] AgentActionKind Kind,
    [property: JsonRequired] string Goal,
    [property: JsonRequired] AgentRole? Role,
    [property: JsonRequired] string? Domain,
    [property: JsonRequired] IReadOnlyList<Guid> Dependencies,
    [property: JsonRequired] IReadOnlyList<Guid> EvidenceIds,
    [property: JsonRequired] AgentBudget Budget,
    [property: JsonRequired] string StopCondition,
    [property: JsonRequired] string Rationale,
    Guid? ParentTaskId = null,
    IReadOnlyList<Guid>? FindingIds = null,
    ReviewToolKind? Tool = null,
    ArtifactReference? ToolArguments = null,
    IReadOnlyList<string>? Paths = null) : IAgentContract
{
    [JsonIgnore]
    public bool CreatesTask => Kind is AgentActionKind.CreateTask or AgentActionKind.RequestEvidence
        or AgentActionKind.RequestVerification or AgentActionKind.RequestRepair;

    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Enum(Kind);
        if (Role.HasValue) ContractGuard.Enum(Role.Value);
        PlannerGuard.Text(Goal, 800); PlannerGuard.Text(StopCondition, 400); PlannerGuard.Text(Rationale, 400);
        PlannerGuard.Ids(Dependencies, 20); PlannerGuard.Ids(EvidenceIds, 32);
        PlannerGuard.Ids(FindingIds ?? [], 16);
        PlannerGuard.Items(Paths ?? [],3);
        ContractGuard.Require((Paths ?? []).All(RepositoryContentSafety.AllowsPath)
            && (Paths ?? []).Distinct(StringComparer.Ordinal).Count()==(Paths?.Count ?? 0),"مسیرهای وظیفه معتبر نیستند.");
        ContractGuard.Require(ParentTaskId != Guid.Empty && ParentTaskId != Id && !Dependencies.Contains(Id), "ارجاع خود action مجاز نیست.");
        ArgumentNullException.ThrowIfNull(Budget); Budget.Validate();
        ContractGuard.Require(Domain is null || ReviewDomain.Available.ContainsKey(Domain), "حوزهٔ action ناشناخته است.");
        ContractGuard.Require(Role != AgentRole.DomainReviewer || Domain is not null, "حوزهٔ reviewer لازم است.");
        ContractGuard.Require(Role == AgentRole.DomainReviewer || Domain is null, "حوزه متعلق به reviewer است.");
        var findings = FindingIds ?? [];
        ContractGuard.Require(Kind switch
        {
            AgentActionKind.CreateTask => Role is AgentRole.ContextScout or AgentRole.DomainReviewer && findings.Count == 0,
            AgentActionKind.RequestEvidence => Role == AgentRole.ContextScout && findings.Count == 0 && Tool.HasValue && ToolArguments is not null,
            AgentActionKind.RequestVerification => Role == AgentRole.FindingVerifier && findings.Count > 0,
            AgentActionKind.RequestRepair => Role == AgentRole.RepairAgent && findings.Count > 0,
            AgentActionKind.Complete or AgentActionKind.NeedKnowledge => Role is null && ParentTaskId is null && findings.Count == 0,
            _ => false
        }, "نوع، نقش یا ورودی action سازگار نیست.");
        if (Tool.HasValue) ContractGuard.Enum(Tool.Value);
        ToolArguments?.Validate();
        ContractGuard.Require(Kind == AgentActionKind.RequestEvidence || Tool is null && ToolArguments is null, "ابزار فقط در درخواست شاهد مجاز است.");
    }
}

public sealed record ReviewPlan(
    [property: JsonRequired] Guid RunId,
    [property: JsonRequired] RepositoryScope Scope,
    [property: JsonRequired] IReadOnlyList<PlanAction> Actions) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RunId); ArgumentNullException.ThrowIfNull(Scope); Scope.Validate();
        PlannerGuard.Items(Actions, 20);
        ContractGuard.Require(Actions.Count > 0, "برنامه خالی است.");
        foreach (var action in Actions) action.Validate();
        ContractGuard.Require(Actions.Select(a => a.Id).Distinct().Count() == Actions.Count, "شناسهٔ action تکراری است.");
        // Complete پیشنهاد پایان است؛ همراه dispatch جدید قابل قبول نیست.
        ContractGuard.Require(!Actions.Any(a => a.Kind == AgentActionKind.Complete) || Actions.Count == 1, "پایان و تحقیق تازه هم‌زمان مجاز نیستند.");
    }
}

public enum AgentClaimKind { Hypothesis, FindingCandidate }

public sealed record AgentClaim([property: JsonRequired] Guid Id, [property: JsonRequired] AgentClaimKind Kind,
    [property: JsonRequired] string Summary, [property: JsonRequired] IReadOnlyList<Guid> EvidenceIds,ReviewFinding? Finding=null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(Id); ContractGuard.Enum(Kind); PlannerGuard.Text(Summary, 600); PlannerGuard.Ids(EvidenceIds, 16);
        ContractGuard.Require(Kind != AgentClaimKind.FindingCandidate || EvidenceIds.Count > 0, "یافتهٔ پیشنهادی شاهد لازم دارد.");
        if(Finding is { } f)ContractGuard.Require(Kind==AgentClaimKind.FindingCandidate && ReviewDomain.Available.ContainsKey(f.Category)
            && ReviewProfile.SeverityRank(f.Severity)>=0 && double.IsFinite(f.Confidence) && f.Confidence is >=0 and <=1
            && ContractGuard.Path(f.File) && f.Line>0 && ContractGuard.Text(f.Title,600) && ContractGuard.Text(f.Description,4000)
            && f.Suggestion.Length<=4000 && f.Evidence.Length<=12000,"جزئیات یافته معتبر نیست.");
    }
}

public sealed record CheckedReviewScope([property: JsonRequired] string Path, [property: JsonRequired] string Domain,
    [property: JsonRequired] CoverageState Coverage, string? Limitation = null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Enum(Coverage);
        ContractGuard.Require(RepositoryContentSafety.AllowsPath(Path) && ReviewDomain.Available.ContainsKey(Domain), "محدودهٔ بررسی معتبر نیست.");
        if (Limitation is not null) PlannerGuard.Text(Limitation, 300);
        ContractGuard.Require(Coverage == CoverageState.Complete || Limitation is not null, "علت پوشش ناقص لازم است.");
    }
}

// این آمار را میزبان از تلاش‌ها و ابزارهای واقعی پر می‌کند؛ self-rating مدل منبع usage نیست.
public sealed record AgentActualUsage([property: JsonRequired] long? InputTokens, [property: JsonRequired] long? OutputTokens,
    [property: JsonRequired] int Requests, [property: JsonRequired] int ToolCalls) : IAgentContract
{
    [JsonIgnore]
    public long? UsedTokens => InputTokens.HasValue && OutputTokens.HasValue ? checked(InputTokens.Value + OutputTokens.Value) : null;
    public void Validate()
    {
        ContractGuard.Require(InputTokens is null or >= 0 && OutputTokens is null or >= 0 && Requests >= 0 && ToolCalls >= 0
            && (InputTokens is null || OutputTokens is null || InputTokens <= long.MaxValue - OutputTokens), "مصرف واقعی معتبر نیست.");
    }
}

public sealed record AgentRuleReference(Guid RuleId,int Version,string ContentHash,BusinessRuleAuthority Authority);
public sealed record AgentMemoryReference(Guid MemoryId,Guid SourceRunId,string Trust,bool Disagreement,bool NeedsHeadRevalidation=true);
public sealed record CompactAgentResult(
    [property: JsonRequired] Guid TaskId,
    [property: JsonRequired] AgentTaskState State,
    [property: JsonRequired] CoverageState Coverage,
    [property: JsonRequired] IReadOnlyList<AgentClaim> Claims,
    [property: JsonRequired] IReadOnlyList<Guid> EvidenceIds,
    [property: JsonRequired] IReadOnlyList<CheckedReviewScope> CheckedScopes,
    [property: JsonRequired] IReadOnlyList<string> Unknowns,
    [property: JsonRequired] AgentActualUsage Usage,IReadOnlyList<FindingVerification>? Verifications=null,
    IReadOnlyList<AgentRuleReference>? Rules=null,IReadOnlyList<AgentMemoryReference>? Memories=null) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(TaskId); ContractGuard.Enum(State); ContractGuard.Enum(Coverage);
        ContractGuard.Require((Rules?.Count ?? 0)<=64 && (Memories?.Count ?? 0)<=64,"تعداد reference دانش بیش از سقف است.");
        foreach(var rule in Rules ?? []){ContractGuard.Id(rule.RuleId);ContractGuard.Enum(rule.Authority);ContractGuard.Require(rule.Version>0 && ContractGuard.Hash(rule.ContentHash),"نسخهٔ قاعده معتبر نیست.");}
        foreach(var memory in Memories ?? []){ContractGuard.Id(memory.MemoryId);ContractGuard.Id(memory.SourceRunId);ContractGuard.Require(Enum.TryParse<MemoryTrust>(memory.Trust,out var trust) && Enum.IsDefined(trust) && memory.NeedsHeadRevalidation,"حافظه شاهد نسخهٔ جاری نیست.");}
        ContractGuard.Require(State is AgentTaskState.Succeeded or AgentTaskState.Failed or AgentTaskState.Cancelled
            or AgentTaskState.BudgetExceeded or AgentTaskState.Unsupported, "نتیجهٔ فشرده باید پایانی باشد.");
        PlannerGuard.Items(Claims, 16); PlannerGuard.Ids(EvidenceIds, 32);
        PlannerGuard.Items(CheckedScopes, 20); PlannerGuard.Items(Unknowns, 16);
        foreach (var claim in Claims) { claim.Validate(); ContractGuard.Require(claim.EvidenceIds.All(EvidenceIds.Contains), "شاهد ادعا در نتیجه موجود نیست."); }
        foreach (var scope in CheckedScopes) scope.Validate();
        foreach (var unknown in Unknowns) PlannerGuard.Text(unknown, 300);
        ArgumentNullException.ThrowIfNull(Usage); Usage.Validate();
        PlannerGuard.Items(Verifications ?? [],8);
        foreach(var v in Verifications ?? []){ContractGuard.Id(v.ClaimId);ContractGuard.Enum(v.Decision);PlannerGuard.Text(v.Reason,300);PlannerGuard.Ids(v.EvidenceIds,32);}
        ContractGuard.Require(Claims.Select(c => c.Id).Distinct().Count() == Claims.Count
            && CheckedScopes.Select(s => (s.Path, s.Domain)).Distinct().Count() == CheckedScopes.Count, "ادعا یا scope تکراری است.");
        ContractGuard.Require(Coverage != CoverageState.Complete || State == AgentTaskState.Succeeded && CheckedScopes.Count > 0
            && CheckedScopes.All(s => s.Coverage == CoverageState.Complete) && Unknowns.Count == 0, "پوشش کامل با نتیجه سازگار نیست.");
        ContractGuard.Require(Coverage == CoverageState.Complete || Unknowns.Count > 0, "عدم قطعیت پوشش باید صریح باشد.");
    }
}

public sealed record PlannerInput(
    [property: JsonRequired] Guid RunId,
    [property: JsonRequired] RepositoryScope Scope,
    [property: JsonRequired] IReadOnlyList<CompactAgentResult> Results,
    [property: JsonRequired] IReadOnlyList<Guid> OmittedTaskIds,
    [property: JsonRequired] CoverageState Coverage) : IAgentContract
{
    public void Validate()
    {
        ContractGuard.Id(RunId); ArgumentNullException.ThrowIfNull(Scope); Scope.Validate(); ContractGuard.Enum(Coverage);
        PlannerGuard.Items(Results, 20); PlannerGuard.Ids(OmittedTaskIds, 20);
        foreach (var result in Results) { result.Validate(); PlannerProtocol.WriteResult(result); }
        ContractGuard.Require(Results.Select(r => r.TaskId).Distinct().Count() == Results.Count
            && !Results.Any(r => OmittedTaskIds.Contains(r.TaskId)), "فهرست نتیجه معتبر نیست.");
        ContractGuard.Require(Coverage != CoverageState.Complete || OmittedTaskIds.Count == 0
            && Results.Count > 0 && Results.All(r => r.Coverage == CoverageState.Complete), "پوشش ورودی کامل نیست.");
    }
}

// فقط میزبان و از منابع ACL-checked همان Run این catalog را می‌سازد؛ جزو خروجی مدل نیست.
public sealed record PlannerTaskNode(Guid Id, IReadOnlyList<Guid> Dependencies, Guid? ParentTaskId = null);
public sealed record PlannerReferenceCatalog(Guid RunId, RepositoryScope Scope, IReadOnlyList<PlannerTaskNode> Tasks,
    IReadOnlySet<Guid> EvidenceIds, IReadOnlySet<Guid> FindingIds, IReadOnlyDictionary<string, ArtifactReference> Arguments);

public static class PlannerProtocol
{
    public const string PlanSchemaId = "review-plan-v1";
    public const string ResultSchemaId = "compact-agent-result-v1";
    public const int MaxPlanBytes = 32768;
    public const int MaxResultBytes = 8192;
    public const int MaxTranscriptBytes = 32768;

    // schema همان DTO است؛ قواعد بین فیلدها، graph و ACL پس از schema دوباره بررسی می‌شوند.
    public static string PlanJsonSchema() => Schema<ReviewPlan>();
    public static string ResultJsonSchema() => Schema<CompactAgentResult>();
    private static string Schema<T>() where T : IAgentContract
    {
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };
        var schema = options.GetJsonSchemaAsNode(typeof(ContractEnvelope<T>));
        schema["properties"]!["Version"]!["const"] = AgentContractJson.Version;
        schema["required"] = new System.Text.Json.Nodes.JsonArray("Version", "Payload");
        return schema.ToJsonString();
    }

    public static string WritePlan(ReviewPlan plan) => Write(plan, MaxPlanBytes);
    public static string WriteResult(CompactAgentResult result) => Write(result, MaxResultBytes);
    public static string WriteInput(PlannerInput input) => Write(input, MaxTranscriptBytes);
    public static ReviewPlan ReadPlan(string json) => Read<ReviewPlan>(json, MaxPlanBytes);
    public static CompactAgentResult ReadResult(string json) => Read<CompactAgentResult>(json, MaxResultBytes);
    public static PlannerInput ReadInput(string json) => Read<PlannerInput>(json, MaxTranscriptBytes);

    internal static string Write<T>(T value, int max) where T : IAgentContract
    {
        var json = AgentContractJson.Write(value); GuardBytes(json, max); return json;
    }
    internal static T Read<T>(string json, int max) where T : IAgentContract
    {
        ValidateJson(json,max);
        return AgentContractJson.Read<T>(json);
    }
    internal static void ValidateJson(string json,int max)
    {
        GuardBytes(json, max);
        using var document = JsonDocument.Parse(json, new() { MaxDepth = 32 });
        RejectDuplicateProperties(document.RootElement);
    }
    private static void GuardBytes(string json, int max)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > max || Encoding.UTF8.GetByteCount(json) > max) throw new JsonException("اندازهٔ قرارداد از سقف مجاز بیشتر است.");
    }
    private static void RejectDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new JsonException("فیلد JSON تکراری است.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateProperties(item);
    }

    public static void ValidatePlan(ReviewPlan plan, PlannerReferenceCatalog catalog)
    {
        WritePlan(plan); ValidateCatalog(catalog);
        ContractGuard.Require(plan.RunId == catalog.RunId && plan.Scope == catalog.Scope, "برنامه به اجرای مجاز تعلق ندارد.");
        var nodes = catalog.Tasks.ToDictionary(t => t.Id);
        ContractGuard.Require(plan.Actions.All(a => !nodes.ContainsKey(a.Id)), "شناسهٔ action قبلاً به وظیفه اختصاص یافته است.");
        foreach (var action in plan.Actions.Where(a => a.CreatesTask))
        {
            nodes.Add(action.Id, new(action.Id, action.Dependencies, action.ParentTaskId));
        }
        foreach (var action in plan.Actions)
        {
            ContractGuard.Require(action.Dependencies.All(nodes.ContainsKey) && action.EvidenceIds.All(catalog.EvidenceIds.Contains)
                && (action.FindingIds ?? []).All(catalog.FindingIds.Contains), "ارجاع برنامه در catalog مجاز موجود نیست.");
            // والد باید وظیفهٔ موجود باشد؛ خود مدل در این batch والد جدید نمی‌سازد.
            ContractGuard.Require(action.ParentTaskId is null || catalog.Tasks.Any(t => t.Id == action.ParentTaskId), "والد action موجود نیست.");
            if (action.ToolArguments is { } args)
                ContractGuard.Require(catalog.Arguments.TryGetValue(args.Id, out var registered) && registered == args, "آرگومان ابزار ثبت نشده یا hash تغییر کرده است.");
        }
        ValidateGraph(nodes);
    }

    public static void ValidateResult(CompactAgentResult result, PlannerReferenceCatalog catalog)
    {
        WriteResult(result); ValidateCatalog(catalog);
        ContractGuard.Require(catalog.Tasks.Any(t => t.Id == result.TaskId) && result.EvidenceIds.All(catalog.EvidenceIds.Contains), "ارجاع نتیجه متعلق به اجرای مجاز نیست.");
    }

    public static void ValidateInput(PlannerInput input, PlannerReferenceCatalog catalog)
    {
        WriteInput(input); ValidateCatalog(catalog);
        ContractGuard.Require(input.RunId == catalog.RunId && input.Scope == catalog.Scope
            && input.OmittedTaskIds.All(id => catalog.Tasks.Any(t => t.Id == id)), "ورودی planner متعلق به اجرای مجاز نیست.");
        foreach (var result in input.Results) ValidateResult(result, catalog);
    }

    private static void ValidateCatalog(PlannerReferenceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog); ContractGuard.Id(catalog.RunId);
        ArgumentNullException.ThrowIfNull(catalog.Scope); catalog.Scope.Validate();
        PlannerGuard.Items(catalog.Tasks, 20);
        ContractGuard.Require(catalog.Tasks.Select(t => t.Id).Distinct().Count() == catalog.Tasks.Count, "وظیفهٔ catalog تکراری است.");
        ArgumentNullException.ThrowIfNull(catalog.EvidenceIds); ArgumentNullException.ThrowIfNull(catalog.FindingIds); ArgumentNullException.ThrowIfNull(catalog.Arguments);
        ContractGuard.Require(!catalog.EvidenceIds.Contains(Guid.Empty) && !catalog.FindingIds.Contains(Guid.Empty), "شناسهٔ catalog خالی است.");
        ValidateGraph(catalog.Tasks.ToDictionary(t => t.Id));
    }

    private static void ValidateGraph(IReadOnlyDictionary<Guid, PlannerTaskNode> nodes)
    {
        // parent و dependency هر دو یال‌اند؛ cycle ترکیبی هم رد می‌شود.
        var state = new Dictionary<Guid, int>();
        foreach (var node in nodes.Values)
        {
            ContractGuard.Id(node.Id); PlannerGuard.Ids(node.Dependencies, 20);
            ContractGuard.Require(node.Dependencies.All(nodes.ContainsKey) && (node.ParentTaskId is null || nodes.ContainsKey(node.ParentTaskId.Value)), "ارجاع graph موجود نیست.");
        }
        foreach (var id in nodes.Keys) Visit(id);
        void Visit(Guid id)
        {
            if (state.TryGetValue(id, out var mark)) { ContractGuard.Require(mark != 1, "وابستگی چرخه‌دار است."); return; }
            state[id] = 1;
            foreach (var dependency in nodes[id].Dependencies) Visit(dependency);
            if (nodes[id].ParentTaskId is { } parent) Visit(parent);
            state[id] = 2;
        }
    }

    public static PlannerInput Pack(Guid runId, RepositoryScope scope, IReadOnlyList<CompactAgentResult> results, int maxBytes)
    {
        PlannerGuard.Items(results, 20);
        ContractGuard.Require(maxBytes is >= 1024 and <= MaxTranscriptBytes && results.Select(r => r.TaskId).Distinct().Count() == results.Count, "بودجه یا نتیجهٔ transcript معتبر نیست.");
        // ترتیب میزبان حفظ می‌شود؛ result کوچک‌تر باعث حذف خاموش نتیجهٔ قبلی نمی‌شود.
        var kept = new List<CompactAgentResult>(); var omitted = results.Select(r => r.TaskId).ToList();
        var input = Make(); GuardBytes(WriteInput(input), maxBytes);
        foreach (var result in results)
        {
            WriteResult(result); kept.Add(result); omitted.Remove(result.TaskId);
            var candidate = Make();
            if (Encoding.UTF8.GetByteCount(AgentContractJson.Write(candidate)) > maxBytes)
            { kept.RemoveAt(kept.Count - 1); omitted.Add(result.TaskId); }
        }
        input = Make(); GuardBytes(WriteInput(input), maxBytes); return input;
        PlannerInput Make() => new(runId, scope, kept.ToArray(), omitted.Order().ToArray(),
            omitted.Count == 0 && kept.Count > 0 && kept.All(r => r.Coverage == CoverageState.Complete) ? CoverageState.Complete : CoverageState.Partial);
    }
}

internal static class PlannerGuard
{
    public static void Items<T>(IReadOnlyList<T>? values, int max)
    { ContractGuard.Items(values); ContractGuard.Require(values!.Count <= max, "فهرست planner از سقف بیشتر است."); }
    public static void Ids(IReadOnlyList<Guid> values, int max)
    { Items(values, max); ContractGuard.Require(values.All(id => id != Guid.Empty) && values.Distinct().Count() == values.Count, "ارجاع planner معتبر نیست."); }
    public static void Text(string value, int max)
    { ContractGuard.Require(ContractGuard.Text(value, max) && !value.Any(char.IsControl) && RepositoryContentSafety.AllowsContent(value), "متن فشرده معتبر نیست."); }
}
