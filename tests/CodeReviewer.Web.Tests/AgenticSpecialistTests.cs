using System.Net;
using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;
using CodeReviewer.Runner.Contracts;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;

namespace CodeReviewer.Web.Tests;

public class AgenticSpecialistTests
{
    private const string Head="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private sealed class Source:ISourceControlProvider
    {
        public const string Project="<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>";
        public const string Oracle="try { new OrderService().Execute(null); return 0; } catch { return 1; }\n";
        public string Kind=>"GitLab";public int Reads;public Action? AfterRead;public bool Defect;public bool SandboxFixture;public bool LiveSandbox;
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)
        {
            Reads++;AfterRead?.Invoke();var text=r.Path switch{"Program.cs" when LiveSandbox=>Oracle,"App.csproj"=>LiveSandbox?Project:"<Project Sdk=\"Microsoft.NET.Sdk\" />","src/OutsideCaller.cs"=>Defect?"class OutsideCaller { void Call() { new OrderService().Execute(null); } }\n":"class OutsideCaller { void Call() { new OrderService().Execute(); } }\n",_=>Defect?"class OrderService { public void Execute(string value) { value.Trim(); } }\n":"class OrderService { public void Execute() {} }\n"};
            return Task.FromResult(new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,text,ReviewStepStore.Hash(text)));
        }
        public Task<RepositoryTreeResult> ReadTreeAtShaAsync(SourceConnection c,RepositoryTreeRequest r,CancellationToken ct)
            =>Task.FromResult(new RepositoryTreeResult(r.Sha,CoverageState.Complete,LiveSandbox?[new("src/OrderService.cs",Head,null),new("App.csproj",Head,null),new("Program.cs",Head,null)]:SandboxFixture?[new("src/OrderService.cs",Head,null),new("App.csproj",Head,null)]:[new("src/OrderService.cs",Head,null),new("tests/OrderServiceTests.cs",Head,null)]));
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>Task.FromResult<IReadOnlyList<MergeRequestItem>>([new(c.Id,repo,1,"fixture",Head,"https://example.invalid","fixture")]);
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class Models:IHttpClientFactory
    {
        public List<string> Bodies {get;}=[];public Action? BeforeResponse {get;set;}public bool Forged;public bool RejectNative;public bool Delegate;public bool VerifyDefect;public bool MultiFileRepair;public bool BadFirstRepair;public bool AlwaysBadRepair;public bool UseMemory;
        public HttpClient CreateClient(string name)=>new(new Handler(this));
        private sealed class Handler(Models owner):HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                var body=await request.Content!.ReadAsStringAsync(ct);owner.Bodies.Add(body);owner.BeforeResponse?.Invoke();
                using var wire=JsonDocument.Parse(body);var prompt=wire.RootElement.GetProperty("messages").EnumerateArray().Single(m=>m.GetProperty("role").GetString()=="user").GetProperty("content").GetString()!;
                var native=wire.RootElement.TryGetProperty("tools",out _);
                if(native && owner.RejectNative)return new(HttpStatusCode.BadRequest){Content=new StringContent("{\"error\":{\"code\":\"unsupported_tools\"}}",System.Text.Encoding.UTF8,"application/json")};
                if(prompt.Contains("UntrustedRepairData",StringComparison.Ordinal))
                {
                    using var repair=JsonDocument.Parse(prompt);var input=repair.RootElement;var patch="";var changes=new List<PatchFile>();
                    foreach(var file in input.GetProperty("RelatedFiles").EnumerateArray())
                    {
                        var path=file.GetProperty("Path").GetString()!;var before=file.GetProperty("Text").GetString()!;
                        if(path!="src/OrderService.cs" && !(path=="src/OutsideCaller.cs" && owner.MultiFileRepair))continue;
                        var after=path=="src/OrderService.cs"?before.Replace("value.Trim();","value?.Trim();"):before.Replace("Execute(null)","Execute(string.Empty)");
                        if(owner.AlwaysBadRepair || owner.BadFirstRepair && input.GetProperty("RepairRound").GetInt32()==0)after=after.Replace("value?.Trim();","value?Trim();");
                        patch+=$"--- a/{path}\n+++ b/{path}\n@@ -1 +1 @@\n-{before}+{after}";
                        changes.Add(new(path,ReviewStepStore.Hash(before),ReviewStepStore.Hash(after)));
                    }
                    var draft=new RepairDraft(input.GetProperty("Claim").GetProperty("Id").GetGuid(),"کنترل null در قرارداد و caller",patch,changes,[],[new("tests/OrderServiceTests.cs","ورودی null خطا ندهد","new OrderService().Execute(null);")]);
                    var result=new SpecialistReply(SpecialistReplyKind.Finish,null,null,[],[],[],Repair:draft);
                    object repairMessage=native?new{role="assistant",content=(string?)null,tool_calls=new[]{new{id="call_repair",type="function",function=new{name="finish_review",arguments=JsonSerializer.Serialize(new{payload=AgentContractJson.Write(result)})}}}}:new{role="assistant",content=AgentContractJson.Write(result)};
                    return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{id="fixture",@object="chat.completion",created=1,model="scripted",choices=new[]{new{index=0,message=repairMessage,finish_reason=native?"tool_calls":"stop"}},usage=new{prompt_tokens=100,completion_tokens=80,total_tokens=180}}),System.Text.Encoding.UTF8,"application/json")};
                }
                using var data=JsonDocument.Parse(prompt[..prompt.IndexOf("\nData: ",StringComparison.Ordinal)]);
                var role=data.RootElement.GetProperty("Role").GetString();var domain=data.RootElement.GetProperty("Domain").ValueKind==JsonValueKind.Null?"correctness":data.RootElement.GetProperty("Domain").GetString()!;
                JsonElement ReadSection(string value){using var section=JsonDocument.Parse(value);return section.RootElement.Clone();}
                var evidence=prompt[(prompt.IndexOf("\nData: ",StringComparison.Ordinal)+7)..].Split('\n',StringSplitOptions.RemoveEmptyEntries)
                    .Select(ReadSection).Where(e=>e.TryGetProperty("Authority",out var authority) && authority.GetString()=="UntrustedRepositoryEvidence").ToArray();
                var outside=evidence.FirstOrDefault(e=>e.GetProperty("Path").GetString()=="src/OutsideCaller.cs");
                SpecialistReply reply;
                if(role=="ContextScout" && owner.Delegate)
                    reply=new(SpecialistReplyKind.Subtask,null,null,[],[],[],new(Guid.NewGuid(),AgentActionKind.CreateTask,"بررسی مستقل تست caller",AgentRole.DomainReviewer,"correctness",[],[],new(MaxRequests:1,MaxToolCalls:1,MaxTasks:1,MaxDepth:0,MaxTokens:2000,TimeoutSeconds:120),"پس از تست قرارداد","caller نیاز به تحقیق دارد"));
                else if(role=="DomainReviewer" && owner.UseMemory && !prompt.Contains("HistoricalMemoryNeedsHeadRevalidation",StringComparison.Ordinal))
                    reply=new(SpecialistReplyKind.Tool,ReviewToolKind.SearchReviewMemory,new(Head,["src/OrderService.cs"],[],[],1,4000,1),[],[],[]);
                else if(role is "ContextScout" or "FindingVerifier" && outside.ValueKind==JsonValueKind.Undefined)
                    reply=new(SpecialistReplyKind.Tool,ReviewToolKind.ReadFileAtSha,new(Head,["src/OutsideCaller.cs"],[],[],1,1000,1),[],[],[]);
                else if(role=="FindingVerifier")
                {
                    var primary=evidence.First(e=>e.GetProperty("Path").GetString()=="src/OrderService.cs");
                    CitationClaim Cite(JsonElement e,string text)=>new(e.GetProperty("Id").GetGuid(),EvidenceSourceKind.HeadCode,e.GetProperty("Path").GetString()!,1,1,Head,e.GetProperty("ContentHash").GetString()!,text);
                    var assessments=data.RootElement.GetProperty("Candidates").EnumerateArray().Select(c=>new FindingAssessment(c.GetProperty("Id").GetGuid(),owner.VerifyDefect?FindingDecision.Verified:FindingDecision.Rejected,
                        "caller نمونهٔ معتبر می‌سازد","قرارداد در caller رعایت شده","فراخوانی از مسیر معتبر انجام می‌شود",
                        [Cite(primary,owner.VerifyDefect?"class OrderService { public void Execute(string value) { value.Trim(); } }\n":"class OrderService { public void Execute() {} }\n"),Cite(outside,owner.VerifyDefect?"class OutsideCaller { void Call() { new OrderService().Execute(null); } }\n":"class OutsideCaller { void Call() { new OrderService().Execute(); } }\n")],[outside.GetProperty("Id").GetGuid()])).ToArray();
                    reply=new(SpecialistReplyKind.Finish,null,null,[],[new("src/OrderService.cs","correctness",CoverageState.Complete)],[],Assessments:assessments);
                }
                else
                {
                    var e=outside.ValueKind!=JsonValueKind.Undefined?outside:evidence[0];var id=e.GetProperty("Id").GetGuid();var path=e.GetProperty("Path").GetString()!;
                    reply=new(SpecialistReplyKind.Finish,null,null,[new(Guid.NewGuid(),role=="ContextScout"?AgentClaimKind.Hypothesis:AgentClaimKind.FindingCandidate,"قرارداد caller نیاز به بررسی مستقل دارد",[owner.Forged?Guid.NewGuid():id])],
                        [new(path,domain,CoverageState.Partial,"verification مستقل انجام نشده")],["IndependentFindingVerificationRequired"]);
                }
                object message=native?new{role="assistant",content=(string?)null,tool_calls=new[]{new{id="call_fixture",type="function",function=new{name=reply.Kind==SpecialistReplyKind.Subtask?"request_subtask":reply.Kind==SpecialistReplyKind.Tool?reply.Tool.ToString():"finish_review",arguments=JsonSerializer.Serialize(new{payload=reply.Kind==SpecialistReplyKind.Tool?JsonSerializer.Serialize(reply.Arguments):AgentContractJson.Write(reply)})}}}}:
                    new{role="assistant",content=AgentContractJson.Write(reply)};
                var json=JsonSerializer.Serialize(new{id="fixture",@object="chat.completion",created=1,model="scripted",choices=new[]{new{index=0,message,finish_reason=native?"tool_calls":"stop"}},usage=new{prompt_tokens=100,completion_tokens=80,total_tokens=180}});
                return new(HttpStatusCode.OK){Content=new StringContent(json,System.Text.Encoding.UTF8,"application/json")};
            }
        }
    }
    private sealed class SandboxModels:IHttpClientFactory
    {
        public HttpClient CreateClient(string name)=>new(new Handler());
        private sealed class Handler:HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                var input=(await request.Content!.ReadFromJsonAsync<SandboxRequest>(ct))!;
                var broken=input.Files.Values.Any(s=>s.Contains("value?Trim();",StringComparison.Ordinal));
                var original=input.Files.Values.Any(s=>s.Contains("value.Trim();",StringComparison.Ordinal));
                var state=broken?SandboxState.BuildFailed:original?SandboxState.TestsFailed:SandboxState.Passed;
                SandboxStage[] stages=broken?[new("restore",0,true),new("build",1,true)]:[new("restore",0,true),new("build",0,true),new("test",original?1:0,true)];
                var result=new SandboxResult(input.ExecutionId,input.RunId,input.SnapshotSha,input.SnapshotHash,input.PatchHash,input.PresetId,state,stages,
                    broken?"build: exit=1; CS1002":"",false,new string('e',64),10,broken?"BuildFailed":original?"TestsFailed":"PresetPassed");
                return new(HttpStatusCode.OK){Content=JsonContent.Create(result)};
            }
        }
    }
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public Source Source {get;}=new();public Models Models {get;}=new();
        public ClaimsPrincipal User {get;}=new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,"reader"),new Claim(ClaimTypes.Role,"Admin")],"fixture"));
        public AuthorizedRetrievalPolicy Policy {get;}public RepositoryAccessStore Access {get;}public OrchestratorSchedulerStore Store {get;}
        public SpecialistAgentRunner Runner {get;}public Guid Run {get;}public AiConnection Small {get;}public AiConnection Large {get;}
        public ReviewTerminalAggregator Aggregator {get;}public RepairArtifactStore Repairs {get;}
        public ReviewProfile Profile {get;}public HashSet<Guid> Allowed {get;}
        private readonly IDisposable lease;
        public Fixture(bool twoModels=true,bool native=false,int smallInput=7000,bool repair=false,bool approvedKnowledge=false,bool repairValidation=false,bool liveSandbox=false)
        {
            Db=Sql.CreateStore();var catalog=new ConnectionCatalogStore(Sql.Protection,Sql.Configuration,Db);
            var source=new SourceConnection{Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};catalog.Upsert(source);
            catalog.Upsert(new AiConnection{Name="small",Endpoint="https://small.invalid/v1",Model="small",ApiKey="fixture"});
            Small=catalog.Snapshot().Models.Single();
            if(twoModels)catalog.Upsert(new AiConnection{Name="large",Endpoint="https://large.invalid/v1",Model="large",ApiKey="fixture"});
            Large=twoModels?catalog.Snapshot().Models.Single(m=>m.Id!=Small.Id):Small;Allowed=[Small.Id,Large.Id];
            Profile=new(){EngineMode=ReviewEngineMode.Agentic,MaxOutputTokens=1024,ModelRetryCount=0,ModelTimeoutSeconds=10,
                Domains=[new(){Key="correctness",ModelId=Large.Id},new(){Key="security",ModelId=Large.Id},new(){Key="business",ModelId=Large.Id}]};
            Access=new(Sql.Configuration);Access.SetGrant(User,source.Id,"repo",RepositoryAccessStore.Actor(User),true);var resolver=new RepositoryPolicyResolver(Access,catalog);
            Policy=resolver.Resolve(User,new(source.Id,"repo",Head),new(true,liveSandbox?new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.BusinessRule,EvidenceSourceKind.ReviewMemory}:new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Test,EvidenceSourceKind.BusinessRule},[],20,16000));
            Run=Db.StartReview(new(source.Id,"repo",1,"fixture",Head,"https://example.invalid","fixture"),"scripted",profile:Profile);
            var root=new ReviewLease(Run,Guid.NewGuid(),1);Sql.Execute("INSERT dbo.ReviewJobs(RunId,Payload,State,LeaseOwner,LeaseFence,LeaseExpiresUtc) VALUES(@run,'{}','Running',@owner,1,DATEADD(minute,10,SYSUTCDATETIME()))",("@run",Run),("@owner",root.Owner));lease=ReviewLeaseContext.Push(root);
            var cache=new RepositoryEvidenceStore(Sql.Configuration,Sql.Protection,resolver);Store=new(Sql.Configuration,Sql.Protection,resolver,cache);
            Store.Initialize(User,Policy,Run,new("بررسی تغییر",["src/OrderService.cs"],["correctness","security","business"]),new(),new(Enabled:true,Retrieval:true,Repair:repair,Memory:liveSandbox));
            var reader=new RepositorySourceReader(resolver,catalog,[Source]);var rules=new BusinessRuleStore(Sql.Configuration,Sql.Protection,resolver);
            if(approvedKnowledge)rules.Save(User,Policy,Guid.NewGuid(),new("null-input","",[],"null input must not throw",[],[new("Execute(null)","no exception")],BusinessRuleOrigin.HumanDecision,"owner:synthetic-acceptance"),true,0);
            var business=new BusinessKnowledgeRetriever(rules,new(Db),resolver);var memory=new ReviewMemorySearch(Sql.Configuration,resolver,new(Sql.Configuration,Sql.Protection,resolver,Db),new(Sql.Configuration,Sql.Protection,resolver,Db));
            var gateway=new ReviewToolGateway(Sql.Configuration,resolver,reader,cache,new(reader,cache,resolver),business,Db,memory:memory);
            var caps=new ModelCapabilityStore(Sql.Configuration);
            foreach(var model in catalog.Snapshot().Models)caps.Save(new(Guid.NewGuid(),ModelCapabilityStore.Identity(model),CapabilityStatus.Supported,native?CapabilityStatus.Supported:CapabilityStatus.Unsupported,native?ModelProtocol.NativeTools:ModelProtocol.ValidatedPlan,
                40000,model.Id==Small.Id?smallInput:16000,model.Id==Small.Id?1024:2048,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddHours(1),TokenParameter:native?TokenParameter.MaxCompletionTokens:TokenParameter.MaxTokens,ProbeState:ProbeState.Ready,Plan:CapabilityStatus.Supported));
            var budgets=new ModelBudgetStore(Sql.Configuration);var runtime=new CalibratedModelRuntime(new(caps,catalog,Models),caps,budgets,Db,catalog);
            Repairs=new(Sql.Configuration,Sql.Protection,resolver);
            Source.SandboxFixture=repairValidation;
            Source.LiveSandbox=liveSandbox;
            var sandboxConfig=new ConfigurationBuilder().AddConfiguration(Sql.Configuration).AddInMemoryCollection(new Dictionary<string,string?>{{"Sandbox:Endpoint","http://localhost:5197"},{"Sandbox:Token",new string('t',40)}}).Build();
            if(liveSandbox)
            {
                sandboxConfig["Sandbox:DefaultOracleId"]="fixture";sandboxConfig["Sandbox:Oracles:0:Id"]="fixture";sandboxConfig["Sandbox:Oracles:0:Version"]="v1";
                sandboxConfig["Sandbox:Oracles:0:TargetedPreset"]="fixture-contract";sandboxConfig["Sandbox:Oracles:0:RegressionPreset"]="fixture-contract";
                sandboxConfig["Sandbox:Oracles:0:ProtectedPaths:0"]="Program.cs";sandboxConfig["Sandbox:Oracles:0:ProtectedPaths:1"]="App.csproj";
                sandboxConfig["Sandbox:Oracles:0:ContentHash"]=SandboxRequest.HashFiles(new Dictionary<string,string>{{"Program.cs",AgenticSpecialistTests.Source.Oracle},{"App.csproj",AgenticSpecialistTests.Source.Project}});
            }
            var sandbox=repairValidation?new SandboxPatchValidation(Repairs,resolver,reader,Db,new(sandboxConfig,Sql.Protection,Repairs),new(liveSandbox?new LiveSandboxModels():new SandboxModels(),sandboxConfig),sandboxConfig):null;
            Runner=new(Store,new(Sql.Configuration,Sql.Protection),gateway,cache,runtime,budgets,catalog,Models,business,memory,Db,new(cache,new(cache,resolver),resolver),reader,Repairs,sandbox);
            Aggregator=new(Store,cache,reader,Db);
        }
        public PlanAction Add(AgentRole role=AgentRole.ContextScout,string? domain=null,IReadOnlyList<Guid>? evidence=null,IReadOnlyList<string>? paths=null)
        {
            var a=new PlanAction(Guid.NewGuid(),AgentActionKind.CreateTask,"بررسی قرارداد caller",role,domain,[],evidence ?? [],new(MaxRequests:4,MaxToolCalls:4,MaxTokens:20000,TimeoutSeconds:120),"پس از بررسی شواهد","شاهد مستقل لازم است",Paths:paths);
            Store.AcceptPlan(User,Policy,Run,Store.Read(User,Policy,Run).Revision,new(Run,Policy.Scope,[a]));return a;
        }
        public Task<CompactAgentResult> Execute(PlanAction a)=>Runner.RunAsync(User,Policy,Run,a.Id,Small.Id,Allowed,Profile,default);
        public void Dispose(){lease.Dispose();Sql.Dispose();}
    }
    private sealed class LiveSandboxModels:IHttpClientFactory
    {
        private readonly CodeReviewer.SandboxRunner.DockerSandboxExecutor runner=new("mcr.microsoft.com/dotnet/sdk:8.0.425-bookworm-slim",[new("fixture-contract","App.csproj",ConsoleContract:true)]);
        public HttpClient CreateClient(string name)=>new(new Handler(runner));
        private sealed class Handler(CodeReviewer.SandboxRunner.DockerSandboxExecutor runner):HttpMessageHandler
        {protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>new(HttpStatusCode.OK){Content=JsonContent.Create(await runner.ExecuteAsync((await request.Content!.ReadFromJsonAsync<SandboxRequest>(ct))!,ct))};}
    }
    private sealed class CyclePlanner:IReviewPlanner
    {
        public int Calls;
        public Task<ReviewPlan> DecideAsync(PlannerTurn turn,CancellationToken ct)
        {
            Calls++;var tasks=turn.State.Tasks;var last=tasks.LastOrDefault();
            var kind=tasks.Count switch{0=>AgentActionKind.CreateTask,1=>AgentActionKind.CreateTask,2=>AgentActionKind.RequestVerification,3=>AgentActionKind.RequestRepair,_=>AgentActionKind.Complete};
            AgentRole? role=tasks.Count switch{0=>AgentRole.ContextScout,1=>AgentRole.DomainReviewer,2=>AgentRole.FindingVerifier,3=>AgentRole.RepairAgent,_=>null};
            var refs=tasks.Count is 2 or 3?last!.Result!.EvidenceIds:[];
            var claims=tasks.Count is 2 or 3?tasks.SelectMany(t=>t.Result?.Claims ?? []).Where(c=>c.Kind==AgentClaimKind.FindingCandidate).Select(c=>c.Id).ToArray():[];
            var action=new PlanAction(Guid.NewGuid(),kind,"تحقیق مرحلهٔ "+tasks.Count,role,role==AgentRole.DomainReviewer?"correctness":null,last is null?[]:[last.Action.Id],refs,
                new(MaxRequests:4,MaxToolCalls:8,MaxTokens:30000,TimeoutSeconds:120),"پس از شاهد مستقل","نتیجهٔ مرحلهٔ قبل بررسی شد",FindingIds:claims);
            return Task.FromResult(new ReviewPlan(turn.RunId,turn.Policy.Scope,[action]));
        }
    }
    [SandboxFact]
    public async Task EndToEndTwoObservedModelsApprovedRuleTrustedMemoryReplanAndRealPatchOracle()
    {
        using var f=new Fixture(repair:true,approvedKnowledge:true,repairValidation:true,liveSandbox:true);f.Source.Defect=true;f.Models.VerifyDefect=true;f.Models.UseMemory=true;
        var catalog=new ConnectionCatalogStore(f.Sql.Protection,f.Sql.Configuration,f.Db);var resolver=new RepositoryPolicyResolver(f.Access,catalog);
        Task<Guid> historicalTask;
        using(ExecutionContext.SuppressFlow())historicalTask=Task.Run(()=>{
            var id=f.Db.StartReview(new(f.Policy.Scope.ConnectionId,"repo",2,"historical",Head,"https://example.invalid","fixture"),"fixture");
            f.Db.FinishReview(id,"Completed",1,[new("correctness","high",.9,"src/OrderService.cs",1,"null contract","null input throws","guard null")]);return id;});
        var historical=await historicalTask;
        var uid=f.Db.History(id:historical).Single().Findings.Single().FindingUid!.Value;
        new FindingJudgmentStore(f.Sql.Configuration,f.Sql.Protection,resolver,f.Db).RecordJudgment(f.User,f.Policy,historical,uid,FindingFeedbackLabel.Valid);
        var planner=new CyclePlanner();var orchestrator=new ReviewOrchestrator(f.Store,planner,f.Runner,f.Aggregator);
        for(var i=0;i<5;i++){await orchestrator.AdvanceAsync(f.User,f.Policy,f.Run,f.Small,f.Profile,default);await orchestrator.RunChildrenAsync(f.User,f.Policy,f.Run,f.Small.Id,f.Allowed,f.Profile,default);}
        var state=f.Store.Read(f.User,f.Policy,f.Run).State;Assert.Equal(5,planner.Calls);Assert.Equal(4,state.Tasks.Count);Assert.Equal("Incomplete",state.Report!.Status);
        Assert.Contains(state.Tasks,t=>t.Binding!.Capability.Identity.ConnectionId==f.Small.Id);Assert.Contains(state.Tasks,t=>t.Binding!.Capability.Identity.ConnectionId==f.Large.Id);
        Assert.Contains(state.Tasks.SelectMany(t=>t.Result?.Memories ?? []),m=>m.Trust==MemoryTrust.VerifiedFinding.ToString());
        Assert.Contains(state.Report.Findings,finding=>finding.Decision==FindingDecision.Verified);
        var artifact=Assert.Single(f.Repairs.List(f.User,f.Policy,f.Run));var validation=f.Repairs.Validations(f.User,f.Policy,f.Run,artifact.Proposal.Id).Last();
        Assert.Equal(RepairStage.FullyValidated,validation.Stage);Assert.NotEmpty(artifact.ReplacementFiles!);
        Assert.Equal(3,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BuildExecutions"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelReservations WHERE IsSettled=0"));
        Assert.True(f.Sql.Scalar("SELECT MAX(ChargedTokens-MaxTokens) FROM dbo.ModelBudgetAccounts")<=0);Assert.False(state.Report.PublicationAuthorized);Assert.False(state.Report.ReleaseApproved);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.Findings")); // historical only; no publication or workspace mutation
    }

    [SqlServerFact]
    public async Task RepairReceivesCompilerDiagnosticsAndStopsAtTwoRevisionsOrModelBudget()
    {
        foreach(var scenario in new[]{(AlwaysBad:false,Requests:4,Expected:2),(AlwaysBad:true,Requests:4,Expected:3),(AlwaysBad:false,Requests:1,Expected:1)})
        {
            using var f=new Fixture(smallInput:16000,repair:true,approvedKnowledge:true,repairValidation:true);
            f.Source.Defect=true;f.Models.VerifyDefect=true;f.Models.BadFirstRepair=true;f.Models.AlwaysBadRepair=scenario.AlwaysBad;
            var review=f.Add(AgentRole.DomainReviewer,"correctness");var reviewed=await f.Execute(review);var claim=Assert.Single(reviewed.Claims);
            var verification=new PlanAction(Guid.NewGuid(),AgentActionKind.RequestVerification,"بررسی caller مستقل",AgentRole.FindingVerifier,null,[review.Id],reviewed.EvidenceIds,
                new(MaxRequests:4,MaxToolCalls:4,MaxTokens:20000,TimeoutSeconds:120),"پس از شاهد مستقل","احراز شرط",FindingIds:[claim.Id]);
            f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[verification]));var verified=await f.Execute(verification);
            var action=new PlanAction(Guid.NewGuid(),AgentActionKind.RequestRepair,"اصلاح bounded با نتیجهٔ build",AgentRole.RepairAgent,null,[verification.Id],verified.EvidenceIds,
                new(MaxRequests:scenario.Requests,MaxToolCalls:8,MaxTokens:30000,TimeoutSeconds:120),"پس از validation یا سقف اصلاح","اصلاح خطای ساخت",FindingIds:[claim.Id]);
            f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[action]));
            var result=await f.Execute(action);Assert.Equal(AgentTaskState.Succeeded,result.State);
            Assert.Equal(scenario.Expected,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairProposals"));
            Assert.Equal(scenario.Expected,result.Usage.Requests);Assert.Equal(scenario.Expected*3,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BuildExecutions"));
            if(scenario.Expected>1)Assert.Contains("CS1002",f.Models.Bodies.Last());
            Assert.DoesNotContain("BuildAndTestsNotExecuted",result.Unknowns);
        }
    }

    [SqlServerFact]
    public async Task RepairRequiresVerifiedFindingAndProducesSingleMultiFileOrExampleOnlyArtifacts()
    {
        foreach(var scenario in new[]{(Native:false,Multi:false,Knowledge:true),(Native:true,Multi:true,Knowledge:true),(Native:false,Multi:false,Knowledge:false)})
        {
            using var f=new Fixture(native:scenario.Native,smallInput:16000,repair:true,approvedKnowledge:scenario.Knowledge);
            f.Source.Defect=true;f.Models.VerifyDefect=true;f.Models.MultiFileRepair=scenario.Multi;
            var reviewer=f.Add(AgentRole.DomainReviewer,"correctness");var reviewed=await f.Execute(reviewer);var claim=Assert.Single(reviewed.Claims);
            var action=new PlanAction(Guid.NewGuid(),AgentActionKind.RequestRepair,"اصلاح قرارداد ورودی",AgentRole.RepairAgent,null,[reviewer.Id],reviewed.EvidenceIds,
                new(MaxRequests:4,MaxToolCalls:8,MaxTokens:30000,TimeoutSeconds:120),"پس از پیشنهاد و کنترل patch","یافته باید تأیید شود",FindingIds:[claim.Id]);
            Assert.Throws<ArgumentException>(()=>f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[action])));
            var verification=new PlanAction(Guid.NewGuid(),AgentActionKind.RequestVerification,"راستی‌آزمایی caller",AgentRole.FindingVerifier,null,[reviewer.Id],reviewed.EvidenceIds,
                new(MaxRequests:4,MaxToolCalls:4,MaxTokens:20000,TimeoutSeconds:120),"پس از بررسی مستقل","شاهد فعلی لازم است",FindingIds:[claim.Id]);
            f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[verification]));
            var verified=await f.Execute(verification);Assert.Equal(FindingDecision.Verified,Assert.Single(verified.Verifications!).Decision);
            action=action with{Dependencies=[verification.Id],EvidenceIds=verified.EvidenceIds};
            f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[action]));
            var result=await f.Execute(action);Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Contains("BuildAndTestsNotExecuted",result.Unknowns);
            var artifactId=Guid.ParseExact(Assert.Single(result.Unknowns,s=>s.StartsWith("RepairArtifact:",StringComparison.Ordinal))["RepairArtifact:".Length..],"N");
            var artifact=f.Repairs.Read(f.User,f.Policy,f.Run,artifactId);
            Assert.Equal(scenario.Multi?2:1,artifact.Proposal.Files.Count);Assert.Single(artifact.Tests);Assert.Contains("کنترل null",artifact.Explanation);
            Assert.Equal(scenario.Knowledge?RepairStage.Proposed:RepairStage.ExampleOnly,artifact.Proposal.Stage);
            var validation=Assert.Single(f.Repairs.Validations(f.User,f.Policy,f.Run,artifactId));
            Assert.Equal(scenario.Knowledge?RepairStage.ApplyValidated:RepairStage.ExampleOnly,validation.Stage);
            var requests=f.Models.Bodies.Count;await f.Execute(action);Assert.Equal(requests,f.Models.Bodies.Count);
            Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.RepairProposals"));
        }
    }

    [SqlServerFact]
    public async Task TerminalAggregationPersistsCoverageActualAttemptTraceAndDeletesWithTheReview()
    {
        using var f=new Fixture();var reviewer=f.Add(AgentRole.DomainReviewer,"correctness");await f.Execute(reviewer);
        var stop=new PlanAction(Guid.NewGuid(),AgentActionKind.Complete,"پایان تحقیق",null,null,[],[],new(),"پایان","نتیجه آماده است");
        f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[stop]));
        var end=await f.Aggregator.FinishAsync(f.User,f.Policy,f.Run,default);var report=end.State.Report!;
        Assert.Equal("Incomplete",report.Status);Assert.Contains(report.Coverage,c=>c.Domain=="security" && c.Coverage==CoverageState.Partial);
        Assert.Single(report.ModelAttempts!);Assert.Equal("DomainReviewer",report.ModelAttempts![0].Role);
        Assert.Equal(100,report.ModelAttempts[0].InputTokens);Assert.False(report.ReleaseApproved);Assert.False(report.PublicationAuthorized);
        Assert.Equal(end.Revision,(await f.Aggregator.FinishAsync(f.User,f.Policy,f.Run,default)).Revision);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentRuns WHERE State='Incomplete'"));
        f.Db.FinishReview(f.Run,"Incomplete",0,[]);f.Sql.Execute("UPDATE dbo.ReviewJobs SET State='Completed' WHERE RunId=@run",("@run",f.Run));
        Assert.Equal(ReviewDeleteResult.Deleted,f.Db.DeleteReview(f.Run));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts"));Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.OrchestratorSessions"));
    }
    [SqlServerFact]
    public async Task NativeAndJsonVerifierReadAnIndependentCallerAndReconcileTheCandidate()
    {
        foreach(var native in new[]{false,true})
        {
            using var f=new Fixture(native:native);var reviewer=f.Add(AgentRole.DomainReviewer,"correctness");var candidate=await f.Execute(reviewer);
            var claim=Assert.Single(candidate.Claims);var action=new PlanAction(Guid.NewGuid(),AgentActionKind.RequestVerification,"راستی‌آزمایی مستقل caller",AgentRole.FindingVerifier,null,[reviewer.Id],candidate.EvidenceIds,
                new(MaxRequests:4,MaxToolCalls:4,MaxTokens:20000,TimeoutSeconds:120),"پس از شاهد مخالف","فرضیه باید مستقل بررسی شود",FindingIds:[claim.Id]);
            f.Store.AcceptPlan(f.User,f.Policy,f.Run,f.Store.Read(f.User,f.Policy,f.Run).Revision,new(f.Run,f.Policy.Scope,[action]));
            var result=await f.Execute(action);Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Empty(result.Claims);
            var verdict=Assert.Single(result.Verifications!);Assert.Equal(FindingDecision.Rejected,verdict.Decision);Assert.Equal("IndependentCounterexample",verdict.Reason);
            Assert.Equal(2,result.Usage.Requests);Assert.Equal(2,result.Usage.ToolCalls);
            Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks WHERE Role='FindingVerifier'"));
        }
    }
    [SqlServerFact]
    public async Task NativeAndJsonChildRequestsUseTheSameHostAssignedParentAndBounds()
    {
        foreach(var native in new[]{false,true})
        {
            using var f=new Fixture(twoModels:false,native:native);f.Models.Delegate=true;var parent=f.Add();var result=await f.Execute(parent);
            Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Contains("ChildInvestigationRequested",result.Unknowns);
            var child=f.Store.Read(f.User,f.Policy,f.Run).State.Tasks.Single(t=>t.Action.Id!=parent.Id);
            Assert.Equal(parent.Id,child.Action.ParentTaskId);Assert.Equal(AgentTaskState.Ready,child.State);Assert.Single(f.Models.Bodies);
            Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks"));
        }
    }
    [SqlServerFact]
    public async Task SingleAndTwoModelsExecuteAllRolesAndDiscoverOutsideTheDiff()
    {
        foreach(var two in new[]{false,true})
        {
            using var f=new Fixture(two);var scout=f.Add();var result=await f.Execute(scout);
            Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Contains(result.CheckedScopes,s=>s.Path=="src/OutsideCaller.cs");Assert.Equal(2,result.Usage.Requests);
            Assert.Equal(2,result.Usage.ToolCalls);Assert.All(result.Claims,c=>Assert.Equal(AgentClaimKind.Hypothesis,c.Kind));
            foreach(var domain in new[]{"correctness","security","business"})
            {
                var a=f.Add(AgentRole.DomainReviewer,domain,result.EvidenceIds);var review=await f.Execute(a);
                Assert.Equal(AgentTaskState.Succeeded,review.State);Assert.All(review.Claims,c=>Assert.Equal(AgentClaimKind.FindingCandidate,c.Kind));
                Assert.Equal(CoverageState.Partial,review.Coverage);
                var binding=f.Store.Read(f.User,f.Policy,f.Run).State.Tasks.Single(t=>t.Action.Id==a.Id).Binding!;
                Assert.Equal(f.Large.Id,binding.Capability.Identity.ConnectionId);Assert.Equal(20000,binding.Budget.MaxTokens);
                if(domain=="business")Assert.Contains("UnknownBusinessKnowledge",review.Unknowns);
            }
            var saved=f.Store.Read(f.User,f.Policy,f.Run).State.Tasks.Single(t=>t.Action.Id==scout.Id);
            Assert.Equal(f.Small.Id,saved.Binding!.Capability.Identity.ConnectionId);Assert.True(f.Source.Reads>0);
            Assert.Equal(4,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentTasks")); // task موازی/جعلی اضافه نشده
            Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.Findings")); // پیشنهاد مدل به یافتهٔ تأییدشده تبدیل نشده
        }
    }

    [SqlServerFact]
    public async Task AcceptedChildResultIsReusedWithoutFurtherModelOrSourceCalls()
    {
        using var f=new Fixture();var a=f.Add();var first=await f.Execute(a);var requests=f.Models.Bodies.Count;var reads=f.Source.Reads;
        Assert.Equal(AgentContractJson.Write(first),AgentContractJson.Write(await f.Execute(a)));Assert.Equal(requests,f.Models.Bodies.Count);Assert.Equal(reads,f.Source.Reads);
    }

    [SqlServerFact]
    public async Task ForgedFindingReferenceCannotBecomeASuccessfulChild()
    {
        using var f=new Fixture();f.Models.Forged=true;var result=await f.Execute(f.Add(AgentRole.DomainReviewer,"security"));
        Assert.Equal(AgentTaskState.Failed,result.State);Assert.Empty(result.Claims);Assert.Equal(CoverageState.Partial,result.Coverage);
    }

    [SqlServerFact]
    public async Task RevocationDuringSourceReadPreventsModelDelivery()
    {
        using var f=new Fixture();f.Source.AfterRead=()=>f.Access.SetGrant(f.User,f.Policy.Scope.ConnectionId,"repo",RepositoryAccessStore.Actor(f.User),false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Execute(f.Add()));Assert.Empty(f.Models.Bodies);
    }

    [SqlServerFact]
    public async Task TombstoneDuringModelResponseCannotProduceAcceptedClaim()
    {
        using var f=new Fixture();f.Models.BeforeResponse=()=>f.Sql.Execute("UPDATE dbo.ContextChunks SET Tombstoned=1");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>f.Execute(f.Add(AgentRole.DomainReviewer,"correctness")));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AgentSteps WHERE LogicalKey IS NOT NULL AND AcceptedOutput IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.ModelAttempts WHERE StepId=AgentSteps.Id)"));
    }

    [SqlServerFact]
    public async Task FailedModelAssignmentDoesNotStopAnIndependentScout()
    {
        using var f=new Fixture();var denied=f.Add(AgentRole.DomainReviewer,"security");var scout=f.Add();
        var results=await f.Runner.RunReadyAsync(f.User,f.Policy,f.Run,f.Small.Id,new HashSet<Guid>{f.Small.Id},f.Profile,default);
        Assert.Equal(AgentTaskState.Failed,results.Single(r=>r.TaskId==denied.Id).State);
        Assert.Equal(AgentTaskState.Succeeded,results.Single(r=>r.TaskId==scout.Id).State);
    }

    [SqlServerFact]
    public async Task ReviewerSelectsCompatibleModelAutomaticallyWithoutDomainOverride()
    {
        using var f=new Fixture();f.Profile.Domains.Single(d=>d.Key=="correctness").ModelId=null;
        var task=f.Add(AgentRole.DomainReviewer,"correctness");Assert.Equal(AgentTaskState.Succeeded,(await f.Execute(task)).State);
        var binding=f.Store.Read(f.User,f.Policy,f.Run).State.Tasks.Single(t=>t.Action.Id==task.Id).Binding!;
        Assert.Equal(f.Large.Id,binding.Capability.Identity.ConnectionId);Assert.Equal("AutomaticCompatibleRoleModel",binding.Reason);
    }

    [SqlServerFact]
    public async Task NativeAndJsonProvidersPerformTheSameMultiStepInvestigation()
    {
        foreach(var native in new[]{false,true})
        {
            using var f=new Fixture(native:native);var result=await f.Execute(f.Add());
            Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Contains(result.CheckedScopes,s=>s.Path=="src/OutsideCaller.cs");
            Assert.Equal(2,result.Usage.Requests);Assert.Equal(2,result.Usage.ToolCalls);
            Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE Protocol=@mode",("@mode",native?"NativeTools":"ValidatedPlan")));
            Assert.All(f.Models.Bodies,b=>Assert.Equal(native,b.Contains("\"tools\"")));
            Assert.All(f.Models.Bodies,b=>Assert.Contains(native?"max_completion_tokens":"max_tokens",b));
        }
    }

    [SqlServerFact]
    public async Task NativeRejectionHasOneBoundedJsonDowngradeInTheSameTask()
    {
        using var f=new Fixture(native:true);f.Models.RejectNative=true;var result=await f.Execute(f.Add(AgentRole.DomainReviewer,"correctness"));
        Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Equal(2,result.Usage.Requests);
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE Protocol='NativeTools' AND ErrorKind='UnsupportedCapability'"));
        Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE Protocol='ValidatedPlan'"));
    }

    [SqlServerFact]
    public async Task AssignedPathsReachBootstrapInsteadOfAlwaysReadingTheFirstSeedFile()
    {
        using var f=new Fixture(twoModels:false);
        var action=f.Add(paths:["src/OutsideCaller.cs"]);
        var result=await f.Execute(action);
        Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Equal(1,result.Usage.Requests);
        using var request=JsonDocument.Parse(Assert.Single(f.Models.Bodies));
        var prompt=request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        using var data=JsonDocument.Parse(prompt[..prompt.IndexOf("\nData: ",StringComparison.Ordinal)]);
        Assert.Equal("src/OutsideCaller.cs",data.RootElement.GetProperty("BootstrapPaths")[0].GetString());
        Assert.Contains(result.CheckedScopes,s=>s.Path=="src/OutsideCaller.cs");
    }

    [SqlServerFact]
    public async Task ReducedInputStillDeliversActualEvidenceToTheSpecialist()
    {
        using var f=new Fixture(twoModels:false,native:true,smallInput:2730);
        var result=await f.Execute(f.Add());
        Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.NotEmpty(result.EvidenceIds);
        Assert.All(f.Models.Bodies,body=>
        {
            using var request=JsonDocument.Parse(body);
            var prompt=request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            Assert.Contains("UntrustedRepositoryEvidence",prompt);Assert.Contains("\"Text\":",prompt);
        });
    }

    [SqlServerFact]
    public async Task NativeSchemaThatDoesNotFitUsesJsonWithoutClaimingNativeExecution()
    {
        using var f=new Fixture(twoModels:false,native:true,smallInput:3300);var result=await f.Execute(f.Add());
        Assert.Equal(AgentTaskState.Succeeded,result.State);Assert.Contains("NativeToolSchemaBudgetFallback",result.Unknowns);
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE Protocol='NativeTools'"));
        Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.ModelAttempts WHERE Protocol='ValidatedPlan'"));
    }

    [Fact]
    public void SpecialistCannotForgeHostUsageOrVerificationAndToolReplyMustBeWellFormed()
    {
        var reply=new SpecialistReply(SpecialistReplyKind.Finish,null,null,[],[],[]);var json=AgentContractJson.Write(reply);
        Assert.Throws<JsonException>(()=>AgentContractJson.Read<SpecialistReply>(json.Replace("\"Kind\":\"Finish\"","\"Kind\":\"Finish\",\"Usage\":{\"Requests\":0}")));
        Assert.Throws<ArgumentException>(()=>new SpecialistReply(SpecialistReplyKind.Tool,ReviewToolKind.ReadFileAtSha,null,[],[],[]).Validate());
    }
}
