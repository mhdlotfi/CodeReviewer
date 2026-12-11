using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticAggregationTests
{
    private static readonly RepositoryScope Scope=new(Guid.NewGuid(),"fixture",new string('a',40));
    private static readonly EvidenceChunk Witness=new(Guid.NewGuid(),Scope,EvidenceSourceKind.HeadCode,"File.cs",1,1,Scope.HeadSha,new("ref",new string('a',64)));
    private static PlanAction Action(AgentRole role=AgentRole.DomainReviewer,string? domain="correctness")=>new(Guid.NewGuid(),AgentActionKind.CreateTask,"بررسی قرارداد",role,domain,[],[],new(),"پایان محدوده","بررسی لازم است");
    private static CompactAgentResult Result(Guid id,string domain="correctness",AgentTaskState status=AgentTaskState.Succeeded)=>new(id,status,status==AgentTaskState.Succeeded?CoverageState.Complete:CoverageState.Partial,[],[Witness.Id],
        [new("File.cs",domain,status==AgentTaskState.Succeeded?CoverageState.Complete:CoverageState.Partial,status==AgentTaskState.Succeeded?null:"بررسی انجام نشد")],status==AgentTaskState.Succeeded?[]:["ModelUnavailable"],new(100,50,1,1));
    private static OrchestratorState State(params ScheduledReviewTask[] tasks)=>new(Guid.NewGuid(),Scope,"fixture","hash",new("بررسی تغییر",["File.cs"],["correctness","security"]),new(),new(true),tasks,"CompletionProposedCoverageNotAggregated");
    [Fact]
    public void FailedSecurityCannotBeHiddenByCompleteCorrectnessAndNoFindingDoesNotApproveRelease()
    {
        var correctness=Action();var security=Action(domain:"security");
        var state=State(new(correctness,AgentTaskState.Succeeded,Result(correctness.Id)),new(security,AgentTaskState.Failed,Result(security.Id,"security",AgentTaskState.Failed)));
        var report=ReviewAggregation.Build(state,_=>Witness,true);
        Assert.Equal("Incomplete",report.Status);Assert.Equal(CoverageState.Complete,report.Coverage.Single(c=>c.Domain=="correctness").Coverage);
        Assert.Equal(CoverageState.Partial,report.Coverage.Single(c=>c.Domain=="security").Coverage);Assert.False(report.ReleaseApproved);Assert.False(report.PublicationAuthorized);
        var complete=ReviewAggregation.Build(State(state.Tasks[0],new(security,AgentTaskState.Succeeded,Result(security.Id,"security"))),_=>Witness,true);
        Assert.Equal("Completed",complete.Status);Assert.Empty(complete.Findings);Assert.False(complete.ReleaseApproved);Assert.False(complete.PublicationAuthorized);
        Assert.Equal("Incomplete",ReviewAggregation.Build(state with{Tasks=[state.Tasks[0]]},_=>throw new UnauthorizedAccessException(),true).Status);
        Assert.Equal("Incomplete",ReviewAggregation.Build(State(state.Tasks[0],new(security,AgentTaskState.Succeeded,Result(security.Id,"security"))),_=>throw new UnauthorizedAccessException(),false).Status);
    }
    [Fact]
    public void CurrentDocumentationCanCompleteItsOwnScopeButCannotStandInForCodeOrHistoricalData()
    {
        var action=Action();var document=Witness with{Path="docs/contract.md",Kind=EvidenceSourceKind.Documentation};
        var result=Result(action.Id) with{CheckedScopes=[new(document.Path,"correctness",CoverageState.Complete)]};
        var state=State(new ScheduledReviewTask(action,AgentTaskState.Succeeded,result)) with{Seed=new("بررسی سند",[document.Path],["correctness"])};
        Assert.Equal("Completed",ReviewAggregation.Build(state,_=>document,true).Status);
        Assert.Equal("Incomplete",ReviewAggregation.Build(state,_=>document with{SourceVersion=new string('b',40)},true).Status);
        var code=state with{Seed=new("بررسی کد",["File.cs"],["correctness"]),Tasks=[new(action,AgentTaskState.Succeeded,Result(action.Id))]};
        Assert.Equal("Incomplete",ReviewAggregation.Build(code,_=>document with{Path="File.cs"},true).Status);
        Assert.Equal("Incomplete",ReviewAggregation.Build(state,_=>document with{Kind=EvidenceSourceKind.ReviewMemory},true).Status);
    }

    [Fact]
    public void DuplicateAgreementNeverInventsProofAndOpposingAssessmentsArePreserved()
    {
        var e=new EvidenceChunk(Guid.NewGuid(),Scope,EvidenceSourceKind.HeadCode,"File.cs",1,1,Scope.HeadSha,new("ref",new string('a',64)));
        var first=Action();var second=Action(domain:"security");var c1=new AgentClaim(Guid.NewGuid(),AgentClaimKind.FindingCandidate,"شرط ورودی رعایت نمی‌شود",[e.Id]);var c2=c1 with{Id=Guid.NewGuid()};
        var state=State(new(first,AgentTaskState.Succeeded,Result(first.Id) with{Claims=[c1],EvidenceIds=[e.Id]}),new(second,AgentTaskState.Succeeded,Result(second.Id,"security") with{Claims=[c2],EvidenceIds=[e.Id]}));
        var unresolved=Assert.Single(FindingVerificationService.Reconcile(state,_=>e));Assert.Equal(2,unresolved.ClaimIds.Count);Assert.Equal(FindingDecision.NeedsHumanReview,unresolved.Decision);
        var v1=Action(AgentRole.FindingVerifier,null) with{Kind=AgentActionKind.RequestVerification,FindingIds=[c1.Id,c2.Id]};var v2=v1 with{Id=Guid.NewGuid()};
        ScheduledReviewTask Verdict(PlanAction a,FindingDecision decision)=>new(a,AgentTaskState.Succeeded,Result(a.Id) with{Verifications=[new(c1.Id,decision,"IndependentCheck",[e.Id]),new(c2.Id,decision,"IndependentCheck",[e.Id])]});
        var verified=state with{Tasks=state.Tasks.Concat([Verdict(v1,FindingDecision.Verified)]).ToArray()};Assert.Equal(FindingDecision.Verified,Assert.Single(FindingVerificationService.Reconcile(verified,_=>e)).Decision);
        var conflict=verified with{Tasks=verified.Tasks.Concat([Verdict(v2,FindingDecision.Rejected)]).ToArray()};
        var final=Assert.Single(FindingVerificationService.Reconcile(conflict,_=>e));Assert.True(final.Disagreement);Assert.Equal(FindingDecision.NeedsHumanReview,final.Decision);Assert.Equal(4,final.Assessments.Count);
        Assert.Equal("Incomplete",ReviewAggregation.Build(conflict,_=>e,true).Status);
    }
    [Fact]
    public void NoveltyUsesContentInsteadOfNewIdsAndChecksEveryActionInTheBatch()
    {
        var e1=Guid.NewGuid();var e2=Guid.NewGuid();var a=Action() with{EvidenceIds=[e1]};var state=State(new ScheduledReviewTask(a,AgentTaskState.Succeeded,Result(a.Id))) with{StopReason=null};
        var repeated=a with{Id=Guid.NewGuid(),EvidenceIds=[e2]};
        Assert.Equal("NoveltyExhausted",Assert.Throws<InvestigationLimitException>(()=>InvestigationSafety.Validate(state,new(state.RunId,Scope,[repeated]),_=>"same-content")).Reason);
        InvestigationSafety.Validate(state,new(state.RunId,Scope,[repeated]),id=>id.ToString());
        InvestigationSafety.Validate(state,new(state.RunId,Scope,[repeated with{Paths=["Other.cs"]}]),_=>"same-content");
        Assert.Throws<InvestigationLimitException>(()=>InvestigationSafety.Validate(state with{Tasks=[]},new(state.RunId,Scope,[a,a with{Id=Guid.NewGuid()}]),_=>"same-content"));
        Assert.Throws<InvestigationLimitException>(()=>InvestigationSafety.Validate(state with{Budget=new(MaxTasks:1)},new(state.RunId,Scope,[repeated]),id=>id.ToString()));
    }
}
