namespace CodeReviewer.Web.Services.Agentic;

public sealed record NativeCoverageItem(string Path, string Domain, ReviewSelectionState Selection,
    ReviewPipelineItemState State, bool Required, bool AnchorValid, bool ReflectionComplete, string? Limitation = null);
public sealed record NativeCoverageSummary(int Selected, int Completed, int Failed, int Waived,
    IReadOnlyDictionary<string, CoverageState> Domains, IReadOnlyList<string> Limitations);

public static class NativeReviewAggregation
{
    public static NativeCoverageSummary Build(ReviewPipelineManifestRecord manifest, IReadOnlyList<NativeCoverageItem> items,
        string currentHead, IReadOnlySet<string> requiredDomains)
    {
        if (manifest.State == ReviewPipelineManifestState.Completed)
        {
            var facts = new ReviewCompletionFacts(manifest.HeadSha, currentHead,
                items.Select(x => new ReviewCompletionItem(x.Selection, x.State, x.Required, x.Domain)).ToArray(), requiredDomains,
                items.Where(x => x.State is ReviewPipelineItemState.Completed or ReviewPipelineItemState.Reused or ReviewPipelineItemState.Waived).Select(x => x.Domain).ToHashSet(),
                items.Where(x => x.Required).All(x => x.AnchorValid), items.Where(x => x.Required).All(x => x.ReflectionComplete),
                items.Where(x => x.Required && x.Limitation is not null).Select(x => x.Limitation!).ToArray());
            NativeReviewDriftDetector.Terminal(manifest.State, facts);
        }
        var limitations = new HashSet<string>(manifest.Limitations, StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item.Selection == ReviewSelectionState.TooLarge && item.State != ReviewPipelineItemState.Waived) limitations.Add("TooLarge:" + item.Domain);
            if (item.Selection == ReviewSelectionState.Denied) limitations.Add("Denied:" + item.Domain);
            if (item.Required && !item.AnchorValid) limitations.Add("WitnessMissing:" + item.Domain);
            if (item.Required && !item.ReflectionComplete) limitations.Add("ReflectionIncomplete:" + item.Domain);
            if (item.Limitation is not null) limitations.Add(item.Limitation);
        }
        var domains = items.GroupBy(x => x.Domain).ToDictionary(x => x.Key, x => x.Any(i => i.Required && i.State == ReviewPipelineItemState.Failed)
            ? CoverageState.Partial : x.Where(i => i.Required).All(i => i.State is ReviewPipelineItemState.Completed or ReviewPipelineItemState.Reused or ReviewPipelineItemState.Waived)
                ? CoverageState.Complete : CoverageState.Partial, StringComparer.Ordinal);
        return new(items.Count(x => x.Selection == ReviewSelectionState.Selected), items.Count(x => x.State is ReviewPipelineItemState.Completed or ReviewPipelineItemState.Reused),
            items.Count(x => x.State == ReviewPipelineItemState.Failed), items.Count(x => x.State == ReviewPipelineItemState.Waived), domains, limitations.Order().ToArray());
    }
}
