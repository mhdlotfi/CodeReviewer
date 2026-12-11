using System.Data;
using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public sealed class NativeReviewPipelineSqlTests
{
    private static readonly string H = new('b', 64);
    private sealed class PreviewSource : ISourceControlProvider
    {
        public string Kind => "GitLab"; public int ChangeCalls { get; private set; }
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection connection, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<RepositoryItem>>([]);
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection connection, string repositoryId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MergeRequestItem>>([]);
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection connection, string repositoryId, int number, CancellationToken cancellationToken)
        { ChangeCalls++; return Task.FromResult<IReadOnlyList<ChangedFile>>([new("src/a.cs", "@@ -1 +1,2 @@\n one\n+two", false, false)]); }
        public Task<string> TestAsync(SourceConnection connection, CancellationToken cancellationToken) => Task.FromResult("ok");
    }
    private sealed class NoModelNetwork : IHttpClientFactory { public int Calls { get; private set; } public HttpClient CreateClient(string name) { Calls++; throw new InvalidOperationException("preview نباید model call داشته باشد."); } }
    private sealed class TwoGroupSource : ISourceControlProvider
    {
        public string Kind => "GitLab";
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection connection, CancellationToken ct) => Task.FromResult<IReadOnlyList<RepositoryItem>>([]);
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection connection, string repositoryId, CancellationToken ct) => Task.FromResult<IReadOnlyList<MergeRequestItem>>([]);
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection connection, string repositoryId, int number, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<ChangedFile>>([
                new("src/a.cs", "@@ -1 +1,2 @@\n one\n+two", false, false),
                new("src/b.cs", "@@ -1 +1,2 @@\n alpha\n+beta", false, false)]);
        public Task<string> TestAsync(SourceConnection connection, CancellationToken ct) => Task.FromResult("ok");
    }
    private sealed class LateModelExecutor : IReviewModelExecutor
    {
        private readonly TaskCompletionSource<ReviewStepOutput> late = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public void ReleaseLate() => late.TrySetResult(Empty());
        public Task<ReviewStepOutput> ExecuteAsync(Guid run, string head, string key, string instructions, string prompt,
            AiConnection model, ReviewProfile profile, Action<string> log, CancellationToken ct, AiConnection? verifiedFallback = null,
            Guid? parentTaskId = null, bool disableCalibration = false)
            => Interlocked.Increment(ref calls) == 1 ? Task.FromResult(Empty()) : late.Task; // عمداً cancellation را نادیده می‌گیرد.
        private static ReviewStepOutput Empty() => new(new([]), 10, 2, "stop");
    }

    [SqlServerFact]
    public void MigrationIsIdempotentAndCreatesConstrainedInventory()
    {
        using var f = new AgenticSqlDatabase(); var store = f.CreateStore(); store.Initialize();
        Assert.Equal(6, f.Scalar("SELECT COUNT(*) FROM sys.tables WHERE name IN ('ReviewPipelineManifests','ReviewPipelineItems','ReviewPipelineGroups','ReviewRuleSnapshots','FindingAnchorResolutions','FindingReflections')"));
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='native-review-pipeline-v1'"));
        Assert.True(f.Scalar("SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.ReviewPipelineItems') AND name='IX_ReviewPipelineItems_Coverage'") == 1);
    }

    [SqlServerFact]
    public void ProtectedManifestIsIdempotentTamperEvidentAndCasControlled()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var mr = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "title", "head", "https://example.invalid", "author");
        var run = db.StartReview(mr, "fixture", profile: new());
        var request = new NativeReviewPipelineRequest(run, new(mr.ConnectionId, mr.RepositoryId, mr.Sha), "secret-actor",
            NativeReviewMode.Shadow, H, H, H, H, H, "native-v1");
        var manifests = new ReviewPipelineManifestStore(f.Configuration, f.Protection);
        var identity = ReviewInputIdentity.Hash("input");
        var created = manifests.Create(request, identity);
        Assert.Equal(created.Id, manifests.Create(request, identity).Id);
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineManifests WHERE ProtectedPayload LIKE '%secret-actor%'"));
        var running = manifests.Transition(run, 0, 0, ReviewPipelineManifestState.Failed, ["fixture"]);
        Assert.Equal(ReviewPipelineManifestState.Failed, running.State);
        Assert.Throws<DBConcurrencyException>(() => manifests.Transition(run, 0, 0, ReviewPipelineManifestState.Failed));

        f.Execute("UPDATE dbo.ReviewPipelineManifests SET ProtectedPayload=ProtectedPayload+'x' WHERE RunId=@run", ("@run", run));
        Assert.ThrowsAny<Exception>(() => manifests.ReadByRun(run));
    }

    [SqlServerFact]
    public void SealRejectsDuplicateAndDeletePurgesPipelineAtomically()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var mr = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "title", "head", "https://example.invalid", "author");
        var run = db.StartReview(mr, "fixture", profile: new());
        var request = new NativeReviewPipelineRequest(run, new(mr.ConnectionId, mr.RepositoryId, mr.Sha), "actor",
            NativeReviewMode.Shadow, H, H, H, H, H, "native-v1");
        var manifests = new ReviewPipelineManifestStore(f.Configuration, f.Protection);
        manifests.Create(request, ReviewInputIdentity.Hash("input"));
        var selection = new[] { new ReviewSelectionDecision(0, "src/a.cs", H, ReviewSelectionState.Selected, "Selected", true) };
        var groups = ReviewGroupPlanner.Plan([new(0, "src/a.cs", 100)]);
        var rules = ReviewRuleResolver.Resolve([]);
        var sealedManifest = manifests.Seal(run, 0, 0, selection, groups, rules);
        Assert.Equal(ReviewPipelineManifestState.Sealed, sealedManifest.State);
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineItems"));
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineGroups"));
        db.FinishReview(run, "Completed", 1, []);
        Assert.Equal(ReviewDeleteResult.Deleted, db.DeleteReview(run));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineManifests"));
    }

    [SqlServerFact]
    public void InvalidStateAndDuplicateItemAreRejectedBySql()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var mr = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "title", "head", "https://example.invalid", "author");
        var run = db.StartReview(mr, "fixture", profile: new()); var manifest = Guid.NewGuid();
        f.Execute("""
            INSERT dbo.ReviewPipelineManifests(Id,RunId,Version,State,Mode,InputIdentity,HeadSha,ActorHash,ProtectedPayload,PayloadHash)
            VALUES(@id,@run,1,'Draft','Shadow',REPLICATE('a',64),'head',REPLICATE('b',64),'protected',REPLICATE('c',64))
            """, ("@id", manifest), ("@run", run));
        Assert.Throws<SqlException>(() => f.Execute("UPDATE dbo.ReviewPipelineManifests SET State='Unknown' WHERE Id=@id", ("@id", manifest)));
        const string insert = "INSERT dbo.ReviewPipelineItems(Id,ManifestId,ItemIndex,PathHash,DiffHash,SelectionState,State,ReasonCode,Required) VALUES(@id,@manifest,0,REPLICATE('d',64),REPLICATE('e',64),'Selected','Pending','Selected',1)";
        f.Execute(insert, ("@id", Guid.NewGuid()), ("@manifest", manifest));
        Assert.Throws<SqlException>(() => f.Execute(insert, ("@id", Guid.NewGuid()), ("@manifest", manifest)));

        Assert.Equal(4, f.Scalar("""
            SELECT COUNT(*) FROM sys.index_columns ic
            JOIN sys.indexes i ON i.object_id=ic.object_id AND i.index_id=ic.index_id
            WHERE i.object_id=OBJECT_ID('dbo.ReviewPipelineItems') AND i.name='IX_ReviewPipelineItems_Coverage'
              AND COL_NAME(ic.object_id,ic.column_id) IN ('ManifestId','Required','SelectionState','State')
            """));
        var finding = Guid.NewGuid(); var reflection = Guid.NewGuid();
        f.Execute("INSERT dbo.FindingIdentities(FindingUid,ReviewId,Fingerprint,IdentityHash,ProtectedIdentity) VALUES(@finding,@run,REPLICATE('f',64),REPLICATE('1',64),'protected')",
            ("@finding", finding), ("@run", run));
        const string addReflection = "INSERT dbo.FindingReflections(Id,ManifestId,FindingUid,Version,Disposition,EvaluatorVersion,DecisionHash,ProtectedPayload,PayloadHash) VALUES(@id,@manifest,@finding,@version,'Accepted','v1',REPLICATE('2',64),'protected',REPLICATE('3',64))";
        f.Execute(addReflection, ("@id", reflection), ("@manifest", manifest), ("@finding", finding), ("@version", 1));
        Assert.Throws<SqlException>(() => f.Execute(addReflection, ("@id", Guid.NewGuid()), ("@manifest", manifest), ("@finding", finding), ("@version", 2)));
    }

    [SqlServerFact]
    public void HistoricalRunWithoutManifestUsesExplicitLegacyProjection()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var mr = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "title", "head", "https://example.invalid", "author");
        var run = db.StartReview(mr, "fixture", origin: "Legacy", profile: new ReviewProfile { EngineMode = ReviewEngineMode.Legacy });
        db.FinishReview(run, "Completed", 0, []);
        var projection = new ReviewPipelineProjection(db, new ReviewPipelineManifestStore(f.Configuration, f.Protection)).ForRun(run);
        Assert.Equal("Legacy", projection.Status); Assert.False(projection.Available); Assert.Null(projection.ManifestId);
    }

    [SqlServerFact]
    public async Task ProtectedRuleRejectsSwapTamperAndRevokedActor()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore(); var catalog = new ConnectionCatalogStore(f.Protection, f.Configuration, db);
        var source = new SourceConnection { Name = "fixture", BaseUrl = "https://example.invalid", Token = "token" }; catalog.Upsert(source);
        var owner = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "owner"), new Claim(ClaimTypes.Role, "Admin")], "fixture"));
        var reader = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "reader")], "fixture"));
        var access = new RepositoryAccessStore(f.Configuration); access.SetGrant(owner, source.Id, "repo", RepositoryAccessStore.Actor(owner), true);
        access.SetGrant(owner, source.Id, "repo", RepositoryAccessStore.Actor(reader), true);
        var resolver = new RepositoryPolicyResolver(access, catalog); var policy = resolver.Resolve(owner,
            new(source.Id, "repo", "head"), new(true, new HashSet<EvidenceSourceKind> { EvidenceSourceKind.HeadCode }, [], 20, 12000));
        var readerPolicy = resolver.Resolve(reader, policy.Scope, policy.Policy);
        var importer = new RepositoryRuleCandidateImporter(resolver); var reads = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => importer.ImportAsync(owner, policy, "/absolute/rules.md", "head", false,
            _ => { reads++; return Task.FromResult("rule"); }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => importer.ImportAsync(owner, policy, "../rules.md", "head", false,
            _ => { reads++; return Task.FromResult("rule"); }, default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => importer.ImportAsync(owner, policy, "docs/rules.md", "head", true,
            _ => { reads++; return Task.FromResult("rule"); }, default));
        Assert.Equal(0, reads);
        var candidate = await importer.ImportAsync(owner, policy, "docs/rules.md", "head", false,
            _ => { reads++; return Task.FromResult("review null handling"); }, default);
        Assert.False(candidate.Approved); Assert.Equal(1, reads);
        var run = db.StartReview(new(source.Id, "repo", 1, "title", "head", "https://example.invalid", "author"), "fixture", profile: new());
        var manifests = new ReviewPipelineManifestStore(f.Configuration, f.Protection); var manifest = manifests.Create(new(run, policy.Scope, policy.Actor,
            NativeReviewMode.Shadow, H, H, H, H, H, "v1"), ReviewInputIdentity.Hash("input"));
        manifest = manifests.Seal(run, manifest.Revision, manifest.LeaseFence,
            [new(0, "src/large.cs", H, ReviewSelectionState.TooLarge, "TokenCeiling", true)], [], ReviewRuleResolver.Resolve([]));
        var waivers = new ReviewSelectionWaiverService(f.Configuration, resolver);
        Assert.Throws<UnauthorizedAccessException>(() => waivers.Waive(reader, readerPolicy, manifest.Id, 0, "reader reason"));
        waivers.Waive(owner, policy, manifest.Id, 0, "approved operational exception");
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineItems WHERE WaiverReasonHash LIKE '%operational%' OR WaiverActorHash LIKE '%owner%'"));
        var artifacts = new NativeReviewArtifactStore(f.Configuration, f.Protection, resolver);
        var finding = Guid.NewGuid();
        f.Execute("INSERT dbo.FindingIdentities(FindingUid,ReviewId,Fingerprint,IdentityHash,ProtectedIdentity) VALUES(@finding,@run,REPLICATE('1',64),REPLICATE('2',64),'protected')", ("@finding", finding), ("@run", run));
        var anchor = new FindingAnchorResolutionContract(finding, FindingAnchorStatus.ExactHunk, "ExactHunk", "src/large.cs", 2, 2, H, "head");
        var anchorId = artifacts.SaveAnchor(owner, policy, manifest.Id, anchor, manifest.Revision);
        Assert.Equal(anchorId, artifacts.SaveAnchor(owner, policy, manifest.Id, anchor, manifest.Revision));
        Assert.Throws<DBConcurrencyException>(() => artifacts.SaveAnchor(owner, policy, manifest.Id, anchor with { Method = "Different" }, manifest.Revision));
        var decision = new ReflectionDecisionContract(finding, ReflectionDisposition.Accepted, [Guid.NewGuid()], "Verified", "independent check", "counter checked", .1, "eval-v1");
        var reflectionId = Guid.NewGuid(); artifacts.AppendReflection(owner, policy, manifest.Id, reflectionId, decision, 1);
        artifacts.AppendReflection(owner, policy, manifest.Id, Guid.NewGuid(), decision, 1);
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.FindingReflections WHERE ManifestId=@manifest", ("@manifest", manifest.Id)));
        var storedDecision = artifacts.ReadReflection(owner, policy, manifest.Id, reflectionId);
        Assert.Equal(decision.FindingId, storedDecision.FindingId); Assert.Equal(decision.Disposition, storedDecision.Disposition);
        Assert.Equal(decision.EvidenceIds, storedDecision.EvidenceIds);
        var first = new ReviewRuleSnapshotContract(Guid.NewGuid(), ReviewRuleLayer.Repository, ReviewRuleAuthority.RepositoryOwner, 1,
            [new("rule-a", "sensitive rule text", ["src/**"], ReviewRuleMergeMode.Replace)], "v1");
        var second = new ReviewRuleSnapshotContract(Guid.NewGuid(), ReviewRuleLayer.Run, ReviewRuleAuthority.Reviewer, 1,
            [new("rule-b", "other text", ["tests/**"], ReviewRuleMergeMode.MergeWithLower)], "v1");
        artifacts.SaveRule(owner, policy, manifest.Id, first); artifacts.SaveRule(owner, policy, manifest.Id, second);
        var approvals = await Task.WhenAll(Enumerable.Range(0, 2).Select(index => Task.Run(() =>
        {
            try
            {
                artifacts.SaveRule(owner, policy, manifest.Id, first with { Id = Guid.NewGuid(), Version = 2, SupersedesId = first.Id,
                    Rules = [new("rule-a", "approved-v2-" + index, ["src/**"], ReviewRuleMergeMode.Replace)] });
                return true;
            }
            catch (Exception e) when (e is DBConcurrencyException or SqlException) { return false; }
        })));
        Assert.Single(approvals, x => x); Assert.Equal(2, f.Scalar("SELECT MAX(Version) FROM dbo.ReviewRuleSnapshots WHERE ManifestId=@manifest AND Layer='Repository'", ("@manifest", manifest.Id)));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewRuleSnapshots WHERE ProtectedPayload LIKE '%sensitive rule text%'"));
        f.Execute("""
            DECLARE @a nvarchar(max)=(SELECT ProtectedPayload FROM dbo.ReviewRuleSnapshots WHERE Id=@first);
            UPDATE dbo.ReviewRuleSnapshots SET ProtectedPayload=@a WHERE Id=@second;
            """, ("@first", first.Id), ("@second", second.Id));
        Assert.ThrowsAny<Exception>(() => artifacts.ReadRules(owner, policy, manifest.Id));
        access.SetGrant(owner, source.Id, "repo", RepositoryAccessStore.Actor(owner), false);
        Assert.Throws<UnauthorizedAccessException>(() => artifacts.ReadRules(owner, policy, manifest.Id));
    }

    [SqlServerFact]
    public async Task ProductionInterfacePreviewSealsSameInputWithoutModelCall()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore(); var catalog = new ConnectionCatalogStore(f.Protection, f.Configuration, db);
        var sourceConnection = new SourceConnection { Name = "fixture", BaseUrl = "https://example.invalid", Token = "token" }; catalog.Upsert(sourceConnection);
        var sourceProvider = new PreviewSource(); var source = new SourceControlService(catalog, [sourceProvider], db);
        var run = db.StartReview(new(sourceConnection.Id, "repo", 3, "title", "head", "https://example.invalid", "author"), "fixture", profile: new());
        var network = new NoModelNetwork(); var executor = new ReviewModelExecutor(db.CreateReviewStepStore(), network);
        INativeReviewPipeline pipeline = new NativeReviewPipeline(source, db, catalog, executor,
            new ReviewPipelineManifestStore(f.Configuration, f.Protection), f.Configuration);
        var request = new NativeReviewPipelineRequest(run, new(sourceConnection.Id, "repo", "head"), "actor", NativeReviewMode.PreviewOnly, H, H, H, H, H, "v1");
        var first = await pipeline.ExecuteAsync(request, default); var second = await pipeline.ExecuteAsync(request, default);
        Assert.Equal(ReviewPipelineManifestState.Sealed, first.State); Assert.Equal(first.ManifestId, second.ManifestId);
        Assert.Equal(0, network.Calls); Assert.Equal(2, sourceProvider.ChangeCalls);
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineItems"));
    }

    [SqlServerFact]
    public async Task CoordinatorCancellationRejectsLateGroupCommitAndPreservesCompletedGroup()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var config = new ConfigurationBuilder().AddConfiguration(f.Configuration).AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ReviewEngine:NativePipeline:MaxGroupFiles"] = "1",
            ["ReviewEngine:NativePipeline:ShadowDispatch"] = "true",
            ["ReviewEngine:NativePipeline:TimeoutSeconds"] = "60"
        }).Build();
        var catalog = new ConnectionCatalogStore(f.Protection, config, db);
        var sourceConnection = new SourceConnection { Name = "fixture", BaseUrl = "https://example.invalid", Token = "token" }; catalog.Upsert(sourceConnection);
        var model = new AiConnection { Name = "fixture-model", Endpoint = "https://model.invalid", Model = "fixture", ApiKey = "key" }; catalog.Upsert(model);
        var source = new SourceControlService(catalog, [new TwoGroupSource()], db);
        var run = db.StartReview(new(sourceConnection.Id, "repo", 3, "title", "head", "https://example.invalid", "author"), "fixture", profile: new());
        var manifests = new ReviewPipelineManifestStore(config, f.Protection); var scripted = new LateModelExecutor();
        INativeReviewPipeline pipeline = new NativeReviewPipeline(source, db, catalog, scripted, manifests, config,
            groupStore: new ReviewPipelineGroupStore(config), budgetStore: new NativeReviewBudgetStore(config));
        var request = new NativeReviewPipelineRequest(run, new(sourceConnection.Id, "repo", "head"), "actor", NativeReviewMode.Shadow,
            H, H, H, H, H, "v1", ModelId: model.Id);
        using var cancellation = new CancellationTokenSource();
        var execution = pipeline.ExecuteAsync(request, cancellation.Token);
        await SpinWaitAsync(() => scripted.Calls == 2, TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        Assert.Equal(ReviewPipelineManifestState.Cancelled, manifests.ReadByRun(run)!.State);
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineGroups WHERE State='Completed'"));
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineGroups WHERE State='Running'"));
        Assert.Equal(2, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineBudgetReservations WHERE IsSettled=1"));
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineBudgetReservations WHERE UsageKnown=0"));
        Assert.Equal("Running", db.History(id: run).Single().Status);
        scripted.ReleaseLate(); await Task.Delay(50);
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineGroups WHERE State='Completed' AND Sequence=1"));
        Assert.Empty(db.History(id: run).Single().Findings);
    }

    private static async Task SpinWaitAsync(Func<bool> condition, TimeSpan timeout)
    {
        var stop = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= stop) throw new TimeoutException("شرط تست در مهلت مقرر برقرار نشد.");
            await Task.Delay(10);
        }
    }

    [SqlServerFact]
    public void ManifestLeaseFenceRejectsSecondWriterAndLateResultButRetryIsIdempotent()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var mr = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "title", "head", "https://example.invalid", "author");
        var run = db.StartReview(mr, "fixture", profile: new()); var store = new ReviewPipelineManifestStore(f.Configuration, f.Protection);
        var request = new NativeReviewPipelineRequest(run, new(mr.ConnectionId, "repo", "head"), "actor", NativeReviewMode.Shadow, H, H, H, H, H, "v1");
        var draft = store.Create(request, ReviewInputIdentity.Hash("input"));
        var selected = new[] { new ReviewSelectionDecision(0, "a.cs", H, ReviewSelectionState.Selected, "Selected", true) };
        var groups = ReviewGroupPlanner.Plan([new(0, "a.cs", 10)]);
        var sealedManifest = store.Seal(run, draft.Revision, 0, selected, groups, ReviewRuleResolver.Resolve([]));
        var groupStore = new ReviewPipelineGroupStore(f.Configuration); var groupOwner = Guid.NewGuid();
        var groupLease = groupStore.Claim(sealedManifest.Id, groups[0].Fingerprint, groupOwner, TimeSpan.FromMinutes(1));
        groupStore.Complete(groupLease, 123); groupStore.Complete(groupLease, 123);
        var reused = groupStore.Claim(sealedManifest.Id, groups[0].Fingerprint, Guid.NewGuid(), TimeSpan.FromMinutes(1));
        Assert.False(reused.ShouldRun); Assert.Equal(123, reused.UsageTokens);
        var owner1 = Guid.NewGuid(); var owner2 = Guid.NewGuid(); var lease1 = store.AcquireLease(run, owner1, TimeSpan.FromMinutes(1));
        Assert.Throws<DBConcurrencyException>(() => store.AcquireLease(run, owner2, TimeSpan.FromMinutes(1)));
        f.Execute("UPDATE dbo.ReviewPipelineManifests SET LeaseExpiresUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE RunId=@run", ("@run", run));
        var lease2 = store.AcquireLease(run, owner2, TimeSpan.FromMinutes(1)); Assert.True(lease2.LeaseFence > lease1.LeaseFence);
        Assert.Throws<ReviewPipelineException>(() => store.Transition(run, lease2.Revision, lease1.LeaseFence, ReviewPipelineManifestState.Running));
        var running = store.Transition(run, lease2.Revision, lease2.LeaseFence, ReviewPipelineManifestState.Running);
        var retry = store.Transition(run, running.Revision, running.LeaseFence, ReviewPipelineManifestState.Running);
        Assert.Equal(running.State, retry.State); Assert.Equal(running.Revision, retry.Revision);
    }

    [SqlServerFact]
    public async Task BudgetReservationsDoNotOversubscribeAndUnknownUsageRetainsCharge()
    {
        using var f = new AgenticSqlDatabase(); var db = f.CreateStore();
        var mr = new MergeRequestItem(Guid.NewGuid(), "repo", 1, "title", "head", "https://example.invalid", "author");
        var run = db.StartReview(mr, "fixture", profile: new());
        var manifests = new ReviewPipelineManifestStore(f.Configuration, f.Protection);
        var manifest = manifests.Create(new(run, new(mr.ConnectionId, "repo", "head"), "actor", NativeReviewMode.Shadow,
            H, H, H, H, H, "v1"), ReviewInputIdentity.Hash("budget-input"));
        var budget = new NativeReviewBudgetStore(f.Configuration);
        var attempts = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
            budget.Reserve(manifest.Id, NativeReviewBudgetStage.Review, 60, 100, 100))));
        var first = Assert.Single(attempts, x => x is not null)!;
        budget.Settle(first, null);
        Assert.Null(budget.Reserve(manifest.Id, NativeReviewBudgetStage.Reflection, 50, 100, 100));
        Assert.Equal(60, f.Scalar("SELECT ChargedTokens FROM dbo.ReviewPipelineBudgets WHERE ManifestId=@id AND Stage='Total'", ("@id", manifest.Id)));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM dbo.ReviewPipelineBudgetReservations WHERE UsageKnown=1"));
        budget.Settle(first, null);
        Assert.Equal(60, f.Scalar("SELECT ChargedTokens FROM dbo.ReviewPipelineBudgets WHERE ManifestId=@id AND Stage='Total'", ("@id", manifest.Id)));
    }
}
