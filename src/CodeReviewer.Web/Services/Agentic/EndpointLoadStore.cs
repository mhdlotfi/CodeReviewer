using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Services.Agentic;

public sealed record OperationalLoadLimit(int Concurrency,int InputTokens,long Revision,string Reason);
public sealed class EndpointLoadStore(IConfiguration config,TimeProvider? timeProvider=null)
{
    private readonly TimeProvider clock=timeProvider ?? TimeProvider.System;
    private static void Add(SqlCommand q,string name,object value)
    {if(value is DateTime time)q.Parameters.Add(name,System.Data.SqlDbType.DateTime2).Value=time;else q.Parameters.AddWithValue(name,value);}
    public OperationalLoadLimit Read(ModelIdentity model,int concurrency,int inputTokens)
    {
        model.Validate();if(concurrency is <1 or >16 || inputTokens<1)throw new ArgumentException("محدودیت بار معتبر نیست.");
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var q=c.CreateCommand();
        Add(q,"@endpoint",ModelCapabilityStore.EndpointKey(model));Add(q,"@model",ModelCapabilityStore.Fingerprint(model));
        q.CommandText="SELECT Concurrency,Revision FROM dbo.EndpointOperationalLimits WHERE EndpointKey=@endpoint";var actual=concurrency;long revision=0;
        using(var r=q.ExecuteReader())if(r.Read()){actual=Math.Min(actual,r.GetInt32(0));revision=r.GetInt64(1);}
        q.CommandText="SELECT InputTokens,Revision FROM dbo.ModelOperationalInputLimits WHERE ModelFingerprint=@model";
        using(var r=q.ExecuteReader())if(r.Read()){inputTokens=Math.Min(inputTokens,r.GetInt32(0));revision=Math.Max(revision,r.GetInt64(1));}
        return new(actual,inputTokens,revision,revision==0?"ObservedBaseline":"ConservativeOperationalReduction");
    }
    public OperationalLoadLimit Observe(ModelIdentity model,Guid observation,ModelErrorKind? error,int concurrency,int inputTokens,long? latencyMilliseconds=null,int timeoutSeconds=120)
    {
        ContractGuard.Id(observation);model.Validate();
        if(concurrency is <1 or >16 || inputTokens<1 || timeoutSeconds is <1 or >600 || latencyMilliseconds<0)throw new ArgumentException("محدودیت observed معتبر نیست.");
        var reason=error==ModelErrorKind.RateLimited?"Observed429":error==ModelErrorKind.AttemptTimeout?"ObservedTimeout":latencyMilliseconds>=timeoutSeconds*800L?"ObservedHighLatency":null;
        if(reason is null)return Read(model,concurrency,inputTokens);
        using var c=new SqlConnection(SqlConnections.ConnectionString(config));c.Open();using var tx=c.BeginTransaction();using var q=c.CreateCommand();q.Transaction=tx;
        Add(q,"@endpoint",ModelCapabilityStore.EndpointKey(model));Add(q,"@model",ModelCapabilityStore.Fingerprint(model));Add(q,"@observation",observation);
        Add(q,"@concurrency",concurrency);Add(q,"@input",inputTokens);Add(q,"@reason",reason);Add(q,"@now",clock.GetUtcNow().UtcDateTime);
        Add(q,"@lockResource","CodeReviewer.ModelEndpoint:"+ModelCapabilityStore.EndpointKey(model));
        q.CommandText="""
            DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=@lockResource,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000;
            IF @lock<0 THROW 51091,N'Operational load lock unavailable',1;
            IF NOT EXISTS(SELECT 1 FROM dbo.OperationalLoadObservations WITH(UPDLOCK,HOLDLOCK) WHERE Id=@observation)
            BEGIN
                IF NOT EXISTS(SELECT 1 FROM dbo.EndpointOperationalLimits WITH(UPDLOCK,HOLDLOCK) WHERE EndpointKey=@endpoint)
                    INSERT dbo.EndpointOperationalLimits(EndpointKey,Concurrency,UpdatedUtc) VALUES(@endpoint,@concurrency,@now);
                IF NOT EXISTS(SELECT 1 FROM dbo.ModelOperationalInputLimits WITH(UPDLOCK,HOLDLOCK) WHERE ModelFingerprint=@model)
                    INSERT dbo.ModelOperationalInputLimits(ModelFingerprint,InputTokens,UpdatedUtc) VALUES(@model,@input,@now);
                UPDATE dbo.EndpointOperationalLimits SET Concurrency=CASE WHEN Concurrency>1 THEN (Concurrency+1)/2 ELSE 1 END,Revision=Revision+1,UpdatedUtc=@now WHERE EndpointKey=@endpoint;
                UPDATE dbo.ModelOperationalInputLimits SET InputTokens=CASE WHEN InputTokens>256 THEN CASE WHEN InputTokens*4/5<256 THEN 256 ELSE InputTokens*4/5 END ELSE InputTokens END,Revision=Revision+1,UpdatedUtc=@now WHERE ModelFingerprint=@model;
                INSERT dbo.OperationalLoadObservations(Id,EndpointKey,ModelFingerprint,Reason,ObservedUtc) VALUES(@observation,@endpoint,@model,@reason,@now);
            END;
            """;
        q.ExecuteNonQuery();tx.Commit();return Read(model,concurrency,inputTokens);
    }
}
