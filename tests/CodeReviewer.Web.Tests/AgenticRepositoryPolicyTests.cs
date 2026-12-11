using System.Security.Claims;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticRepositoryPolicyTests
{
    [SqlServerFact]
    public async Task ReaderChecksAclBeforeFetchAndAgainAfterAwaitAndRejectsForeignSha()
    {
        using var fixture=new AgenticSqlDatabase();var db=fixture.CreateStore();var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var connection=new SourceConnection{Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};catalog.Upsert(connection);
        var access=new RepositoryAccessStore(fixture.Configuration);var resolver=new RepositoryPolicyResolver(access,catalog);var user=User("reader");var admin=User("owner",true);
        var sha=new string('a',40);var scope=new RepositoryScope(connection.Id,"repo",sha);access.SetGrant(admin,connection.Id,"repo",RepositoryAccessStore.Actor(user),true);
        var policy=resolver.Resolve(user,scope,Policy());var provider=new RevokingSource(()=>access.SetGrant(admin,connection.Id,"repo",RepositoryAccessStore.Actor(user),false));
        var reader=new RepositorySourceReader(resolver,catalog,[provider]);
        Assert.Equal(RepositoryReadState.Denied,(await reader.ReadFileAsync(user,policy,sha,"secrets/key",100,default)).State);Assert.Equal(0,provider.Reads);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>reader.ReadFileAsync(user,policy,new string('b',40),"File.cs",100,default));Assert.Equal(0,provider.Reads);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>reader.ReadFileAsync(user,policy,sha,"File.cs",100,default));Assert.Equal(1,provider.Reads);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>reader.ReadFileAsync(user,policy,sha,"File.cs",100,default));Assert.Equal(1,provider.Reads);
    }
    private sealed class RevokingSource(Action revoke):ISourceControlProvider
    {
        public string Kind=>"GitLab";public int Reads;
        public Task<RepositoryFileResult> ReadFileAtShaAsync(SourceConnection c,RepositoryFileRequest r,CancellationToken ct)
        {Reads++;revoke();return Task.FromResult(new RepositoryFileResult(r.Path,r.Sha,RepositoryReadState.Found,"synthetic",ReviewStepStore.Hash("synthetic")));}
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    [Fact]
    public void InvalidPolicyIsRejectedAndUntrustedLayersCannotEnableOrExpandOrganization()
    {
        Assert.False(RepositoryPolicyResolver.Combine(Policy(false),Policy(true)).Enabled);
        var reduced=RepositoryPolicyResolver.Combine(Policy(),Policy() with {Sources=new HashSet<EvidenceSourceKind>{EvidenceSourceKind.Test}});
        Assert.False(reduced.Enabled);Assert.Empty(reduced.Sources);
        Assert.Throws<ArgumentException>(()=>RepositoryPolicyResolver.Combine(Policy() with {ExcludedPrefixes=["../secret/"]}));
        Assert.Throws<ArgumentException>(()=>RepositoryPolicyResolver.Combine(Policy() with {MaxTokens=0}));
    }
    private static ClaimsPrincipal User(string name,bool admin=false)=>new(new ClaimsIdentity(
        admin ? [new Claim(ClaimTypes.NameIdentifier,name),new Claim(ClaimTypes.Role,"Admin")] : [new Claim(ClaimTypes.NameIdentifier,name)],"fixture"));
    private static RetrievalPolicy Policy(bool enabled=true,int files=10,int tokens=2000)=>new(enabled,
        new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode,EvidenceSourceKind.Documentation},["secrets/"],files,tokens);
    [SqlServerFact]
    public void GrantsAreScopedRevocableAndAnonymousAndOrdinaryUsersCannotGrant()
    {
        using var fixture=new AgenticSqlDatabase(); fixture.CreateStore(); var access=new RepositoryAccessStore(fixture.Configuration);
        var user=User("reviewer");var admin=User("owner",true);var connection=Guid.NewGuid();var actor=RepositoryAccessStore.Actor(user);
        Assert.Null(access.Revision(user,connection,"repo"));
        Assert.Throws<UnauthorizedAccessException>(()=>access.SetGrant(user,connection,"repo",actor,true));
        Assert.Throws<UnauthorizedAccessException>(()=>access.Revision(new ClaimsPrincipal(),connection,"repo"));
        access.SetGrant(admin,connection,"repo",actor,true);var revision=access.Revision(user,connection,"repo");Assert.NotNull(revision);
        Assert.Null(access.Revision(user,connection,"Repo"));Assert.Null(access.Revision(User("Reviewer"),connection,"repo"));
        Assert.Null(access.Revision(user,Guid.NewGuid(),"repo"));
        access.SetGrant(admin,connection,"repo",actor,false);Assert.Null(access.Revision(user,connection,"repo"));
        access.SetGrant(admin,connection,"repo",actor,true);Assert.NotEqual(revision,access.Revision(user,connection,"repo"));
    }
    [SqlServerFact]
    public void OrganizationLimitsCannotBeWeakenedAndRegrantInvalidatesOldAuthorization()
    {
        using var fixture=new AgenticSqlDatabase();var db=fixture.CreateStore();var catalog=new ConnectionCatalogStore(fixture.Protection,fixture.Configuration,db);
        var connection=new SourceConnection{Name="fixture",BaseUrl="https://example.invalid",Token="fixture"};catalog.Upsert(connection);
        var access=new RepositoryAccessStore(fixture.Configuration);var resolver=new RepositoryPolicyResolver(access,catalog);var user=User("reviewer");var admin=User("owner",true);
        var scope=new RepositoryScope(connection.Id,"repo","head");
        Assert.Throws<UnauthorizedAccessException>(()=>resolver.Resolve(user,scope,Policy()));
        access.SetGrant(admin,connection.Id,"repo",RepositoryAccessStore.Actor(user),true);
        var result=resolver.Resolve(user,scope,Policy(),Policy(files:100,tokens:20000) with {ExcludedPrefixes=[]},Policy(files:3));
        Assert.Equal(3,result.Policy.MaxFiles);Assert.Equal(2000,result.Policy.MaxTokens);Assert.False(result.AllowsPath("secrets/key"));
        Assert.False(result.AllowsPath("../private"));Assert.True(result.AllowsPath("src/File.cs"));
        Assert.False(resolver.Resolve(user,scope,Policy(false),Policy(true)).Policy.Enabled);
        var narrow=resolver.Resolve(user,scope,Policy(),Policy() with {Sources=new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode}});
        Assert.DoesNotContain(EvidenceSourceKind.Documentation,narrow.Policy.Sources);Assert.NotEqual(result.Hash,narrow.Hash);
        resolver.Revalidate(user,result);access.SetGrant(admin,connection.Id,"repo",RepositoryAccessStore.Actor(user),true);
        Assert.Throws<UnauthorizedAccessException>(()=>resolver.Revalidate(user,result));
        result=resolver.Resolve(user,scope,Policy());connection.BaseUrl="https://other.invalid";catalog.Upsert(connection);
        Assert.Throws<UnauthorizedAccessException>(()=>resolver.Revalidate(user,result));
        result=resolver.Resolve(user,scope,Policy());connection.Enabled=false;catalog.Upsert(connection);
        Assert.Throws<UnauthorizedAccessException>(()=>resolver.Revalidate(user,result));
    }
}
