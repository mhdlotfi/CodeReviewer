namespace CodeReviewer.Web.Services.Agentic;

public sealed class AgenticReviewEngine(SqlDataStore database,ConnectionCatalogStore catalog,SourceControlService source,
    RepositoryPolicyResolver policies,AgenticRunContextStore contexts,OrchestratorSchedulerStore scheduler,ReviewOrchestrator orchestrator,
    CalibratedModelRuntime runtime,AdaptivePolicyStore tuning,RepositoryEvidenceStore evidence,IConfiguration config,RepositorySourceReader reader,
    AdaptiveTuningCoordinator? tuningCoordinator=null,ReviewPublicationService? publication=null,INativeReviewPipeline? nativePipeline=null):IAgenticReviewEngine
{
    public async Task<ReviewResult> ReviewAsync(ReviewInvocation invocation,ReviewEngineSelection selection,CancellationToken ct)
    {
        var user=ReviewActorContext.Current ?? throw new UnauthorizedAccessException("هویت ثبت‌شدهٔ کاربر برای اجرای صف لازم است.");
        var run=invocation.ExistingRunId ?? throw new InvalidOperationException("بازبینی Agentic باید از صف پایدار آغاز شود.");
        if(ReviewLeaseContext.Current?.RunId!=run)throw new ReviewLeaseLostException();
        var request=invocation.Request;var profile=invocation.Profile;var model=catalog.Snapshot().Models.Single(m=>m.Enabled && m.Id==invocation.ModelId);
        if(invocation.OnStarted is not null)await invocation.OnStarted(run);
        var frozen=contexts.Read(user,run);
        if(frozen is null)
        {
            var sources=new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.Documentation,EvidenceSourceKind.BusinessRule};
            if(selection.Features.Memory)sources.Add(EvidenceSourceKind.ReviewMemory);
            var policy=policies.Resolve(user,new(request.ConnectionId,request.RepositoryId,request.Sha),
                new(selection.Features.Retrieval,sources,config.GetSection("ReviewEngine:Agentic:ExcludedPrefixes").Get<string[]>() ?? [],
                    Math.Clamp(config.GetValue<int?>("ReviewEngine:Agentic:MaxFiles") ?? 20,1,256),Math.Clamp(config.GetValue<int?>("ReviewEngine:Agentic:MaxContextTokens") ?? 12000,1,120000)));
            if(!policy.Policy.Enabled)throw new ModelRequestFailure(ModelErrorKind.ToolUnavailable);
            frozen=contexts.Create(user,run,policy,invocation.PublishToMergeRequest);
        }
        var authorized=frozen.Policy();policies.Revalidate(user,authorized);
        async Task<bool> CurrentHead()=>await reader.ObserveRequestHeadAsync(user,authorized,request.Number,ct)==request.Sha;
        if(!await CurrentHead())
        {
            database.FinishReview(run,"Stale",0,[],"نسخهٔ درخواست تغییر کرده یا در دسترس نیست.");return new(request,[],0);
        }
        var changes=await source.GetChangesAsync(request.ConnectionId,request.RepositoryId,request.Number,ct);
        policies.Revalidate(user,authorized);
        if(!await CurrentHead())
        {
            database.FinishReview(run,"Stale",0,[],"نسخهٔ درخواست هنگام دریافت تغییرات تغییر کرد.");return new(request,[],0);
        }
        var paths=changes.Where(c=>!c.Generated && authorized.AllowsPath(c.Path)).Select(c=>c.Path).Distinct(StringComparer.Ordinal).ToArray();
        // The full required set must fit. Never silently truncate coverage to the first N paths.
        if(paths.Length==0 || paths.Length>authorized.Policy.MaxFiles)throw new ModelRequestFailure(ModelErrorKind.BudgetExceeded);
        var nativeMode=Enum.TryParse<NativeReviewMode>(config["ReviewEngine:NativePipeline:Mode"],true,out var configuredNative)
            ?configuredNative:NativeReviewMode.Off;
        if(nativeMode!=NativeReviewMode.Off && nativePipeline is not null)
        {
            var diffHash=ReviewInputIdentity.Hash(System.Text.Json.JsonSerializer.Serialize(changes.Select(c=>new{c.Path,Diff=ReviewInputIdentity.Hash(c.Diff),c.Generated,c.TooLarge}).OrderBy(c=>c.Path,StringComparer.Ordinal)));
            var profileHash=ReviewInputIdentity.Hash(System.Text.Json.JsonSerializer.Serialize(profile));
            var capabilityHash=ModelCapabilityStore.Fingerprint(ModelCapabilityStore.Identity(model));
            var budgetHash=ReviewInputIdentity.Hash(System.Text.Json.JsonSerializer.Serialize(new{profile.TimeoutSeconds,profile.ConcurrentFiles,profile.ModelRetryCount,profile.MaxOutputTokens}));
            try
            {
                var nativePublishAllowed=nativeMode is NativeReviewMode.Pilot or NativeReviewMode.Default
                    && frozen.PublishAllowed && invocation.PublishToMergeRequest;
                var native=await nativePipeline.ExecuteAsync(new(run,authorized.Scope,authorized.Actor,nativeMode,diffHash,authorized.Hash,profileHash,capabilityHash,budgetHash,
                    "native-review-v1",nativePublishAllowed,model.Id),ct);
                database.AppendReviewEvent(run,$"Native pipeline: {native.State}؛ انتخاب {native.Selected}؛ کامل {native.Completed}؛ خطا {native.Failed}.");
                if(nativeMode is NativeReviewMode.Pilot or NativeReviewMode.Default)
                {
                    var completed=database.History(id:run).Single();
                    if(publication is not null)await NativeReviewSideEffectPolicy.ExecuteMutationAsync(
                        new(NativeReviewOperation.Publication,nativeMode,completed.Origin,frozen.PublishAllowed && invocation.PublishToMergeRequest),
                        async()=>{await publication.PublishAsync(run,ct);});
                    return new(request,completed.Findings,completed.FilesReviewed);
                }
            }
            catch(Exception error) when(nativeMode is NativeReviewMode.PreviewOnly or NativeReviewMode.Shadow && error is not OperationCanceledException and not ReviewLeaseLostException)
            {database.AppendReviewEvent(run,$"Native pipeline در حالت {nativeMode} کامل نشد: {error.GetType().Name}.","Warning");}
        }
        database.AppendReviewEvent(run,"فایل‌های درخواست آماده شدند؛ در حال بررسی توان اتصال مدل و آماده‌سازی برنامه‌ریز است.",total:paths.Length);
        var capability=await runtime.CapabilityForRunAsync(run,model,ct,AgentRole.Orchestrator);
        if(ReviewModelProtocol.Select(capability,true) is null)throw new PlannerProtocolUnavailableException();
        var budget=new AgentBudget(MaxTokens:Math.Max(1,config.GetValue<long?>("ReviewEngine:Agentic:MaxTokens") ?? 120000),
            MaxRequests:Math.Max(1,config.GetValue<int?>("ReviewEngine:Agentic:MaxRequests") ?? 40),TimeoutSeconds:Math.Min(profile.TimeoutSeconds,1800));
        EffectiveAdaptivePolicy? effective=null;
        if(selection.Features.Tuning)
        {
            var baseline=tuning.Initialize(user,authorized,capability,AgentRole.Orchestrator,new(capability.ObservedInputTokens,
                Concurrency:profile.ConcurrentFiles,TimeoutSeconds:profile.ModelTimeoutSeconds,RetryCount:Math.Min(5,profile.ModelRetryCount)),budget,profile.AdaptiveManualOverrides.ToHashSet());
            AdaptiveTuningDiagnostic? observation=null;
            if(tuningCoordinator is not null)observation=await tuningCoordinator.ObserveAsync(user,authorized,baseline,capability,
                profile.Domains.Where(d=>d.ModelId.HasValue).Select(d=>d.ModelId!.Value).Append(model.Id).ToHashSet(),profile.AdaptiveManualOverrides.ToHashSet(),ct);
            effective=tuning.FreezeRun(user,authorized,baseline.ScopeKey,run);
            database.SaveSnapshot(request.ConnectionId,$"adaptive-diagnostic:{run}",new AdaptiveTuningDiagnostic(effective.Version.Id,effective.Version.Hash,observation?.Reason ?? effective.Reason,true));
        }
        using var settings=AdaptiveExecutionContext.Push(effective?.Version.Settings);
        using var tuningBudget=effective is {IsCanary:true,CandidateId:{} candidate}?tuning.BudgetScope(user,authorized,candidate):null;
        if(effective is not null)
        {
            profile=System.Text.Json.JsonSerializer.Deserialize<ReviewProfile>(System.Text.Json.JsonSerializer.Serialize(profile))!;
            var value=effective.Version.Settings;
            if(!profile.AdaptiveManualOverrides.Contains("TimeoutSeconds"))profile.ModelTimeoutSeconds=Math.Min(value.TimeoutSeconds,budget.TimeoutSeconds);
            if(!profile.AdaptiveManualOverrides.Contains("RetryPolicy"))profile.ModelRetryCount=value.RetryCount;
            if(!profile.AdaptiveManualOverrides.Contains("ResearchDepth"))budget=budget with{MaxDepth=Math.Min(budget.MaxDepth,value.ResearchDepth)};
            if(!profile.AdaptiveManualOverrides.Contains("RoleModelAssignment"))
                foreach(var domain in profile.Domains.Where(d=>d.ModelId is null))
                    if(value.RoleModels?.TryGetValue(domain.Key,out var assignment)==true && catalog.Snapshot().Models.Any(m=>m.Id==assignment && m.Enabled))domain.ModelId=assignment;
        }
        scheduler.Initialize(user,authorized,run,new("بازبینی تغییرات در نسخهٔ ثابت؛ ابتدا قرارداد و فراخوان‌ها را بررسی کن، یافته را مستقل راستی‌آزمایی کن و ابهام را صریح نگه دار.",paths,profile.Domains.Select(d=>d.Key).ToArray()),budget,selection.Features);
        database.AppendReviewEvent(run,"بازبینی Agentic آغاز شد؛ مدل و اندازهٔ ورودی بر اساس توان مشاهده‌شده انتخاب شدند.",total:paths.Length);
        var models=profile.Domains.Where(d=>d.ModelId.HasValue).Select(d=>d.ModelId!.Value).Append(model.Id).ToHashSet();
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();policies.Revalidate(user,authorized);
                var advance=await orchestrator.AdvanceAsync(user,authorized,run,model,profile,ct);
                var checkpoint=scheduler.Read(user,authorized,run);
                if(checkpoint.State.Report is { } report)
                {
                    var findings=AgenticFindingProjection.Verified(checkpoint.State,id=>evidence.ResolveEvidence(user,authorized,run,id).Evidence).Where(profile.Accepts).ToArray();
                    var completedFiles=report.Coverage.GroupBy(c=>c.Path).Count(g=>g.All(c=>c.Coverage==CoverageState.Complete));
                    database.FinishReview(run,report.Status,completedFiles,findings);
                    database.AppendReviewEvent(run,$"بازبینی Agentic پایان یافت: {report.Status}.",completed:completedFiles,total:paths.Length);
                    if(frozen.PublishAllowed && publication is not null)
                    {
                        try{await publication.PublishAsync(run,ct);}
                        catch(Exception error)when(error is not ReviewLeaseLostException)
                        {database.AppendReviewEvent(run,"انتشار کامل نشد؛ گزارش و اختیار اولیه برای تلاش مجدد محفوظ‌اند.","Warning");}
                    }
                    return new(request,findings,report.Coverage.Select(c=>c.Path).Distinct().Count());
                }
                database.AppendReviewEvent(run,$"برنامهٔ بازبینی: {advance.Tasks.Count} وظیفه؛ {advance.Tasks.Count(t=>t.Result is not null)} نتیجه ذخیره شده است.");
                await orchestrator.RunChildrenAsync(user,authorized,run,model.Id,models,profile,ct);
            }
        }
        catch(PlannerProtocolUnavailableException){throw;}
        catch(OperationCanceledException)
        {
            var stopped=scheduler.Stop(user,authorized,run,"Cancelled");
            var report=ReviewAggregation.Build(stopped.State,id=>evidence.ResolveEvidence(user,authorized,run,id).Evidence,false);
            scheduler.Finish(user,authorized,run,stopped.Revision,report);
            database.FinishReview(run,"Cancelled",0,[],"بازبینی لغو شد؛ شواهد مرحله‌ای محفوظ‌اند.");throw;
        }
    }
}
