namespace CodeReviewer.Web.Services.Agentic;

// The host establishes this scope. Models cannot create it or select a budget account.
public static class TuningBudgetContext
{
    private static readonly AsyncLocal<(Guid Candidate,Action<long,ModelIdentity?> ProbeCharge,Func<DateTimeOffset> Clock)?> current=new();
    public static Guid? CandidateId=>current.Value?.Candidate;
    public static DateTime DayUtc=>current.Value?.Clock().UtcDateTime.Date ?? DateTime.UtcNow.Date;
    public static void ChargeProbe(long tokens,ModelIdentity? model=null)=>current.Value?.ProbeCharge(tokens,model);
    public static IDisposable Push(Guid candidate,Action<long,ModelIdentity?> probeCharge,Func<DateTimeOffset>? clock=null)
    {
        ContractGuard.Id(candidate);var previous=current.Value;current.Value=(candidate,probeCharge,clock ?? (()=>DateTimeOffset.UtcNow));return new Scope(previous);
    }
    private sealed class Scope((Guid Candidate,Action<long,ModelIdentity?> ProbeCharge,Func<DateTimeOffset> Clock)? previous):IDisposable
    {public void Dispose()=>current.Value=previous;}
}
