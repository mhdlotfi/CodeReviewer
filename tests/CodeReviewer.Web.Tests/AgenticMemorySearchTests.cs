using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticMemorySearchTests
{
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public Guid Run {get;}public Guid[] Uids {get;}
        public ClaimsPrincipal Owner {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"owner"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public SourceConnection Connection {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};
        public RepositoryAccessStore Access {get;}public RepositoryPolicyResolver Resolver {get;}public AuthorizedRetrievalPolicy Policy {get;}
        public ReviewMemoryStore Historical {get;}public FindingJudgmentStore Judgments {get;}public ReviewMemorySearch Search {get;}
        public Fixture()
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);catalog.Upsert(Connection);Access=new(Sql.Configuration);Resolver=new(Access,catalog);
            Access.SetGrant(Owner,Connection.Id,"repo",RepositoryAccessStore.Actor(Owner),true);Policy=Resolver.Resolve(Owner,new(Connection.Id,"repo",Sha),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.ReviewMemory},[],20,24000));
            Run=Db.StartReview(new(Connection.Id,"repo",1,"fixture",Sha,"https://example.invalid","fixture"),"fixture","manual");
            Db.FinishReview(Run,"Completed",1,new[]{"confirmed","rejected","legacy"}.Select(t=>new ReviewFinding("Correctness","high",.9,"File.cs",2,"Submit "+t,"checkout fails","add guard","Submit")).ToArray());
            Uids=Db.History(id:Run).Single().Findings.Select(f=>f.FindingUid!.Value).ToArray();Historical=new(Sql.Configuration,Sql.Protection,Resolver,Db);Judgments=new(Sql.Configuration,Sql.Protection,Resolver,Db);Search=new(Sql.Configuration,Resolver,Historical,Judgments);
            Historical.ImportHistorical(Owner,Policy,Run);Judgments.RecordJudgment(Owner,Policy,Run,Uids[0],FindingFeedbackLabel.Valid);Judgments.RecordJudgment(Owner,Policy,Run,Uids[1],FindingFeedbackLabel.FalsePositive);
        }
        public void Dispose()=>Sql.Dispose();
    }
    private static MemorySearchQuery Query=>new(["File.cs"],["checkout"],["Submit"],[],[],[],10,20000);
    [SqlServerFact]
    public void ConfirmedRejectedAndHistoricalHaveDeterministicRankAndActualProvenance()
    {
        using var f=new Fixture();var result=f.Search.Search(f.Owner,f.Policy,Query);
        Assert.Equal(CoverageState.Complete,result.Coverage);Assert.Equal(5,result.Hits.Count);
        Assert.Equal(MemoryTrust.VerifiedFinding,result.Hits[0].EffectiveTrust);Assert.Equal(MemoryTrust.RejectedFinding,result.Hits[1].EffectiveTrust);
        Assert.Contains(result.Hits,h=>h.EffectiveTrust==MemoryTrust.UnverifiedHistorical);
        Assert.All(result.Hits,h=>{Assert.Equal(f.Run,h.Entry.SourceRunId);Assert.Equal("repo",h.Entry.Scope.RepositoryId);Assert.Equal(Sha,h.Entry.SourceVersion);Assert.True(h.NeedsHeadRevalidation);Assert.Equal(EvidenceSourceKind.ReviewMemory,h.SourceKind);});
        Assert.Contains(result.Hits,h=>h.Reasons.Contains("FeatureTextMatch"));
        Assert.Equal(result.Hits.Select(h=>h.Entry.Id),f.Search.Search(f.Owner,f.Policy,Query).Hits.Select(h=>h.Entry.Id));
        var fingerprint=MemorySearchRanking.ErrorFingerprint(f.Db.History(id:f.Run).Single().Findings[2]);
        var exact=f.Search.Search(f.Owner,f.Policy,Query with {Paths=[],Features=[],Symbols=[],ErrorFingerprints=[fingerprint]});
        Assert.Contains(exact.Hits,h=>h.Reasons.Contains("ErrorFingerprintMatch"));
    }
    [SqlServerFact]
    public void SupersededRejectionIsNotCurrentAndDisagreementIsPreserved()
    {
        using var f=new Fixture();var previous=f.Judgments.Current(f.Owner,f.Policy,f.Run,f.Uids[1]).Single().Validity!;
        f.Judgments.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uids[1],FindingFeedbackLabel.Valid,"new caller conditions",previous.Id);
        var result=f.Search.Search(f.Owner,f.Policy,Query);Assert.DoesNotContain(result.Hits,h=>h.EffectiveTrust==MemoryTrust.RejectedFinding && h.FindingUid==f.Uids[1]);
        Assert.Contains(f.Search.Search(f.Owner,f.Policy,Query with {IncludeSuperseded=true}).Hits,h=>h.EffectiveTrust==MemoryTrust.Superseded && !h.Current);
        var other=new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"other"),new Claim(ClaimTypes.Role,"Reviewer")],"fixture"));
        f.Access.SetGrant(f.Owner,f.Connection.Id,"repo",RepositoryAccessStore.Actor(other),true);
        var policy=f.Resolver.Resolve(other,f.Policy.Scope,f.Policy.Policy);f.Judgments.RecordJudgment(other,policy,f.Run,f.Uids[0],FindingFeedbackLabel.FalsePositive,"independent rejection");
        result=f.Search.Search(f.Owner,f.Policy,Query);Assert.Contains("ConflictingHumanJudgments",result.Limitations);Assert.Equal(2,result.Hits.Count(h=>h.FindingUid==f.Uids[0] && h.Origin=="HumanJudgment" && h.Disagreement));
    }
    [SqlServerFact]
    public void ForeignRepositoryRevocationAndDeletedReviewCannotBeRetrieved()
    {
        using var f=new Fixture();var wrong=f.Policy with {Scope=f.Policy.Scope with {RepositoryId="other"}};
        Assert.Throws<UnauthorizedAccessException>(()=>f.Search.Search(f.Owner,wrong,Query));
        f.Access.SetGrant(f.Owner,f.Connection.Id,"other",RepositoryAccessStore.Actor(f.Owner),true);var other=f.Resolver.Resolve(f.Owner,new(f.Connection.Id,"other",Sha),f.Policy.Policy);
        Assert.Empty(f.Search.Search(f.Owner,other,Query).Hits);
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.Empty(f.Search.Search(f.Owner,f.Policy,Query).Hits);
        f.Access.SetGrant(f.Owner,f.Connection.Id,"repo",RepositoryAccessStore.Actor(f.Owner),false);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Search.Search(f.Owner,f.Policy,Query));
    }
    [SqlServerFact]
    public void BoundsAndMissingRuleVersionStayExplicitlyPartial()
    {
        using var f=new Fixture();var small=f.Search.Search(f.Owner,f.Policy,Query with {MaxTokens=1});Assert.Empty(small.Hits);Assert.Equal(CoverageState.Partial,small.Coverage);Assert.Contains("MemoryEvidenceBudget",small.Limitations);
        Assert.Equal(CoverageState.Partial,f.Search.Search(f.Owner,f.Policy,Query with {MaxCandidates=1}).Coverage);
        var rules=f.Search.Search(f.Owner,f.Policy,Query with {RuleVersions=["unknown-rule:2"]});Assert.Equal(CoverageState.Partial,rules.Coverage);Assert.Contains("RuleVersionMetadataUnavailable",rules.Limitations);
        f.Sql.Execute("UPDATE dbo.ReviewMemoryEntries SET RuleVersion='forged-rule:1'");
        rules=f.Search.Search(f.Owner,f.Policy,Query with {RuleVersions=["forged-rule:1"]});Assert.All(rules.Hits,h=>Assert.Null(h.RuleVersion));Assert.Contains("RuleVersionMetadataUnverified",rules.Limitations);
    }
    [SqlServerFact]
    public void LargeHistoryIsBoundedBeforeDecryptingPayloads()
    {
        using var f=new Fixture();
        f.Sql.Execute("DECLARE @n int=0; WHILE @n<101 BEGIN INSERT dbo.ReviewMemoryEntries(Id,SourceRunId,FindingUid,ConnectionId,RepositoryId,HeadSha,Trust,Origin,SourceVersion,ContentHash,ProtectedClaim) VALUES(NEWID(),@run,@uid,@connection,'repo',@sha,'Hypothesis','HumanDecision',@sha,REPLICATE('a',64),'not-decrypted'); SET @n=@n+1; END",("@run",f.Run),("@uid",f.Uids[0]),("@connection",f.Connection.Id),("@sha",Sha));
        var result=f.Search.Search(f.Owner,f.Policy,Query);Assert.Equal(CoverageState.Partial,result.Coverage);Assert.Contains("MemoryHistoryLimit",result.Limitations);
        Assert.DoesNotContain(result.Hits,h=>h.FindingUid==f.Uids[0]);
    }
    [SqlServerFact]
    public void RevokedChildDoesNotResurrectSupersededTrustAndCorruptPayloadIsNotDelivered()
    {
        using var f=new Fixture();var previous=f.Judgments.Current(f.Owner,f.Policy,f.Run,f.Uids[0]).Single().Validity!;
        var child=f.Judgments.RecordJudgment(f.Owner,f.Policy,f.Run,f.Uids[0],FindingFeedbackLabel.FalsePositive,"changed conditions",previous.Id);
        f.Sql.Execute("UPDATE dbo.ReviewMemoryEntries SET Status='Revoked' WHERE DecisionId=@id",("@id",child.Id));
        var result=f.Search.Search(f.Owner,f.Policy,Query);Assert.DoesNotContain(result.Hits,h=>h.FindingUid==f.Uids[0] && h.EffectiveTrust==MemoryTrust.VerifiedFinding);
        f.Sql.Execute("UPDATE dbo.ReviewMemoryEntries SET ProtectedClaim='corrupt' WHERE FindingUid=@uid",("@uid",f.Uids[2]));
        result=f.Search.Search(f.Owner,f.Policy,Query);Assert.Equal(CoverageState.Partial,result.Coverage);Assert.DoesNotContain(result.Hits,h=>h.FindingUid==f.Uids[2]);
    }
}
