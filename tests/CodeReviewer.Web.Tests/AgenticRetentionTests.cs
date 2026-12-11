using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticRetentionTests
{
    private sealed class FutureClock:TimeProvider{public override DateTimeOffset GetUtcNow()=>DateTimeOffset.UtcNow.AddDays(40);}
    [SqlServerFact]
    public void AutomaticExpiryHonorsLegalHoldThenPurgesArtifactsAndIndexWithoutTouchingOtherRepository()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();
        var policy=f.Policies.Resolve(f.User,f.Policy.Scope,new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.ReviewMemory},[],20,12000));
        var repairs=new RepairArtifactStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);repairs.Save(f.User,policy,f.Artifact());
        var memories=new ReviewMemoryStore(f.Sql.Configuration,f.Sql.Protection,f.Policies,f.Db);memories.ImportHistorical(f.User,policy,f.Run);
        var cache=new RepositoryEvidenceStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);
        var snapshot=cache.Begin(f.User,policy,new(policy.Scope.HeadSha,CoverageState.Complete,[new("File.cs","",null)]));
        cache.PutFile(f.User,policy,snapshot.Id,new("File.cs",policy.Scope.HeadSha,RepositoryReadState.Found,"value.Trim();\n",ReviewStepStore.Hash("value.Trim();\n")));
        var other=f.Db.StartReview(new(policy.Scope.ConnectionId,"another-repo",1,"other",policy.Scope.HeadSha,"https://example.invalid","fixture"),"fixture");f.Db.FinishReview(other,"Completed",0,[]);
        var retention=new RepositoryRetentionStore(f.Sql.Configuration,f.Policies,f.Db,new FutureClock());
        retention.Configure(f.User,policy,30,true);Assert.Equal("LegalHold",retention.Purge(f.User,policy).Reason);
        Assert.Single(repairs.List(f.User,policy,f.Run));Assert.NotEmpty(cache.ReadChunks(f.User,policy,snapshot.Id));
        retention.Configure(f.User,policy,30,false);var result=retention.Purge(f.User,policy);
        Assert.Equal(1,result.DeletedRuns);Assert.Equal(1,result.DeletedSnapshots);Assert.Empty(f.Db.History(id:f.Run));
        Assert.Single(f.Db.History(id:other));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairProposals"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ContextChunks"));
        Assert.Throws<UnauthorizedAccessException>(()=>cache.ReadChunks(f.User,policy,snapshot.Id));
        Assert.Equal(0,retention.Purge(f.User,policy).DeletedRuns);
    }

    [SqlServerFact]
    public void ConfiguredAutomaticPurgeRevalidatesProtectedAuthorityAfterGrantRevocation()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var actors=new ReviewActor(f.Sql.Protection);
        var retention=new RepositoryRetentionStore(f.Sql.Configuration,f.Policies,f.Db,new FutureClock(),f.Sql.Protection,actors);
        retention.Configure(f.User,f.Policy,1,true);Assert.Equal("LegalHold",Assert.Single(retention.PurgeConfigured()).Reason);
        f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,f.Policy.Scope.RepositoryId,f.Policy.Actor,false);
        Assert.Equal("AuthorityRevoked",Assert.Single(retention.PurgeConfigured()).Reason);Assert.Single(f.Db.History(id:f.Run));
    }

    [SqlServerFact]
    public void PurgeFailureRollsBackAllRunsAndLegalHoldDoesNotChangeExplicitReviewDeletion()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var retention=new RepositoryRetentionStore(f.Sql.Configuration,f.Policies,f.Db,new FutureClock());
        retention.Configure(f.User,f.Policy,1,false);
        f.Sql.Execute("CREATE TRIGGER dbo.TestRefuseDelete ON dbo.ReviewRuns AFTER DELETE AS THROW 51199,'Fixture rollback',1;");
        Assert.Throws<Microsoft.Data.SqlClient.SqlException>(()=>retention.Purge(f.User,f.Policy));Assert.Single(f.Db.History(id:f.Run));
        f.Sql.Execute("DROP TRIGGER dbo.TestRefuseDelete");
        retention.Configure(f.User,f.Policy,1,true);Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));
    }
}
