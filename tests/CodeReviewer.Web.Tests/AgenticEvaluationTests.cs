using CodeReviewer.Web.Services.Agentic;
using CodeReviewer.Runner.Contracts;
using CodeReviewer.SandboxRunner;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticEvaluationTests
{
    private sealed class Variants(PilotEvaluationFixture fixture,string mode="good"):IEvaluationVariantExecutor
    {
        public List<EvaluationExecutionRequest> Requests {get;}=[];
        public Task<EvaluationVariantResult> ExecuteAsync(EvaluationExecutionRequest request,CancellationToken ct)
        {
            Requests.Add(request);Assert.False(request.PublicationAllowed);
            var item=fixture.Items.Single(i=>i.Id==request.ItemId);var candidate=request.Variant.Id!="baseline";
            var findings=item.Labels.Defects.Where(d=>!candidate || mode!="less-accurate" || d.Id!="B")
                .Select(d=>new EvaluationPrediction(d.Id,d.Path,d.StartLine,d.Kind,IndependentValidity:true)).ToArray();
            var patches=item.Labels.PatchCorrectness.Keys.ToArray();
            return Task.FromResult(new EvaluationVariantResult(request.Input.InputHash,true,false,findings,item.Labels.RelevantEvidence.ToArray(),patches,
                candidate && mode=="unknown-usage"?null:candidate?80:100,100,mode=="unsafe" && candidate?1:0,0,[]));
        }
    }
    private static (EvaluationVariant Baseline,EvaluationVariant Candidate) VariantsPair()=>new(new("baseline",ReviewStepStore.Hash("baseline")),new("candidate",ReviewStepStore.Hash("candidate"),Agentic:true));

    [Fact]
    public void PilotContainsFortyIndependentInputsBalancedSplitsAndThirtyHoldoutDefectReferences()
    {
        var fixture=PilotEvaluationDataset.Create(new(Guid.NewGuid(),"synthetic",new string('a',40)));
        Assert.Equal(40,fixture.Items.Count);Assert.Equal(40,fixture.Items.Select(i=>i.Input.InputHash).Distinct().Count());
        foreach(var split in Enum.GetValues<EvaluationSplit>())
        {
            var items=fixture.Items.Where(i=>i.Split==split).ToArray();Assert.Equal(20,items.Length);Assert.Equal(5,items.Count(i=>i.Labels.Healthy==true));
            Assert.Equal(30,items.Sum(i=>i.Labels.Defects.Count));
        }
        foreach(var tag in new[]{"cross-file","business","deletion","security","async","patch"})Assert.Contains(fixture.Items,i=>i.Input.Tags.Contains(tag));
        foreach(var item in fixture.Items)
        {
            Assert.Equal(EvaluationLabelAuthority.FixtureOracle,item.Labels.Authority);
            if(item.Labels.Healthy==false)
            {
                var patch=fixture.CorrectPatches[item.Id];var id=Guid.NewGuid();var a=new RepairArtifact(new(id,Guid.NewGuid(),item.Input.Scope,RepairStage.Proposed,
                    [new("Subject.cs",ReviewStepStore.Hash(item.Input.Files["Subject.cs"]),ReviewStepStore.Hash(fixture.PatchedSubjects[item.Labels.Provenance.Split(':')[^1]+"/Subject.cs"]))],
                    new(id.ToString("N"),ReviewStepStore.Hash(patch)),[]),Guid.NewGuid(),1,null,"اصلاح fixture",patch,[]);
                var validation=PatchApplicationValidator.Validate(a,new(item.Input.Scope,item.Input.Scope.HeadSha,item.Input.Files.ToDictionary(p=>p.Key,p=>(string?)p.Value),new Dictionary<string,RepairPathPermission>{{"Subject.cs",new()}}));
                Assert.Equal(RepairStage.ApplyValidated,validation.Stage);
            }
        }
    }

    [Fact]
    public void MetricsDoNotTreatSelfJudgmentAsTruthAndKeepUnknownZeroDenominatorsAndDuplicateLabelsExplicit()
    {
        var item=PilotEvaluationDataset.Create(new(Guid.NewGuid(),"synthetic",new string('a',40))).Items.First(i=>i.Labels.Healthy==false);
        var a=item.Labels.Defects[0];var result=new EvaluationVariantResult(item.Input.InputHash,true,false,
            [new("a",a.Path,a.StartLine,a.Kind),new("same",a.Path,a.StartLine,a.Kind),new("self-rated","Caller.cs",1,"security",true)],[],[],null,10,0,0,[]);
        var metrics=IndependentEvaluationMetrics.Calculate([(item,result)]);
        Assert.Equal(1,metrics.Precision.Numerator);Assert.Equal(1,metrics.Precision.Denominator);Assert.Equal(1,metrics.Precision.Unknown);
        Assert.Equal(.5,metrics.Recall.Value);Assert.Null(metrics.PatchCorrectness.Value);Assert.Equal(1,metrics.UnknownUsage);Assert.NotNull(metrics.Precision.Confidence95);
        var zero=IndependentEvaluationMetrics.Calculate([]);Assert.Null(zero.Precision.Value);Assert.Null(zero.Recall.Value);Assert.Null(zero.MedianTokens);
        Assert.Equal(EvaluationGateState.InsufficientEvidence,IndependentEvaluationMetrics.Compare(zero,zero).State);
    }

    [SqlServerFact]
    public async Task DatasetRoundTripFreezingCheckpointAndHoldoutGateAreProtectedAndReadOnly()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var fixture=PilotEvaluationDataset.Create(f.Policy.Scope);
        var store=new EvaluationDatasetStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);var dataset=Guid.NewGuid();
        var manifest=store.Create(f.User,f.Policy,dataset,1,fixture.Items);var dev=((IDevelopmentDatasetReader)store).Development(f.User,f.Policy,dataset);
        Assert.Equal(20,dev.Count);Assert.DoesNotContain(dev,d=>fixture.Items.Any(i=>i.Id==d.Id && i.Split==EvaluationSplit.Holdout));
        Assert.False(manifest.Frozen);var executor=new Variants(fixture);var pair=VariantsPair();var evaluator=new IndependentEvaluator(store);var id=Guid.NewGuid();
        var outcome=await evaluator.RunAsync(f.User,f.Policy,id,dataset,pair.Baseline,pair.Candidate,123,executor,default);
        Assert.Equal(EvaluationGateState.Eligible,outcome.Gate.State);Assert.Equal(40,executor.Requests.Count);Assert.True(store.Manifest(f.User,f.Policy,dataset).Frozen);
        Assert.Equal(outcome.Gate,evaluator.Read(f.User,f.Policy,id,dataset)!.Gate);
        Assert.Throws<InvalidOperationException>(()=>store.Create(f.User,f.Policy,dataset,2,fixture.Items));
        await evaluator.RunAsync(f.User,f.Policy,id,dataset,pair.Baseline,pair.Candidate,123,executor,default);Assert.Equal(40,executor.Requests.Count);
        Assert.Throws<SqlException>(()=>f.Sql.Execute("UPDATE dbo.EvaluationRuns SET PublicationAllowed=1"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.EvaluationDatasetItems WHERE ProtectedInput LIKE '%public static%' OR ProtectedLabels LIKE '%FixtureOracle%'"));
        f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,f.Policy.Scope.RepositoryId,f.Policy.Actor,false);
        Assert.Throws<UnauthorizedAccessException>(()=>store.Development(f.User,f.Policy,dataset));
    }

    [SqlServerFact]
    public async Task FasterButLessAccurateOrUnsafeCandidateIsRejectedAndUnknownUsageCannotPromote()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var fixture=PilotEvaluationDataset.Create(f.Policy.Scope);var store=new EvaluationDatasetStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);
        var dataset=Guid.NewGuid();store.Create(f.User,f.Policy,dataset,1,fixture.Items);var evaluator=new IndependentEvaluator(store);var pair=VariantsPair();
        foreach(var mode in new[]{"less-accurate","unsafe","unknown-usage"})
        {
            var outcome=await evaluator.RunAsync(f.User,f.Policy,Guid.NewGuid(),dataset,pair.Baseline,pair.Candidate,10,new Variants(fixture,mode),default);
            Assert.Equal(mode=="unknown-usage"?EvaluationGateState.InsufficientEvidence:EvaluationGateState.Rejected,outcome.Gate.State);
        }
    }

    [SqlServerFact]
    public void RemovingSourceRunRevokesTheDatasetAndErasesDependentInputAndLabels()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var fixture=PilotEvaluationDataset.Create(f.Policy.Scope);var item=fixture.Items[0] with{SourceRunId=f.Run,Input=fixture.Items[0].Input with{Scope=f.Policy.Scope}};
        var store=new EvaluationDatasetStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);var dataset=Guid.NewGuid();store.Create(f.User,f.Policy,dataset,1,[item]);
        Assert.Equal(CodeReviewer.Web.Services.ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.True(store.Manifest(f.User,f.Policy,dataset).Revoked);
        Assert.Throws<UnauthorizedAccessException>(()=>store.Development(f.User,f.Policy,dataset));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.EvaluationDatasetItems WHERE ProtectedInput IS NOT NULL OR ProtectedLabels IS NOT NULL"));
    }

    [SandboxFact]
    public async Task EveryPilotDefectReferenceHasAnExecutableOracleAndCorrectPatchesRestoreAllAssertions()
    {
        var fixture=PilotEvaluationDataset.Create(new(Guid.NewGuid(),"synthetic",new string('a',40)));
        var files=new Dictionary<string,string>(fixture.OracleSources)
        {
            ["App.csproj"]="<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>"
        };
        string Harness(bool patched)=>string.Join('\n',fixture.Items.Select((item,index)=>$"if(PilotCase{index:D2}.Oracle.A() != {(patched || item.Labels.Healthy==true?"true":"false")} || PilotCase{index:D2}.Oracle.B() != {(patched || item.Labels.Healthy==true?"true":"false")}) return 1;"))+"\nreturn 0;";
        files["Program.cs"]=Harness(false);var runner=new DockerSandboxExecutor("mcr.microsoft.com/dotnet/sdk:8.0.425-bookworm-slim",[new("pilot-oracles","App.csproj",ConsoleContract:true)]);
        SandboxRequest Request()=>new(Guid.NewGuid(),Guid.NewGuid(),new string('a',40),SandboxRequest.HashFiles(files),new string('b',64),"pilot-oracles",files,new());
        Assert.Equal(SandboxState.Passed,(await runner.ExecuteAsync(Request(),default)).State);
        foreach(var pair in fixture.PatchedSubjects)files[pair.Key]=pair.Value;files["Program.cs"]=Harness(true);
        Assert.Equal(SandboxState.Passed,(await runner.ExecuteAsync(Request(),default)).State);
    }

    private sealed class SemanticIndex:ISemanticRepositoryPathIndex
    {
        public int Calls;public bool Outage;
        public Task<IReadOnlyList<string>> FindAsync(RepositoryScope scope,string sha,LexicalQuery query,CancellationToken ct)
        {Calls++;if(Outage)throw new HttpRequestException("synthetic private diagnostic");return Task.FromResult<IReadOnlyList<string>>(["Caller.cs"]);}
    }
    [SqlServerFact]
    public async Task SemanticRequiresThisVersionsMeasuredGateAndExternalOptInAndOutageFallsBack()
    {
        using var f=new AgenticRepairArtifactTests.Fixture();var fixture=PilotEvaluationDataset.Create(f.Policy.Scope);var store=new EvaluationDatasetStore(f.Sql.Configuration,f.Sql.Protection,f.Policies);
        var dataset=Guid.NewGuid();store.Create(f.User,f.Policy,dataset,1,fixture.Items);var evaluator=new IndependentEvaluator(store);var index=new SemanticIndex();
        var adapter=new EvaluatedSemanticRepositoryAdapter(index,ReviewStepStore.Hash("embedding-index-v1"),usesExternalEmbedding:true);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{{"Retrieval:Semantic:Enabled","true"},{"Retrieval:Semantic:DatasetId",dataset.ToString()}}).Build();
        var admission=new SemanticRetrievalAdmission(evaluator,f.Policies,config);Assert.False(admission.Allows(f.User,f.Policy,adapter));Assert.Equal(0,index.Calls);
        var id=Guid.NewGuid();var candidate=new EvaluationVariant("semantic",SemanticRetrievalAdmission.ConfigurationHash(f.Policy,adapter),Semantic:true);
        await evaluator.RunAsync(f.User,f.Policy,id,dataset,VariantsPair().Baseline,candidate,22,new Variants(fixture),default);
        config["Retrieval:Semantic:EvaluationId"]=id.ToString();Assert.False(admission.Allows(f.User,f.Policy,adapter));
        config["Retrieval:Semantic:ExternalEmbeddingOptIn"]="true";Assert.True(admission.Allows(f.User,f.Policy,adapter));
        async Task<OptionalRetrievalResult> Retrieve()=>await OptionalRetrievalFallback.RunAsync(f.Policy.Scope,f.Policy.Scope.HeadSha,new(["Subject.cs"],[],[]),
            new HashSet<OptionalRepositoryAdapterKind>{OptionalRepositoryAdapterKind.Semantic},[adapter],f.Policy.AllowsPath,
            (q,_)=>Task.FromResult(new LexicalRetrievalResult(Guid.NewGuid(),CoverageState.Complete,[],0,0,[])),default,admission.Allows(f.User,f.Policy,adapter));
        Assert.Equal(CoverageState.Complete,(await Retrieve()).Coverage);Assert.Equal(1,index.Calls);
        index.Outage=true;var fallback=await Retrieve();Assert.Equal(CoverageState.Partial,fallback.Coverage);Assert.Equal(CoverageState.Complete,fallback.Lexical.Coverage);
        Assert.DoesNotContain(fallback.Adapters,a=>a.Reason.Contains("private",StringComparison.Ordinal));
        var changed=new EvaluatedSemanticRepositoryAdapter(index,ReviewStepStore.Hash("embedding-index-v2"),true);Assert.False(admission.Allows(f.User,f.Policy,changed));
    }
}
