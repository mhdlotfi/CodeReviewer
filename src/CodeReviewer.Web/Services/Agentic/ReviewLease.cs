using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record ReviewLease(Guid RunId, Guid Owner, long Fence);
public sealed class ReviewLeaseLostException() : OperationCanceledException("مالکیت اجرای بازبینی از دست رفت.");

public static class ReviewLeaseContext
{
    private static readonly AsyncLocal<ReviewLease?> CurrentLease = new();
    public static ReviewLease? Current => CurrentLease.Value;
    public static IDisposable Push(ReviewLease lease)
    {
        var previous=CurrentLease.Value; CurrentLease.Value=lease;
        return new Scope(()=>CurrentLease.Value=previous);
    }
    private sealed class Scope(Action restore) : IDisposable { public void Dispose()=>restore(); }

    // قفل تا commit نگه داشته می‌شود؛ مالک جدید نمی‌تواند میان کنترل fence و write وارد شود.
    public static void Guard(SqlCommand command,Guid? runId=null)
    {
        if(Current is not { } lease) return;
        if(runId.HasValue && runId.Value!=lease.RunId) throw new ReviewLeaseLostException();
        var previous=command.CommandText;
        command.CommandText="SELECT COUNT(*) FROM dbo.ReviewJobs WITH(UPDLOCK,HOLDLOCK) WHERE RunId=@leaseRun AND LeaseOwner=@leaseOwner AND LeaseFence=@leaseFence AND State='Running' AND LeaseExpiresUtc>SYSUTCDATETIME()";
        command.Parameters.AddWithValue("@leaseRun",lease.RunId); command.Parameters.AddWithValue("@leaseOwner",lease.Owner); command.Parameters.AddWithValue("@leaseFence",lease.Fence);
        var owned=(int)command.ExecuteScalar()! == 1;
        command.Parameters.RemoveAt("@leaseRun"); command.Parameters.RemoveAt("@leaseOwner"); command.Parameters.RemoveAt("@leaseFence"); command.CommandText=previous;
        if(!owned) throw new ReviewLeaseLostException();
    }
}
