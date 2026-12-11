namespace CodeReviewer.Web.Services.Agentic;

public enum NativeReviewOperation { ActiveReport, Publication, Preview, Shadow, Evaluation, Comparison, Export }
public sealed record NativeReviewSideEffectContext(NativeReviewOperation Operation,NativeReviewMode Mode,string Origin,bool PublishAllowed);

public static class NativeReviewSideEffectPolicy
{
    public static bool AllowsMutation(NativeReviewSideEffectContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if(MemoryJudgmentTrust.ExcludedOrigin(context.Origin))return false;
        if(context.Mode is not(NativeReviewMode.Pilot or NativeReviewMode.Default))return false;
        return context.Operation switch
        {
            NativeReviewOperation.ActiveReport=>true,
            NativeReviewOperation.Publication=>context.PublishAllowed,
            _=>false
        };
    }

    public static async Task<bool> ExecuteMutationAsync(NativeReviewSideEffectContext context,Func<Task> mutation)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        if(!AllowsMutation(context))return false;
        await mutation();return true;
    }
}
