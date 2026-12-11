using System.Diagnostics.Metrics;

namespace CodeReviewer.Web.Services.Agentic;

public static class NativeReviewTelemetry
{
    private static readonly Meter Meter = new("CodeReviewer.NativeReview", "1.0.0");
    private static readonly Counter<long> Events = Meter.CreateCounter<long>("native_review_events");
    private static readonly Histogram<double> Usage = Meter.CreateHistogram<double>("native_review_usage", "tokens");

    public static void Event(string stage, string outcome) => Events.Add(1,
        new KeyValuePair<string, object?>("stage", Safe(stage)), new KeyValuePair<string, object?>("outcome", Safe(outcome)));
    public static void Tokens(string stage, long tokens) => Usage.Record(Math.Max(0, tokens), new KeyValuePair<string, object?>("stage", Safe(stage)));
    private static string Safe(string value) => value switch
    {
        "selection" or "grouping" or "review" or "anchor" or "reflection" or "terminal" or "comparison" or "export" => value,
        "success" or "failed" or "ambiguous" or "missing" or "accepted" or "rejected" or "human" or "partial" => value,
        _ => "other"
    };
}
