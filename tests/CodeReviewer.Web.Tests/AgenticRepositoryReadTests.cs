using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CodeReviewer.Web.Services;
using CodeReviewer.Web.Services.Agentic;

namespace CodeReviewer.Web.Tests;

public class AgenticRepositoryReadTests
{
    [Theory]
    [InlineData("opened",true)]
    [InlineData("closed",false)]
    [InlineData("merged",false)]
    public async Task GitLabCurrentHeadReadsTheExactOpenRequestInsteadOfListingRequests(string state,bool open)
    {
        var factory=new CaptureFactory();factory.Add(JsonSerializer.Serialize(new{iid=6,title="synthetic",sha=Sha,state,web_url="https://example.invalid/group/repo/-/merge_requests/6",
            author=new{name="fixture"},description="",source_branch="feature",target_branch="main"}));
        var result=await new GitLabProvider(factory).GetOpenRequestAsync(Connection(),"group/repo",6,default);
        Assert.Equal(open,result is not null);if(open)Assert.Equal(Sha,result!.Sha);
        Assert.Equal("https://example.invalid/api/v4/projects/group%2Frepo/merge_requests/6",Assert.Single(factory.Urls));
    }
    private sealed class HeadProvider:ISourceControlProvider
    {
        public string Kind=>"GitLab";public int Calls;public bool Unavailable;
        public Task<MergeRequestItem?> GetOpenRequestAsync(SourceConnection c,string repo,int number,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();if(++Calls==1 || Unavailable)throw new HttpRequestException("synthetic outage");
            return Task.FromResult<MergeRequestItem?>(new(c.Id,repo,number,"synthetic",Sha,"https://example.invalid","fixture"));
        }
        public Task<IReadOnlyList<MergeRequestItem>> GetOpenRequestsAsync(SourceConnection c,string repo,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<RepositoryItem>> GetRepositoriesAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<IReadOnlyList<ChangedFile>> GetChangesAsync(SourceConnection c,string repo,int number,CancellationToken ct)=>throw new NotSupportedException();
        public Task<string> TestAsync(SourceConnection c,CancellationToken ct)=>throw new NotSupportedException();
    }
    [SqlServerFact]
    public async Task CurrentHeadRetriesOneTransientFailureAndRemainsBoundedAndCancellable()
    {
        using var sql=new AgenticSqlDatabase();var db=sql.CreateStore();var catalog=new ConnectionCatalogStore(sql.Protection,sql.Configuration,db);
        var connection=Connection();connection.Name="fixture";catalog.Upsert(connection);
        var user=new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([
            new(System.Security.Claims.ClaimTypes.NameIdentifier,"fixture"),new(System.Security.Claims.ClaimTypes.Role,"Admin")],"fixture"));
        var access=new RepositoryAccessStore(sql.Configuration);access.SetGrant(user,connection.Id,"repo",RepositoryAccessStore.Actor(user),true);
        var resolver=new RepositoryPolicyResolver(access,catalog);
        var policy=resolver.Resolve(user,new(connection.Id,"repo",Sha),new(true,new HashSet<EvidenceSourceKind>{EvidenceSourceKind.HeadCode},[],20,12000));
        var provider=new HeadProvider();var reader=new RepositorySourceReader(resolver,catalog,[provider]);
        Assert.Equal(Sha,await reader.ObserveRequestHeadAsync(user,policy,6,default));Assert.Equal(2,provider.Calls);
        provider.Unavailable=true;Assert.Null(await reader.ObserveRequestHeadAsync(user,policy,6,default));Assert.Equal(4,provider.Calls);
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>reader.ObserveRequestHeadAsync(user,policy,6,cancelled.Token));Assert.Equal(4,provider.Calls);
    }
    private const string Sha="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Tree="bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private static SourceConnection Connection()=>new(){BaseUrl="https://example.invalid",Token="secret-canary"};
    private static string FileJson(string text,string sha=Sha)=>JsonSerializer.Serialize(new {commit_id=sha,file_path="src/File.cs",encoding="base64",size=Encoding.UTF8.GetByteCount(text),
        content=Convert.ToBase64String(Encoding.UTF8.GetBytes(text)),content_sha256=ReviewStepStore.Hash(text)});
    [Theory]
    [InlineData(200,"code",Sha,RepositoryReadState.Found)]
    [InlineData(200,"binary\0text",Sha,RepositoryReadState.Binary)]
    [InlineData(200,"code",Tree,RepositoryReadState.Mismatch)]
    [InlineData(404,"code",Sha,RepositoryReadState.Missing)]
    [InlineData(403,"code",Sha,RepositoryReadState.Denied)]
    public async Task GitLabFileIsBoundToExactCommitAndFailuresContainNoContent(int status,string text,string sha,RepositoryReadState expected)
    {
        var factory=new CaptureFactory();factory.Add(FileJson(text,sha),(HttpStatusCode)status);
        var result=await new GitLabProvider(factory).ReadFileAtShaAsync(Connection(),new("group/repo",Sha,"src/File.cs"),default);
        Assert.Equal(expected,result.State);
        if(expected==RepositoryReadState.Found) Assert.Equal(text,result.Text);else Assert.Null(result.Text);
        Assert.Contains("ref="+Sha,Assert.Single(factory.Urls));Assert.DoesNotContain("secret-canary",factory.Urls[0]);
    }
    [Fact]
    public async Task FileLimitsAndTraversalAreRejectedBeforeUnsafeDelivery()
    {
        var factory=new CaptureFactory();var provider=new GitLabProvider(factory);
        await Assert.ThrowsAsync<ArgumentException>(()=>provider.ReadFileAtShaAsync(Connection(),new("repo",Sha,"../private"),default));
        await Assert.ThrowsAsync<ArgumentException>(()=>provider.ReadFileAtShaAsync(Connection(),new("repo","main","src/File.cs"),default));
        await Assert.ThrowsAsync<ArgumentException>(()=>provider.ReadFileAtShaAsync(Connection(),new("repo",Sha,"%2e%2e/private"),default));Assert.Empty(factory.Urls);
        factory.Add(FileJson(new string('x',100)));var result=await provider.ReadFileAtShaAsync(Connection(),new("repo",Sha,"src/File.cs",10),default);
        Assert.Equal(RepositoryReadState.TooLarge,result.State);Assert.Null(result.Text);
        factory.Add(new string('x',20000));result=await provider.ReadFileAtShaAsync(Connection(),new("repo",Sha,"src/File.cs",10),default);
        Assert.Equal(RepositoryReadState.TooLarge,result.State);
    }
    [Fact]
    public async Task GitHubUsesCommitTreeAndVerifiedBlobWithoutFollowingProviderUrls()
    {
        var bytes=Encoding.UTF8.GetBytes("synthetic code");var blob=Convert.ToHexStringLower(SHA1.HashData(Encoding.ASCII.GetBytes($"blob {bytes.Length}\0").Concat(bytes).ToArray()));
        var factory=new CaptureFactory();factory.Add(JsonSerializer.Serialize(new {sha=Sha,tree=new {sha=Tree,url="https://evil.invalid"}}));
        factory.Add(JsonSerializer.Serialize(new {sha=Tree,truncated=false,tree=new[]{new {path="File.cs",sha=blob,type="blob",mode="100644",size=bytes.Length,url="https://evil.invalid"}}}));
        factory.Add(JsonSerializer.Serialize(new {sha=blob,encoding="base64",content=Convert.ToBase64String(bytes)}));
        var result=await new GitHubProvider(factory).ReadFileAtShaAsync(Connection(),new("owner/repo",Sha,"File.cs"),default);
        Assert.Equal(RepositoryReadState.Found,result.State);Assert.Equal("synthetic code",result.Text);
        Assert.Equal(3,factory.Urls.Count);Assert.All(factory.Urls,u=>Assert.StartsWith("https://example.invalid/",u));
    }
    [Fact]
    public async Task GitHubWrongCommitAndTruncatedTreeDoNotReturnFalseSuccess()
    {
        var factory=new CaptureFactory();factory.Add(JsonSerializer.Serialize(new {sha=Tree,tree=new {sha=Tree}}));
        var provider=new GitHubProvider(factory);var result=await provider.ReadFileAtShaAsync(Connection(),new("owner/repo",Sha,"File.cs"),default);
        Assert.Equal(RepositoryReadState.Mismatch,result.State);Assert.Single(factory.Urls);
        factory.Add(JsonSerializer.Serialize(new {sha=Sha,tree=new {sha=Tree}}));
        factory.Add(JsonSerializer.Serialize(new {sha=Tree,truncated=true,tree=Array.Empty<object>()}));
        var tree=await provider.ReadTreeAtShaAsync(Connection(),new("owner/repo",Sha),default);Assert.Equal(CoverageState.Partial,tree.Coverage);
        Assert.Empty(tree.Entries);
    }
    [Fact]
    public async Task GitLabTreeValidatesCommitAndBoundsInventory()
    {
        var factory=new CaptureFactory();factory.Add(JsonSerializer.Serialize(new {id=Sha}));
        factory.Add(JsonSerializer.Serialize(new[]{new {path="One.cs",id=Tree,type="blob",mode="100644"},new {path="Two.cs",id=Tree,type="blob",mode="100644"}}));
        var tree=await new GitLabProvider(factory).ReadTreeAtShaAsync(Connection(),new("repo",Sha,MaxEntries:1),default);
        Assert.Equal(CoverageState.Partial,tree.Coverage);Assert.Null(Assert.Single(tree.Entries).Size);Assert.Equal(2,factory.Urls.Count);
    }
    [Fact]
    public async Task ScopedGitLabTreeUsesPinnedPathAndRejectsEscapes()
    {
        var factory=new CaptureFactory();factory.Add(JsonSerializer.Serialize(new {id=Sha}));
        factory.Add(JsonSerializer.Serialize(new[]{new {path="src/Services/Caller.cs",id=Tree,type="blob",mode="100644"}}));
        var provider=new GitLabProvider(factory);var result=await provider.ReadTreeAtShaAsync(Connection(),new("repo",Sha,RootPath:"src/Services"),default);
        Assert.Equal(CoverageState.Complete,result.Coverage);Assert.Equal("src/Services/Caller.cs",Assert.Single(result.Entries).Path);
        Assert.Contains("path=src%2FServices",factory.Urls[1]);
        await Assert.ThrowsAsync<ArgumentException>(()=>provider.ReadTreeAtShaAsync(Connection(),new("repo",Sha,RootPath:"../other"),default));
        Assert.Equal(2,factory.Urls.Count);
    }
    [Fact]
    public async Task ScopedGitHubTreeWalksAuthorizedRootWithinRequestLimit()
    {
        var factory=new CaptureFactory();factory.Add(JsonSerializer.Serialize(new {sha=Sha,tree=new {sha=Tree}}));
        factory.Add(JsonSerializer.Serialize(new {sha=Tree,truncated=false,tree=new[]{new {path="src",sha=Sha,type="tree"}}}));
        factory.Add(JsonSerializer.Serialize(new {sha=Sha,truncated=false,tree=new[]{new {path="Caller.cs",sha=Tree,type="blob",mode="100644",size=12}}}));
        var result=await new GitHubProvider(factory).ReadTreeAtShaAsync(Connection(),new("owner/repo",Sha,MaxRequests:3,RootPath:"src"),default);
        Assert.Equal(CoverageState.Complete,result.Coverage);Assert.Equal("src/Caller.cs",Assert.Single(result.Entries).Path);Assert.Equal(3,factory.Urls.Count);
    }
    [Fact]
    public void ContentHashAndGitBlobMismatchAndInvalidUtf8AreRejected()
    {
        var request=new RepositoryFileRequest("repo",Sha,"File.cs");
        Assert.Equal(RepositoryReadState.Mismatch,RepositoryReadGuard.Decode(request,Convert.ToBase64String(Encoding.UTF8.GetBytes("code")),sha256:Sha).State);
        Assert.Equal(RepositoryReadState.Mismatch,RepositoryReadGuard.Decode(request,Convert.ToBase64String(Encoding.UTF8.GetBytes("code")),gitBlob:Sha).State);
        Assert.Equal(RepositoryReadState.Binary,RepositoryReadGuard.Decode(request,Convert.ToBase64String([255,254,0])).State);
    }
    private sealed class CaptureFactory:IHttpClientFactory
    {
        private readonly Queue<(string Body,HttpStatusCode Status)> replies=[];public List<string> Urls {get;}=[];
        public void Add(string body,HttpStatusCode status=HttpStatusCode.OK)=>replies.Enqueue((body,status));
        public HttpClient CreateClient(string name)=>new(new Handler(this));
        private sealed class Handler(CaptureFactory owner):HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();owner.Urls.Add(request.RequestUri!.AbsoluteUri);var reply=owner.replies.Dequeue();
                return Task.FromResult(new HttpResponseMessage(reply.Status){Content=new StringContent(reply.Body,Encoding.UTF8,"application/json")});
            }
        }
    }
    [Fact]
    public async Task DeletedFileIsMissingAtHeadAndOnlyExplicitBaseReadReturnsOldContent()
    {
        var factory=new CaptureFactory();factory.Add("{}",HttpStatusCode.NotFound);factory.Add(FileJson("old synthetic code",Tree));var provider=new GitLabProvider(factory);
        var head=await provider.ReadFileAtShaAsync(Connection(),new("repo",Sha,"src/File.cs"),default);
        var baseline=await provider.ReadFileAtShaAsync(Connection(),new("repo",Tree,"src/File.cs"),default);
        Assert.Equal(RepositoryReadState.Missing,head.State);Assert.Null(head.Text);
        Assert.Equal(RepositoryReadState.Found,baseline.State);Assert.Equal(Tree,baseline.Sha);Assert.Contains("ref="+Tree,factory.Urls[1]);
    }
}
