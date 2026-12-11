using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticFindingJudgmentTests
{
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public Guid Run {get;}public Guid Uid {get;}
        public ClaimsPrincipal Owner {get;}=User("owner","Admin");public SourceConnection Connection {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};
        public RepositoryAccessStore Access {get;}public RepositoryPolicyResolver Resolver {get;}public AuthorizedRetrievalPolicy Policy {get;}public FindingJudgmentStore Store {get;}
        public Fixture(string origin="manual")
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);catalog.Upsert(Connection);Access=new(Sql.Configuration);Resolver=new(Access,catalog);
            Policy=For(Owner);Run=Db.StartReview(new(Connection.Id,"repo",1,"fixture",Sha,"https://example.invalid","fixture"),"fixture",origin);
            Db.FinishReview(Run,"Completed",1,[new("Correctness","high",.9,"File.cs",2,"missing guard","observable failure","add guard","exact witness")]);
            Uid=Db.History(id:Run).Single().Findings.Single().FindingUid!.Value;Store=new(Sql.Configuration,Sql.Protection,Resolver,Db);
        }
        public AuthorizedRetrievalPolicy For(ClaimsPrincipal user) {Access.SetGrant(Owner,Connection.Id,"repo",RepositoryAccessStore.Actor(user),true);return Resolver.Resolve(user,new(Connection.Id,"repo",Sha),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.ReviewMemory},[],20,12000));}
        public void Dispose()=>Sql.Dispose();
    }
    private static ClaimsPrincipal User(string name,string role)=>new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,name),new Claim(ClaimTypes.Role,role)],"fixture"));
    [Fact]
    public void SilenceModelAgreementAndUsefulnessCannotEstablishValidity()
    {
        Assert.Equal(MemoryTrust.Hypothesis,MemoryJudgmentTrust.From(null,FindingFeedbackAuthority.Human,"manual"));
        foreach(var authority in new[]{FindingFeedbackAuthority.Model,FindingFeedbackAuthority.Tool}) Assert.Equal(MemoryTrust.Hypothesis,MemoryJudgmentTrust.From(FindingFeedbackLabel.Valid,authority,"manual"));
        foreach(var label in new[]{FindingFeedbackLabel.Useful,FindingFeedbackLabel.NotUseful,FindingFeedbackLabel.AlreadyKnown}) Assert.Equal(MemoryTrust.Hypothesis,MemoryJudgmentTrust.From(label,FindingFeedbackAuthority.Human,"manual"));
        Assert.Equal(MemoryTrust.Hypothesis,MemoryJudgmentTrust.From(FindingFeedbackLabel.Valid,FindingFeedbackAuthority.Human,"Evaluation"));
    }
    [SqlServerFact]
    public void ChangedJudgmentPreservesReportHistoryAndIndependentUsefulness()
    {
        using var f=new Fixture();var before=JsonSerializer.Serialize(f.Db.History(id:f.Run).Single());
        Assert.Empty(f.Store.Current(f.Owner,f.Policy,f.Run,f.Uid));
        var rejected=f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.FalsePositive,"caller has a guard");
        f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Useful);
        var current=Assert.Single(f.Store.Current(f.Owner,f.Policy,f.Run,f.Uid));Assert.Equal(FindingFeedbackLabel.FalsePositive,current.Validity!.Label);Assert.Equal(FindingFeedbackLabel.Useful,current.Usefulness!.Label);
        var valid=f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Valid,"guard applies to another caller",rejected.Id);
        Assert.Equal(rejected.Id,valid.SupersedesId);Assert.Equal(3,f.Store.ReadFeedback(f.Owner,f.Policy,f.Run,f.Uid).Count);
        Assert.Equal(FindingFeedbackLabel.Valid,Assert.Single(f.Store.Current(f.Owner,f.Policy,f.Run,f.Uid)).Validity!.Label);
        Assert.Equal(before,JsonSerializer.Serialize(f.Db.History(id:f.Run).Single()));
        var memory=f.Store.ReadMemory(f.Owner,f.Policy,f.Run,f.Uid);Assert.Equal(3,memory.Count);
        Assert.Contains(memory,m=>m.Entry.Trust==MemoryTrust.RejectedFinding);Assert.Contains(memory,m=>m.Entry.Trust==MemoryTrust.VerifiedFinding);
        Assert.Contains(memory,m=>m.Judgment?.Label==FindingFeedbackLabel.Useful && m.Entry.Trust==MemoryTrust.Hypothesis);
    }
    [SqlServerFact]
    public void DecisionsAndOutcomesHaveCommitProvenanceWithoutImplicitValidity()
    {
        using var f=new Fixture();var decision=f.Store.RecordDecision(f.Owner,f.Policy,f.Run,f.Uid,FindingDecisionKind.Defer,"need more evidence");
        var accepted=f.Store.RecordDecision(f.Owner,f.Policy,f.Run,f.Uid,FindingDecisionKind.AcceptSuggestion,"reviewed suggestion",decision.Id);
        Assert.Equal(decision.Id,accepted.SupersedesId);Assert.Equal(2,f.Store.ReadDecisions(f.Owner,f.Policy,f.Run,f.Uid).Count);
        Assert.Throws<ArgumentException>(()=>f.Store.RecordOutcome(f.Owner,f.Policy,f.Run,f.Uid,FindingOutcomeKind.FixAccepted,"reviewed fix"));
        var outcome=f.Store.RecordOutcome(f.Owner,f.Policy,f.Run,f.Uid,FindingOutcomeKind.FixAccepted,"human accepted at commit",new string('b',40));
        Assert.Equal(outcome,Assert.Single(f.Store.ReadOutcomes(f.Owner,f.Policy,f.Run,f.Uid)));
        Assert.Empty(f.Store.Current(f.Owner,f.Policy,f.Run,f.Uid));Assert.All(f.Store.ReadMemory(f.Owner,f.Policy,f.Run,f.Uid),m=>Assert.Equal(MemoryTrust.Hypothesis,m.Entry.Trust));
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingDecisions"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingOutcomes"));
    }
    [SqlServerFact]
    public void SupersessionCannotForkOrCrossActorDimensionOrFinding()
    {
        using var f=new Fixture();var previous=f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.FalsePositive);
        var results=new System.Collections.Concurrent.ConcurrentBag<bool>();
        Parallel.For(0,2,_=>{try {f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Valid,"changed reasoning",previous.Id);results.Add(true);}catch(InvalidOperationException) {results.Add(false);}});
        Assert.Equal(1,results.Count(x=>x));Assert.Equal(1,results.Count(x=>!x));
        Assert.Throws<InvalidOperationException>(()=>f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Useful,"invalid dimension",previous.Id));
        var other=User("other","Reviewer");var otherPolicy=f.For(other);
        Assert.Throws<InvalidOperationException>(()=>f.Store.RecordJudgment(other,otherPolicy,f.Run,f.Uid,FindingFeedbackLabel.Valid,"cross actor",previous.Id));
        f.Store.RecordJudgment(other,otherPolicy,f.Run,f.Uid,FindingFeedbackLabel.FalsePositive,"independent judgment");
        Assert.Equal(2,f.Store.Current(f.Owner,f.Policy,f.Run,f.Uid).Count);Assert.Equal(3,f.Store.ReadFeedback(f.Owner,f.Policy,f.Run,f.Uid).Count);
    }
    [SqlServerFact]
    public void UnauthorizedInputsAndSensitiveReasonsCannotCreateJudgments()
    {
        using var f=new Fixture();var reader=User("reader","Reader");var policy=f.For(reader);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.RecordJudgment(reader,policy,f.Run,f.Uid,FindingFeedbackLabel.Valid));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,Guid.NewGuid(),FindingFeedbackLabel.Valid));
        Assert.Throws<ArgumentException>(()=>f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Valid,"password='synthetic-secret'"));
        f.Access.SetGrant(f.Owner,f.Connection.Id,"repo",RepositoryAccessStore.Actor(f.Owner),false);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Store.ReadFeedback(f.Owner,f.Policy,f.Run,f.Uid));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingFeedback"));
    }
    [SqlServerFact]
    public void DiagnosticOrEvaluationLabelsCannotContaminateTrustedMemory()
    {
        using var f=new Fixture("FeedbackDiagnostic");f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Valid,"synthetic test judgment");
        Assert.Equal(MemoryTrust.Hypothesis,Assert.Single(f.Store.ReadMemory(f.Owner,f.Policy,f.Run,f.Uid)).Entry.Trust);
        f.Db.Initialize();Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-finding-judgments-v1'"));
    }
    [SqlServerFact]
    public void MemoryFailureRollsBackFeedbackAndPreservesReview()
    {
        using var f=new Fixture();f.Sql.Execute("CREATE TRIGGER dbo.FailJudgedMemory ON dbo.ReviewMemoryEntries AFTER INSERT AS THROW 51999,N'synthetic failure',1;");
        Assert.Throws<Microsoft.Data.SqlClient.SqlException>(()=>f.Store.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uid,FindingFeedbackLabel.Valid));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.FindingFeedback"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ReviewMemoryEntries"));Assert.Single(f.Db.History(id:f.Run).Single().Findings);
    }
}
