namespace CodeReviewer.Web.Services.Agentic;

public sealed record AgenticFeatureSnapshot(bool Enabled = false, bool Retrieval = false,
    bool Memory = false, bool Repair = false, bool Tuning = false)
{
    public static AgenticFeatureSnapshot Read(IConfiguration config) => new(
        config.GetValue<bool>("ReviewEngine:Agentic:Enabled"),
        config.GetValue<bool>("ReviewEngine:Agentic:Retrieval"),
        config.GetValue<bool>("ReviewEngine:Agentic:Memory"),
        config.GetValue<bool>("ReviewEngine:Agentic:Repair"),
        config.GetValue<bool>("ReviewEngine:Agentic:Tuning"));
}

public sealed record ReviewEngineSelection(ReviewEngineMode Requested, ReviewEngineMode Selected,
    AgenticFeatureSnapshot Features, string ReasonCode, string Reason);

public sealed record ReviewInvocation(MergeRequestItem Request, Guid ModelId, ReviewProfile Profile,
    Guid? ExistingRunId, bool PublishToMergeRequest, Func<Guid, Task>? OnStarted = null);

public interface IAgenticReviewEngine
{
    Task<ReviewResult> ReviewAsync(ReviewInvocation invocation, ReviewEngineSelection selection, CancellationToken ct);
}

public sealed class ReviewEngineRouter(IConfiguration config, IEnumerable<IAgenticReviewEngine> engines,SqlDataStore? database=null)
{
    private readonly IAgenticReviewEngine? engine = engines.SingleOrDefault();

    public ReviewEngineSelection Select(ReviewEngineMode requested, AgenticFeatureSnapshot? frozen = null)
    {
        ContractGuard.Enum(requested);
        var features = frozen ?? AgenticFeatureSnapshot.Read(config);
        if (requested == ReviewEngineMode.Legacy)
            return new(requested, ReviewEngineMode.Legacy, features, "LegacyRequested", "موتور فعلی انتخاب شده است.");
        if(config.GetValue<bool>("ReviewEngine:Agentic:DispatchPaused"))
            return new(requested,ReviewEngineMode.Legacy,features,"AgenticDispatchPaused","شروع کار تازهٔ Agentic متوقف است؛ مسیر Legacy اجرا می‌شود.");
        if (!features.Enabled)
            return new(requested, ReviewEngineMode.Legacy, features, "AgenticDisabled", "موتور Agentic غیرفعال است؛ مسیر فعلی اجرا می‌شود.");
        if (engine is null)
            return new(requested, ReviewEngineMode.Legacy, features, "AgenticUnavailable", "موتور Agentic هنوز در دسترس نیست؛ مسیر فعلی اجرا می‌شود.");
        return new(requested, ReviewEngineMode.Agentic, features, "AgenticAvailable", "موتور Agentic انتخاب شد.");
    }

    public async Task<ReviewResult> DispatchAsync(ReviewInvocation invocation, ReviewEngineSelection selection,
        Func<ReviewInvocation, CancellationToken, Task<ReviewResult>> legacy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // انتخاب و اختیار انتشار از invocation ثابت می‌آیند، نه از برنامهٔ تولیدشدهٔ مدل.
        if (selection.Requested != invocation.Profile.EngineMode)
            throw new InvalidOperationException("انتخاب موتور با پروفایل اجرا سازگار نیست.");
        if (selection.Selected == ReviewEngineMode.Agentic)
        {
            if (!selection.Features.Enabled || engine is null)
                throw new InvalidOperationException("موتور انتخاب‌شده در دسترس نیست.");
            try{return await engine.ReviewAsync(invocation, selection, ct);}
            catch(PlannerProtocolUnavailableException)
            {
                ct.ThrowIfCancellationRequested();
                async Task Started(Guid run)
                {
                    if(invocation.OnStarted is not null)await invocation.OnStarted(run);
                    database?.SaveSnapshot(invocation.Request.ConnectionId,$"engine:{run}",selection with{Selected=ReviewEngineMode.Legacy,ReasonCode="PlannerProtocolUnsupported",Reason="مدل planner پروتکل قابل استفاده ندارد؛ مسیر Legacy اجرا شد."});
                    database?.AppendReviewEvent(run,"مدل planner پروتکل قابل استفاده ندارد؛ مسیر Legacy اجرا شد.","Warning");
                }
                var result=await legacy(invocation with{OnStarted=Started},ct);
                return result with{FallbackReason="PlannerProtocolUnsupported"};
            }
        }
        return await legacy(invocation, ct);
    }
}
