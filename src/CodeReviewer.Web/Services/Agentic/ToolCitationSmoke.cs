using System.Text.Json;

namespace CodeReviewer.Web.Services.Agentic;

public static class ToolCitationSmoke
{
    public static async Task<bool> RunAsync(IServiceProvider services,IConfiguration config,ReviewRun original,string path,CancellationToken ct)
    {
        var user=EngineeringKnowledgeSetup.LocalOwner(config);var catalog=services.GetRequiredService<ConnectionCatalogStore>().Snapshot();
        var connection=catalog.Sources.Single(c=>c.Id==original.MergeRequest.ConnectionId && c.Enabled);
        if(connection.Provider!="GitLab") throw new NotSupportedException("این smoke برای GitLab است.");
        using var client=services.GetRequiredService<IHttpClientFactory>().CreateClient(ServiceHttp.SourceControlClientName);
        client.BaseAddress=new Uri(connection.BaseUrl.TrimEnd('/')+"/");client.Timeout=TimeSpan.FromSeconds(20);client.DefaultRequestHeaders.Add("PRIVATE-TOKEN",connection.Token);
        var endpoint=$"api/v4/projects/{Uri.EscapeDataString(original.MergeRequest.RepositoryId)}/merge_requests/{original.MergeRequest.Number}";
        async Task<string?> Observe(CancellationToken token) {using var json=await GitLabProvider.Get(client,endpoint,token);return json.RootElement.GetProperty("sha").GetString();}
        Console.WriteLine(JsonSerializer.Serialize(new {Phase="ObserveCurrentHead"}));
        var head=await Observe(ct) ?? throw new InvalidOperationException("head معتبر دریافت نشد.");
        var scope=new RepositoryScope(connection.Id,original.MergeRequest.RepositoryId,head);
        var policy=services.GetRequiredService<RepositoryPolicyResolver>().Resolve(user,scope,
            new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.Documentation},[],20,12000));
        var db=services.GetRequiredService<SqlDataStore>();var run=db.StartReview(original.MergeRequest with {Sha=head},"diagnostic","ToolCitationSmoke",new());
        try
        {
            Console.WriteLine(JsonSerializer.Serialize(new {Phase="BindTaskAndReadWitness"}));
            var lease=services.GetRequiredService<ReviewStepStore>().Begin(run,head,"citation-smoke","diagnostic","metadata-only",Guid.NewGuid())!;
            var tools=services.GetRequiredService<ReviewToolGateway>().Bind(user,policy,run,lease,3);
            var args=tools.RegisterArguments(new(head,[path],[],[]));
            var result=await tools.InvokeAsync(new(lease.TaskId,ReviewToolKind.ReadFileAtSha,scope,policy.Actor,args,12000),ct);
            if(result.Evidence.Count==0) {Console.WriteLine(JsonSerializer.Serialize(new {Status="NoWitness",Coverage=result.Coverage.ToString()}));return false;}
            var evidence=result.Evidence.OrderByDescending(e=>e.StartLine).First();var content=services.GetRequiredService<RepositoryEvidenceStore>().ResolveEvidence(user,policy,run,evidence.Id).Chunk;
            Console.WriteLine(JsonSerializer.Serialize(new {Phase="ValidateWitness",Witnesses=result.Evidence.Count}));
            var claim=new CitationClaim(evidence.Id,evidence.Kind,evidence.Path,evidence.StartLine,evidence.EndLine,evidence.SourceVersion,evidence.Content.ContentHash,content.Text);
            var validator=services.GetRequiredService<CitationValidator>();var anchors=new Dictionary<string,IReadOnlySet<int>>();
            var valid=await validator.ValidateAsync(user,policy,run,claim,Observe,anchors,ct);
            Task<string?> FrozenHead(CancellationToken token)=>Task.FromResult<string?>(head);
            var badLine=await validator.ValidateAsync(user,policy,run,claim with {EndLine=claim.EndLine+1000},FrozenHead,anchors,ct);
            var badHash=await validator.ValidateAsync(user,policy,run,claim with {ContentHash=new string('0',64)},FrozenHead,anchors,ct);
            var missing=await validator.ValidateAsync(user,policy,run,claim with {EvidenceId=Guid.NewGuid()},FrozenHead,anchors,ct);
            var deletion=await validator.ValidateAsync(user,policy,run,claim with {Deletion=true},FrozenHead,anchors,ct);
            Console.WriteLine(JsonSerializer.Serialize(new {Status="CitationSmoke",scope.RepositoryId,Head=head,Path=path,result.Coverage,ValidWitness=valid.ValidWitness,
                InvalidLineRejected=!badLine.ValidWitness,HashMismatchRejected=!badHash.ValidWitness,MissingWitnessRejected=!missing.ValidWitness,
                DeletionCannotVerify=!deletion.CanSupportVerification,DeletionCannotInline=!deletion.CanInline,InlineWithoutAddedAnchor=valid.CanInline,
                PublicationCalls=0,ModelCalls=0}));
            return valid.ValidWitness && !badLine.ValidWitness && !badHash.ValidWitness && !missing.ValidWitness && !deletion.CanSupportVerification && !deletion.CanInline && !valid.CanInline;
        }
        finally {db.FinishReview(run,"DiagnosticCompleted",0,[]);db.DeleteReview(run);}
    }
}
