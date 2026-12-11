using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed class ModelCapabilityStore(IConfiguration config, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    internal SqlConnection Open() { var c = new SqlConnection(SqlConnections.ConnectionString(config)); c.Open(); return c; }
    public static ModelIdentity Identity(AiConnection model) => new(model.Id, model.Provider,
        new Uri(model.Endpoint.TrimEnd('/') + "/").AbsoluteUri, model.Model, model.CredentialRevision,
        model.Provider == "AgentClientProtocol" ? "acp-v1" : "chat-dialect-v2");
    public static string Fingerprint(ModelIdentity identity)
    {
        identity.Validate(); return ReviewStepStore.Hash(AgentContractJson.Write(identity));
    }
    public static string EndpointKey(ModelIdentity identity) => ReviewStepStore.Hash(new Uri(identity.Endpoint).AbsoluteUri);
    public ModelCapabilitySnapshot? Read(ModelIdentity identity)
    {
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "SELECT TOP(1) Snapshot FROM dbo.ModelCapabilitySnapshots WHERE Fingerprint=@key AND Invalidated=0 AND ExpiresUtc>@now ORDER BY TestedUtc DESC";
        q.Parameters.AddWithValue("@key", Fingerprint(identity)); q.Parameters.AddWithValue("@now", clock.GetUtcNow().UtcDateTime);
        return q.ExecuteScalar() is string json ? AgentContractJson.Read<ModelCapabilitySnapshot>(json) : null;
    }
    public void Save(ModelCapabilitySnapshot snapshot)
    {
        snapshot.Validate(); using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "INSERT dbo.ModelCapabilitySnapshots(Id,ConnectionId,Fingerprint,Version,Snapshot,TestedUtc,ExpiresUtc) VALUES(@id,@connection,@key,1,@json,@tested,@expires)";
        q.Parameters.AddWithValue("@id", snapshot.Id); q.Parameters.AddWithValue("@connection", snapshot.Identity.ConnectionId);
        q.Parameters.AddWithValue("@key", Fingerprint(snapshot.Identity)); q.Parameters.AddWithValue("@json", AgentContractJson.Write(snapshot));
        q.Parameters.AddWithValue("@tested", snapshot.TestedUtc.UtcDateTime); q.Parameters.AddWithValue("@expires", snapshot.ExpiresUtc.UtcDateTime); q.ExecuteNonQuery();
    }
    public void Invalidate(ModelIdentity identity)
    {
        using var c = Open(); using var q = c.CreateCommand();
        q.CommandText = "UPDATE dbo.ModelCapabilitySnapshots SET Invalidated=1 WHERE Fingerprint=@key";
        q.Parameters.AddWithValue("@key", Fingerprint(identity)); q.ExecuteNonQuery();
    }
    // قفل بین میزبان‌هاست؛ پایان scope حتی در cancellation آن را آزاد می‌کند.
    internal async Task<SqlConnection> AcquireProbeLockAsync(ModelIdentity identity, CancellationToken ct)
    {
        // Session applock نباید همراه connection به pool برگردد؛ بستن این session قفل را قطعی آزاد می‌کند.
        var c = new SqlConnection(new SqlConnectionStringBuilder(SqlConnections.ConnectionString(config)) {Pooling=false}.ConnectionString);
        try
        {
            await c.OpenAsync(ct); using var q = c.CreateCommand();
            q.CommandText = "DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@key,@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=1000; SELECT @r;";
            q.Parameters.AddWithValue("@key", "CodeReviewer.ModelEndpoint:" + EndpointKey(identity));
            while (Convert.ToInt32(await q.ExecuteScalarAsync(ct)) < 0) { await Task.Delay(100, ct); }
            using var active=c.CreateCommand();
            active.CommandText="SELECT COUNT(*) FROM dbo.ModelReservations WHERE EndpointKey=@endpoint AND IsSettled=0 AND SlotExpiresUtc>SYSUTCDATETIME()";
            active.Parameters.AddWithValue("@endpoint",EndpointKey(identity));
            while(Convert.ToInt32(await active.ExecuteScalarAsync(ct))>0) await Task.Delay(100,ct);
            return c;
        }
        catch { await c.DisposeAsync(); throw; }
    }
}
