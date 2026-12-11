using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class FindingJudgmentSmoke
{
    // Test labels belong to a temporary diagnostic copy, never to the real source review.
    public static void Run(IServiceProvider services,IConfiguration config,ReviewRun original)
    {
        var user=EngineeringKnowledgeSetup.LocalOwner(config);var db=services.GetRequiredService<SqlDataStore>();
        var before=JsonSerializer.Serialize(original);var claim=original.Findings.FirstOrDefault() ?? throw new InvalidOperationException("سابقهٔ واقعی یافته ندارد.");
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,new(original.MergeRequest.ConnectionId,original.MergeRequest.RepositoryId,original.MergeRequest.Sha),
            new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.ReviewMemory},[],20,12000));
        var run=db.StartReview(original.MergeRequest,"diagnostic","FeedbackDiagnostic",new());
        try
        {
            db.FinishReview(run,"DiagnosticCompleted",1,[claim]);var uid=db.History(id:run).Single().Findings.Single().FindingUid!.Value;
            var store=services.GetRequiredService<FindingJudgmentStore>();
            var rejected=store.RecordJudgment(user,policy,run,uid,FindingFeedbackLabel.FalsePositive,"synthetic diagnostic judgment; not a real finding assessment");
            store.RecordJudgment(user,policy,run,uid,FindingFeedbackLabel.Useful,"synthetic usefulness only");
            var approved=store.RecordJudgment(user,policy,run,uid,FindingFeedbackLabel.Valid,"synthetic changed judgment; no trusted quality label",rejected.Id);
            store.RecordDecision(user,policy,run,uid,FindingDecisionKind.Defer,"synthetic decision; investigate later");
            store.RecordOutcome(user,policy,run,uid,FindingOutcomeKind.Unknown,"synthetic outcome; no accepted repair asserted");
            var feedback=store.ReadFeedback(user,policy,run,uid);var current=store.Current(user,policy,run,uid).Single();var memory=store.ReadMemory(user,policy,run,uid);
            var unchanged=before==JsonSerializer.Serialize(db.History(id:original.Id).Single());
            var passed=feedback.Count==3 && approved.SupersedesId==rejected.Id && current.Validity?.Label==FindingFeedbackLabel.Valid && current.Usefulness?.Label==FindingFeedbackLabel.Useful && memory.Count==5 && memory.All(m=>m.Entry.Trust==MemoryTrust.Hypothesis) && unchanged;
            Console.WriteLine(JsonSerializer.Serialize(new {Diagnostic="FindingJudgmentRealSql",original.MergeRequest.RepositoryId,SourceRun=original.Id,FeedbackHistory=feedback.Count,
                ChangedJudgmentPreserved=approved.SupersedesId==rejected.Id,UsefulIndependent=current.Usefulness?.Label==FindingFeedbackLabel.Useful,
                DecisionRecords=store.ReadDecisions(user,policy,run,uid).Count,OutcomeRecords=store.ReadOutcomes(user,policy,run,uid).Count,
                MemoryRecords=memory.Count,TrustedTestLabels=memory.Count(m=>m.Entry.Trust!=MemoryTrust.Hypothesis),OriginalReviewUnchanged=unchanged,Passed=passed,ModelCalls=0,PublicationCalls=0}));
            if(!passed) throw new InvalidOperationException("آزمون واقعی قضاوت پاس نشد.");
        }
        finally
        {
            if(db.ReadReviewLog(run)?.Status=="Running") db.FinishReview(run,"Failed",0,[]);
            if(db.DeleteReview(run)!=ReviewDeleteResult.Deleted) throw new InvalidOperationException("پاک‌سازی اجرای تشخیصی کامل نشد.");
            Console.WriteLine(JsonSerializer.Serialize(new {Diagnostic="FindingJudgmentRealSql",TemporaryRunDeleted=true}));
        }
    }
}
