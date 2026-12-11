namespace CodeReviewer.Web.Services.Agentic;

public static class NativeReviewStateMachine
{
    private static readonly IReadOnlyDictionary<ReviewPipelineManifestState, IReadOnlySet<ReviewPipelineManifestState>> Manifest =
        new Dictionary<ReviewPipelineManifestState, IReadOnlySet<ReviewPipelineManifestState>>
        {
            [ReviewPipelineManifestState.Draft] = Set(ReviewPipelineManifestState.Sealed, ReviewPipelineManifestState.Cancelled, ReviewPipelineManifestState.Failed),
            [ReviewPipelineManifestState.Sealed] = Set(ReviewPipelineManifestState.Running, ReviewPipelineManifestState.Cancelled, ReviewPipelineManifestState.Stale, ReviewPipelineManifestState.Failed),
            [ReviewPipelineManifestState.Running] = Set(ReviewPipelineManifestState.Completed, ReviewPipelineManifestState.Incomplete, ReviewPipelineManifestState.Failed, ReviewPipelineManifestState.TimedOut, ReviewPipelineManifestState.Cancelled, ReviewPipelineManifestState.Stale),
            [ReviewPipelineManifestState.Completed] = Set(), [ReviewPipelineManifestState.Incomplete] = Set(),
            [ReviewPipelineManifestState.Failed] = Set(), [ReviewPipelineManifestState.TimedOut] = Set(),
            [ReviewPipelineManifestState.Cancelled] = Set(), [ReviewPipelineManifestState.Stale] = Set()
        };

    private static readonly IReadOnlyDictionary<ReviewPipelineItemState, IReadOnlySet<ReviewPipelineItemState>> Item =
        new Dictionary<ReviewPipelineItemState, IReadOnlySet<ReviewPipelineItemState>>
        {
            [ReviewPipelineItemState.Pending] = ItemSet(ReviewPipelineItemState.Running, ReviewPipelineItemState.Reused, ReviewPipelineItemState.Waived, ReviewPipelineItemState.Failed),
            [ReviewPipelineItemState.Running] = ItemSet(ReviewPipelineItemState.Completed, ReviewPipelineItemState.Failed),
            [ReviewPipelineItemState.Completed] = ItemSet(), [ReviewPipelineItemState.Reused] = ItemSet(),
            [ReviewPipelineItemState.Failed] = ItemSet(), [ReviewPipelineItemState.Waived] = ItemSet()
        };

    public static bool CanTransition(ReviewPipelineManifestState from, ReviewPipelineManifestState to) => from == to || Manifest[from].Contains(to);
    public static bool CanTransition(ReviewPipelineItemState from, ReviewPipelineItemState to) => from == to || Item[from].Contains(to);
    public static bool CanTransition(ReviewPipelineGroupState from, ReviewPipelineGroupState to)
        => CanTransition((ReviewPipelineItemState)from, (ReviewPipelineItemState)to);

    public static void EnsureTransition(ReviewPipelineManifestState from, ReviewPipelineManifestState to)
    {
        if (!CanTransition(from, to)) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "InvalidManifestTransition", $"گذار {from} به {to} مجاز نیست.");
    }

    public static void EnsureTransition(ReviewPipelineItemState from, ReviewPipelineItemState to)
    {
        if (!CanTransition(from, to)) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "InvalidItemTransition", $"گذار {from} به {to} مجاز نیست.");
    }

    private static IReadOnlySet<ReviewPipelineManifestState> Set(params ReviewPipelineManifestState[] states) => states.ToHashSet();
    private static IReadOnlySet<ReviewPipelineItemState> ItemSet(params ReviewPipelineItemState[] states) => states.ToHashSet();
}

public sealed record ReviewCompletionItem(ReviewSelectionState Selection, ReviewPipelineItemState State, bool Required, string Domain);
public sealed record ReviewCompletionFacts(string FrozenHead, string CurrentHead, IReadOnlyList<ReviewCompletionItem> Items,
    IReadOnlySet<string> RequiredDomains, IReadOnlySet<string> CompletedDomains, bool AnchorsComplete,
    bool ReflectionsComplete, IReadOnlyList<string> BlockingLimitations);

public static class ReviewCompletionPredicate
{
    public static bool IsCompleted(ReviewCompletionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (!string.Equals(facts.FrozenHead, facts.CurrentHead, StringComparison.Ordinal)) return false;
        if (facts.BlockingLimitations.Count != 0 || !facts.AnchorsComplete || !facts.ReflectionsComplete) return false;
        if (!facts.RequiredDomains.IsSubsetOf(facts.CompletedDomains)) return false;
        foreach (var item in facts.Items.Where(x => x.Required))
        {
            if (item.Selection is ReviewSelectionState.Denied or ReviewSelectionState.TooLarge) return false;
            if (item.Selection == ReviewSelectionState.Selected && item.State is not (ReviewPipelineItemState.Completed or ReviewPipelineItemState.Reused or ReviewPipelineItemState.Waived)) return false;
        }
        return true;
    }
}

public static class ReviewRecoveryPolicy
{
    public static bool Retry(ReviewPipelineFailureClass failure, int attempt, int maxAttempts = 3) => attempt < maxAttempts
        && failure is ReviewPipelineFailureClass.Transient or ReviewPipelineFailureClass.Truncation or ReviewPipelineFailureClass.Tool;
    public static bool Repack(ReviewPipelineFailureClass failure) => failure is ReviewPipelineFailureClass.Truncation or ReviewPipelineFailureClass.Budget;
}
