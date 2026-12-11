using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public sealed class NativeReviewPipelineCoreTests
{
    private static readonly string H = new('a', 64);
    private static NativeReviewPipelineRequest Request(NativeReviewMode mode = NativeReviewMode.Shadow) => new(Guid.NewGuid(),
        new(Guid.NewGuid(), "repo", "head", "base"), "actor", mode, H, H, H, H, H, "native-v1");
    private sealed class SuggestOnce(RelocationSuggestion suggestion) : IRelocationSuggester
    {
        public int Calls { get; private set; }
        public Task<RelocationSuggestion?> SuggestAsync(string path, string quote, IReadOnlyList<string> allowedPaths, CancellationToken ct)
        { Calls++; return Task.FromResult<RelocationSuggestion?>(suggestion); }
    }
    private sealed class SlowReflection : IReflectionEvaluator
    {
        public async Task<ReflectionDecisionContract> EvaluateAsync(ReflectionCandidate candidate, CancellationToken ct)
        { await Task.Delay(TimeSpan.FromSeconds(5), ct); throw new InvalidOperationException(); }
    }
    private sealed class ReflectionTools(Func<AuthorizedToolCall,CancellationToken,Task<RetrievalResult>> invoke) : IBoundReviewTools
    {
        public int Registrations {get;private set;}
        public ArtifactReference RegisterArguments(RepositoryToolArguments input){Registrations++;return new("args",H);}
        public Task<RetrievalResult> InvokeAsync(AuthorizedToolCall call,CancellationToken ct)=>invoke(call,ct);
    }

    [Fact]
    public void ContractRoundTripRejectsUnknownEnumAndOversizedPayload()
    {
        var request = Request();
        Assert.Equal(request, NativeReviewContractJson.Read<NativeReviewPipelineRequest>(NativeReviewContractJson.Write(request)));
        var json = NativeReviewContractJson.Write(request).Replace("\"Shadow\"", "\"FutureMode\"");
        Assert.Throws<JsonException>(() => NativeReviewContractJson.Read<NativeReviewPipelineRequest>(json));
        Assert.Throws<JsonException>(() => NativeReviewContractJson.Read<NativeReviewPipelineRequest>(new string('x', NativeReviewContractJson.MaxPayloadBytes + 1)));
        Assert.DoesNotContain("source", NativeReviewContractJson.Write(request), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SelectorSecurityPrecedesIncludeAndSealDetectsDrift()
    {
        var policy = new ReviewSelectionPolicy(["**"], ["src/**"], ["secret/**"]);
        var denied = ReviewSelector.Decide(new(0, "secret/token.txt", "x", false, false), policy);
        Assert.Equal(ReviewSelectionState.Denied, denied.State);
        var inputs = new[] { new ReviewSelectionInput(0, "src/a.cs", "+x", false, false) };
        var sealedItems = ReviewSelector.Build(inputs, policy);
        Assert.Throws<ReviewPipelineException>(() => ReviewSelector.EnsureSealed(sealedItems,
            [new(0, "src/a.cs", "+y", false, false)], policy));
    }

    [Fact]
    public void SelectorReasonPrecedenceCoversEveryGate()
    {
        var policy = new ReviewSelectionPolicy(["included/**"], ["excluded/**"], ["denied/**"], 10, true);
        Assert.Equal("SecurityDenied", ReviewSelector.Decide(new(0, "denied/a", "x", false, false, Binary: true), policy).ReasonCode);
        Assert.Equal("Binary", ReviewSelector.Decide(new(1, "included/a", "x", false, false, Binary: true), policy).ReasonCode);
        Assert.Equal("ProviderTooLarge", ReviewSelector.Decide(new(2, "a", "x", false, true), policy).ReasonCode);
        Assert.Equal("TokenCeiling", ReviewSelector.Decide(new(3, "a", "x", false, false, EstimatedTokens: 11), policy).ReasonCode);
        Assert.Equal("Deleted", ReviewSelector.Decide(new(4, "a", "x", false, false, Deleted: true), policy).ReasonCode);
        Assert.Equal("ApprovedExclude", ReviewSelector.Decide(new(5, "excluded/a", "x", false, false), policy).ReasonCode);
        Assert.Equal("Generated", ReviewSelector.Decide(new(6, "a", "x", true, false), policy).ReasonCode);
        Assert.Equal("CapabilityUnsupported", ReviewSelector.Decide(new(7, "a", "x", false, false, CapabilitySupported: false), policy).ReasonCode);
        Assert.Equal("ApprovedInclude", ReviewSelector.Decide(new(8, "included/a", "x", true, false), policy).ReasonCode);
        Assert.Equal("Selected", ReviewSelector.Decide(new(9, "a", "x", false, false), policy).ReasonCode);
    }

    [Fact]
    public void SelectionNormalizationHandlesUnicodeCrlfAndStableOrdering()
    {
        var composed = "src/caf\u00e9.cs"; var decomposed = "src/cafe\u0301.cs";
        var a = ReviewSelector.Decide(new(0, composed, "+x\r\n y", false, false), ReviewSelectionPolicy.Default);
        var b = ReviewSelector.Decide(new(0, decomposed, "+x\n y", false, false), ReviewSelectionPolicy.Default);
        Assert.Equal(a.Path, b.Path); Assert.Equal(a.DiffHash, b.DiffHash);
        var random = new Random(42);
        for (var i = 0; i < 200; i++)
        {
            var path = $"src/{random.Next(100000):D5}/f{random.Next(100000):D5}.cs";
            Assert.Equal(ReviewSelectionState.Selected, ReviewSelector.Decide(new(i, path, "+line", false, false), ReviewSelectionPolicy.Default).State);
        }
    }

    [Fact]
    public void InputIdentityIsOrderIndependentButSensitiveToEffectiveInput()
    {
        var request = Request();
        var a = new ReviewSelectionDecision(0, "a.cs", H, ReviewSelectionState.Selected, "Selected", true);
        var b = new ReviewSelectionDecision(1, "b.cs", H, ReviewSelectionState.Selected, "Selected", true);
        var first = ReviewInputIdentity.Create(request, [a, b], H);
        var second = ReviewInputIdentity.Create(request, [b, a], H);
        Assert.Equal(first, second);
        Assert.NotEqual(first, ReviewInputIdentity.Create(request with { PipelineVersion = "native-v2" }, [a, b], H));
    }

    [Fact]
    public void GroupPlannerIsBoundedDeterministicAndCoversEveryItemOnce()
    {
        ReviewGroupingItem[] items = [new(0, "src/a.cs", 100), new(1, "src/b.cs", 100), new(2, "tests/a.cs", 100)];
        var first = ReviewGroupPlanner.Plan(items, new(1, 1000));
        var second = ReviewGroupPlanner.Plan(items.Reverse().ToArray(), new(1, 1000));
        Assert.Equal(first.Select(x => x.Fingerprint), second.Select(x => x.Fingerprint));
        Assert.All(first, x => Assert.Single(x.ItemIndexes));
        ReviewGroupPlanner.ValidateCoverage([0, 1, 2], first);
        Assert.Throws<ReviewPipelineException>(() => ReviewGroupPlanner.AcceptSuggestion(items, [new("bad", [0, 0, 2])]));
    }

    [Fact]
    public async Task GroupingModelContractHasNoSourceAndProviderFailureFallsBackWithoutDroppingItems()
    {
        ReviewGroupingItem[] items = [new(0, "src/a.cs", 2000), new(1, "tests/a.cs", 3000)];
        ReviewGroupingModelRequest? observed = null;
        var fallback = await ReviewGroupPlanner.PlanWithFallbackAsync(items, (request, _) =>
        {
            observed = request; throw new JsonException("bad grouping");
        }, new(1, 10000), default);
        Assert.NotNull(observed); Assert.DoesNotContain("src/a.cs", NativeReviewContractJson.Write(observed!));
        Assert.Equal([0, 1], fallback.SelectMany(x => x.ItemIndexes).Order().ToArray());
        Assert.All(fallback, x => Assert.Single(x.ItemIndexes));
    }

    [Fact]
    public void HeuristicPlannerRecognizesEverySupportedStrategy()
    {
        Assert.Equal("SingleFile", Assert.Single(ReviewGroupPlanner.Plan([new(0, "src/a.cs", 1)])).Strategy);
        Assert.Contains(ReviewGroupPlanner.Plan([new(0, "src/a.cs", 1), new(1, "src/b.cs", 1)]), x => x.Strategy == "SmallChange");
        Assert.Contains(ReviewGroupPlanner.Plan([new(0, "src/new.cs", 1, "src/old.cs"), new(1, "src/x.cs", 1, "src/y.cs")]), x => x.Strategy == "RenamePair");
        Assert.Contains(ReviewGroupPlanner.Plan([new(0, "src/Order.cs", 1), new(1, "tests/Order.cs", 1)]), x => x.Strategy == "ProductionTest");
        Assert.Contains(ReviewGroupPlanner.Plan([new(0, "contracts/IOrder.cs", 1), new(1, "src/Order.cs", 1)]), x => x.Strategy == "ContractImplementation");
        Assert.Contains(ReviewGroupPlanner.Plan([new(0, "locale/fa.po", 1), new(1, "locale/en.po", 1)]), x => x.Strategy == "LocalizationSibling");
    }

    [Fact]
    public void StateMachineRejectsTerminalRewriteAndCompletionRequiresCoverage()
    {
        Assert.True(NativeReviewStateMachine.CanTransition(ReviewPipelineManifestState.Running, ReviewPipelineManifestState.Completed));
        Assert.False(NativeReviewStateMachine.CanTransition(ReviewPipelineManifestState.Completed, ReviewPipelineManifestState.Failed));
        Assert.Throws<ReviewPipelineException>(() => NativeReviewStateMachine.EnsureTransition(ReviewPipelineManifestState.Completed, ReviewPipelineManifestState.Failed));
        var facts = new ReviewCompletionFacts("h", "h", [new(ReviewSelectionState.TooLarge, ReviewPipelineItemState.Pending, true, "security")],
            new HashSet<string> { "security" }, new HashSet<string> { "security" }, true, true, []);
        Assert.False(ReviewCompletionPredicate.IsCompleted(facts));
        Assert.True(ReviewCompletionPredicate.IsCompleted(facts with
        {
            Items = [new(ReviewSelectionState.Selected, ReviewPipelineItemState.Completed, true, "security")]
        }));
    }

    [Fact]
    public void StateMachinesEnumerateEveryPairAndCompletionHonorsWaiverAndRequiredDomain()
    {
        var terminal = new HashSet<ReviewPipelineManifestState> { ReviewPipelineManifestState.Completed, ReviewPipelineManifestState.Incomplete,
            ReviewPipelineManifestState.Failed, ReviewPipelineManifestState.TimedOut, ReviewPipelineManifestState.Cancelled, ReviewPipelineManifestState.Stale };
        foreach (var from in Enum.GetValues<ReviewPipelineManifestState>())
        foreach (var to in Enum.GetValues<ReviewPipelineManifestState>())
            if (terminal.Contains(from) && from != to) Assert.False(NativeReviewStateMachine.CanTransition(from, to));
        foreach (var from in Enum.GetValues<ReviewPipelineItemState>())
        foreach (var to in Enum.GetValues<ReviewPipelineItemState>())
            if (from is ReviewPipelineItemState.Completed or ReviewPipelineItemState.Reused or ReviewPipelineItemState.Failed or ReviewPipelineItemState.Waived && from != to)
                Assert.False(NativeReviewStateMachine.CanTransition(from, to));

        var waived = new ReviewCompletionFacts("h", "h", [new(ReviewSelectionState.Excluded, ReviewPipelineItemState.Waived, true, "security")],
            new HashSet<string> { "security" }, new HashSet<string>(), true, true, []);
        Assert.False(ReviewCompletionPredicate.IsCompleted(waived));
        Assert.True(ReviewCompletionPredicate.IsCompleted(waived with { CompletedDomains = new HashSet<string> { "security" } }));
        Assert.False(ReviewCompletionPredicate.IsCompleted(waived with { CompletedDomains = new HashSet<string> { "security" }, BlockingLimitations = ["NoFindingsButCoverageIncomplete"] }));
    }

    [Fact]
    public void RuleResolutionIsStableAndHigherLayerReplacesLower()
    {
        var low = new ReviewRuleSnapshotContract(Guid.NewGuid(), ReviewRuleLayer.Server, ReviewRuleAuthority.System, 1,
            [new("R1", "low", ["src/**"], ReviewRuleMergeMode.Replace)], "v1");
        var high = new ReviewRuleSnapshotContract(Guid.NewGuid(), ReviewRuleLayer.Run, ReviewRuleAuthority.Reviewer, 1,
            [new("R1", "high", ["src/a.cs"], ReviewRuleMergeMode.Replace)], "v2");
        var resolved = ReviewRuleResolver.Resolve([high, low]);
        Assert.Equal("high", Assert.Single(resolved.Rules).Text);
        Assert.Equal(resolved.Fingerprint, ReviewRuleResolver.Resolve([low, high]).Fingerprint);
        Assert.Throws<ArgumentException>(() => new ReviewRuleDefinition("x", "x", ["../secret"], ReviewRuleMergeMode.Replace).Validate());
    }

    [Fact]
    public void RuleChangeInvalidatesOnlyMatchingItemsAndBusinessAuthorityStaysSeparate()
    {
        var oldRules = ReviewRuleResolver.Resolve([new(Guid.NewGuid(), ReviewRuleLayer.Server, ReviewRuleAuthority.System, 1,
            [new("R", "old", ["src/orders/**"], ReviewRuleMergeMode.Replace)], "v1")]);
        var newRules = ReviewRuleResolver.Resolve([new(Guid.NewGuid(), ReviewRuleLayer.Server, ReviewRuleAuthority.System, 2,
            [new("R", "new", ["src/orders/**"], ReviewRuleMergeMode.Replace)], "v2")]);
        var items = new[] { new ReviewSelectionDecision(0, "src/orders/a.cs", H, ReviewSelectionState.Selected, "Selected", true),
            new ReviewSelectionDecision(1, "src/users/a.cs", H, ReviewSelectionState.Selected, "Selected", true) };
        Assert.Equal([0], ReviewRuleResolver.AffectedItems(oldRules, newRules, items));
        var draft = new BusinessRuleDraft("decision", "orders", ["src/orders/"], "must preserve total", [], [], BusinessRuleOrigin.HumanDecision, "owner");
        var business = new BusinessKnowledgeResult(new(), [new(Guid.NewGuid(), 1, Guid.NewGuid(), "repo", draft, BusinessRuleAuthority.VerifiedRule, "owner", DateTimeOffset.UtcNow, H)], [], CoverageState.Complete, H);
        var context = ReviewRuleContextComposer.Compose(newRules, business);
        Assert.Single(context.BusinessRules); Assert.Contains("NeedKnowledge", context.Limitations);
    }

    [Fact]
    public async Task AnchorResolverCorrectsLineAndRefusesAmbiguity()
    {
        var id = Guid.NewGuid(); var resolver = new FindingAnchorResolver();
        var diff = UnifiedDiffParser.Parse("a.cs", "@@ -1,2 +1,3 @@\n one\n+target\n two");
        var exact = await resolver.ResolveAsync(new(id, "a.cs", 99, "target", "head"), diff, [new("a.cs", "one\ntarget\ntwo")], default);
        Assert.Equal(FindingAnchorStatus.ExactHunk, exact.Status); Assert.Equal(2, exact.StartLine);
        var ambiguous = await resolver.ResolveAsync(new(id, "a.cs", 1, "target", "head"), [], [new("a.cs", "target\ntarget")], default);
        Assert.Equal(FindingAnchorStatus.Ambiguous, ambiguous.Status); Assert.Null(ambiguous.Path);
    }

    [Fact]
    public async Task DiffParserNormalizesCrlfAndSuggestionNeedsExactUniqueResolution()
    {
        var lf = UnifiedDiffParser.Parse("renamed.cs", "@@ -2,2 +2,3 @@\n old\n+added\n end\n\\ No newline at end of file");
        var crlf = UnifiedDiffParser.Parse("renamed.cs", "@@ -2,2 +2,3 @@\r\n old\r\n+added\r\n end\r\n\\ No newline at end of file");
        Assert.Equal(lf, crlf); Assert.Equal(3, lf.Single(x => x.Text == "added").NewLine);
        var suggester = new SuggestOnce(new("renamed.cs", "actual")); var resolver = new FindingAnchorResolver(suggester); var id = Guid.NewGuid();
        var resolved = await resolver.ResolveAsync(new(id, "renamed.cs", 1, "missing", "head"), [], [new("renamed.cs", "one\nactual\nthree")], default);
        Assert.Equal(1, suggester.Calls); Assert.Equal(FindingAnchorStatus.ExactHead, resolved.Status); Assert.Equal("SuggestedThenExact", resolved.Method);
        var duplicate = new FindingAnchorResolver(new SuggestOnce(new("renamed.cs", "actual")));
        resolved = await duplicate.ResolveAsync(new(id, "renamed.cs", 1, "missing", "head"), [], [new("renamed.cs", "actual\nactual")], default);
        Assert.Equal(FindingAnchorStatus.Ambiguous, resolved.Status);
    }

    [Fact]
    public void DeterministicReflectionCannotAutoAcceptWeakFinding()
    {
        var finding = new ReviewFinding("security", "high", .9, "a.cs", 1, "title", "desc", "fix", "quote", "");
        var anchor = new FindingAnchorResolutionContract(Guid.NewGuid(), FindingAnchorStatus.Missing, "none", null, null, null, H, "head");
        var candidate = new ReflectionCandidate(anchor.FindingId, finding, anchor, "head", "head", "security", []);
        var result = DeterministicReflectionChecks.Check(candidate);
        Assert.False(result.CanAutoAccept); Assert.Contains("InvalidAnchor", result.ReasonCodes); Assert.Contains("MissingImpact", result.ReasonCodes);
    }

    [Fact]
    public async Task IndependentReflectionTimeoutNeverDropsCandidateOrAutoAccepts()
    {
        var id = Guid.NewGuid(); var finding = new ReviewFinding("security", "high", .9, "a.cs", 1, "title", "desc", "fix", "quote", "impact");
        var anchor = new FindingAnchorResolutionContract(id, FindingAnchorStatus.ExactHunk, "ExactHunk", "a.cs", 1, 1, H, "head");
        var candidate = new ReflectionCandidate(id, finding, anchor, "head", "head", "security", [Guid.NewGuid()]);
        var result = await new IndependentReflectionRunner(new SlowReflection()).RunAsync(candidate, [candidate], TimeSpan.FromMilliseconds(10), default);
        Assert.Equal(ReflectionDisposition.NeedsHumanReview, result.Disposition); Assert.Equal("ReflectionTimeout", result.ReasonCode);
    }

    [Fact]
    public async Task ReflectionRetrievalRejectsRevocationOtherPathAndSensitiveResultBeforeDelivery()
    {
        var scope=new RepositoryScope(Guid.NewGuid(),"repo","head");
        var policy=new AuthorizedRetrievalPolicy(scope,"actor",Guid.NewGuid(),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode},[],4,8000),H,H);
        var id=Guid.NewGuid();var finding=new ReviewFinding("security","high",.9,"src/a.cs",1,"title","description","fix","quote","impact");
        var candidate=new ReflectionCandidate(id,finding,new(id,FindingAnchorStatus.ExactHunk,"ExactHunk","src/a.cs",1,1,H,"head"),"head","head","security",[Guid.NewGuid()]);
        var lease=new ReviewStepLease(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),1);var allowed=new HashSet<string>{"src/a.cs"};
        var never=new ReflectionTools((_,_)=>throw new InvalidOperationException("fetch نباید اجرا شود"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ReflectionEvidenceRetriever.RetrieveAsync(never,policy,lease,candidate,allowed,
            new(["src/other.cs"],[],["caller"]),default));
        Assert.Equal(0,never.Registrations);
        var revoked=new ReflectionTools((_,_)=>throw new UnauthorizedAccessException("grant revoked"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ReflectionEvidenceRetriever.RetrieveAsync(revoked,policy,lease,candidate,allowed,
            new(["src/a.cs"],[],["caller"]),default));
        var unsafeEvidence=new EvidenceChunk(Guid.NewGuid(),scope,EvidenceSourceKind.HeadCode,"secrets/token.cs",1,1,"head",new("content",H));
        var unsafeTools=new ReflectionTools((_,_)=>Task.FromResult(new RetrievalResult(CoverageState.Complete,[unsafeEvidence])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>ReflectionEvidenceRetriever.RetrieveAsync(unsafeTools,policy,lease,candidate,allowed,
            new(["src/a.cs"],[],["caller"]),default));
    }

    [Fact]
    public void ReflectionBehaviorSeparatesOutcomesAndShadowCannotCreateTrustedLabels()
    {
        var dispositions = new[] { ReflectionDisposition.Accepted, ReflectionDisposition.Rejected,
            ReflectionDisposition.NeedsHumanReview, ReflectionDisposition.Rejected };
        var judgments = new[] { new ReflectionBehaviorJudgment(FindingFeedbackLabel.Valid, true),
            new ReflectionBehaviorJudgment(FindingFeedbackLabel.FalsePositive, true),
            new ReflectionBehaviorJudgment(FindingFeedbackLabel.FalsePositive, false) };
        var production = ReflectionBehaviorAssessment.Calculate(dispositions, judgments, trustedLabelsAllowed: true);
        Assert.Equal((4, 1, 2, 1), (production.Produced, production.Accepted, production.Rejected, production.Unknown));
        Assert.Equal(1, production.TrustedFalsePositives); Assert.Equal(2, production.TrustedValidityDenominator);
        Assert.Equal(.5, production.FalsePositiveRate);
        var shadow = ReflectionBehaviorAssessment.Calculate(dispositions, judgments, trustedLabelsAllowed: false);
        Assert.Equal(0, shadow.TrustedValidityDenominator); Assert.Null(shadow.FalsePositiveRate);
    }

    [Theory]
    [InlineData(ModelErrorKind.ProviderTransient, 0, 1, ReviewRecoveryAction.Retry, ReviewPipelineFailureClass.Transient)]
    [InlineData(ModelErrorKind.ProviderTransient, 1, 1, ReviewRecoveryAction.Stop, ReviewPipelineFailureClass.Transient)]
    [InlineData(ModelErrorKind.InputTooLarge, 0, 1, ReviewRecoveryAction.Repack, ReviewPipelineFailureClass.Input)]
    [InlineData(ModelErrorKind.TruncatedOutput, 0, 1, ReviewRecoveryAction.Repack, ReviewPipelineFailureClass.Truncation)]
    [InlineData(ModelErrorKind.Authentication, 0, 5, ReviewRecoveryAction.Stop, ReviewPipelineFailureClass.Authorization)]
    [InlineData(ModelErrorKind.Authorization, 0, 5, ReviewRecoveryAction.Stop, ReviewPipelineFailureClass.Authorization)]
    [InlineData(ModelErrorKind.BudgetExceeded, 0, 5, ReviewRecoveryAction.Stop, ReviewPipelineFailureClass.Budget)]
    public void RecoveryMatrixBoundsRetryAndNeverRetriesAuthorization(ModelErrorKind kind,int used,int cap,
        ReviewRecoveryAction expected,ReviewPipelineFailureClass failureClass)
    {
        var decision=ModelReviewRecoveryPolicy.Decide(kind,used,cap,schemaRepairUsed:false,fallbackAvailable:false,fallbackUsed:false);
        Assert.Equal(expected,decision.Action);Assert.Equal(failureClass,decision.FailureClass);
    }

    [Fact]
    public void RecoveryMatrixRepairsSchemaOnceThenUsesOneVerifiedFallback()
    {
        Assert.Equal(ReviewRecoveryAction.RepairSchema,ModelReviewRecoveryPolicy.Decide(ModelErrorKind.InvalidSchema,0,1,false,true,false).Action);
        Assert.Equal(ReviewRecoveryAction.UseFallback,ModelReviewRecoveryPolicy.Decide(ModelErrorKind.InvalidSchema,0,1,true,true,false).Action);
        Assert.Equal(ReviewRecoveryAction.Stop,ModelReviewRecoveryPolicy.Decide(ModelErrorKind.InvalidSchema,0,1,true,true,true).Action);
    }

    [Fact]
    public void ReconcileTreatsAnchorAndReflectionAsNonAuthoritativeInputs()
    {
        var id = Guid.NewGuid(); var evidence = Guid.NewGuid();
        var verification = new FindingVerification(id, FindingDecision.Verified, "verified", [evidence]);
        var anchor = new FindingAnchorResolutionContract(id, FindingAnchorStatus.ExactHunk, "ExactHunk", "a.cs", 1, 1, H, "head");
        var accepted = new ReflectionDecisionContract(id, ReflectionDisposition.Accepted, [evidence], "accepted", "checked", null, .1, "v1");
        Assert.Equal(FindingDecision.Verified, FindingVerificationService.Reconcile(verification, anchor, accepted, true));
        Assert.Equal(FindingDecision.NeedsHumanReview, FindingVerificationService.Reconcile(verification, anchor with { Status = FindingAnchorStatus.Ambiguous, Path = null, StartLine = null, EndLine = null }, accepted, true));
        Assert.Equal(FindingDecision.Rejected, FindingVerificationService.Reconcile(verification, anchor, accepted with { Disposition = ReflectionDisposition.Rejected }, true));
    }

    [Fact]
    public void ComparisonUsesNotReviewedAndExportsNoFakeSarifLocation()
    {
        var comparison = FindingComparisonClassifier.Compare([new("id", "a.cs", "p")], [], new HashSet<string>());
        Assert.Equal(FindingComparisonState.NotReviewed, Assert.Single(comparison).State);
        var projection = new AuthorizedReviewProjection(Guid.NewGuid(), "v1", ReviewPipelineManifestState.Incomplete, "head", 1, 0, 1, ["partial"],
            [new("id", "security", "high", "t", "d", null, null, null, FindingAnchorStatus.Ambiguous, ReflectionDisposition.NeedsHumanReview)]);
        var sarif = System.Text.Encoding.UTF8.GetString(NativeReviewExporter.Sarif(projection).Content);
        Assert.Contains("\"locations\": []", sarif); Assert.Contains("\"$schema\"", sarif);
        Assert.Equal(NativeReviewExporter.Json(projection).Content, NativeReviewExporter.Json(projection).Content);
    }

    [Fact]
    public void AuthorizedProjectionExcludesOtherRunRejectedHiddenAndSensitiveDiagnostics()
    {
        var run=Guid.NewGuid();var now=DateTimeOffset.UtcNow;
        var manifest=new ReviewPipelineManifestRecord(Guid.NewGuid(),run,1,1,1,ReviewPipelineManifestState.Completed,NativeReviewMode.Default,
            H,H,H,"head",false,now,now,now,[]);
        ReviewProjectionCandidate Candidate(Guid candidateRun,ReflectionDisposition disposition,bool visible=true,bool verified=true,string title="safe")
        {
            var id=Guid.NewGuid();var finding=new ReviewFinding("security","high",.9,"a.cs",1,title,"description","fix","quote","impact");
            var anchor=new FindingAnchorResolutionContract(id,FindingAnchorStatus.ExactHunk,"ExactHunk","a.cs",1,1,H,"head");
            var reflection=new ReflectionDecisionContract(id,disposition,[Guid.NewGuid()],"verified","checked",null,.1,"v1");
            return new(candidateRun,id,finding,anchor,reflection,visible,verified);
        }
        var accepted=Candidate(run,ReflectionDisposition.Accepted);
        var projection=AuthorizedReviewProjectionBuilder.Build(manifest,"v1",5,1,0,[accepted,
            Candidate(Guid.NewGuid(),ReflectionDisposition.Accepted),Candidate(run,ReflectionDisposition.Rejected),
            Candidate(run,ReflectionDisposition.Accepted,visible:false),Candidate(run,ReflectionDisposition.Accepted,title:"api_key='secret-canary-value'")],
            ["PartialCoverage","password='secret-canary-value'"],12);
        Assert.Equal(accepted.FindingId.ToString("N"),Assert.Single(projection.Findings).Id);
        Assert.Equal(["PartialCoverage"],projection.Warnings);Assert.Equal(12,projection.UsedTokens);
    }

    [Fact]
    public async Task ReadOnlyOperationsCannotInvokePublicationOrAnyMutation()
    {
        var writes=0;
        Task Write(){writes++;return Task.CompletedTask;}
        foreach(var context in new[]
        {
            new NativeReviewSideEffectContext(NativeReviewOperation.Preview,NativeReviewMode.PreviewOnly,"Agentic",true),
            new NativeReviewSideEffectContext(NativeReviewOperation.Shadow,NativeReviewMode.Shadow,"Agentic",true),
            new NativeReviewSideEffectContext(NativeReviewOperation.Evaluation,NativeReviewMode.Default,"Evaluation",true),
            new NativeReviewSideEffectContext(NativeReviewOperation.Comparison,NativeReviewMode.Default,"Comparison",true),
            new NativeReviewSideEffectContext(NativeReviewOperation.Export,NativeReviewMode.Default,"Agentic",true),
            new NativeReviewSideEffectContext(NativeReviewOperation.Publication,NativeReviewMode.Default,"Agentic",false)
        }) Assert.False(await NativeReviewSideEffectPolicy.ExecuteMutationAsync(context,Write));
        Assert.Equal(0,writes);
        Assert.True(await NativeReviewSideEffectPolicy.ExecuteMutationAsync(
            new(NativeReviewOperation.Publication,NativeReviewMode.Pilot,"Agentic",true),Write));
        Assert.Equal(1,writes);
    }

    [Fact]
    public void FindingIdentityIgnoresPresentationAndRenameCoverageCanResolve()
    {
        var identity = new FindingIdentityV1("repo", "defect", "security", "evidence", "precondition", "Symbol");
        var first = NativeFindingIdentity.Create(identity); var second = NativeFindingIdentity.Create(identity with { EvidenceKey = "  evidence  " });
        Assert.Equal(first, second); Assert.NotEqual(first, NativeFindingIdentity.Create(identity with { PreconditionKey = "different" }));
        var old = new ComparableFinding(first, "old/a.cs", "p");
        var result = FindingComparisonClassifier.Compare([old], [], new HashSet<string> { "new/a.cs" }, new Dictionary<string, string> { ["old/a.cs"] = "new/a.cs" });
        Assert.Equal(FindingComparisonState.Resolved, Assert.Single(result).State);
    }

    [Fact]
    public void RedactionAndDriftChecksNeverExposeCanaryAndFailClosed()
    {
        const string canary = "sk-proj-VERY_SECRET_CANARY";
        var redacted = NativeReviewRedactor.Exception(new InvalidOperationException(canary));
        Assert.DoesNotContain(canary, redacted); Assert.Contains("InvalidOperationException", redacted);
        var item = new ReviewSelectionDecision(0, "a.cs", H, ReviewSelectionState.Selected, "Selected", true);
        Assert.Throws<ReviewPipelineException>(() => NativeReviewDriftDetector.Selection(H, [item]));
        var anchor = new FindingAnchorResolutionContract(Guid.NewGuid(), FindingAnchorStatus.Ambiguous, "ambiguous", null, null, null, H, "head");
        Assert.Throws<ReviewPipelineException>(() => NativeReviewDriftDetector.AnchorCitation(anchor, true));
        var facts = new ReviewCompletionFacts("head", "other", [], new HashSet<string>(), new HashSet<string>(), true, true, []);
        Assert.Throws<ReviewPipelineException>(() => NativeReviewDriftDetector.Terminal(ReviewPipelineManifestState.Completed, facts));
        NativeReviewTelemetry.Event("repository/secret", canary);
    }

    [Fact]
    public void NativeEvaluationVariantsRequireSameFrozenInputAndNeverExposePublication()
    {
        var baseline = NativeEvaluationVariants.Baseline(H); var candidate = NativeEvaluationVariants.PipelineV1(H);
        NativeEvaluationVariants.ValidatePair(baseline, candidate);
        Assert.NotEqual(baseline.IdentityHash, candidate.IdentityHash);
        Assert.Throws<ArgumentException>(() => NativeEvaluationVariants.ValidatePair(baseline, NativeEvaluationVariants.PipelineV1(new string('c', 64))));
        var request = new EvaluationExecutionRequest(Guid.NewGuid(), Guid.NewGuid(), new(new(Guid.NewGuid(), "repo", "head"), "diff", H, H, H,
            new Dictionary<string, string> { ["a.cs"] = "x" }, []), candidate, 0, 42);
        Assert.False(request.PublicationAllowed);
    }

    [Fact]
    public void ManifestAggregationReportsCoverageLimitationsAndRejectsFalseCompleted()
    {
        var now = DateTimeOffset.UtcNow; var manifest = new ReviewPipelineManifestRecord(Guid.NewGuid(), Guid.NewGuid(), 1, 1, 0,
            ReviewPipelineManifestState.Incomplete, NativeReviewMode.Shadow, H, H, H, "head", false, now, now, now, []);
        NativeCoverageItem[] items = [new("a.cs", "security", ReviewSelectionState.TooLarge, ReviewPipelineItemState.Pending, true, false, false),
            new("deleted.cs", "correctness", ReviewSelectionState.Deleted, ReviewPipelineItemState.Waived, false, true, true)];
        var summary = NativeReviewAggregation.Build(manifest, items, "head", new HashSet<string> { "security" });
        Assert.Contains("TooLarge:security", summary.Limitations); Assert.Contains("WitnessMissing:security", summary.Limitations);
        Assert.Throws<ReviewPipelineException>(() => NativeReviewAggregation.Build(manifest with { State = ReviewPipelineManifestState.Completed }, items, "head", new HashSet<string> { "security" }));
    }

    [Fact]
    public void RenameMatcherRejectsCopyAmbiguityAndMetricsPreserveUnknownDenominators()
    {
        var hash = new string('d', 64);
        var map = RenameIdentityMatcher.ValidatedMap([new("GitLab", "old.cs", "new.cs", hash, hash)]);
        Assert.Equal("new.cs", map["old.cs"]);
        map = RenameIdentityMatcher.ValidatedMap([new("GitHub", "old.cs", "copy1.cs", hash, hash), new("GitHub", "old.cs", "copy2.cs", hash, hash)]);
        Assert.Empty(map);
        var empty = NativePipelineMetrics.Calculate([]);
        Assert.Null(empty.AnchorAccuracy.Value); Assert.Null(empty.MedianTokens);
        var metrics = NativePipelineMetrics.Calculate([new(true, false, ReflectionDisposition.Accepted, false, true, true, 100, 25),
            new(null, true, null, null, null, false, null, null)]);
        Assert.Equal(1, metrics.AnchorAccuracy.Numerator); Assert.True(metrics.AnchorAccuracy.Unknown > 0);
        Assert.True(metrics.UnknownLabels > 0); Assert.True(metrics.UnknownUsage > 0);
    }
}
