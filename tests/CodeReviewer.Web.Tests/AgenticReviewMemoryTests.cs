using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;

namespace CodeReviewer.Web.Tests;

public class AgenticReviewMemoryTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static ReviewFinding Finding(string title="missing guard")=>new("Correctness","high",.9,"File.cs",2,title,"observable failure","add guard","exact witness");
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public Guid Run {get;}
        public ClaimsPrincipal Owner {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"owner"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public SourceConnection Connection {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};
        public RepositoryAccessStore Access {get;}public RepositoryPolicyResolver Resolver {get;}public AuthorizedRetrievalPolicy Policy {get;}public ReviewMemoryStore Memory {get;}
        public Fixture(string origin="manual",IReadOnlyList<ReviewFinding>? findings=null,bool finish=true)
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);catalog.Upsert(Connection);
            Access=new(Sql.Configuration);Access.SetGrant(Owner,Connection.Id,"repo",RepositoryAccessStore.Actor(Owner),true);
            Resolver=new(Access,catalog);Policy=Resolver.Resolve(Owner,new(Connection.Id,"repo",Head),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.ReviewMemory},[],20,12000));
            Run=Db.StartReview(new(Connection.Id,"repo",1,"fixture",Head,"https://example.invalid","fixture"),"fixture",origin);
            if(finish) Db.FinishReview(Run,"Completed",1,findings ?? [Finding()]);
            Memory=new(Sql.Configuration,Sql.Protection,Resolver,Db);
        }
        public void Dispose()=>Sql.Dispose();
    }
    [Fact]
    public void FingerprintCollisionAndDuplicateOccurrencesDoNotMergeFindingIdentity()
    {
        var run=Guid.NewGuid();var forcedFingerprint=new string('a',64);
        var first=FindingIdentity.DeriveUid(run,forcedFingerprint,FindingIdentity.Material(Head,Finding()));
        var second=FindingIdentity.DeriveUid(run,forcedFingerprint,FindingIdentity.Material(Head,Finding("different defect")));
        Assert.NotEqual(first,second);Assert.Equal(first,FindingIdentity.DeriveUid(run,forcedFingerprint,FindingIdentity.Material(Head,Finding())));
        Assert.NotEqual(first,FindingIdentity.DeriveUid(run,forcedFingerprint,FindingIdentity.Material(Head,Finding()),1));
        Assert.NotEqual(first,FindingIdentity.DeriveUid(Guid.NewGuid(),forcedFingerprint,FindingIdentity.Material(Head,Finding())));
    }
    [SqlServerFact]
    public void MigrationAndLegacyBackfillAreIdempotentAndPreserveHistoricalText()
    {
        using var f=new Fixture(findings:[]);
        f.Sql.Execute("INSERT dbo.Findings(ReviewId,Category,Severity,Confidence,FilePath,Line,Title,Description,Suggestion) VALUES(@run,'Correctness','high',0.9,'File.cs',2,'legacy title','legacy claim','legacy fix')",("@run",f.Run));
        var before=JsonSerializer.Serialize(f.Db.History(id:f.Run).Single().Findings);
        f.Db.Initialize();var uid=Assert.Single(f.Db.History(id:f.Run).Single().Findings).FindingUid;
        Assert.NotNull(uid);Assert.Equal(before,JsonSerializer.Serialize(f.Db.History(id:f.Run).Single().Findings));
        f.Db.Initialize();Assert.Equal(uid,Assert.Single(f.Db.History(id:f.Run).Single().Findings).FindingUid);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-review-memory-v1'"));
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingIdentities"));
    }
    [SqlServerFact]
    public void ProgressiveReportRewriteKeepsCanonicalUidAndDuplicateRecordsDistinct()
    {
        using var f=new Fixture(finish:false);var findings=new[]{Finding(),Finding()};
        f.Db.FinishReview(f.Run,"Running",1,findings);var first=f.Db.History(id:f.Run).Single().Findings.Select(x=>x.FindingUid).ToArray();
        Assert.Equal(2,first.Distinct().Count());
        f.Db.FinishReview(f.Run,"Completed",1,findings.Select(x=>x with {Confidence=.95}).ToArray());
        Assert.Equal(first,f.Db.History(id:f.Run).Single().Findings.Select(x=>x.FindingUid));Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingIdentities"));
    }
    [SqlServerFact]
    public void HistoricalImportNeverPromotesTrustAndProtectedRecordsRoundTripIdempotently()
    {
        using var f=new Fixture();var before=JsonSerializer.Serialize(f.Db.History(id:f.Run).Single());
        var first=f.Memory.ImportHistorical(f.Owner,f.Policy,f.Run);Assert.Equal(1,first.Imported);
        var record=Assert.Single(f.Memory.ReadHistorical(f.Owner,f.Policy,f.Run));Assert.Equal(MemoryTrust.UnverifiedHistorical,record.Entry.Trust);
        Assert.Equal(Head,record.Entry.SourceVersion);Assert.Equal(Finding() with {FindingUid=null},record.Claim);
        var again=f.Memory.ImportHistorical(f.Owner,f.Policy,f.Run);Assert.Equal(0,again.Imported);Assert.Equal(1,again.Existing);
        Assert.Equal(before,JsonSerializer.Serialize(f.Db.History(id:f.Run).Single()));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingFeedback"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries WHERE ProtectedClaim LIKE '%observable failure%'"));
    }
    [SqlServerFact]
    public void ForeignRepositoryRevokedAccessSensitiveClaimsAndEvaluationAreNotImported()
    {
        using(var f=new Fixture(findings:[Finding() with {File=".env"},Finding() with {Description="password='synthetic-secret'"}]))
        {
            Assert.Equal(2,f.Memory.ImportHistorical(f.Owner,f.Policy,f.Run).Filtered);Assert.Empty(f.Memory.ReadHistorical(f.Owner,f.Policy,f.Run));
            var wrong=f.Policy with {Scope=f.Policy.Scope with {RepositoryId="other"}};
            Assert.Throws<UnauthorizedAccessException>(()=>f.Memory.ImportHistorical(f.Owner,wrong,f.Run));
            f.Access.SetGrant(f.Owner,f.Connection.Id,"repo",RepositoryAccessStore.Actor(f.Owner),false);
            Assert.Throws<UnauthorizedAccessException>(()=>f.Memory.ReadHistorical(f.Owner,f.Policy,f.Run));
        }
        using(var f=new Fixture(origin:"Evaluation")) {Assert.True(f.Memory.ImportHistorical(f.Owner,f.Policy,f.Run).ExcludedOrigin);Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));}
    }
    [SqlServerFact]
    public void FeedbackUpdatesAreForbiddenAndExplicitTerminalReviewDeletionPurgesDependencies()
    {
        using var f=new Fixture();f.Memory.ImportHistorical(f.Owner,f.Policy,f.Run);
        var uid=Assert.Single(f.Db.History(id:f.Run).Single().Findings).FindingUid!.Value;var feedback=Guid.NewGuid();
        f.Sql.Execute("INSERT dbo.FindingFeedback(Id,FindingUid,Actor,Label,Authority,ProtectedComment) VALUES(@id,@uid,'owner','Useful','Human','protected-fixture')",("@id",feedback),("@uid",uid));
        Assert.Throws<SqlException>(()=>f.Sql.Execute("UPDATE dbo.FindingFeedback SET Label='Valid' WHERE Id=@id",("@id",feedback)));
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingFeedback WHERE Label='Useful'"));
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));
        foreach(var table in new[]{"ReviewMemoryEntries","FindingFeedback","FindingIdentities"}) Assert.Equal(0,f.Sql.Scalar($"SELECT COUNT(*) FROM dbo.{table}"));
    }
    [SqlServerFact]
    public void ImportFailureRollsBackAllClaimsAndDoesNotChangeReview()
    {
        using var f=new Fixture(findings:[Finding(),Finding("second defect")]);
        f.Sql.Execute("CREATE TRIGGER dbo.FailMemoryImport ON dbo.ReviewMemoryEntries AFTER INSERT AS THROW 51999,N'synthetic failure',1;");
        Assert.Throws<SqlException>(()=>f.Memory.ImportHistorical(f.Owner,f.Policy,f.Run));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));Assert.Equal(2,f.Db.History(id:f.Run).Single().Findings.Count);
    }
}
