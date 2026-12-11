using System.Diagnostics.Metrics;

namespace CodeReviewer.Web.Services.Agentic;

// Only numeric measurements and closed enums enter this surface. No prompt, body,
// repository path, endpoint, user identity, credential or provider request ID is accepted.
public static class AgenticTelemetry
{
    public const string MeterName="CodeReviewer.Agentic";
    private static readonly Meter meter=new(MeterName,"1.0");
    private static readonly Counter<long> requests=meter.CreateCounter<long>("review.model.requests");
    private static readonly Counter<long> reserved=meter.CreateCounter<long>("review.model.reserved_tokens");
    private static readonly Counter<long> errors=meter.CreateCounter<long>("review.model.errors");
    private static readonly Histogram<long> latency=meter.CreateHistogram<long>("review.model.latency_ms");
    public static void Reserved(long tokens,bool tuning){requests.Add(1,new KeyValuePair<string,object?>("tuning",tuning));reserved.Add(tokens,new KeyValuePair<string,object?>("tuning",tuning));}
    public static void Error(ModelErrorKind kind)=>errors.Add(1,new KeyValuePair<string,object?>("error",kind.ToString()));
    public static void Latency(long milliseconds)=>latency.Record(Math.Max(0,milliseconds));
}
