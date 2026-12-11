using System.Security.Claims;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticBusinessKnowledgeTests
{
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static ProjectContext Context()=>new(){Name="fixture",Architecture="layered",Boundaries="backend authorization",Features=[new(){Name="Orders",PathPrefixes=["src/Orders/"],
        Exceptions=["draft orders may be empty"],Scenarios=[new("submit validated order","saved","src/Orders/Save.cs",10,"fixture","/orders")]}]};
    private static ReviewProfile Profile()=>new(){Id=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),BusinessRules="An approved order must preserve its total."};
    private static ClaimsPrincipal User(string name,bool admin=false)=>new(new ClaimsIdentity(admin?
        [new Claim(ClaimTypes.NameIdentifier,name),new Claim(ClaimTypes.Role,"Admin")]:[new Claim(ClaimTypes.NameIdentifier,name)],"fixture"));
    private sealed class Fixture:IDisposable
    {
        public AgenticSqlDatabase Sql {get;}=new();public SqlDataStore Db {get;}public ConnectionCatalogStore Catalog {get;}
        public SourceConnection Source {get;}=new(){Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};
        public ClaimsPrincipal Reader {get;}=User("reader");public ClaimsPrincipal Owner {get;}=User("owner",true);
        public RepositoryAccessStore Access {get;}public RepositoryPolicyResolver Resolver {get;}public BusinessRuleStore Rules {get;}
        public AuthorizedRetrievalPolicy OwnerPolicy {get;}public AuthorizedRetrievalPolicy ReaderPolicy {get;}
        public ProjectContextStore Contexts {get;}public BusinessKnowledgeRetriever Retriever {get;}
        public Fixture()
        {
            Db=Sql.CreateStore();Catalog=new(Sql.Protection,Sql.Configuration,Db);Catalog.Upsert(Source);Access=new(Sql.Configuration);
            foreach(var actor in new[]{Reader,Owner}) Access.SetGrant(Owner,Source.Id,"repo",RepositoryAccessStore.Actor(actor),true);
            Resolver=new(Access,Catalog);var policy=new RetrievalPolicy(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.BusinessRule},[],20,12000);
            OwnerPolicy=Resolver.Resolve(Owner,new(Source.Id,"repo",Sha),policy);ReaderPolicy=Resolver.Resolve(Reader,OwnerPolicy.Scope,policy);
            Rules=new(Sql.Configuration,Sql.Protection,Resolver);Contexts=new(Db);Retriever=new(Rules,Contexts,Resolver);Contexts.Save(Source.Id,"repo",Context());
        }
        public void Dispose()=>Sql.Dispose();
    }
    [Fact]
    public void ForFilePreservesScenariosBoundariesPathsAndExceptionsWithoutSharingMutableLists()
    {
        var context=Context();var file=context.ForFile("src/Orders/Save.cs");var feature=Assert.Single(file.Features);
        Assert.Equal(context.Boundaries,file.Boundaries);Assert.Equal(context.Architecture,file.Architecture);
        Assert.Equal(context.Features[0].Scenarios,feature.Scenarios);Assert.Equal(context.Features[0].PathPrefixes,feature.PathPrefixes);
        Assert.Equal(context.Features[0].Exceptions,feature.Exceptions);feature.Scenarios.Clear();feature.PathPrefixes.Clear();feature.Exceptions.Clear();
        Assert.Single(context.Features[0].Scenarios);Assert.Single(context.Features[0].Exceptions);
        var historical=JsonSerializer.Deserialize<ProjectContext>("{\"Features\":[{\"Name\":\"legacy\",\"PathPrefixes\":[\"src/\"]}]}")!;
        historical.Validate();Assert.Empty(historical.Features[0].Exceptions);
        context.Features[0].Scenarios.Add(null!);Assert.Throws<ArgumentException>(()=>context.Validate());
    }
    [SqlServerFact]
    public void ImportIsIdempotentHypothesisEncryptedAndExplicitApprovalCreatesImmutableVersion()
    {
        using var f=new Fixture();var imported=f.Rules.Import(f.Owner,f.OwnerPolicy,Context(),Profile());
        Assert.Equal(2,imported.Count);Assert.All(imported,r=>Assert.Equal(BusinessRuleAuthority.Hypothesis,r.Authority));
        var again=f.Rules.Import(f.Owner,f.OwnerPolicy,Context(),Profile());Assert.Equal(imported.Select(r=>r.RuleId),again.Select(r=>r.RuleId));
        Assert.Equal(2,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BusinessRuleVersions"));
        var rule=imported.First();var approved=f.Rules.Save(f.Owner,f.OwnerPolicy,rule.RuleId,rule.Rule,true,1);
        Assert.Equal(2,approved.Version);Assert.Equal(BusinessRuleAuthority.VerifiedRule,approved.Authority);Assert.Equal(RepositoryAccessStore.Actor(f.Owner),approved.Actor);
        Assert.Equal(3,f.Rules.Read(f.Reader,f.ReaderPolicy).Count);f.Db.Initialize();Assert.Equal(1,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.AppMigrations WHERE Id='agentic-business-rules-v1'"));
        Assert.Equal(0,f.Sql.Scalar("SELECT COUNT(*) FROM dbo.BusinessRuleVersions WHERE ProtectedRule LIKE '%approved order%'"));
        Assert.Throws<InvalidOperationException>(()=>f.Rules.Save(f.Owner,f.OwnerPolicy,rule.RuleId,rule.Rule,true,1));
        Assert.Throws<UnauthorizedAccessException>(()=>f.Rules.Save(f.Reader,f.ReaderPolicy,Guid.NewGuid(),rule.Rule,true,0));
    }
    [SqlServerFact]
    public void ApprovedRuleAndHypothesisAreDistinguishedAndConflictRequiresKnowledge()
    {
        using var f=new Fixture();var draft=BusinessKnowledge.Import(Context(),Profile())[0] with {Origin=BusinessRuleOrigin.HumanDecision,SourceReference="owner:acceptance"};
        f.Rules.Save(f.Owner,f.OwnerPolicy,Guid.NewGuid(),draft,true,0);
        var result=f.Retriever.Retrieve(f.Reader,f.ReaderPolicy,"src/Orders/Save.cs",Profile());
        Assert.Contains(result.Rules,r=>r.Authority==BusinessRuleAuthority.VerifiedRule);Assert.Contains(result.Rules,r=>r.Authority==BusinessRuleAuthority.Hypothesis);
        Assert.Empty(result.Questions);Assert.Single(result.Context.Features[0].Scenarios);Assert.Single(result.Context.Features[0].Exceptions);
        f.Rules.Save(f.Owner,f.OwnerPolicy,Guid.NewGuid(),draft with {Acceptance="reject the same validated order"},true,0);
        result=f.Retriever.Retrieve(f.Reader,f.ReaderPolicy,"src/Orders/Save.cs",Profile());
        Assert.Equal(CoverageState.Partial,result.Coverage);Assert.Contains(result.Questions,q=>q.Code=="NeedKnowledge");
    }
    [SqlServerFact]
    public void ChangedLegacySourceDoesNotReuseOldApprovalAndMissingKnowledgeStaysUnknown()
    {
        using var f=new Fixture();var original=Assert.Single(f.Rules.Import(f.Owner,f.OwnerPolicy,Context(),new()));
        f.Rules.Save(f.Owner,f.OwnerPolicy,original.RuleId,original.Rule,true,1);
        var changed=Context();changed.Features[0].Scenarios=[new("submit validated order","new acceptance")];f.Contexts.Save(f.Source.Id,"repo",changed);
        var result=f.Retriever.Retrieve(f.Reader,f.ReaderPolicy,"src/Orders/Save.cs",new());
        Assert.DoesNotContain(result.Rules,r=>r.Authority==BusinessRuleAuthority.VerifiedRule);
        Assert.Contains(result.Questions,q=>q.Code=="RuleSourceChanged");Assert.Contains(result.Questions,q=>q.Code=="UnknownBusinessKnowledge");
    }
    [SqlServerFact]
    public async Task ConcurrentApprovalsCannotOverwriteTheSameVersion()
    {
        using var f=new Fixture();var id=Guid.NewGuid();var draft=BusinessKnowledge.Import(Context(),Profile())[0];
        var results=await Task.WhenAll(Enumerable.Range(0,2).Select(_=>Task.Run(()=>
        {
            try {f.Rules.Save(f.Owner,f.OwnerPolicy,id,draft,true,0);return true;}catch(InvalidOperationException) {return false;}
        })));
        Assert.Single(results,r=>r);Assert.Single(f.Rules.Read(f.Reader,f.ReaderPolicy));
    }
    [SqlServerFact]
    public void EngineeringStandardsDoNotInventBusinessAcceptance()
    {
        using var f=new Fixture();var draft=new BusinessRuleDraft("engineering.solid","",[],EngineeringKnowledgeSetup.Standards[1],[],[],BusinessRuleOrigin.HumanDecision,"owner:solid",BusinessRuleCategory.EngineeringStandard);
        f.Rules.Save(f.Owner,f.OwnerPolicy,Guid.NewGuid(),draft,true,0);
        var result=f.Retriever.Retrieve(f.Reader,f.ReaderPolicy,"src/Orders/Save.cs",new());
        Assert.Contains(result.Rules,r=>r.Authority==BusinessRuleAuthority.VerifiedRule && r.Rule.Category==BusinessRuleCategory.EngineeringStandard);
        Assert.Contains(result.Questions,q=>q.Code=="UnknownBusinessKnowledge");Assert.Equal(CoverageState.Partial,result.Coverage);
    }
    [SqlServerFact]
    public void RevokeCrossRepositoryAndSecretKnowledgeAreRejected()
    {
        using var f=new Fixture();f.Rules.Import(f.Owner,f.OwnerPolicy,Context(),Profile());
        f.Access.SetGrant(f.Owner,f.Source.Id,"other",RepositoryAccessStore.Actor(f.Reader),true);
        var other=f.Resolver.Resolve(f.Reader,f.ReaderPolicy.Scope with {RepositoryId="other"},f.ReaderPolicy.Policy);
        Assert.Empty(f.Rules.Read(f.Reader,other));
        var restricted=f.Resolver.Resolve(f.Reader,f.ReaderPolicy.Scope,f.ReaderPolicy.Policy with {ExcludedPrefixes=["src/Orders/"]});
        Assert.Throws<UnauthorizedAccessException>(()=>f.Retriever.Retrieve(f.Reader,restricted,"src/Orders/Save.cs",Profile()));
        f.Access.SetGrant(f.Owner,f.Source.Id,"repo",RepositoryAccessStore.Actor(f.Reader),false);
        Assert.Throws<UnauthorizedAccessException>(()=>f.Retriever.Retrieve(f.Reader,f.ReaderPolicy,"src/Orders/Save.cs",Profile()));
        var secret=BusinessKnowledge.Import(Context(),Profile())[0] with {Acceptance="-----BEGIN PRIVATE KEY-----\nsynthetic\n"};
        Assert.Throws<UnauthorizedAccessException>(()=>f.Rules.Save(f.Owner,f.OwnerPolicy,Guid.NewGuid(),secret,false,0));
    }
}
