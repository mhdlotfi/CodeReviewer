using System.Security.Claims;
using System.Text;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Tests;

public class AgenticRepairArtifactTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    internal sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();
        public SqlDataStore Db {get;}
        public ClaimsPrincipal User {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"repairer"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public RepositoryAccessStore Access {get;}
        public RepositoryPolicyResolver Policies {get;}
        public AuthorizedRetrievalPolicy Policy {get;}
        public RepairArtifactStore Store {get;}
        public Guid Run {get;}
        public Guid Finding {get;}
        public Fixture()
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);
            var source=new SourceConnection{Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};catalog.Upsert(source);
            Access=new(Sql.Configuration);Access.SetGrant(User,source.Id,"repo",RepositoryAccessStore.Actor(User),true);
            Policies=new(Access,catalog);Policy=Policies.Resolve(User,new(source.Id,"repo",Head),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode},[],20,12000));
            Run=Db.StartReview(new(source.Id,"repo",1,"fixture",Head,"https://example.invalid","fixture"),"fixture");
            Db.FinishReview(Run,"Completed",1,[new("correctness","high",.9,"File.cs",1,"guard","null input","add guard")]);
            Finding=Db.History(id:Run).Single().Findings.Single().FindingUid!.Value;
            Store=new(Sql.Configuration,Sql.Protection,Policies);
        }
        public RepairArtifact Artifact(int version=1,Guid? previous=null)
        {
            const string diff="--- a/File.cs\n+++ b/File.cs\n@@ -1 +1 @@\n-value.Trim();\n+value?.Trim();\n";
            var id=Guid.NewGuid();return new(new(id,Finding,Policy.Scope,RepairStage.Proposed,
                [new("File.cs",ReviewStepStore.Hash("value.Trim();\n"),ReviewStepStore.Hash("value?.Trim();\n"))],
                new(id.ToString("N"),ReviewStepStore.Hash(diff)),[]),Run,version,previous,"کنترل ورودی null",diff,
                [new("Tests.cs","ورودی null باید پذیرفته شود","Check(null);")]);
        }
        public void Dispose()=>Sql.Dispose();
    }

    [SqlServerFact]
    public async Task CorrectionBudgetIsSharedByTheWholeRunAndResumeDoesNotSpendItTwice()
    {
        using var f=new Fixture();var outcomes=await Task.WhenAll(Enumerable.Range(0,8).Select(i=>Task.Run(()=>f.Store.TryReserveCorrection(f.User,f.Policy,f.Run,"correction:"+i))));
        Assert.Equal(2,outcomes.Count(p=>p));Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairCorrectionReservations"));
        var accepted=Array.FindIndex(outcomes,p=>p);Assert.True(f.Store.TryReserveCorrection(f.User,f.Policy,f.Run,"correction:"+accepted));
        Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairCorrectionReservations"));
    }

    [SqlServerFact]
    public void MigrationRoundTripVersionsAndProtectedPayloadPreserveHistoricalReport()
    {
        using var f=new Fixture();f.Db.Initialize();f.Db.Initialize();
        var artifact=f.Store.Save(f.User,f.Policy,f.Artifact());var next=f.Store.Save(f.User,f.Policy,f.Artifact(2,artifact.Proposal.Id));
        var read=f.Store.Read(f.User,f.Policy,f.Run,artifact.Proposal.Id);
        Assert.Equal(artifact.UnifiedDiff,read.UnifiedDiff);Assert.Equal(artifact.Proposal.Files,read.Proposal.Files);
        Assert.Equal(next.PreviousId,f.Store.Read(f.User,f.Policy,f.Run,next.Proposal.Id).PreviousId);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-repair-artifacts-v1'"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairProposals WHERE ProtectedArtifact LIKE '%value%Trim%'"));
        Assert.Throws<InvalidOperationException>(()=>f.Store.Save(f.User,f.Policy,f.Artifact(3,artifact.Proposal.Id)));
        Assert.Throws<SqlException>(()=>f.Sql.Execute("UPDATE dbo.RepairProposals SET Version=99"));
        Assert.Equal("Completed",f.Db.History(id:f.Run).Single().Status);
        Assert.Equal("guard",f.Db.History(id:f.Run).Single().Findings.Single().Title);
    }

    [SqlServerFact]
    public void RevokedGrantOtherActorScopeFindingAndExcludedPathsCannotReadOrWriteArtifacts()
    {
        using var f=new Fixture();var artifact=f.Store.Save(f.User,f.Policy,f.Artifact());
        var other=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"other"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Read(other,f.Policy,f.Run,artifact.Proposal.Id));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Read(f.User,f.Policy,Guid.NewGuid(),artifact.Proposal.Id));
        var invalid=f.Artifact();
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Save(f.User,f.Policy,invalid with{Proposal=invalid.Proposal with{FindingId=Guid.NewGuid()}}));
        var narrow=f.Policies.Resolve(f.User,f.Policy.Scope,new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode},["File.cs"],20,12000));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Download(f.User,narrow,f.Run,artifact.Proposal.Id,Head));
        f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,"repo",f.Policy.Actor,false);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Read(f.User,f.Policy,f.Run,artifact.Proposal.Id));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Save(f.User,f.Policy,f.Artifact()));
    }

    [SqlServerFact]
    public void ApplicationHistoryCannotClaimExecutedTestsAndDownloadRetainsOriginalSha()
    {
        using var f=new Fixture();var artifact=f.Store.Save(f.User,f.Policy,f.Artifact());
        var images=artifact.Proposal.Files.ToDictionary(p=>p.Path,p=>p.PreimageHash);
        var valid=f.Store.RecordApplicationValidation(f.User,f.Policy,f.Run,artifact.Proposal.Id,RepairStage.ApplyValidated,"ExactPreimages",Head,images);
        Assert.Equal(1,valid.Version);
        Assert.Throws<ArgumentException>(()=>f.Store.RecordApplicationValidation(f.User,f.Policy,f.Run,artifact.Proposal.Id,RepairStage.TestsPassed,"model says pass",Head,images));
        Assert.Throws<ArgumentException>(()=>f.Store.RecordApplicationValidation(f.User,f.Policy,f.Run,artifact.Proposal.Id,RepairStage.ApplyValidated,"mismatch",Head,new Dictionary<string,string?>()));
        var stale=f.Store.RecordApplicationValidation(f.User,f.Policy,f.Run,artifact.Proposal.Id,RepairStage.Stale,"HeadChanged","bbbb",images);
        Assert.Equal(2,stale.Version);Assert.Equal(2,f.Store.Validations(f.User,f.Policy,f.Run,artifact.Proposal.Id).Count);
        var download=f.Store.Download(f.User,f.Policy,f.Run,artifact.Proposal.Id,new string('b',40));
        Assert.True(download.Stale);Assert.Contains("-stale.patch",download.FileName);
        var text=Encoding.UTF8.GetString(download.Content);Assert.Contains(Head,text);Assert.Contains("# Status: Stale",text);Assert.Contains(artifact.UnifiedDiff,text);
        Assert.Equal("Completed",f.Db.History(id:f.Run).Single().Status);
    }

    [SqlServerFact]
    public void DeleteIsAtomicAndPreservesUnrelatedRuns()
    {
        using var f=new Fixture();var artifact=f.Store.Save(f.User,f.Policy,f.Artifact());
        f.Store.RecordApplicationValidation(f.User,f.Policy,f.Run,artifact.Proposal.Id,RepairStage.Rejected,"Synthetic",Head,new Dictionary<string,string?>());
        var other=f.Db.StartReview(new(f.Policy.Scope.ConnectionId,"repo",2,"fixture",Head,"https://example.invalid","fixture"),"fixture");f.Db.FinishReview(other,"Completed",0,[]);
        f.Sql.Execute("CREATE TRIGGER dbo.RepairDeleteFailure ON dbo.RepairProposals AFTER DELETE AS THROW 51071,N'Synthetic delete failure',1;");
        Assert.Throws<SqlException>(()=>f.Db.DeleteReview(f.Run));
        Assert.Single(f.Store.Validations(f.User,f.Policy,f.Run,artifact.Proposal.Id));Assert.Single(f.Db.History(id:f.Run));
        f.Sql.Execute("DROP TRIGGER dbo.RepairDeleteFailure");
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairProposals"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairValidations"));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.Read(f.User,f.Policy,f.Run,artifact.Proposal.Id));Assert.Single(f.Db.History(id:other));
    }

    [SqlServerFact]
    public void TamperedHashesAndMalformedVersionChainsAreRejected()
    {
        using var f=new Fixture();var artifact=f.Artifact();
        Assert.Throws<ArgumentException>(()=>f.Store.Save(f.User,f.Policy,artifact with{UnifiedDiff=artifact.UnifiedDiff+"tamper"}));
        Assert.Throws<ArgumentException>(()=>f.Store.Save(f.User,f.Policy,artifact with{Version=2}));
        Assert.Throws<ArgumentException>(()=>f.Store.Save(f.User,f.Policy,artifact with{Proposal=artifact.Proposal with{Stage=RepairStage.FullyValidated}}));
        f.Store.Save(f.User,f.Policy,artifact);
        f.Sql.Execute("DISABLE TRIGGER dbo.RepairProposals_Immutable ON dbo.RepairProposals; UPDATE dbo.RepairProposals SET ContentHash=REPLICATE('0',64); ENABLE TRIGGER dbo.RepairProposals_Immutable ON dbo.RepairProposals;");
        Assert.Throws<InvalidOperationException>(()=>f.Store.Read(f.User,f.Policy,f.Run,artifact.Proposal.Id));
    }
}
