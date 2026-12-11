namespace CodeReviewer.Web.Services.Agentic;

// Development CLI only. Uses the actual Windows operator and an existing repository grant;
// it neither creates grants nor changes the web authentication scheme.
public static class LocalAgenticReviewStart
{
    public static async Task<Guid> StartAsync(IServiceProvider services,IConfiguration config,ReviewRun previous,CancellationToken ct)
    {
        var user=EngineeringKnowledgeSetup.LocalOwner(config);
        var access=services.GetRequiredService<RepositoryAccessStore>();
        var request=previous.MergeRequest;
        if(access.Revision(user,request.ConnectionId,request.RepositoryId) is null)
            throw new UnauthorizedAccessException("مجوز موجود اپراتور برای این مخزن لازم است.");
        var database=services.GetRequiredService<SqlDataStore>();
        var profile=database.Profiles().Single(p=>p.Id==previous.Profile!.Id);
        if(profile.EngineMode!=ReviewEngineMode.Agentic || services.GetRequiredService<ReviewEngineRouter>().Select(profile.EngineMode).Selected!=ReviewEngineMode.Agentic
            || !AgenticFeatureSnapshot.Read(config).Retrieval)
            throw new InvalidOperationException("موتور Agentic و بازیابی زمینه باید فعال باشند.");
        var source=services.GetRequiredService<SourceControlService>();
        var maxFiles=Math.Clamp(config.GetValue<int?>("ReviewEngine:Agentic:MaxFiles") ?? 20,1,256);
        var candidates=await source.GetOpenRequestsAsync(request.ConnectionId,request.RepositoryId,ct);
        var requestedNumber=config.GetValue<int?>("LocalReviewNumber");
        var available=new List<(MergeRequestItem Request,int Files)>();
        foreach(var candidate in candidates.Where(r=>!requestedNumber.HasValue || r.Number==requestedNumber.Value))
        {
            var changes=await source.GetChangesAsync(candidate.ConnectionId,candidate.RepositoryId,candidate.Number,ct);
            var paths=changes.Where(c=>!c.Generated && RepositoryContentSafety.AllowsPath(c.Path))
                .Select(c=>c.Path).Distinct(StringComparer.Ordinal).Count();
            if(paths is >0 && paths<=maxFiles)available.Add((candidate,paths));
        }
        var selected=available.OrderBy(c=>c.Request.Number==request.Number?0:1).ThenBy(c=>c.Files).FirstOrDefault();
        if(selected.Request is null)throw new InvalidOperationException("درخواست باز متناسب با سقف فایل Agentic پیدا نشد؛ پوشش فایل‌ها محدود نمی‌شود.");
        var catalog=services.GetRequiredService<ConnectionCatalogStore>().Snapshot();
        var run=await services.GetRequiredService<ReviewStartService>().StartAsync(user,
            new(selected.Request.ConnectionId,selected.Request.RepositoryId,selected.Request.Number,
                profile.ModelId ?? catalog.DefaultModelId,profile.Id,false,ExpectedSha:selected.Request.Sha),ct);
        database.AppendReviewEvent(run,"آزمون محلی با هویت واقعی اپراتور Windows و مجوز موجود مخزن آغاز شد؛ انتشار غیرفعال است.");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Status="AgenticQueued",RunId=run,MergeRequest=selected.Request.Number,
            selected.Files,PublishToMergeRequest=false,Authentication="VerifiedLocalDatabaseOwner"}));
        return run;
    }
}
