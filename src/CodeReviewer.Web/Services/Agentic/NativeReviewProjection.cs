namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewPipelineProjectionStatus(string Status, bool Available, Guid? ManifestId,
    ReviewPipelineManifestState? ManifestState, string ReasonCode);

public sealed class ReviewPipelineProjection(SqlDataStore database, ReviewPipelineManifestStore manifests)
{
    public ReviewPipelineProjectionStatus ForRun(Guid run)
    {
        var review = database.History(id: run, includeDetails: false).SingleOrDefault()
            ?? throw new KeyNotFoundException("گزارش یافت نشد.");
        var manifest = manifests.ReadByRun(run);
        if (manifest is not null) return new("Native", true, manifest.Id, manifest.State, "ManifestAvailable");
        return review.Origin is "ContextAware" or "ConnectedModel"
            ? new("ContextAware", false, null, null, "NoNativeManifest")
            : new("Unavailable", false, null, null, "ManifestUnavailable");
    }
}
