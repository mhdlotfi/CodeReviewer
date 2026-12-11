namespace CodeReviewer.Web.Services.Agentic;

public sealed record NativePipelineEvaluationMetrics(int Version, MetricRatio AnchorAccuracy, MetricRatio AnchorAmbiguity,
    MetricRatio ReflectionAccepted, MetricRatio FalsePositiveRate, MetricRatio CriticalRecall, MetricRatio CoverageCompletion,
    double? MedianTokens, double? P95Latency, int UnknownLabels, int UnknownUsage);

public sealed record NativeEvaluationObservation(bool? AnchorCorrect, bool AnchorAmbiguous, ReflectionDisposition? Reflection,
    bool? FalsePositive, bool? CriticalFound, bool? CoverageComplete, long? Tokens, long? LatencyMilliseconds);

public static class NativePipelineMetrics
{
    public static NativePipelineEvaluationMetrics Calculate(IReadOnlyList<NativeEvaluationObservation> rows)
    {
        static MetricRatio Ratio(IEnumerable<bool?> values)
        {
            var a = values.ToArray(); return new(a.Count(x => x == true), a.Count(x => x.HasValue), a.Count(x => !x.HasValue));
        }
        var anchors = rows.Where(x => x.AnchorCorrect.HasValue).ToArray();
        var tokens = rows.Where(x => x.Tokens.HasValue).Select(x => (double)x.Tokens!.Value).Order().ToArray();
        var latency = rows.Where(x => x.LatencyMilliseconds.HasValue).Select(x => (double)x.LatencyMilliseconds!.Value).Order().ToArray();
        static double? Percentile(double[] values, double p) => values.Length == 0 ? null : values[Math.Clamp((int)Math.Ceiling(p * values.Length) - 1, 0, values.Length - 1)];
        var reflection = rows.Select(x => x.Reflection.HasValue ? x.Reflection == ReflectionDisposition.Accepted : (bool?)null);
        return new(1, Ratio(rows.Select(x => x.AnchorCorrect)), new(rows.Count(x => x.AnchorAmbiguous), anchors.Length, rows.Count(x => !x.AnchorCorrect.HasValue)),
            Ratio(reflection), Ratio(rows.Select(x => x.FalsePositive)), Ratio(rows.Select(x => x.CriticalFound)), Ratio(rows.Select(x => x.CoverageComplete)),
            tokens.Length == 0 ? null : Percentile(tokens, .5), Percentile(latency, .95),
            rows.Count(x => !x.FalsePositive.HasValue || !x.CriticalFound.HasValue), rows.Count(x => !x.Tokens.HasValue || !x.LatencyMilliseconds.HasValue));
    }
}
