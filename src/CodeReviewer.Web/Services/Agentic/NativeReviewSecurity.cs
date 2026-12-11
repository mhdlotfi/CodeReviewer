namespace CodeReviewer.Web.Services.Agentic;

public static class NativeReviewRedactor
{
    public static string Exception(Exception error) => error switch
    {
        ReviewPipelineException pipeline => $"NativePipeline:{pipeline.FailureClass}:{SafeCode(pipeline.Code)}",
        OperationCanceledException => "NativePipeline:Cancelled",
        UnauthorizedAccessException => "NativePipeline:Authorization",
        _ => "NativePipeline:Internal:" + error.GetType().Name
    };
    public static string SafeCode(string code) => code.Length <= 100 && code.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or ':') ? code : "Redacted";
}

public static class NativeReviewDriftDetector
{
    public static void Selection(string expected, IEnumerable<ReviewSelectionDecision> actual)
    {
        if (expected != ReviewSelector.Fingerprint(actual)) throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "SelectionDrift", "selection drift");
    }
    public static void AnchorCitation(FindingAnchorResolutionContract anchor, bool citationValid)
    {
        if (!citationValid || anchor.Status is FindingAnchorStatus.Ambiguous or FindingAnchorStatus.Missing or FindingAnchorStatus.Stale)
            throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "AnchorCitationDrift", "anchor/citation drift");
    }
    public static void Terminal(ReviewPipelineManifestState state, ReviewCompletionFacts facts)
    {
        if (state == ReviewPipelineManifestState.Completed && !ReviewCompletionPredicate.IsCompleted(facts))
            throw new ReviewPipelineException(ReviewPipelineFailureClass.Integrity, "TerminalCoverageDrift", "terminal/coverage drift");
    }
}
