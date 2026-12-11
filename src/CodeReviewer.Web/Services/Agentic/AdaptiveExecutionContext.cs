namespace CodeReviewer.Web.Services.Agentic;

public static class AdaptiveExecutionContext
{
    private static readonly AsyncLocal<AdaptiveSettings?> current=new();
    public static AdaptiveSettings? Current=>current.Value;
    public static string PromptInstruction=>Current?.PromptVersion=="compact-v1"?" Keep each summary brief; preserve witnesses, uncertainty and all required schema fields.":"";
    public static IDisposable Push(AdaptiveSettings? settings)
    {settings?.Validate();var previous=current.Value;current.Value=settings;return new Scope(previous);}
    private sealed class Scope(AdaptiveSettings? previous):IDisposable{public void Dispose()=>current.Value=previous;}
}
